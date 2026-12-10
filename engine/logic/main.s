; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Logic layer entry: loads the start map and the player, then runs the frame
; loop. Map changes are requested through req_map / req_x / req_y / req_facing.
;
; Screen: Mode 1. BG1 = lower map layer, BG2 = upper map layer (64×32 maps),
; BG3 = HUD text (2bpp, high priority), OBJ = player. VRAM layout: VRAM_* below.
; CGRAM: colors 0-15 = BG3 text palettes, 16-127 = map palettes 1-7,
; 128-143 = player palette (OBJ palette 0).

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "party.inc"

.import Font8x8Debug, FONT8X8_DEBUG_SIZE
.importzp core_soft_reset
.import Core_SoftReset
.import Map_Init, Map_Load, Map_FillWindow, Camera_Update, Map_ReloadTileset, unpack_buf: far
.import Player_Init, Player_Place, Player_Update
.import Chars_Load, Chars_Update, Chars_Draw
.importzp pl_x, pl_y, pl_speed, map_index
.import Text_Init, Text_Show, Text_Update
.import Sound_Init, Sound_Update, Sound_MapMusic
.import Menu_Yield
.importzp text_state, pl_moving
.import Events_Init, Events_Load, Events_Update, Events_Busy
.import Party_NewGame, MainMenu_Run, Shop_Run, req_shop_bank
.import Save_Init, Save_Load, SaveScreen_Run, req_save, req_load
.import Title_Run, Title_Restart, GameOver_Run, req_title
.exportzp req_map, req_x, req_y, req_facing, req_text, req_text_bank
.export Main_FadeOut, Main_FadeIn, Main_EnableNmi, Main_RestoreMapScreen, req_menu, req_menu_bank
.import Menu_Test, Battle_Test: far, req_battle: far, Battle_Run: far
.import Encounter_Reset
.import Effects_EnterMap: far, Effects_Frame: far, Effects_Apply: far, Effects_Base: far, fx_map: far
.import Transition_Reset: far
.import Hud_Load: far, Hud_EnterMap: far, Hud_Frame: far

; Logic_Main is declared global in core_api.inc

VRAM_MAP_CHR    = $0000                 ; BG1/BG2 4bpp tiles (loaded by Map_Load)
VRAM_BG3_CHR    = $4000
VRAM_BG3_MAP    = $4800
VRAM_BG1_MAP    = $5000
VRAM_BG2_MAP    = $5800
VRAM_OBJ_CHR    = $6000
BG3_BYTES       = (VRAM_BG1_MAP - VRAM_BG3_CHR) * 2   ; BG3 characters, map and text tiles
CGRAM_OBJ       = 128
FADE_STEP       = 3                     ; brightness steps per frame: 15 -> 0 in 5 frames

TILE_PRIORITY   = $2000
.define TEXT_ATTR(palette) (TILE_PRIORITY | ((palette) << 10))

HUD_ROW         = 1                     ; debug line at the top (the message window uses rows 17-26)
HUD_COLS        = 32

.segment "ZEROPAGE"
print_attr:     .res 2
hex_value:      .res 2
print_lead:     .res 2                  ; non-zero once a digit was printed (leading zeros)
req_map:        .res 2                  ; map change request: map index, $FFFF = none
req_x:          .res 2
req_y:          .res 2
req_facing:     .res 2
fade_level:     .res 2
req_text:       .res 2                  ; message request: address
req_text_bank:  .res 2                  ; bank, 0 = none

.segment "RODATA"
ZeroByte:       .byte 0

.segment "BSS"
nmi_on:         .res 2                  ; non-zero: Main_EnableNmi has turned the NMI on
req_menu:       .res 2                  ; menu test request (Menu_Test): script address
req_menu_bank:  .res 2                  ; bank, 0 = none
hud_line:       .res HUD_COLS * 2       ; one tilemap row

.segment "CODE"

