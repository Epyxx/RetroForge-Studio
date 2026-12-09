; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Battle screen: the picture of a battle and the means to show what happens.
;
; - Video: mode 1. BG1 = the battle background (tiles from VRAM $0000, palettes
;   1-4, 32 × 32 map at $5000), BG2 = the troop's enemies composed by the build
;   (tiles from $4000, palettes 5-7, map at $5800; rows 0-17), BG3 = the menu
;   canvas (windows and text in front of everything, menu.s), OBJ = the target
;   cursor and damage numbers (OBJ tiles 384+, OBJ palette 0, priority 3). The
;   map's charsets stay in VRAM (OBJ tiles 0-383); everything else of the map
;   screen is set up again by Main_RestoreMapScreen when the battle ends.
; - Windows: the party's status (rows 18-27: per member name, HP / max HP, MP) or
;   the message window in the same place (4 lines of text drawn at run time,
;   Text_Canvas). A targeted actor's status line shows in the cursor palette.
; - Enemies: bt_map0 holds the troop's BG2 rows, bt_map what is shown. Flashing
;   hides an enemy's cells twice (16 frames); erasing dissolves them in 16 steps
;   of a 4 × 4 ordered pattern. Changed rows are queued in Battle_Frame.
; - Numbers: up to 8 (one per battler slot), 1-4 digits of 8 × 16 pixels (two
;   8 × 8 sprites each), rising 4 pixels in the first frames, shown NUM_FRAMES frames.
; - Battle state lives in bank $7E (low WRAM is full): every access is long.
; - Test hook: req_battle = troop id runs the script in bt_script_buf (Battle_Test).
;
; - Code: segment CODE1 (ROM bank $81); the engine's routines in bank $80 are
;   called through CALL80 (core/farcall.s). DBR stays $80, so the tables in
;   RODATA and the low WRAM variables are read as usual.
;
; Routines: AXY16, D = $0000, DBR = $80.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "party.inc"

.import Menu_Begin, Menu_Show, Menu_ClearCanvas, Menu_Update, Menu_Window, Menu_Clear, Menu_Strip
.import Menu_Number, Menu_Char, Menu_Palette, Menu_YieldFor
.import mn_x, mn_y, mn_w, mn_h, mn_pal, mn_value, mn_attr
.import Main_FadeOut, Main_FadeIn, Main_RestoreMapScreen
.import Sound_Update, Sound_PlaySong, snd_song
.import Text_Canvas, Chars_Draw, Chars_Invalidate, Chars_LoadPalettes, Party_ActorOffset, Party_Parameter
.import unpack_buf: far, oam_buffer
.importzp map_info

.export Battle_Open, Battle_Close, Battle_Frame, Battle_Status, Battle_Messages, Battle_Line
.export Battle_Cursor, Battle_Number, Battle_Flash, Battle_Erase, Battle_Center
.export Battle_Test: far
.export req_battle, bt_script_buf, bt_paused, bt_map, bt_rec, bt_foes
.import Battle_Fight, GameOver_Run, Battle_Animate, fa_hold: far

VRAM_BG_CHR     = $0000
VRAM_ENEMY_CHR  = $4000
VRAM_BG1_MAP    = $5000
VRAM_BG2_MAP    = $5800
VRAM_SPRITES    = $7800                 ; OBJ tile 384
CGRAM_BACKGROUND = 16
CGRAM_ENEMIES   = 80
CGRAM_SPRITES   = 128
AREA_ROWS       = 18
ROW_BYTES       = 64
MAP_ROWS_BYTES  = AREA_ROWS * ROW_BYTES

STATUS_X        = 0
STATUS_Y        = 18
STATUS_W        = 32
STATUS_H        = 10
LINE_Y          = 19                    ; first member / message line; 2 rows each
LINE_X          = 1
LINE_W          = 30
NAME_X          = 1
HP_TERM_X       = 14
HP_RIGHT        = 19
SLASH_X         = 20
MAXHP_RIGHT     = 24
MP_TERM_X       = 26
MP_RIGHT        = 30
HP_DIGITS       = 4
MP_DIGITS       = 3
TERM_HP         = 2
TERM_MP         = 3
PAL_WINDOW      = 1
PAL_CURSOR      = 2

FIRST_ENEMY     = 4                     ; battler index of the first enemy
NONE            = $FFFF
OBJ_HIDDEN      = $F0
OBJ_ATTR        = $31                   ; priority 3, palette 0, second name table
CURSOR_TILE     = 384 & $FF
DIGIT_TILE      = (384 + 1) & $FF       ; digit d: upper tile + 2d, lower tile + 2d + 1
SPRITE_ENTRIES  = 1 + 8 * 8             ; cursor, 8 numbers of up to 4 digits (2 sprites each)
NUM_SLOTS       = 8
NUM_FRAMES      = 48
NUM_RISE        = 4
FLASH_FRAMES    = 16
ERASE_STEPS     = 16
ACTOR_NUM_Y     = 128                   ; actors' numbers stand above the status window
ACTOR_ANIM_Y    = 112                   ; and their animations
OBJSEL_BATTLE   = 1 << 5 | $6000 >> 13  ; OBJ sizes 8 × 8 / 32 × 32, name base $6000
SOUND_LINES     = 120                   ; Battle_Frame: lines a sound command may take (driver answer)
FRAME_LINES     = 60                    ;   lines for the animations, OAM and the canvas and enemy rows

