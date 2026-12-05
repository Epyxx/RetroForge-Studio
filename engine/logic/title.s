; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; The title screen, game over and the way back to the title.
;
; - Title screen: the picture of AssetTitle on BG1 (tiles at VRAM $0000, palettes
;   1-7; none = black), the menu canvas on BG3 with New game / Continue
;   (Continue only with a valid save; the cursor starts on it then), the title
;   song. Continue opens the save screen for loading (save.s).
; - Game over: a window with the term on black; any of A, B, Start goes on to
;   the title.
; - Back to the title (Return to title, game over, Quit in the main menu, soft
;   reset L+R+Start+Select): fade out, the sound driver goes back to the IPL ROM,
;   and the game restarts at the reset handler, so every module starts clean.
;
; The places are the constants of editor/RetroForge.Compiler/Menus/MenuLayouts.cs,
; the C# reference is TitleScreens.cs. All routines: AXY16, D = $0000, DBR = $80.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"

.export Title_Run, Title_Restart, GameOver_Run, req_title

.import Menu_Begin, Menu_Show, Menu_Frame, Menu_Swap, Menu_ClearCanvas, Menu_Palette
.import Menu_ListInput, Menu_ListCursor
.import mn_x, mn_y, mn_w, mn_h, mn_pal, mn_attr
.import ls_x, ls_y, ls_w, ls_rows, ls_count, ls_top, ls_cursor, ls_draw, ls_step, ls_pal
.import DrawLayout, Buzzer, Confirm
.import Save_Any, SaveScreen_Draw, SaveScreen_Loop
.import Sound_PlaySong, Sound_Reset, Main_FadeOut, Main_EnableNmi
.import Core_SoftReset
.import unpack_buf: far

LAYOUT_TITLE    = 6
LAYOUT_GAME_OVER = 8
TITLE_X         = 12
TITLE_W         = 10
CMD_NEW_GAME    = 0
CMD_CONTINUE    = 1

VRAM_MAP_CHR    = $0000
VRAM_BG1_MAP    = $5000
CGRAM_PICTURE   = 16
TM_TITLE        = $05                   ; BG1 and BG3
TM_MENU         = $04
PAL_WINDOW      = 1
PAL_DISABLED    = 3
LIST_CONFIRM    = 2
REQ_TITLE       = 1
REQ_GAME_OVER   = 2

.segment "BSS"
req_title:      .res 2                  ; the event VM asks: 1 back to the title, 2 game over
ti_save:        .res 2                  ; non-zero: a file can be loaded

.segment "CODE"

; The title screen until New game or a loaded file. Forced blank on entry; it
; turns the NMI on. Out: A = 0 (Z set) new game, 1 a file was loaded (the position is in
; req_map ...); forced blank again.
.proc Title_Run
        .a16
        .i16
        lda AssetTitle + TITLE_PICTURE
        cmp #2
        bne :+
        lda #0                          ; no title screen (testing): a new game
        rts
:       jsr Main_EnableNmi
        jsr ShowPicture
        jsr Menu_Begin
        lda #$2000                      ; the canvas in front of the picture
        sta mn_attr
        jsr Save_Any
        sta ti_save
        beq :+
        lda #CMD_CONTINUE               ; a save: the cursor on Continue
:       jsr DrawTitle
        lda AssetTitle + TITLE_SONG
        jsr Sound_PlaySong
        jsr Menu_Show
@frame:
        jsr Menu_Frame
        jsr Menu_ListInput
        cmp #LIST_CONFIRM
        bne @frame
        lda ls_cursor
        cmp #CMD_CONTINUE
        beq @continue
        jsr Confirm
        jsr Main_FadeOut
        lda #0
        rts
@continue:
        lda ti_save
        bne :+
        jsr Buzzer
        bra @frame
:       jsr Confirm
        lda #1                          ; the save screen, loading
        jsr SaveScreen_Draw
        jsr Menu_Swap
        jsr SaveScreen_Loop
        bcc @loaded
        lda #CMD_CONTINUE               ; B: the title again
        jsr DrawTitle
        jsr Menu_Swap
        bra @frame