; Entered with JML from the core after reset. A8, I16, D = $0000, DBR = $80,
; forced blank, NMI disabled.
.proc Logic_Main
        AXY16
        lda #$FFFF
        sta req_map
        stz req_text_bank
        lda #0                          ; no battle requested (a soft reset keeps WRAM)
        sta f:req_flags
        jsl Transition_Reset            ; nothing hidden
        jsr Map_Init
        jsr Events_Init
        jsr Party_NewGame               ; party, items and gold of a new game
        lda AssetStart + START_SPEED    ; the player's speed of a new game (a loaded file sets its own)
        sta pl_speed
        jsr Save_Init                   ; play time 0

        ; --- player graphics ---
        A8
        lda AssetPlayerInfo + PLINFO_CHR + 2
        sta core_arg_bank
        stz core_arg_mode
        A16
        lda AssetPlayerInfo + PLINFO_CHR_SIZE
        ldx AssetPlayerInfo + PLINFO_CHR
        ldy #VRAM_OBJ_CHR
        jsl Core_VramNow

        jsr PlayerPalette
        jsr Bg3Base
        jsr Sound_Init                  ; IPL upload: interrupts must still be off

        ; --- title screen: a new game or a loaded file (it turns the NMI on) ---
        jsr Title_Run
        bne :+
        lda AssetStart + START_X        ; new game: the start position
        sta req_x
        lda AssetStart + START_Y
        sta req_y
        lda AssetStart + START_FACING
        sta req_facing
        lda AssetStart + START_MAP
        sta req_map
:
        ; --- map screen (forced blank) ---
        jsr MapScreen
        jsr LoadMap

@frame:
        jsr Events_Update
        jsl Effects_Frame               ; tint, flash, shake, mosaic
        jsr Chars_Update
        lda text_state                  ; the player waits while a message is open or
        bne @locked                     ; the interpreter runs, but finishes a step
        jsr Events_Busy
        bcc @move
@locked:
        lda pl_moving
        beq :+
@move:
        jsr Player_Update
:       jsr OpenMenu
        lda req_title                   ; (requested by the event VM)
        beq @no_title
        cmp #2
        bne :+
        jmp GameOver_Run
:       jmp Title_Restart
@no_title:
        lda f:req_flags
        beq :+
        jsl Battle_Run                  ; (requested by the event VM or an encounter)
:       lda req_shop_bank
        beq :+
        jsr Shop_Run                    ; (requested by the event VM)
:       lda req_save
        beq :+
        jsr SaveScreen_Run              ; (requested by the event VM)
:       lda req_load                    ; (test hook: load file req_load - 1)
        beq :+
        dec a
        stz req_load
        jsr Save_Load
:       lda req_map
        inc a
        beq :+                          ; $FFFF: no request
        jsr ChangeMap
:       lda req_text_bank
        beq :+
        A8
        sta core_arg_bank
        A16
        ldx req_text
        stz req_text_bank
        jsr Text_Show
:       lda req_menu_bank
        beq :+
        jsr Menu_Test                   ; (tests: a menu screen from a script in WRAM)
:       lda f:req_battle
        beq :+
        jsl Battle_Test                 ; (tests: a battle screen from a script in WRAM)
:       jsr Camera_Update
        jsr Chars_Draw
        jsr Text_Update
        jsr Sound_Update
        jsl Hud_Frame                   ; the player's HUD
        jsr UpdateHud
        A8
        lda #^hud_line
        sta core_arg_bank
        A16
        lda #HUD_COLS * 2
        ldx #.loword(hud_line)
        ldy #VRAM_BG3_MAP + HUD_ROW * 32
        jsl Core_QueueVram

        jsl Core_WaitFrame

        lda core_soft_reset
        bne :+
        jmp @frame
:       jmp Title_Restart               ; L+R+Start+Select
.endproc

; The map screen's registers, BG3 scroll and the HUD row (forced blank). AXY16.
.proc MapScreen
        .a16
        .i16
        lda #TEXT_ATTR(0)
        sta print_attr
        jsr InitHud
        jsr UpdateHud
        A8
        lda #$80
        sta VMAIN
        A16
        lda #VRAM_BG3_MAP + HUD_ROW * 32
        sta VMADDL
        ldx #0