; test script
OP_END          = $00
OP_OPEN         = $01
OP_STATUS       = $02
OP_MESSAGES     = $03
OP_LINE         = $04
OP_CURSOR       = $05
OP_NUMBER       = $06
OP_FLASH        = $07
OP_ERASE        = $08
OP_WAIT         = $09
OP_PAUSE        = $0A
OP_CLOSE        = $0B
OP_FIGHT        = $0C                   ; the battle itself (fight.s); a defeat ends in game over
OP_ANIM         = $0D                   ; animation8, battler8 ($FF = the enemies' middle), hold8 (frame + 1 to pause at, 0 = none)

.segment "BSS7E" : far
req_battle:     .res 2                  ; test hook: troop id, 0 = none
bt_rec:         .res 2                  ; troop record (bank $80)
bt_bg:          .res 2                  ; background record (bank $80)
bt_foes:        .res 2                  ; enemies of the troop
bt_song:        .res 2                  ; the map's song
bt_rows:        .res 4                  ; BG2 rows to upload (bits 0-17)
bt_gone:        .res 2                  ; enemies erased (bit per enemy)
bt_flash:       .res 2                  ; enemies flashing
bt_flash_t:     .res 2
bt_erase:       .res 2                  ; enemies dissolving
bt_erase_t:     .res 2
bt_cursor:      .res 2                  ; battler under the cursor, NONE
bt_num_t:       .res NUM_SLOTS * 2      ; frames shown, 0 = none
bt_num_x:       .res NUM_SLOTS * 2
bt_num_y:       .res NUM_SLOTS * 2
bt_num_n:       .res NUM_SLOTS * 2      ; digits
bt_num_d:       .res NUM_SLOTS * 4      ; digit values, first digit first
bt_fx:          .res 2                  ; an enemy's cells (FoeRect)
bt_fy:          .res 2
bt_fw:          .res 2
bt_fh:          .res 2
bt_i:           .res 2
bt_j:           .res 2
bt_k:           .res 2
bt_tmp:         .res 4
bt_pc:          .res 2                  ; test script position
bt_paused:      .res 2                  ; test: non-zero until the test clears it
bt_map0:        .res MAP_ROWS_BYTES     ; the troop's BG2 rows
bt_map:         .res MAP_ROWS_BYTES     ; the rows as shown
bt_script_buf:  .res 256

.segment "RODATA"
; 4 × 4 ordered dissolve: step at which cell (x & 3, y & 3) disappears
Dissolve:       .byte 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5
Powers:         .word 1000, 100, 10, 1
Bits:           .repeat 16, i
                .word 1 << i
                .endrep

.segment "CODE1"

; --- opening and closing ---------------------------------------------------------

; Start the battle against troop A (from 1) from the map screen: battle music,
; mosaic, fade out, set up the screen in forced blank, the party's status, fade in.
.proc Battle_Open
        .a16
        .i16
        dec a
        asl a
        clc
        adc AssetBattle + BATTLE_TROOPS
        tax
        lda a:0, x
        sta f:bt_rec
        tax
        lda a:TROOP_COUNT, x
        sta f:bt_foes
        lda snd_song
        sta f:bt_song
        lda AssetBattle + BATTLE_SONG
        cmp #SOUND_NONE
        beq :+
        CALL80 Sound_PlaySong
:       jsr Mosaic
        CALL80 Main_FadeOut
        jsr SetupScreen
        jsr Battle_Status
        CALL80 Menu_Show
        rts
.endproc

; 15 frames of a growing mosaic on BG1 and BG2.
.proc Mosaic
        .a16
        .i16
        lda #1
        sta f:bt_i
@frame:
        CALL80 Sound_Update
        jsl Core_WaitFrame
        lda f:bt_i                      ; written right after the NMI (V-blank)
        asl a
        asl a
        asl a
        asl a
        ora #3
        A8
        sta shadow_mosaic
        A16
        lda f:bt_i
        inc a
        sta f:bt_i
        cmp #16
        bne @frame
        rts
.endproc

; Fade out and give the screen back to the map; the map's song plays again.
.proc Battle_Close
        .a16
        .i16
        CALL80 Main_FadeOut
        CALL80 Main_RestoreMapScreen
        lda f:bt_song
        CALL80 Sound_PlaySong
        CALL80 Chars_Invalidate         ; animations used the event frames' OBJ tiles
        CALL80 Chars_LoadPalettes       ; and OBJ palette 1
        CALL80 Chars_Draw
        CALL80 Main_FadeIn
        stz core_lag_frames
        rts
.endproc

; Registers, graphics, palettes, sprites and an empty canvas (forced blank).
.proc SetupScreen
        .a16
        .i16
        A8
        lda #$09                        ; mode 1, BG3 high priority
        sta BGMODE
        lda #(VRAM_BG1_MAP >> 10) << 2  ; 32 × 32
        sta BG1SC
        lda #(VRAM_BG2_MAP >> 10) << 2
        sta BG2SC
        lda #(VRAM_BG_CHR >> 12) | (VRAM_ENEMY_CHR >> 12) << 4
        sta BG12NBA
        stz shadow_mosaic
        lda #OBJSEL_BATTLE              ; large sprites 32 × 32 (animation cells)
        sta OBJSEL
        stz CGWSEL                      ; color math off (screen flashes use it)
        stz CGADSUB
        lda #$E0
        sta COLDATA
        lda #$17                        ; BG1, BG2, BG3, OBJ
        sta shadow_tm
        A16
        stz shadow_bg_scroll + 0
        stz shadow_bg_scroll + 4
        lda #$FFFF                      ; V = -1: the first line shows row 0
        sta shadow_bg_scroll + 2
        sta shadow_bg_scroll + 6

        lda map_info                    ; the map's background: record at index × 11
        tax
        lda a:MAPINFO_BATTLE_BG, x
        cmp #NO_BATTLE_BG
        bne @picture
        A8                              ; black: no BG1
        lda #$16
        sta shadow_tm
        A16
        bra @troop
@picture:
        sta f:bt_tmp
        asl a
        clc
        adc f:bt_tmp                    ; × 3
        asl a
        asl a                           ; × 12
        sec
        sbc f:bt_tmp                    ; × 11
        clc
        adc AssetBattle + BATTLE_BACKGROUNDS
        sta f:bt_bg
        tax
        lda a:BGINFO_CHR + 2, x
        pha
        lda a:BGINFO_CHR, x
        tax
        pla
        jsr Unpack
        lda f:bt_bg
        tax
        lda a:BGINFO_CHR_SIZE, x
        ldy #VRAM_BG_CHR
        jsr UploadBuffer
        lda f:bt_bg
        tax
        lda a:BGINFO_MAP + 2, x
        pha
        lda a:BGINFO_MAP, x
        tax
        pla
        jsr Unpack
        lda #32 * 32 * 2
        ldy #VRAM_BG1_MAP
        jsr UploadBuffer
        lda f:bt_bg
        tax
        A8
        lda a:BGINFO_PALETTES + 2, x
        sta core_arg_bank
        A16
        lda a:BGINFO_PALETTES, x
        tax
        lda #4 * 32
        ldy #CGRAM_BACKGROUND
        jsl Core_CgramNow

@troop:
        lda f:bt_rec
        tax
        lda a:TROOP_CHR_SIZE, x
        pha
        lda a:TROOP_CHR + 2, x
        pha
        lda a:TROOP_CHR, x
        tax
        pla
        jsr Unpack
        pla
        ldy #VRAM_ENEMY_CHR
        jsr UploadBuffer
        lda f:bt_rec                    ; the BG2 rows into bt_map0 and bt_map
        tax
        A8
        lda a:TROOP_MAP + 2, x
        sta core_arg_bank
        lda #^bt_map0
        sta core_arg_mode
        A16
        lda a:TROOP_MAP, x
        tax
        ldy #.loword(bt_map0)
        jsl Core_Decompress
        lda f:bt_rec                    ; again into bt_map (DMA cannot copy WRAM to WRAM)
        tax
        A8
        lda a:TROOP_MAP + 2, x
        sta core_arg_bank
        lda #^bt_map
        sta core_arg_mode
        A16
        lda a:TROOP_MAP, x
        tax
        ldy #.loword(bt_map)
        jsl Core_Decompress
        A8
        lda #^bt_map
        sta core_arg_bank
        stz core_arg_mode
        A16
        lda #MAP_ROWS_BYTES
        ldx #.loword(bt_map)
        ldy #VRAM_BG2_MAP
        jsl Core_VramNow
        jsr ZeroBuffer                  ; rows 18-31: empty
        lda #(32 - AREA_ROWS) * ROW_BYTES
        ldy #VRAM_BG2_MAP + AREA_ROWS * 32
        jsr UploadBuffer
        lda f:bt_rec
        tax
        A8
        lda a:TROOP_PALETTES + 2, x
        sta core_arg_bank
        A16
        lda a:TROOP_PALETTES, x
        tax
        lda #3 * 32
        ldy #CGRAM_ENEMIES
        jsl Core_CgramNow

        A8                              ; sprites
        lda AssetBattle + BATTLE_SPRITES + 2
        sta core_arg_bank
        stz core_arg_mode
        A16
        lda AssetBattle + BATTLE_SPRITES_SIZE
        ldx AssetBattle + BATTLE_SPRITES
        ldy #VRAM_SPRITES
        jsl Core_VramNow
        A8
        lda AssetBattle + BATTLE_SPRITE_PAL + 2
        sta core_arg_bank
        A16
        lda #32
        ldx AssetBattle + BATTLE_SPRITE_PAL
        ldy #CGRAM_SPRITES
        jsl Core_CgramNow

        lda #0                          ; state
        sta f:bt_rows
        sta f:bt_rows + 2
        sta f:bt_gone
        sta f:bt_flash
        sta f:bt_erase
        ldx #NUM_SLOTS * 2 - 2
:       sta f:bt_num_t, x
        dex
        dex
        bpl :-
        lda #NONE
        sta f:bt_cursor
        jsr HideSprites
        jsr WriteOam

        CALL80 Menu_Begin                  ; the canvas in front of the battle
        lda #$2000
        sta mn_attr
        CALL80 Menu_ClearCanvas
        rts
.endproc

; RFLZ data at X in bank A (low byte) into unpack_buf.
.proc Unpack
        .a16
        .i16
        A8
        sta core_arg_bank
        lda #^unpack_buf
        sta core_arg_mode
        A16
        ldy #.loword(unpack_buf)
        jsl Core_Decompress
        rts
.endproc

; A bytes of unpack_buf to VRAM word address Y (forced blank).
.proc UploadBuffer
        .a16
        .i16
        pha
        A8
        lda #^unpack_buf
        sta core_arg_bank
        stz core_arg_mode
        A16
        pla
        ldx #.loword(unpack_buf)
        jsl Core_VramNow
        rts
.endproc

; The first 2 KB of unpack_buf zero.
.proc ZeroBuffer
        .a16
        .i16
        A8
        lda #^ZeroByte
        sta core_arg_bank
        lda #^unpack_buf
        sta core_arg_mode
        A16
        lda #32 * 32 * 2
        ldx #.loword(ZeroByte)
        ldy #.loword(unpack_buf)
        jsl Core_FillWram
        rts
.endproc

.segment "RODATA"
ZeroByte:       .byte 0
.segment "CODE1"

; Every OAM entry hidden, the high table clear.
.proc HideSprites
        .a16
        .i16
        ldx #0
        lda #OBJ_HIDDEN << 8            ; x = 0, y = hidden
:       sta oam_buffer, x
        stz oam_buffer + 2, x
        inx
        inx
        inx
        inx
        cpx #512
        bne :-
:       stz oam_buffer, x
        inx
        inx
        cpx #544
        bne :-
        rts
.endproc

; --- windows ---------------------------------------------------------------------

; The status window: per party member its name, HP / max HP and MP.
.proc Battle_Status
        .a16
        .i16
        jsr BottomWindow
        lda #0
        sta f:bt_i
@member:
        lda f:bt_i
        cmp f:game_party_size
        bcc :+
        rts
:       jsr MemberLine
        lda f:bt_i
        inc a
        sta f:bt_i
        bra @member
.endproc

; The empty window at the bottom (status or messages).
.proc BottomWindow
        .a16
        .i16
        lda #STATUS_X
        sta mn_x
        lda #STATUS_Y
        sta mn_y
        lda #STATUS_W
        sta mn_w
        lda #STATUS_H
        sta mn_h
        CALL80 Menu_Window
        rts
.endproc

; Status line of party slot bt_i.
.proc MemberLine
        .a16
        .i16
        lda f:bt_i
        asl a
        clc
        adc #LINE_Y
        sta f:bt_j                      ; row
        lda f:bt_i
        tax
        lda f:game_party, x
        and #$00FF
        sta f:bt_k                      ; actor id
        CALL80 Party_ActorOffset
        tax
        lda f:game_actors + ACT_NAME_STRIP, x
        ldx #NAME_X
        jsr StripAt
        lda #TERM_HP
        ldx #HP_TERM_X
        jsr TermAt
        lda f:bt_k
        CALL80 Party_ActorOffset
        tax
        lda f:game_actors + ACT_HP, x
        ldx #HP_RIGHT
        ldy #HP_DIGITS
        jsr Value
        lda #SLASH_X
        sta mn_x
        lda f:bt_j
        sta mn_y
        lda #DIGIT_SLASH
        CALL80 Menu_Char
        lda f:bt_k
        ldx #0                          ; Max HP
        CALL80 Party_Parameter
        ldx #MAXHP_RIGHT
        ldy #HP_DIGITS
        jsr Value
        lda #TERM_MP
        ldx #MP_TERM_X
        jsr TermAt
        lda f:bt_k
        CALL80 Party_ActorOffset
        tax
        lda f:game_actors + ACT_MP, x
        ldx #MP_RIGHT
        ldy #MP_DIGITS
        jmp Value
.endproc

; Strip A at column X of row bt_j unless it is NO_STRIP.
.proc StripAt
        .a16
        .i16
        stx mn_x
        pha
        lda f:bt_j
        sta mn_y
        pla
        cmp #NO_STRIP
        beq :+
        CALL80 Menu_Strip
        rts
:       rts
.endproc

; Strip of term A at column X of row bt_j.
.proc TermAt
        .a16
        .i16
        asl a
        phx
        clc
        adc AssetMenu + MENU_TERMS
        tax
        lda a:0, x
        plx
        jmp StripAt
.endproc

; Number A right-aligned in Y digit cells ending at column X of row bt_j.
.proc Value
        .a16
        .i16
        sta mn_value
        stz mn_value + 2
        stx mn_x
        sty mn_w
        lda f:bt_j
        sta mn_y
        CALL80 Menu_Number
        rts
.endproc

; The message window: the bottom window empty.
.proc Battle_Messages
        .a16
        .i16
        jmp BottomWindow
.endproc

; Message line A (0-3): the text at X (bank core_arg_bank, $00-terminated).
.proc Battle_Line
        .a16
        .i16
        phx
        A8
        ldy core_arg_bank               ; (the canvas routines use it)
        phy
        A16
        asl a
        clc
        adc #LINE_Y
        sta f:bt_j
        sta mn_y
        lda #LINE_X
        sta mn_x
        lda #LINE_W
        sta mn_w
        lda #2
        sta mn_h
        CALL80 Menu_Clear
        lda #LINE_X
        sta mn_x
        lda f:bt_j
        sta mn_y
        A8
        ply
        sty core_arg_bank
        A16
        plx
        CALL80 Text_Canvas
        rts
.endproc

; --- cursor and numbers ------------------------------------------------------------

; The cursor on battler A: an enemy gets the cursor sprite, an actor its status
; line in the cursor palette; NONE removes it.
.proc Battle_Cursor
        .a16
        .i16
        pha
        lda f:bt_cursor
        cmp #FIRST_ENEMY
        bcs :+                          ; an enemy or NONE: no line to restore
        ldx #PAL_WINDOW
        jsr LinePalette
:       pla
        sta f:bt_cursor
        cmp #FIRST_ENEMY
        bcs :+
        ldx #PAL_CURSOR
        jmp LinePalette
:       rts
.endproc

; Status line of party slot A in palette X.
.proc LinePalette
        .a16
        .i16
        stx mn_pal
        asl a
        clc
        adc #LINE_Y
        sta mn_y
        lda #LINE_X
        sta mn_x
        lda #LINE_W
        sta mn_w
        lda #2
        sta mn_h
        CALL80 Menu_Palette
        rts
.endproc

; Show number X (0-9999) at battler A for NUM_FRAMES frames.
.proc Battle_Number
        .a16
        .i16
        pha
        txa
        sta f:bt_tmp                    ; value
        lda 1, s                        ; the battler
        and #NUM_SLOTS - 1
        asl a
        sta f:bt_k                      ; slot × 2
        lda #0                          ; digits, without leading zeros (at least one)
        sta f:bt_j                      ; count
        sta f:bt_tmp + 2                ; power index
@power:
        lda f:bt_tmp + 2
        asl a
        tax
        lda Powers, x
        sta f:bt_i
        ldy #0
@sub:
        lda f:bt_tmp
        cmp f:bt_i
        bcc @digit
        sec
        sbc f:bt_i
        sta f:bt_tmp
        iny
        bra @sub
@digit:
        tya
        bne @put
        lda f:bt_j
        bne @put0
        lda f:bt_tmp + 2
        cmp #3                          ; the ones digit is always shown
        bne @next
@put0:  tya
@put:
        pha
        lda f:bt_k                      ; bt_num_d + slot × 4 + count
        asl a
        clc
        adc f:bt_j
        tax
        pla
        A8
        sta f:bt_num_d, x
        A16
        lda f:bt_j
        inc a
        sta f:bt_j
@next:
        lda f:bt_tmp + 2
        inc a
        sta f:bt_tmp + 2
        cmp #4
        bne @power

        lda f:bt_k
        tax
        lda f:bt_j
        sta f:bt_num_n, x
        pla                             ; position: centred over the battler
        cmp #FIRST_ENEMY
        bcs @enemy
        asl a                           ; actor slot: x = 48 + 64 × slot
        asl a
        asl a
        asl a
        asl a
        asl a
        clc
        adc #48
        sta f:bt_i
        lda #ACTOR_NUM_Y
        bra @place
@enemy:
        sec
        sbc #FIRST_ENEMY
        jsr FoeRect
        lda f:bt_fw                     ; centre: (fx + fw / 2) × 8
        asl a
        asl a
        clc
        sta f:bt_i
        lda f:bt_fx
        asl a
        asl a
        asl a
        clc
        adc f:bt_i
        sta f:bt_i
        lda f:bt_fh                     ; y: middle of the enemy - 8
        asl a
        asl a
        sta f:bt_tmp
        lda f:bt_fy
        asl a
        asl a
        asl a
        clc
        adc f:bt_tmp
        sec
        sbc #8
@place:
        pha
        lda f:bt_k
        tax
        pla
        sta f:bt_num_y, x
        lda f:bt_j                      ; x = centre - digits × 4
        asl a
        asl a
        sta f:bt_tmp
        lda f:bt_i
        sec
        sbc f:bt_tmp
        sta f:bt_num_x, x
        lda #1
        sta f:bt_num_t, x
        rts
.endproc

; The middle of battler A in pixels: X = x, Y = y (an enemy's cells; a member
; above the status window, like its numbers).
.proc Battle_Center
        .a16
        .i16
        cmp #FIRST_ENEMY
        bcs @enemy
        asl a                           ; 48 + 64 × slot
        asl a
        asl a
        asl a
        asl a
        asl a
        clc
        adc #48
        tax
        ldy #ACTOR_ANIM_Y
        rts
@enemy:
        sec
        sbc #FIRST_ENEMY
        jsr FoeRect
        lda f:bt_fw                     ; x = fx × 8 + fw × 4
        asl a
        asl a
        sta f:bt_tmp
        lda f:bt_fx
        asl a
        asl a
        asl a
        clc
        adc f:bt_tmp
        tax
        lda f:bt_fh                     ; y = fy × 8 + fh × 4
        asl a
        asl a
        sta f:bt_tmp
        lda f:bt_fy
        asl a
        asl a
        asl a
        clc
        adc f:bt_tmp
        tay
        rts
.endproc

; bt_fx, bt_fy, bt_fw, bt_fh = cells of enemy A (0-7). Keeps A.
.proc FoeRect
        .a16
        .i16
        pha
        asl a
        asl a
        asl a
        clc
        adc f:bt_rec
        tax
        lda a:TROOP_FOES + FOE_X, x
        and #$00FF
        sta f:bt_fx
        lda a:TROOP_FOES + FOE_Y, x
        and #$00FF
        sta f:bt_fy
        lda a:TROOP_FOES + FOE_W, x
        and #$00FF
        sta f:bt_fw
        lda a:TROOP_FOES + FOE_H, x
        and #$00FF
        sta f:bt_fh
        pla
        rts
.endproc

; --- enemies -------------------------------------------------------------------

; Enemy A (0-7) flashes (shown, hidden, shown, hidden, shown over FLASH_FRAMES).
.proc Battle_Flash
        .a16
        .i16
        asl a
        tax
        lda Bits, x
        ora f:bt_flash
        sta f:bt_flash
        lda #0
        sta f:bt_flash_t
        rts
.endproc

; Enemy A (0-7) dissolves over ERASE_STEPS frames and is gone.
.proc Battle_Erase
        .a16
        .i16
        asl a
        tax
        lda Bits, x
        ora f:bt_erase
        sta f:bt_erase
        lda #0
        sta f:bt_erase_t
        rts
.endproc

; One frame of the animations: numbers, flashing, dissolving.
.proc Animate
        .a16
        .i16
        ldx #0                          ; numbers
@number:
        lda f:bt_num_t, x
        beq :+
        inc a
        cmp #NUM_FRAMES + 1
        bcc @keep
        lda #0
@keep:  sta f:bt_num_t, x
:       inx
        inx
        cpx #NUM_SLOTS * 2
        bne @number

        lda f:bt_flash
        beq @erase
        lda f:bt_flash_t
        inc a
        sta f:bt_flash_t
        cmp #4
        beq @hide
        cmp #12
        beq @hide
        cmp #8
        beq @show
        cmp #FLASH_FRAMES
        bne @erase
        jsr ForFlashing
        lda #0
        sta f:bt_flash
        bra @erase
@hide:
        lda #.loword(HideCells)
        sta f:bt_tmp + 2
        jsr EachFlashing
        bra @erase
@show:
        jsr ForFlashing

@erase:
        lda f:bt_erase
        bne :+
        rts
:       lda #0
        sta f:bt_k
@foe:
        lda f:bt_k
        asl a
        tax
        lda Bits, x
        and f:bt_erase
        beq :+
        lda f:bt_k
        jsr FoeRect
        jsr DissolveStep
:       lda f:bt_k
        inc a
        sta f:bt_k
        cmp f:bt_foes
        bcc @foe
        lda f:bt_erase_t
        inc a
        sta f:bt_erase_t
        cmp #ERASE_STEPS
        bcc :+
        lda f:bt_erase
        ora f:bt_gone
        sta f:bt_gone
        lda #0
        sta f:bt_erase
:       rts
.endproc

; Show the flashing enemies again (those not gone).
.proc ForFlashing
        .a16
        .i16
        lda #.loword(ShowCells)
        sta f:bt_tmp + 2
        ; fall through
.endproc

; Call routine bt_tmp + 2 for each flashing enemy (cells in bt_fx..).
.proc EachFlashing
        .a16
        .i16
        lda #0
        sta f:bt_k
@foe:
        lda f:bt_k
        asl a
        tax
        lda Bits, x
        and f:bt_flash
        beq @next
        lda Bits, x
        and f:bt_gone
        bne @next
        lda f:bt_k
        jsr FoeRect
        jsr CallTmp
@next:
        lda f:bt_k
        inc a
        sta f:bt_k
        cmp f:bt_foes
        bcc @foe
        rts
.endproc

.proc CallTmp
        .a16
        .i16
        lda f:bt_tmp + 2
        dec a
        pha
        rts
.endproc

; X = byte offset of cell (bt_fx + bt_i, bt_fy + bt_j) in bt_map.
.proc CellOffset
        .a16
        .i16
        lda f:bt_fy
        clc
        adc f:bt_j
        xba                             ; row × 64 = row << 6
        lsr a
        lsr a
        sta f:bt_tmp
        lda f:bt_fx
        clc
        adc f:bt_i
        asl a
        clc
        adc f:bt_tmp
        tax
        rts
.endproc

; Mark row bt_fy + bt_j for upload.
.proc MarkRow
        .a16
        .i16
        lda f:bt_fy
        clc
        adc f:bt_j
        cmp #16
        bcs @high
        asl a
        tax
        lda Bits, x
        ora f:bt_rows
        sta f:bt_rows
        rts
@high:
        sec
        sbc #16
        asl a
        tax
        lda Bits, x
        ora f:bt_rows + 2
        sta f:bt_rows + 2
        rts
.endproc

; All cells of the enemy in bt_fx.. empty.
.proc HideCells
        .a16
        .i16
        lda #0
        sta f:bt_j
@row:
        lda #0
        sta f:bt_i
@cell:
        jsr CellOffset
        lda #0
        sta f:bt_map, x
        lda f:bt_i
        inc a
        sta f:bt_i
        cmp f:bt_fw
        bcc @cell
        jsr MarkRow
        lda f:bt_j
        inc a
        sta f:bt_j
        cmp f:bt_fh
        bcc @row
        rts
.endproc

; All cells of the enemy in bt_fx.. as in bt_map0.
.proc ShowCells
        .a16
        .i16
        lda #0
        sta f:bt_j
@row:
        lda #0
        sta f:bt_i
@cell:
        jsr CellOffset
        lda f:bt_map0, x
        sta f:bt_map, x
        lda f:bt_i
        inc a
        sta f:bt_i
        cmp f:bt_fw
        bcc @cell
        jsr MarkRow
        lda f:bt_j
        inc a
        sta f:bt_j
        cmp f:bt_fh
        bcc @row
        rts
.endproc

; The cells of the enemy in bt_fx.. whose dissolve step is bt_erase_t empty.
.proc DissolveStep
        .a16
        .i16
        lda #0
        sta f:bt_j
@row:
        lda #0
        sta f:bt_i
@cell:
        lda f:bt_fy                     ; step of the cell: Dissolve[(y & 3) × 4 + (x & 3)]
        clc
        adc f:bt_j
        and #3
        asl a
        asl a
        sta f:bt_tmp
        lda f:bt_fx
        clc
        adc f:bt_i
        and #3
        ora f:bt_tmp
        tax
        lda Dissolve, x
        and #$00FF
        cmp f:bt_erase_t
        bne :+
        jsr CellOffset
        lda #0
        sta f:bt_map, x
:       lda f:bt_i
        inc a
        sta f:bt_i
        cmp f:bt_fw
        bcc @cell
        jsr MarkRow
        lda f:bt_j
        inc a
        sta f:bt_j
        cmp f:bt_fh
        bcc @row
        rts
.endproc

; --- frames ------------------------------------------------------------------------

; One battle frame: sound, animations, sprites, canvas and enemy rows. It never
; makes a lag frame: when too little of the frame is left (after long drawing or
; a slow answer of the sound driver), it waits for the next one first.
.proc Battle_Frame
        .a16
        .i16
        lda #SOUND_LINES                ; the sound driver may take long to answer a command:
        CALL80 Menu_YieldFor            ; start it early in a frame
        CALL80 Sound_Update
        lda #FRAME_LINES                ; and leave the uploads for the next frame if it did
        CALL80 Menu_YieldFor
        jsr Animate
        jsr WriteOam
        CALL80 Menu_Update
        jsr UploadRows
        jsl Core_WaitFrame
        rts
.endproc

; Queue the changed BG2 rows.
.proc UploadRows
        .a16
        .i16
        lda #0
        sta f:bt_i
@row:
        lda f:bt_i
        cmp #16
        bcs @high
        asl a
        tax
        lda Bits, x
        and f:bt_rows
        beq @next
        eor f:bt_rows
        sta f:bt_rows
        bra @queue
@high:
        sec
        sbc #16
        asl a
        tax
        lda Bits, x
        and f:bt_rows + 2
        beq @next
        eor f:bt_rows + 2
        sta f:bt_rows + 2
@queue:
        A8
        lda #^bt_map
        sta core_arg_bank
        A16
        lda f:bt_i                      ; source bt_map + row × 64, VRAM map + row × 32
        xba
        lsr a
        lsr a
        pha
        clc
        adc #.loword(bt_map)
        tax
        pla
        lsr a
        clc
        adc #VRAM_BG2_MAP
        tay
        lda #ROW_BYTES
        jsl Core_QueueVram
@next:
        lda f:bt_i
        inc a
        sta f:bt_i
        cmp #AREA_ROWS
        bcc @row
        rts
.endproc

; OAM entries 0 (cursor) to SPRITE_ENTRIES - 1 (numbers).
.proc WriteOam
        .a16
        .i16
        lda f:bt_cursor                 ; the cursor above an enemy's middle
        cmp #NONE
        beq @no_cursor
        cmp #FIRST_ENEMY
        bcc @no_cursor
        sec
        sbc #FIRST_ENEMY
        jsr FoeRect
        lda f:bt_fx                     ; x = fx × 8 + fw × 4 - 4
        asl a
        asl a
        asl a
        sta f:bt_tmp
        lda f:bt_fw
        asl a
        asl a
        clc
        adc f:bt_tmp
        sec
        sbc #4
        A8
        sta oam_buffer + 0
        A16
        lda f:bt_fy                     ; y = fy × 8 - 8 (at least 0), - 1 (the PPU's line offset)
        asl a
        asl a
        asl a
        sec
        sbc #8
        bpl :+
        lda #0
:       dec a
        A8
        sta oam_buffer + 1
        lda #CURSOR_TILE
        sta oam_buffer + 2
        lda #OBJ_ATTR
        sta oam_buffer + 3
        A16
        bra @numbers
@no_cursor:
        lda #OBJ_HIDDEN << 8
        sta oam_buffer + 0
@numbers:
        lda #0
        sta f:bt_k                      ; slot × 2
        ldy #4                          ; OAM offset
@slot:
        lda f:bt_k
        tax
        lda f:bt_num_t, x
        bne @shown
        lda #8                          ; 8 hidden entries
        sta f:bt_j
:       lda #OBJ_HIDDEN << 8
        sta oam_buffer, y
        iny
        iny
        iny
        iny
        lda f:bt_j
        dec a
        sta f:bt_j
        bne :-
        jmp @next
@shown:
        lda f:bt_num_t, x               ; rise: NUM_RISE - (t - 1) pixels below, at least 0
        dec a
        sta f:bt_tmp
        lda #NUM_RISE
        sec
        sbc f:bt_tmp
        bpl :+
        lda #0
:       clc
        adc f:bt_num_y, x
        dec a                           ; the PPU's line offset
        sta f:bt_tmp + 2                ; y of the upper tiles
        lda f:bt_num_x, x
        sta f:bt_tmp                    ; x of the next digit
        lda #0
        sta f:bt_j                      ; digit
@digit:
        lda f:bt_k
        tax
        lda f:bt_j
        cmp f:bt_num_n, x
        bcs @rest
        lda f:bt_k                      ; digit value
        asl a
        clc
        adc f:bt_j
        tax
        lda f:bt_num_d, x
        and #$00FF
        asl a
        clc
        adc #DIGIT_TILE
        sta f:bt_i                      ; upper tile (low 8 bits)
        lda f:bt_tmp                    ; upper entry
        A8
        sta oam_buffer, y
        lda f:bt_tmp + 2
        sta oam_buffer + 1, y
        lda f:bt_i
        sta oam_buffer + 2, y
        lda #OBJ_ATTR
        sta oam_buffer + 3, y
        lda f:bt_tmp                    ; lower entry
        sta oam_buffer + 4, y
        lda f:bt_tmp + 2
        clc
        adc #8
        sta oam_buffer + 5, y
        lda f:bt_i
        inc a
        sta oam_buffer + 6, y
        lda #OBJ_ATTR
        sta oam_buffer + 7, y
        A16
        tya
        clc
        adc #8
        tay
        lda f:bt_tmp
        clc
        adc #8
        sta f:bt_tmp
        lda f:bt_j
        inc a
        sta f:bt_j
        jmp @digit
@rest:                                  ; the slot's unused entries hidden
        lda #4
        sec
        sbc f:bt_j
        asl a
        sta f:bt_j
        beq @next
:       lda #OBJ_HIDDEN << 8
        sta oam_buffer, y
        iny
        iny
        iny
        iny
        lda f:bt_j
        dec a
        sta f:bt_j
        bne :-
@next:
        lda f:bt_k
        inc a
        inc a
        sta f:bt_k
        cmp #NUM_SLOTS * 2
        bcs :+
        jmp @slot
:       rts
.endproc

; --- test hook ---------------------------------------------------------------------

; Run the test script in bt_script_buf (req_battle = the troop), then go on with
; the map (called with JSL from the map loop). Script bytes: OP_* and their
; arguments.
.proc Battle_Test
        .a16
        .i16
        jsr TestRun
        rtl
.endproc

.proc TestRun
        .a16
        .i16
        lda #0
        sta f:bt_pc
        ; fall through
.endproc

; The next script operation.
.proc TestNext
        .a16
        .i16
        jsr ScriptByte
        asl a
        tax
        jmp (Ops, x)
.endproc

Ops:    .addr TestEnd, TestOpen, TestStatus, TestMessages, TestLine, TestCursor, TestNumber
        .addr TestFlash, TestErase, TestWait, TestPause, TestClose, TestFight, TestAnim

; A = next script byte.
.proc ScriptByte
        .a16
        .i16
        lda f:bt_pc
        tax
        inc a
        sta f:bt_pc
        lda f:bt_script_buf, x
        and #$00FF
        rts
.endproc

.proc TestEnd
        lda #0
        sta f:req_battle
        rts
.endproc

.proc TestOpen
        lda f:req_battle
        jsr Battle_Open
        jmp TestNext
.endproc

.proc TestStatus
        jsr Battle_Status
        jmp TestNext
.endproc

.proc TestMessages
        jsr Battle_Messages
        jmp TestNext
.endproc

.proc TestLine
        jsr ScriptByte                  ; line, then the text up to its $00
        pha
        lda f:bt_pc
        clc
        adc #.loword(bt_script_buf)
        tax
        A8
        lda #^bt_script_buf
        sta core_arg_bank
        A16
        pla
        jsr Battle_Line
:       jsr ScriptByte
        bne :-
        jmp TestNext
.endproc

.proc TestCursor
        jsr ScriptByte
        cmp #$FF
        bne :+
        lda #NONE
:       jsr Battle_Cursor
        jmp TestNext
.endproc

.proc TestNumber
        jsr ScriptByte                  ; battler, value (low, high)
        pha
        jsr ScriptByte
        sta f:bt_tmp + 2
        jsr ScriptByte
        xba
        ora f:bt_tmp + 2
        tax
        pla
        jsr Battle_Number
        jmp TestNext
.endproc

.proc TestFlash
        jsr ScriptByte
        jsr Battle_Flash
        jmp TestNext
.endproc

.proc TestErase
        jsr ScriptByte
        jsr Battle_Erase
        jmp TestNext
.endproc

.proc TestWait
        jsr ScriptByte
        sta f:bt_i + 0
        tax
        beq @done
:       phx
        jsr Battle_Frame
        plx
        dex
        bne :-
@done:  jmp TestNext
.endproc

.proc TestPause
        jsr WriteOam                    ; frames without animations until the test clears it
        lda #1
        sta f:bt_paused
:
        CALL80 Menu_Update
        jsr UploadRows
        CALL80 Sound_Update
        jsl Core_WaitFrame
        lda f:bt_paused
        bne :-
        jmp TestNext
.endproc

.proc TestClose
        jsr Battle_Close
        jmp TestNext
.endproc

.proc TestFight
        lda f:req_battle
        jsr Battle_Fight
        cmp #2                          ; FIGHT_DEFEAT
        bne :+
        CALL80 GameOver_Run             ; (does not return)
:       jmp TestNext
.endproc

.proc TestAnim
        jsr ScriptByte                  ; animation, battler, hold
        pha
        jsr ScriptByte
        pha
        jsr ScriptByte
        sta f:fa_hold
        ply                             ; battler
        pla                             ; animation
        jsr Battle_Animate
        lda #0
        sta f:fa_hold
        jmp TestNext
.endproc
