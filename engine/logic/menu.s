; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Menu screens on BG3. The C# reference is
; editor/RetroForge.Compiler/Menus/MenuCanvas.cs.
;
; - Canvas: one 2bpp tile per screen cell (32 x 28 cells, cell n = tile n) at
;   VRAM $2000 and a 32 x 32 tilemap at $3C00. While a menu is shown, BG3 uses
;   them and BG1, BG2 and the sprites are off. The map's tiles below $2000 stay;
;   a tileset with more than 512 tiles is uploaded again when the menu closes.
; - The canvas is built in WRAM (the map's unpack buffer, free while a menu is
;   open) and Menu_Update queues the changed rows for upload, runs of
;   neighbouring rows as one transfer (up to 7 cell rows, 3.5 KB).
; - Windows copy the window skin's frame tiles into their border cells and fill
;   the inside with color 3; text strips (MenuCompiler.cs: raw, wide ones RFLZ)
;   and digit cells are copied into cells; every cell has its palette in the tilemap:
;   1 window, 2 cursor row, 3 not available. The tiles have no priority bit, so
;   sprites (the party's charsets) appear in front of the windows; the title
;   screen sets it (mn_attr), so the canvas covers the picture on BG1.
; - Layout scripts (Menu_Draw): $00 end, $01 window x y w h, $02 clear x y w h,
;   $03 strip x y strip16, $04 number right y width value24, $05 palette x y w h p.
;   Menu_Test also knows $06 list x y w rows count strip16 (rows show the
;   strips from strip16 on).
; - Long drawing (a new screen) waits for the next frame when the current one
;   is nearly over (Menu_Yield, at every marked row; a packed strip also when its
;   unpacking would not fit before the V-blank), so it never makes a lag frame;
;   the picture stays as it is until Menu_Update or Menu_Swap uploads the rows.
; - Lists: rows of ls_step cell rows from (ls_x, ls_y); the cursor row is
;   highlighted from ls_x - 1 over ls_w cells. ls_draw draws item A at
;   (mn_x, mn_y); ls_pal (if not 0) gives the palette of item A (1 or 3). The
;   cursor wraps around; when the list scrolls, all rows are drawn again.
;
; Routines: AXY16, D = $0000, DBR = $80 (the canvas routines also run in forced blank).

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"

.export Menu_Enter, Menu_Show, Menu_Leave, Menu_Update, Menu_Draw, Menu_ClearCanvas, Menu_Swap
.export Menu_Window, Menu_Clear, Menu_Strip, Menu_Number, Menu_Palette, Menu_Char
.export Menu_ListDraw, Menu_ListInput, Menu_ListCursor, Menu_ListUncursor, Menu_ListPush, Menu_ListPop
.export Menu_Test, Menu_PlaySound, Menu_Close, Menu_Frame, Menu_Yield, Menu_YieldFor, Menu_Begin, Menu_MarkRow
.export mn_x, mn_y, mn_w, mn_h, mn_pal, mn_value, mn_attr
.export ls_x, ls_y, ls_w, ls_rows, ls_count, ls_top, ls_cursor, ls_draw, ls_step, ls_pal

.import fx_map: far
.import Main_FadeOut, Main_FadeIn, Map_RestoreTileset, Sound_Update, Sound_PlaySfx
.import unpack_buf: far
.import req_menu, req_menu_bank

COLUMNS         = 32
ROWS            = 28
TILE_BYTES      = 16
ROW_BYTES       = COLUMNS * TILE_BYTES          ; 512
TILES_BYTES     = ROWS * ROW_BYTES              ; 14336
MAP_ROW_BYTES   = COLUMNS * 2
MAP_BYTES       = 32 * MAP_ROW_BYTES            ; 2048
VRAM_MENU_CHR   = $2000
VRAM_MENU_MAP   = $3C00
VRAM_BG3_CHR    = $4000                         ; the map screen's BG3 (main.s)
VRAM_BG3_MAP    = $4800
CGRAM_MENU      = 8                             ; BG3 palettes 2 and 3
PAL_SHIFT       = 10
PAL_MASK        = $1C00
PAL_WINDOW      = 1
PAL_CURSOR      = 2
TM_MENU         = $04                           ; BG3 only

; window skin tiles (WindowSkin order, 4 per image row)
SKIN_TL         = 0
SKIN_T          = 1
SKIN_TR         = 2
SKIN_L          = 4
SKIN_R          = 6
SKIN_BL         = 8
SKIN_B          = 9
SKIN_BR         = 10

TILE_RUN        = 7                             ; cell rows per upload (3.5 KB)
YIELD_LINE      = 176                           ; drawing past this line waits for the next frame
SOUND_LINES     = 120                           ; Menu_Frame: lines a sound command may take (driver answer)
VBLANK_LINE     = 225
PACKED_LINES    = 5                             ; lines to unpack and copy one cell of a packed strip
PACKED_MARGIN   = 16
.assert PACKED_LINES = 5, error, "Menu_Strip computes cells * 5"
REPEAT_DELAY    = 16                            ; frames before a held direction repeats
REPEAT_RATE     = 4

LIST_NONE       = 0
LIST_MOVED      = 1
LIST_CONFIRM    = 2
LIST_CANCEL     = 3

menu_tiles      = unpack_buf
menu_map        = unpack_buf + TILES_BYTES
menu_strip      = unpack_buf + TILES_BYTES + MAP_BYTES   ; a strip on its way into the canvas

.segment "ZEROPAGE"
mn_src:         .res 3                          ; skin, digits or script

.segment "BSS"
mn_x:           .res 2                          ; arguments
mn_y:           .res 2
mn_w:           .res 2
mn_h:           .res 2
mn_pal:         .res 2
mn_value:       .res 4
mn_row:         .res 2
mn_col:         .res 2
mn_cell:        .res 2                          ; byte offset of a cell in menu_tiles
mn_tmp:         .res 4
mn_digits:      .res 8                          ; digit indices of a number
mn_script:      .res 3
mn_saved_tm:    .res 2
mn_saved_h:     .res 2                          ; BG3 horizontal scroll of the map screen
mn_attr:        .res 2                          ; tilemap priority bit: 0 (sprites in front), $2000 (over BG1)
mn_flags:       .res 2                          ; RunLength: the flags
mn_limit:       .res 2
mn_dirty:       .res ROWS                       ; non-zero: the cell row's tiles changed
mn_map_dirty:   .res ROWS                       ; non-zero: the tilemap row changed
ls_x:           .res 2
ls_y:           .res 2
ls_w:           .res 2
ls_rows:        .res 2
ls_count:       .res 2
ls_top:         .res 2
ls_cursor:      .res 2
ls_draw:        .res 2                          ; routine: draw item A at (mn_x, mn_y)
ls_step:        .res 2                          ; cell rows per item
ls_pal:         .res 2                          ; routine: A = palette of item A, 0 = window
ls_held:        .res 2                          ; frames a direction is held
ls_strips:      .res 2                          ; Menu_Test: strip of item 0
ls_row:         .res 2
LIST_STATE      = 20                            ; bytes from ls_x to ls_pal
LIST_DEPTH      = 4
ls_stack:       .res LIST_STATE * LIST_DEPTH
ls_sp:          .res 2

.segment "RODATA"
Zero:           .word 0
FillFF:         .byte $FF
; skin tile for (row kind, column kind): top, middle, bottom x left, inside, right
SkinTiles:      .word SKIN_TL, SKIN_T, SKIN_TR
                .word SKIN_L, $FFFF, SKIN_R
                .word SKIN_BL, SKIN_B, SKIN_BR
PowersLow:      .word .loword(10000000), .loword(1000000), .loword(100000), 10000, 1000, 100, 10, 1
PowersHigh:     .word ^10000000, ^1000000, ^100000, 0, 0, 0, 0, 0
POWERS          = 8

.segment "CODE"

; --- screen ---------------------------------------------------------------------------

; Fade out and switch BG3 to an empty canvas. Returns in forced blank; draw,
; then call Menu_Show.
.proc Menu_Enter
        .a16
        .i16
        jsr Main_FadeOut
        A8
        lda shadow_tm
        sta mn_saved_tm
        lda #TM_MENU
        sta shadow_tm
        A16
        lda shadow_bg_scroll + 8
        sta mn_saved_h
        stz shadow_bg_scroll + 8
        ; fall through
.endproc

; BG3 shows an empty canvas (forced blank; no fade, nothing saved: the title
; screen and game over use it directly).
.proc Menu_Begin
        .a16
        .i16
        stz mn_attr
        stz ls_sp
        stz ls_held
        jsr Menu_ClearCanvas
        A8
        lda #(VRAM_MENU_MAP >> 10) << 2
        sta BG3SC
        lda #VRAM_MENU_CHR >> 12
        sta BG34NBA
        lda #$80                        ; the asset tables are in bank $80
        sta core_arg_bank
        A16
        lda #16
        ldx AssetMenu + MENU_PALETTES
        ldy #CGRAM_MENU
        jsl Core_CgramNow
        rts
.endproc

; Empty canvas: every cell transparent, tilemap cell n = tile n in palette 1.
; Clobbers the drawing arguments (mn_x ... mn_pal).
.proc Menu_ClearCanvas
        .a16
        .i16
        ldy #.loword(menu_tiles)        ; all cells transparent, 4 rows at a time
@tiles:
        jsr Menu_Yield
        phy
        lda #4 * ROW_BYTES
        ldx #.loword(Zero)
        jsr Fill
        pla
        clc
        adc #4 * ROW_BYTES
        tay
        cpy #.loword(menu_tiles) + TILES_BYTES
        bne @tiles
        stz mn_x                        ; tilemap: cell n = tile n, palette 1
        stz mn_y
        lda #COLUMNS
        sta mn_w
        lda #ROWS
        sta mn_h
        lda #PAL_WINDOW
        sta mn_pal
        jsr Menu_Palette
        lda #MAP_BYTES - ROWS * MAP_ROW_BYTES   ; the rows below the screen: 0
        ldx #.loword(Zero)
        ldy #.loword(menu_map) + ROWS * MAP_ROW_BYTES
        jsr Fill
        ldx #ROWS - 1
        A8
:       stz mn_dirty, x
        stz mn_map_dirty, x
        dex
        bpl :-
        A16
        rts
.endproc

; Show the whole canvas at once (a new screen): one frame in forced blank to
; upload it, then the display is on again.
.proc Menu_Swap
        .a16
        .i16
        A8
        lda #$80
        sta shadow_inidisp
        A16
        jsl Core_WaitFrame
        jsr Upload
        A8
        lda #$0F
        sta shadow_inidisp
        A16
        stz core_lag_frames
        rts
.endproc

; Upload the whole canvas (forced blank) and fade in.
.proc Menu_Show
        .a16
        .i16
        jsr Upload
        stz core_lag_frames
        stz core_perf_max
        jmp Main_FadeIn
.endproc

; The whole canvas to VRAM (forced blank).
.proc Upload
        .a16
        .i16
        A8
        lda #^menu_tiles
        sta core_arg_bank
        stz core_arg_mode
        A16
        lda #TILES_BYTES
        ldx #.loword(menu_tiles)
        ldy #VRAM_MENU_CHR
        jsl Core_VramNow
        lda #MAP_BYTES
        ldx #.loword(menu_map)
        ldy #VRAM_MENU_MAP
        jsl Core_VramNow
        ldx #ROWS - 1
        A8
:       stz mn_dirty, x
        stz mn_map_dirty, x
        dex
        bpl :-
        A16
        rts
.endproc

; Fade out, give BG3 back to the map screen, fade in.
.proc Menu_Leave
        .a16
        .i16
        jsr Menu_Close
        jmp Main_FadeIn
.endproc

; Fade out and give BG3 back to the map screen; returns in forced blank (call
; Main_FadeIn after restoring anything else).
.proc Menu_Close
        .a16
        .i16
        jsr Main_FadeOut
        A8
        lda #(VRAM_BG3_MAP >> 10) << 2
        sta BG3SC
        lda #VRAM_BG3_CHR >> 12
        sta BG34NBA
        lda mn_saved_tm
        sta shadow_tm
        A16
        lda mn_saved_h
        sta shadow_bg_scroll + 8
        jsr Map_RestoreTileset
        lda #1                          ; the map screen again: Main_FadeIn applies the effects
        sta f:fx_map
        stz core_lag_frames
        stz core_perf_max
        rts
.endproc

; One menu frame: uploads, sound, wait for the next frame.
.proc Menu_Frame
        .a16
        .i16
        jsr Menu_Update
        lda #SOUND_LINES                ; a sound command may wait for the driver's answer
        jsr Menu_YieldFor
        jsr Sound_Update
        jsl Core_WaitFrame
        rts
.endproc

; Queue the changed rows for upload (once per frame): each run of neighbouring
; changed rows is one transfer (cell rows: at most TILE_RUN rows). Rows that do
; not fit into the DMA queue stay marked for the next frame.
.proc Menu_Update
        .a16
        .i16
        A8
        lda #^menu_tiles
        sta core_arg_bank
        A16
        stz mn_row
@tiles:
        ldx mn_row
        cpx #ROWS
        bcs @maps
        lda mn_dirty, x
        and #$00FF
        bne :+
        inc mn_row
        bra @tiles
:       ldy #TILE_RUN
        jsr RunLength                   ; mn_tmp = first row, mn_tmp + 2 = rows
        lda mn_tmp + 2                  ; bytes: rows × 512
        xba
        asl a
        pha
        lda mn_tmp                      ; source: row × 512, VRAM: row × 256
        xba
        tay
        asl a
        clc
        adc #.loword(menu_tiles)
        tax
        tya
        clc
        adc #VRAM_MENU_CHR
        tay
        pla
        jsl Core_QueueVram
        bcs @done
        ldx #.loword(mn_dirty)
        jsr ClearRun
        bra @tiles
@maps:
        stz mn_row
@map:
        ldx mn_row
        cpx #ROWS
        bcs @done
        lda mn_map_dirty, x
        and #$00FF
        bne :+
        inc mn_row
        bra @map
:       ldy #ROWS
        ldx #.loword(mn_map_dirty)
        jsr RunLengthOf
        lda mn_tmp + 2                  ; bytes: rows × 64
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        pha
        lda mn_tmp                      ; source: row × 64, VRAM: row × 32
        asl a
        asl a
        asl a
        asl a
        asl a
        tay
        asl a
        clc
        adc #.loword(menu_map)
        tax
        tya
        clc
        adc #VRAM_MENU_MAP
        tay
        pla
        jsl Core_QueueVram
        bcs @done
        ldx #.loword(mn_map_dirty)
        jsr ClearRun
        bra @map
@done:
        rts
.endproc

; The run of marked rows in mn_dirty from mn_row, at most Y rows:
; mn_tmp = first row, mn_tmp + 2 = number of rows.
.proc RunLength
        .a16
        .i16
        ldx #.loword(mn_dirty)
        ; fall through
.endproc

; As RunLength for the flags at X.
.proc RunLengthOf
        .a16
        .i16
        stx mn_flags
        sty mn_limit
        lda mn_row
        sta mn_tmp
        stz mn_tmp + 2
@row:
        lda mn_row
        clc
        adc mn_tmp + 2
        cmp #ROWS
        bcs @done
        clc
        adc mn_flags
        tax
        lda a:0, x
        and #$00FF
        beq @done
        inc mn_tmp + 2
        lda mn_tmp + 2
        cmp mn_limit
        bne @row
@done:
        rts
.endproc

; Unmark the run mn_tmp / mn_tmp + 2 in the flags at X; mn_row = the row after it.
.proc ClearRun
        .a16
        .i16
        txa
        clc
        adc mn_tmp
        tax
        ldy mn_tmp + 2
        A8
:       stz a:0, x
        inx
        dey
        bne :-
        A16
        lda mn_tmp
        clc
        adc mn_tmp + 2
        sta mn_row
        rts
.endproc

; --- drawing ----------------------------------------------------------------------------

; A window at (mn_x, mn_y), mn_w x mn_h cells: skin frame, color 3 inside, palette 1.
; Each row is one run of DMA transfers to the WRAM port: the frame cells from
; the skin, the inside as one fill.
.proc Menu_Window
        .a16
        .i16
        A8
        lda AssetText + TEXT_WINDOW_TILES + 2
        sta mn_src + 2
        A16
        lda AssetText + TEXT_WINDOW_TILES
        sta mn_src
        stz mn_row
@row:
        lda mn_y
        clc
        adc mn_row
        pha
        jsr Menu_MarkRow
        ldx mn_x
        pla
        jsr CellOffset
        jsr DmaTarget
        lda mn_row                      ; kind of row: 0 top, 1 middle, 2 bottom
        ldx mn_h
        jsr EdgeKind
        sta mn_tmp
        asl a
        clc
        adc mn_tmp
        asl a
        sta mn_tmp                      ; offset of the row's line in SkinTiles
        tax
        lda SkinTiles, x                ; left cell
        jsr SkinCell
        lda mn_w
        cmp #2
        bcc @next
        sbc #2                          ; cells between the left and right one
        beq @right
        sta mn_cell
        ldx mn_tmp
        lda SkinTiles + 2, x
        bpl @edge
        lda mn_cell                     ; the inside: one fill
        asl a
        asl a
        asl a
        asl a
        jsr DmaFill
        bra @right
@edge:
        ldx mn_tmp
        lda SkinTiles + 2, x
        jsr SkinCell
        dec mn_cell
        bne @edge
@right:
        ldx mn_tmp
        lda SkinTiles + 4, x
        jsr SkinCell
@next:
        inc mn_row
        lda mn_row
        cmp mn_h
        bne @row
        lda #PAL_WINDOW
        sta mn_pal
        jmp Menu_Palette
.endproc

; One window cell to the WRAM port: skin tile A, or color 3 if A is negative.
.proc SkinCell
        .a16
        .i16
        cmp #$8000
        bcs @inside
        asl a
        asl a
        asl a
        asl a
        clc
        adc mn_src
        tax
        lda #TILE_BYTES
        jmp DmaTiles
@inside:
        lda #TILE_BYTES
        jmp DmaFill
.endproc

; Point the WRAM port at the canvas cell offset X: the following channel 1
; transfers (DmaTiles, DmaFill) write from there on.
.proc DmaTarget
        .a16
        .i16
        txa
        clc
        adc #.loword(menu_tiles)
        sta WMADDL                      ; WMADDL/WMADDM
        A8
        lda #(^menu_tiles) & $01
        sta WMADDH
        A16
        rts
.endproc

; A (not 0) bytes from X in bank mn_src + 2 to the WRAM port (channel 1).
.proc DmaTiles
        .a16
        .i16
        sta DAS0L + $10
        stx A1T0L + $10
        lda #(<WMDATA << 8) | DMAP_1REG
        sta DMAP0 + $10                 ; DMAP1 + BBAD1
        A8
        lda mn_src + 2
        sta A1B0 + $10
        lda #$02
        sta MDMAEN
        A16
        rts
.endproc

; A (not 0) bytes of color 3 to the WRAM port (channel 1).
.proc DmaFill
        .a16
        .i16
        sta DAS0L + $10
        lda #.loword(FillFF)
        sta A1T0L + $10
        lda #(<WMDATA << 8) | DMAP_1REG | DMAP_FIXED
        sta DMAP0 + $10
        A8
        lda #^FillFF
        sta A1B0 + $10
        lda #$02
        sta MDMAEN
        A16
        rts
.endproc

; A = position in a run of X cells -> A = 0 first, 2 last, 1 between.
.proc EdgeKind
        .a16
        .i16
        cmp #0
        beq @done
        inc a
        stx mn_cell
        cmp mn_cell
        beq @last
        lda #1
        rts
@last:
        lda #2
@done:
        rts
.endproc

; Fill mn_w x mn_h cells at (mn_x, mn_y) with the window background (color 3).
.proc Menu_Clear
        .a16
        .i16
        stz mn_row
@row:
        lda mn_y
        clc
        adc mn_row
        jsr Menu_MarkRow
        ldx mn_x
        lda mn_y
        clc
        adc mn_row
        jsr CellOffset
        jsr CellAddress                 ; Y = destination
        lda mn_w
        asl a
        asl a
        asl a
        asl a                           ; bytes: w × 16
        ldx #.loword(FillFF)
        jsr Fill
        inc mn_row
        lda mn_row
        cmp mn_h
        bne @row
        rts
.endproc

; Copy strip A to (mn_x, mn_y) and (mn_x, mn_y + 1). Out: A = its width in cells.
.proc Menu_Strip
        .a16
        .i16
        asl a
        asl a
        clc
        adc AssetMenu + MENU_STRIPS
        tax
        lda a:3, x                      ; cells (+ STRIP_RFLZ)
        and #$00FF
        sta mn_w
        lda a:0, x
        sta mn_src
        A8
        lda a:2, x
        sta mn_src + 2
        A16
        lda mn_y
        jsr Menu_MarkRow
        lda mn_y
        inc a
        jsr Menu_MarkRow
        lda mn_w
        bit #STRIP_RFLZ
        bne @packed
        asl a                           ; raw: bytes per half = cells × 16, by DMA
        asl a
        asl a
        asl a
        sta mn_tmp
        A8
        lda mn_src + 2
        sta core_arg_bank
        lda #^menu_tiles
        sta core_arg_mode
        A16
        ldx mn_x                        ; upper half
        lda mn_y
        jsr CellOffset
        jsr CellAddress
        ldx mn_src
        lda mn_tmp
        jsl Core_CopyToWram
        ldx mn_x                        ; lower half
        lda mn_y
        inc a
        jsr CellOffset
        jsr CellAddress
        lda mn_src
        clc
        adc mn_tmp
        tax
        lda mn_tmp
        jsl Core_CopyToWram
        lda mn_w
        rts
@packed:
        and #.loword(~STRIP_RFLZ)
        sta mn_w
        asl a                           ; unpacking needs about PACKED_LINES per cell
        asl a
        clc
        adc mn_w
        adc #PACKED_MARGIN
        jsr Menu_YieldFor
        A8
        lda mn_src + 2
        sta core_arg_bank
        lda #^menu_strip
        sta core_arg_mode
        A16
        ldx mn_src
        ldy #.loword(menu_strip)
        jsl Core_Decompress
        lda mn_w                        ; bytes per half: cells × 16
        asl a
        asl a
        asl a
        asl a
        sta mn_tmp
        ldx mn_x                        ; upper half
        lda mn_y
        jsr CellOffset
        jsr CellAddress
        ldx #.loword(menu_strip)
        lda mn_tmp
        jsr Move
        ldx mn_x                        ; lower half
        lda mn_y
        inc a
        jsr CellOffset
        jsr CellAddress
        lda #.loword(menu_strip)
        clc
        adc mn_tmp
        tax
        lda mn_tmp
        jsr Move
        lda mn_w
        rts
.endproc

; A number (mn_value, unsigned, at most 8 digits) with its last digit in cell
; mn_x, in a field of mn_w cells at row mn_y (blanks in front; the lowest
; digits if it is longer).
.proc Menu_Number
        .a16
        .i16
        ldy #0                          ; power (× 2)
        ldx #0                          ; digits written
        lda mn_value + 2
        bne @power                      ; 32 bits: all powers
        ldy #(POWERS - 5) * 2           ; 16 bits: from 10000 on, one word
@power16:
        stz mn_tmp
        lda mn_value
@sub16:
        cmp PowersLow, y
        bcc @digit16
        sbc PowersLow, y
        inc mn_tmp
        bra @sub16
@digit16:
        sta mn_value
        lda mn_tmp
        bne @write16
        cpx #0
        bne @write16
        cpy #(POWERS - 1) * 2
        bne @skip16
@write16:
        A8
        sta mn_digits, x
        A16
        inx
@skip16:
        iny
        iny
        cpy #POWERS * 2
        bne @power16
        jmp @place
@power:
        stz mn_tmp                      ; this digit
@subtract:
        lda mn_value
        sec
        sbc PowersLow, y
        sta mn_tmp + 2
        lda mn_value + 2
        sbc PowersHigh, y
        bcc @digit
        sta mn_value + 2
        lda mn_tmp + 2
        sta mn_value
        inc mn_tmp
        bra @subtract
@digit:
        lda mn_tmp
        bne @write
        cpx #0
        bne @write                      ; a zero after other digits
        cpy #(POWERS - 1) * 2
        bne @skip                       ; a leading zero
@write:
        A8
        sta mn_digits, x
        A16
        inx
@skip:
        iny
        iny
        cpy #POWERS * 2
        bne @power
@place:
        stx mn_tmp                      ; n digits
        lda mn_y
        jsr Menu_MarkRow
        lda mn_y
        inc a
        jsr Menu_MarkRow
        lda mn_tmp                      ; j = n - w: the digit of the field's first cell
        sec
        sbc mn_w
        sta mn_tmp + 2
        lda mn_x                        ; first cell of the field
        sec
        sbc mn_w
        inc a
        sta mn_col
        lda mn_w
        jmp PlaceDigits
.endproc

; Digit cell A (index in "0123456789 -/:") at (mn_x, mn_y) and (mn_x, mn_y + 1).
.proc Menu_Char
        .a16
        .i16
        pha
        lda mn_y
        jsr Menu_MarkRow
        lda mn_y
        inc a
        jsr Menu_MarkRow
        pla
        A8
        sta mn_digits
        A16
        stz mn_tmp + 2                  ; j = 0
        lda mn_x
        sta mn_col
        lda #1
        jmp PlaceDigits
.endproc

; A cells from column mn_col on, rows mn_y and mn_y + 1: digit mn_digits[j] for
; j = mn_tmp + 2, + 1, ... (a blank while j is negative). Neighbouring cells
; are neighbours in the canvas, so each half row is one run of transfers.
.proc PlaceDigits
        .a16
        .i16
        pha
        A8
        lda AssetMenu + MENU_DIGITS + 2
        sta mn_src + 2
        A16
        lda AssetMenu + MENU_DIGITS
        sta mn_src
        ldx mn_col                      ; upper halves
        lda mn_y
        jsr CellOffset
        jsr DmaTarget
        lda 1, s
        sta mn_cell
        stz mn_tmp
        jsr Run
        ldx mn_col                      ; lower halves
        lda mn_y
        inc a
        jsr CellOffset
        jsr DmaTarget
        pla
        sta mn_cell
        lda #TILE_BYTES
        sta mn_tmp
Run:                                    ; mn_cell cells, half mn_tmp of each glyph
        lda #(<WMDATA << 8) | DMAP_1REG
        sta DMAP0 + $10                 ; DMAP1 + BBAD1
        A8
        lda mn_src + 2
        sta A1B0 + $10
        A16
        ldx mn_tmp + 2
@cell:
        txa
        bmi @blank
        lda mn_digits, x
        and #$00FF
        bra @glyph
@blank:
        lda #DIGIT_SPACE
@glyph:
        asl a                           ; × 32
        asl a
        asl a
        asl a
        asl a
        clc
        adc mn_tmp
        adc mn_src
        sta A1T0L + $10
        lda #TILE_BYTES
        sta DAS0L + $10
        A8
        lda #$02
        sta MDMAEN
        A16
        inx
        dec mn_cell
        bne @cell
        rts
.endproc

; Palette mn_pal for mn_w x mn_h cells at (mn_x, mn_y). Cell n always shows
; tile n, so the tilemap words are written without reading them, by the
; unrolled stores of PaintCells (entered so that mn_w of them are left).
.proc Menu_Palette
        .a16
        .i16
        lda mn_pal
        xba
        asl a
        asl a
        ora mn_attr
        sta mn_tmp                      ; priority, palette << 10
        lda #COLUMNS                    ; entry: PaintCells + 5 × (32 - w), minus 1 for RTS
        sec
        sbc mn_w
        sta mn_tmp + 2
        asl a
        asl a
        adc mn_tmp + 2
        adc #.loword(PaintCells) - 1
        sta mn_tmp + 2
        stz mn_row
@row:
        jsr Menu_Yield
        lda mn_y
        clc
        adc mn_row
        tax
        A8
        lda #1
        sta mn_map_dirty, x
        A16
        txa
        asl a                           ; cell number: row × 32 + x
        asl a
        asl a
        asl a
        asl a
        clc
        adc mn_x
        sta mn_cell
        adc mn_w                        ; X: word offset (cell + w) × 2 (see PaintCells)
        asl a
        tax
        lda mn_cell
        ora mn_tmp
        ldy mn_tmp + 2
        jsr Paint
        inc mn_row
        lda mn_row
        cmp mn_h
        bne @row
        rts
Paint:
        phy                             ; RTS continues at Y + 1
        rts
.endproc

; Tilemap words A, A + 1, ... up to the end of a run of 32: store k writes the
; word at menu_map - 64 + 2k + X.
.proc PaintCells
        .a16
        .i16
.repeat ::COLUMNS, k
        sta f:menu_map - 2 * COLUMNS + 2 * k, x
        inc a
.endrep
        rts
.endproc

; X = column, A = row -> X = byte offset of the cell in menu_tiles.
.proc CellOffset
        .a16
        .i16
        xba                             ; row × 512
        asl a
        sta mn_cell
        txa
        asl a
        asl a
        asl a
        asl a
        clc
        adc mn_cell
        tax
        rts
.endproc

; X = cell offset -> Y = its address in bank $7E (for MVN).
.proc CellAddress
        .a16
        .i16
        txa
        clc
        adc #.loword(menu_tiles)
        tay
        rts
.endproc

; Mark cell row A for upload (after a Menu_Yield).
.proc Menu_MarkRow
        .a16
        .i16
        pha
        jsr Menu_Yield
        plx
        A8
        lda #1
        sta mn_dirty, x
        A16
        rts
.endproc

; Wait for the next frame if this one is past YIELD_LINE (but not yet in the
; V-blank that follows the NMI). Nothing is queued, so the old picture stays.
; Keeps X and Y.
.proc Menu_Yield
        .a16
        .i16
        lda #VBLANK_LINE - YIELD_LINE
        ; fall through
.endproc

; Wait for the next frame unless A more lines of drawing fit before the V-blank.
; Keeps X and Y.
.proc Menu_YieldFor
        .a16
        .i16
        eor #$FFFF                      ; the last line to start on: VBLANK_LINE - A
        sec
        adc #VBLANK_LINE
        pha
        A8
        lda f:STAT78                    ; resets the OPHCT/OPVCT read flip-flops
        lda f:SLHV                      ; latch H and V
        lda f:OPVCT
        xba
        lda f:OPVCT
        and #$01
        xba
        A16                             ; A = line
        cmp 1, s
        bcc @done
        cmp #VBLANK_LINE
        bcs @done
        jsl Core_WaitFrame
@done:
        pla
        rts
.endproc

; Copy A bytes from X to Y within bank $7E.
.proc Move
        .a16
        .i16
        dec a
        phb
        mvn #^menu_tiles, #^menu_tiles
        plb
        rts
.endproc

; Fill A bytes at Y (bank of menu_tiles) with the byte at X (bank $80).
.proc Fill
        .a16
        .i16
        pha
        A8
        lda #$80
        sta core_arg_bank
        lda #^menu_tiles
        sta core_arg_mode
        A16
        pla
        jsl Core_FillWram
        rts
.endproc

; --- layout scripts ---------------------------------------------------------------------

; Draw the layout script at X in bank core_arg_bank (see the top of this file).
; Out: carry set if it ended with a list ($06, set up but not drawn).
.proc Menu_Draw
        .a16
        .i16
        stx mn_script
        A8
        lda core_arg_bank
        sta mn_script + 2
        A16
        ; fall through
.endproc

.proc DrawOp
        .a16
        .i16
        jsr ScriptPointer
        lda [mn_src]
        and #$00FF
        beq @end
        cmp #6
        beq @list
        cmp #6
        bcs @end                        ; unknown: stop
        asl a
        tax
        jmp (Ops - 2, x)
@end:
        clc
        rts
@list:
        ldy #1
        jsr Args5
        lda mn_x
        sta ls_x
        lda mn_y
        sta ls_y
        lda mn_w
        sta ls_w
        lda mn_h
        sta ls_rows
        lda mn_pal
        sta ls_count
        ldy #6
        lda [mn_src], y
        sta ls_strips
        stz ls_top
        stz ls_cursor
        sec
        rts
.endproc

.segment "RODATA"
Ops:            .addr OpWindow, OpClear, OpStrip, OpNumber, OpPalette
.segment "CODE"

; mn_src = mn_script.
.proc ScriptPointer
        .a16
        .i16
        lda mn_script
        sta mn_src
        A8
        lda mn_script + 2
        sta mn_src + 2
        A16
        rts
.endproc

; Read bytes at mn_src + Y into mn_x, mn_y, mn_w, mn_h, mn_pal (5 arguments).
.proc Args5
        .a16
        .i16
        ldx #0
:       lda [mn_src], y
        and #$00FF
        sta mn_x, x
        iny
        inx
        inx
        cpx #10
        bne :-
        rts
.endproc

; Advance the script by A bytes and continue.
.proc NextOp
        .a16
        .i16
        clc
        adc mn_script
        sta mn_script
        jmp DrawOp
.endproc

.proc OpWindow
        .a16
        .i16
        ldy #1
        jsr Args5
        jsr Menu_Window
        lda #5
        jmp NextOp
.endproc

.proc OpClear
        .a16
        .i16
        ldy #1
        jsr Args5
        jsr Menu_Clear
        lda #5
        jmp NextOp
.endproc

.proc OpStrip
        .a16
        .i16
        ldy #1
        jsr Args5                       ; x, y, strip (low, high) in mn_w/mn_h
        lda mn_h
        xba
        ora mn_w
        jsr Menu_Strip
        lda #5
        jmp NextOp
.endproc

.proc OpNumber
        .a16
        .i16
        ldy #1
        jsr Args5                       ; right, y, width, value low, value middle
        lda mn_h
        sta mn_value
        lda mn_pal
        xba
        ora mn_value
        sta mn_value
        ldy #6
        lda [mn_src], y
        and #$00FF
        sta mn_value + 2
        jsr Menu_Number
        lda #7
        jmp NextOp
.endproc

.proc OpPalette
        .a16
        .i16
        ldy #1
        jsr Args5
        jsr Menu_Palette
        lda #6
        jmp NextOp
.endproc

; --- lists -----------------------------------------------------------------------------

; Draw the visible rows of the list (each in its palette) and the cursor.
.proc Menu_ListDraw
        .a16
        .i16
        stz ls_row
@row:
        jsr RowY
        lda ls_x
        sta mn_x
        lda ls_w
        dec a
        sta mn_w
        lda ls_step
        sta mn_h
        jsr Menu_Clear
        lda ls_top
        clc
        adc ls_row
        cmp ls_count
        bcs :+
        ldx #0
        jsr (ls_draw, x)
:       jsr RowY
        lda ls_top
        clc
        adc ls_row
        jsr RowPalette
        jsr PaintRow
        inc ls_row
        lda ls_row
        cmp ls_rows
        bne @row
        ; fall through: the cursor
.endproc

; Highlight the cursor row.
.proc Menu_ListCursor
        .a16
        .i16
        lda #PAL_CURSOR
        jmp CursorPalette
.endproc

; Give the cursor row its own palette again.
.proc Menu_ListUncursor
        .a16
        .i16
        lda #PAL_WINDOW
        jmp CursorPalette
.endproc

; Save the list state (ls_x .. ls_pal) for a nested list.
.proc Menu_ListPush
        .a16
        .i16
        ldx #0
        ldy ls_sp
:       lda ls_x, x
        sta ls_stack, y
        inx
        inx
        iny
        iny
        cpx #LIST_STATE
        bne :-
        sty ls_sp
        stz ls_held
        rts
.endproc

; Restore the list state saved last.
.proc Menu_ListPop
        .a16
        .i16
        lda ls_sp
        sec
        sbc #LIST_STATE
        sta ls_sp
        tay
        ldx #0
:       lda ls_stack, y
        sta ls_x, x
        inx
        inx
        iny
        iny
        cpx #LIST_STATE
        bne :-
        stz ls_held
        rts
.endproc

; mn_y = first cell row of visible row ls_row.
.proc RowY
        .a16
        .i16
        lda ls_row
        ldx ls_step
:       dex
        beq :+
        clc
        adc ls_row
        bra :-
:       clc
        adc ls_y
        sta mn_y
        rts
.endproc

; A = palette of item A (ls_pal; the window palette without it or beyond the list).
.proc RowPalette
        .a16
        .i16
        cmp ls_count
        bcs @window
        ldx ls_pal
        beq @window
        ldx #0
        jmp (ls_pal, x)
@window:
        lda #PAL_WINDOW
        rts
.endproc

; Palette A for the row at mn_y (ls_w cells from ls_x - 1, ls_step rows).
.proc PaintRow
        .a16
        .i16
        sta mn_pal
        lda ls_x
        dec a
        sta mn_x
        lda ls_w
        sta mn_w
        lda ls_step
        sta mn_h
        jmp Menu_Palette
.endproc

; Palette A for the cursor row (PAL_WINDOW: the row's own palette).
.proc CursorPalette
        .a16
        .i16
        pha
        lda ls_cursor
        sec
        sbc ls_top
        sta ls_row
        jsr RowY
        pla
        cmp #PAL_WINDOW
        bne :+
        lda ls_cursor
        jsr RowPalette
:       jmp PaintRow
.endproc

; Handle the pad for the list. Out: A = LIST_NONE, LIST_MOVED, LIST_CONFIRM or
; LIST_CANCEL. Up and down repeat while held.
.proc Menu_ListInput
        .a16
        .i16
        lda joy1_pressed
        bit #PAD_A
        beq :+
        lda #LIST_CONFIRM
        rts
:       bit #PAD_B
        beq :+
        lda AssetSystemSounds + SYSSND_CANCEL
        jsr Menu_PlaySound
        lda #LIST_CANCEL
        rts
:       lda joy1_held
        and #PAD_UP | PAD_DOWN
        bne :+
        stz ls_held
        lda #LIST_NONE
        rts
:       lda ls_held                     ; 0 = just pressed
        inc ls_held
        cmp #0
        beq @move
        cmp #REPEAT_DELAY
        bcc @none
        sec
        sbc #REPEAT_DELAY
        and #REPEAT_RATE - 1
        bne @none
@move:
        lda ls_count
        cmp #2
        bcc @none
        lda #PAL_WINDOW
        jsr CursorPalette
        lda joy1_held
        bit #PAD_DOWN
        beq @up
        lda ls_cursor
        inc a
        cmp ls_count
        bcc @set
        lda #0
        bra @set
@up:
        lda ls_cursor
        bne :+
        lda ls_count
:       dec a
@set:
        sta ls_cursor
        ; scroll so the cursor is visible: top = clamp(top, cursor - rows + 1, cursor)
        lda ls_top
        cmp ls_cursor
        bcc :+
        lda ls_cursor                   ; cursor above the window
        bra @top
:       lda ls_cursor
        sec
        sbc ls_rows
        inc a
        bmi @keep
        cmp ls_top
        bcc @keep
        beq @keep
        bra @top                        ; cursor below the window
@keep:
        lda ls_top
@top:
        cmp ls_top
        beq :+
        sta ls_top
        jsr Menu_ListDraw
:       lda #PAL_CURSOR
        jsr CursorPalette
        lda AssetSystemSounds + SYSSND_CURSOR
        jsr Menu_PlaySound
        lda #LIST_MOVED
        rts
@none:
        lda #LIST_NONE
        rts
.endproc

; Play system sound A (byte, SOUND_NONE = nothing).
.proc Menu_PlaySound
        .a16
        .i16
        and #$00FF
        jmp Sound_PlaySfx
.endproc

; --- test screen ----------------------------------------------------------------------

; Show the layout script at req_menu / req_menu_bank (tests). A list at its end
; can be scrolled; B closes the screen.
.proc Menu_Test
        .a16
        .i16
        jsr Menu_Enter
        A8
        lda req_menu_bank
        sta core_arg_bank
        A16
        ldx req_menu
        stz req_menu_bank
        stz ls_count
        jsr Menu_Draw
        bcc :+
        lda #.loword(TestRow)
        sta ls_draw
        lda #2
        sta ls_step
        stz ls_pal
        jsr Menu_ListDraw
:       jsr Menu_Show
@frame:
        lda ls_count
        beq @input
        jsr Menu_ListInput
        cmp #LIST_CANCEL
        beq @leave
        bra @wait
@input:
        lda joy1_pressed
        bit #PAD_B
        bne @leave
@wait:
        jsr Menu_Frame
        bra @frame
@leave:
        jmp Menu_Leave
.endproc

; List row of the test screen: strip ls_strips + A.
.proc TestRow
        .a16
        .i16
        clc
        adc ls_strips
        jmp Menu_Strip
.endproc