:       lda hud_line, x
        sta VMDATAL
        inx
        inx
        cpx #HUD_COLS * 2
        bne :-
        A8
        lda #$09                        ; mode 1, BG3 high priority
        sta BGMODE
        lda #(VRAM_BG1_MAP >> 10) << 2 | 1 ; 64×32
        sta BG1SC
        lda #(VRAM_BG2_MAP >> 10) << 2 | 1
        sta BG2SC
        lda #(VRAM_BG3_MAP >> 10) << 2  ; 32×32
        sta BG3SC
        lda #(VRAM_MAP_CHR >> 12) | (VRAM_MAP_CHR >> 12) << 4
        sta BG12NBA
        lda #VRAM_BG3_CHR >> 12
        sta BG34NBA
        lda #VRAM_OBJ_CHR >> 13         ; OBJ sizes 8×8 / 16×16
        sta OBJSEL
        stz shadow_mosaic
        lda #$17                        ; main screen: BG1, BG2, BG3, OBJ
        sta shadow_tm
        A16
        stz shadow_bg_scroll + 8
        lda #$FFFF                      ; BG3 V = -1 (see Camera_Compute)
        sta shadow_bg_scroll + 10
        rts
.endproc

; HUD font (1bpp glyphs into the low bytes of 2bpp tiles), text palette, window
; skin (forced blank). AXY16.
.proc Bg3Base
        .a16
        .i16
        A8
        lda #^Font8x8Debug
        sta core_arg_bank
        lda #1
        sta core_arg_mode
        A16
        lda #FONT8X8_DEBUG_SIZE
        ldx #.loword(Font8x8Debug)
        ldy #VRAM_BG3_CHR
        jsl Core_VramNow
        A8
        lda #^TextPalette
        sta core_arg_bank
        A16
        lda #TEXT_PALETTE_SIZE
        ldx #.loword(TextPalette)
        ldy #0
        jsl Core_CgramNow
        jsl Hud_Load                    ; the HUD's digits and terms
        jmp Text_Init
.endproc