@loaded:
        jsr Main_FadeOut
        lda #1
        rts
.endproc

; The picture on BG1, mode 1 with BG3 in front (forced blank).
.proc ShowPicture
        .a16
        .i16
        A8
        lda #$09                        ; mode 1, BG3 high priority
        sta BGMODE
        lda #(VRAM_BG1_MAP >> 10) << 2  ; 32 × 32
        sta BG1SC
        lda #(VRAM_MAP_CHR >> 12) | (VRAM_MAP_CHR >> 12) << 4
        sta BG12NBA
        lda #TM_TITLE
        sta shadow_tm
        A16
        stz shadow_bg_scroll + 0
        stz shadow_bg_scroll + 8
        lda #$FFFF                      ; V = -1: the first line shows row 0
        sta shadow_bg_scroll + 2
        sta shadow_bg_scroll + 10
        lda AssetTitle + TITLE_PICTURE
        bne :+
        rts                             ; black (VRAM is clear after reset)
:       ldx AssetTitle + TITLE_CHR      ; tiles
        lda AssetTitle + TITLE_CHR + 2
        jsr Unpack
        lda AssetTitle + TITLE_CHR_SIZE
        ldy #VRAM_MAP_CHR
        jsr UploadBuffer
        ldx AssetTitle + TITLE_MAP      ; tilemap
        lda AssetTitle + TITLE_MAP + 2
        jsr Unpack
        lda #32 * 32 * 2
        ldy #VRAM_BG1_MAP
        jsr UploadBuffer
        A8                              ; palettes 1-7
        lda AssetTitle + TITLE_PALETTES + 2
        sta core_arg_bank
        A16
        lda #7 * 32
        ldx AssetTitle + TITLE_PALETTES
        ldy #CGRAM_PICTURE
        jsl Core_CgramNow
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

; The command window with the cursor on command A.
.proc DrawTitle
        .a16
        .i16
        pha
        jsr Menu_ClearCanvas
        lda #LAYOUT_TITLE
        jsr DrawLayout
        lda #TITLE_X
        sta ls_x
        lda AssetTitle + TITLE_ROW      ; (the window's position from the game settings)
        sta ls_y
        lda #TITLE_W
        sta ls_w
        lda #2
        sta ls_rows
        sta ls_count
        sta ls_step
        stz ls_top
        pla
        sta ls_cursor
        stz ls_draw
        lda #.loword(TitlePalette)
        sta ls_pal
        lda #CMD_CONTINUE               ; Continue in its palette
        jsr TitlePalette
        sta mn_pal
        lda #TITLE_X - 1
        sta mn_x
        lda AssetTitle + TITLE_ROW
        inc a
        inc a
        sta mn_y
        lda #TITLE_W
        sta mn_w
        lda #2
        sta mn_h
        jsr Menu_Palette
        jmp Menu_ListCursor
.endproc

; Palette of title command A: Continue needs a save.
.proc TitlePalette
        .a16
        .i16
        cmp #CMD_CONTINUE
        bne @yes
        lda ti_save
        bne @yes
        lda #PAL_DISABLED
        rts
@yes:
        lda #PAL_WINDOW
        rts
.endproc

; Game over (from the map): the window on black until A, B or Start, then the title.
.proc GameOver_Run
        .a16
        .i16
        jsr Main_FadeOut
        lda #$FF                        ; silence
        jsr Sound_PlaySong
        A8
        lda #TM_MENU
        sta shadow_tm
        A16
        stz shadow_bg_scroll + 8
        jsr Menu_Begin
        lda #LAYOUT_GAME_OVER
        jsr DrawLayout
        jsr Menu_Show
@frame:
        jsr Menu_Frame
        lda joy1_pressed
        and #PAD_A | PAD_B | PAD_START
        beq @frame
        ; fall through
.endproc

; Back to the title: fade out, the sound driver to the IPL ROM, restart.
.proc Title_Restart
        .a16
        .i16
        jsr Main_FadeOut
        jsr Sound_Reset
        jml Core_SoftReset
.endproc