; The player's charset palette (OBJ palette 0). AXY16.
.proc PlayerPalette
        .a16
        .i16
        A8
        lda AssetPlayerInfo + PLINFO_PALETTE + 2
        sta core_arg_bank
        A16
        lda AssetPlayerInfo + PLINFO_PALETTE_SIZE
        ldx AssetPlayerInfo + PLINFO_PALETTE
        ldy #CGRAM_OBJ
        jsl Effects_Base                ; (the palettes' own colors for the effects)
        jsl Core_CgramNow
        rts
.endproc

; The map screen again after a screen that used its VRAM (a battle: BG3 characters
; and map, BG1/BG2 tiles and maps, palettes 1-7 and OBJ palette 0): registers, the
; BG3 font, skin, an empty BG3 map with the HUD row, the tileset, the BG window
; around the camera and the player's palette. Charsets in VRAM stay. Forced blank.
; AXY16.
.proc Main_RestoreMapScreen
        .a16
        .i16
        A8                              ; BG3 characters and map (-) zero first: the
        lda #^ZeroByte                  ; font fills only the low bytes of its tiles
        sta core_arg_bank
        lda #^unpack_buf
        sta core_arg_mode
        A16
        lda #BG3_BYTES
        ldx #.loword(ZeroByte)
        ldy #.loword(unpack_buf)
        jsl Core_FillWram
        A8
        lda #^unpack_buf
        sta core_arg_bank
        stz core_arg_mode
        A16
        lda #BG3_BYTES
        ldx #.loword(unpack_buf)
        ldy #VRAM_BG3_CHR
        jsl Core_VramNow
        jsr Bg3Base
        jsr MapScreen
        jsr Map_ReloadTileset
        jsr Map_FillWindow
        lda #0                          ; the HUD at once
        jsl Hud_EnterMap
        lda #1                          ; the map screen again: Main_FadeIn applies the effects
        sta f:fx_map
        jmp PlayerPalette
.endproc

; Fade out, load map req_map with the player at (req_x, req_y) facing
; req_facing, fade in. Loading happens in forced blank; the NMIs during the
; load count as lag frames, so the lag counter is reset afterwards. AXY16.
.proc ChangeMap
        .a16
        .i16
        jsr Main_FadeOut
        ; fall through
.endproc

; ChangeMap from forced blank on.
.proc LoadMap
        .a16
        .i16
        lda req_map
        jsr Map_Load                    ; (NMI off at boot without a title screen)
        jsl Effects_EnterMap            ; the map's tint
        lda req_map
        jsr Sound_MapMusic
        jsr Events_Load
        jsr Chars_Load
        ldx req_x
        ldy req_y
        lda req_facing
        jsr Player_Place
        jsr Map_FillWindow
        jsr Chars_Draw
        jsr Encounter_Reset             ; a new wait for the map's encounters
        lda #1                          ; the HUD or the map's name
        jsl Hud_EnterMap
        lda #1                          ; the map screen: Main_FadeIn applies the effects
        sta f:fx_map
        lda #$FFFF
        sta req_map
        jsr Main_EnableNmi
        stz core_lag_frames
        stz core_perf_max
        jmp Main_FadeIn
.endproc

; Turn the NMI on (once) at the start of a V-blank, so the first frame gets a
; whole frame (an earlier NMI would find it unfinished and count a lag frame).
.proc Main_EnableNmi
        .a16
        .i16
        lda nmi_on
        bne @done
        inc nmi_on
        A8
:       lda HVBJOY                      ; bit 7: in vblank
        bmi :-
:       lda HVBJOY
        bpl :-
        lda RDNMI                       ; clear the vblank flag: the first NMI comes a frame later
        lda #$81                        ; NMI + auto-joypad read
        sta NMITIMEN
        A16
@done:
        rts
.endproc

; X opens the main menu while the player stands, no event runs, no message is
; open and the menu is allowed. AXY16.
.proc OpenMenu
        .a16
        .i16
        lda joy1_pressed
        bit #PAD_X
        beq @no
        lda text_state
        bne @no
        lda pl_moving
        bne @no
        lda req_map
        inc a
        bne @no                         ; a map change is waiting
        jsr Events_Busy
        bcs @no
        lda f:game_flags
        and #FLAG_NO_MENU
        bne @no
        jmp MainMenu_Run
@no:
        rts
.endproc

; Fade to black, then forced blank from the next V-blank on (5 + 1 frames). AXY16.
.proc Main_FadeOut
        .a16
        .i16
        lda #0                          ; leaving the map screen (if it was up)
        sta f:fx_map
        lda #15
        sta fade_level
@out:
        lda fade_level
        sec
        sbc #FADE_STEP
        sta fade_level
        A8
        sta shadow_inidisp
        A16
        jsr Menu_Yield                  ; (late in the frame, e.g. after loading: wait first)
        jsr Sound_Update                ; sound effects and song uploads go on
        jsl Core_WaitFrame
        lda fade_level
        bne @out
        A8
        lda #$80
        sta shadow_inidisp
        stz shadow_wobjsel              ; no transition window on other screens (Effects_Apply restores it)
        stz shadow_cgwsel
        stz shadow_hdmaen
        stz shadow_ts                   ; no translucent OBJs on other screens either
        stz shadow_cgadsub
        A16
        jsl Core_WaitFrame
        rts
.endproc

; Fade in from black (5 frames). AXY16.
.proc Main_FadeIn
        .a16
        .i16
        lda f:fx_map                    ; back on the map: its tint, flash and mosaic
        beq @in
        jsl Effects_Apply
@in:
        lda fade_level
        clc
        adc #FADE_STEP
        sta fade_level
        A8
        sta shadow_inidisp
        A16
        jsr Menu_Yield
        jsr Sound_Update
        jsl Core_WaitFrame
        lda fade_level
        cmp #15
        bcc @in
        rts
.endproc

; Fill hud_line with blanks and the labels. A16, I16.
.proc InitHud
        .a16
        .i16
        ldx #0
@clear:
        lda print_attr                  ; tile 0 = space
        sta hud_line, x
        inx
        inx
        cpx #HUD_COLS * 2
        bne @clear
        ldx #.loword(TextPos)           ; columns 1-5
        ldy #1 * 2
        jsr PutText
        ldx #.loword(TextComma)         ; columns 10-11
        ldy #10 * 2
        jsr PutText
        ldx #.loword(TextLag)           ; columns 17-20
        ldy #17 * 2
        jsr PutText
        ldx #.loword(TextCpu)           ; columns 24-26, 30
        ldy #24 * 2
        jmp PutText
.endproc

; Refresh the numbers: cell X/Y and lag frames. A16, I16.
.proc UpdateHud
        .a16
        .i16
        lda pl_x
        ldx #6 * 2                      ; columns 6-9
        jsr PutHex16
        lda pl_y
        ldx #12 * 2                     ; columns 12-15
        jsr PutHex16
        lda core_lag_frames
        ldx #21 * 2                     ; columns 21-22
        jsr PutHex8
        ; logic time of the last frame in percent of a frame (core_perf_frame / 100
        ; units = 223.36 on NTSC, 265.98 on PAL)
        lda core_perf_last
        ldy #223
        ldx core_perf_frame
        cpx #26000
        bcc :+
        lsr a
        ldy #133
:       jsr Divide8
        ldx #27 * 2                     ; columns 27-29
        jmp PutDec3
.endproc

; A (16) = A / Y (8 bits) with the S-CPU divider, hex_value = remainder.
; Debug display only: the logic layer otherwise avoids S-CPU math (SA-1 profile).
.proc Divide8
        .a16
        .i16
        sta WRDIVL                      ; WRDIVL + WRDIVH
        tya
        A8
        sta WRDIVB
        A16
        nop                             ; the result is ready after 16 cycles
        nop
        nop
        nop
        nop
        nop
        nop
        lda RDMPYL                      ; remainder
        sta hex_value
        lda RDDIVL
        rts
.endproc

; Print A (0-999) as three decimal digits without leading zeros at column X / 2.
.proc PutDec3
        .a16
        .i16
        stz print_lead
        ldy #100
        jsr Divide8
        jsr PutDigit
        lda hex_value
        ldy #10
        jsr Divide8
        jsr PutDigit
        inc print_lead                  ; the last digit is always shown
        lda hex_value
        ; fall through
.endproc

; Print digit A at column X / 2 (a space for a leading zero), X += 2.
.proc PutDigit
        .a16
        .i16
        cmp #0
        bne @show
        ldy print_lead
        bne @show
        lda print_attr                  ; tile 0 = space
        bra @store
@show:
        inc print_lead
        clc
        adc #'0' - $20
        ora print_attr
@store:
        sta hud_line, x
        inx
        inx
        rts
.endproc

; Copy a zero-terminated string into hud_line.
; A16, I16: X = string address (bank $80), Y = byte offset in hud_line.
.proc PutText
        .a16
        .i16
        A8
@next:
        lda a:0, x
        beq @done
        A16
        and #$00FF                      ; B is undefined after A8 (CPU 3-9.19)
        sec
        sbc #$20                        ; font starts at ASCII $20
        ora print_attr
        sta hud_line, y
        A8
        inx
        iny
        iny
        bra @next
@done:
        A16
        rts
.endproc

; Write A as 4 hex digit tiles to hud_line at byte offset X. A16, I16.
.proc PutHex16
        .a16
        .i16
        sta hex_value
        ldy #4
digits:
@digit:
        lda hex_value
        and #$F000
        xba
        lsr a
        lsr a
        lsr a
        lsr a
        cmp #10
        bcc :+
        adc #6                          ; carry is set: +7 skips $3A-$40
:       clc
        adc #'0' - $20
        ora print_attr
        sta hud_line, x
        inx
        inx
        asl hex_value
        asl hex_value
        asl hex_value
        asl hex_value
        dey
        bne @digit
        rts
.endproc

.proc PutHex8
        .a16
        .i16
        xba
        and #$FF00
        sta hex_value
        ldy #2
        bra PutHex16::digits
.endproc

.segment "RODATA"

TextPalette:
        .word $0000, $7FFF, $0000, $0000        ; BG3 palette 0: backdrop, white
TEXT_PALETTE_SIZE = * - TextPalette

TextPos:        .asciiz "POS $"
TextComma:      .asciiz ",$"
TextLag:        .asciiz "LAG "
TextCpu:        .asciiz "CPU   %"
