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
;   open) and Menu_Update queues the changed rows for upload: 512 bytes per
;   cell row, 64 per tilemap row.
; - Windows copy the window skin's frame tiles into their border cells and fill
;   the inside with color 3; text strips (MenuCompiler.cs: raw, wide ones RFLZ)
;   and digit cells are copied into cells; every cell has its palette in the tilemap:
;   1 window, 2 cursor row, 3 not available.
; - Layout scripts (Menu_Draw): $00 end, $01 window x y w h, $02 clear x y w h,
;   $03 strip x y strip16, $04 number right y width value24, $05 palette x y w h p.
;   Menu_Test also knows $06 list x y w rows count strip16 (rows show the
;   strips from strip16 on).
; - Lists: rows of 2 cell rows from (ls_x, ls_y); the cursor row is
;   highlighted from ls_x - 1 over ls_w cells. ls_draw draws item A at
;   (mn_x, mn_y). The cursor wraps around; when the list scrolls, all rows are
;   drawn again.
;
; Routines: AXY16, D = $0000, DBR = $80 (the canvas routines also run in forced blank).

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"

.export Menu_Enter, Menu_Show, Menu_Leave, Menu_Update, Menu_Draw
.export Menu_Window, Menu_Clear, Menu_Strip, Menu_Number, Menu_Palette
.export Menu_ListDraw, Menu_ListInput, Menu_Test
.export mn_x, mn_y, mn_w, mn_h, mn_pal, mn_value
.export ls_x, ls_y, ls_w, ls_rows, ls_count, ls_top, ls_cursor, ls_draw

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
ATTR            = $2000                         ; priority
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
ls_held:        .res 2                          ; frames a direction is held
ls_strips:      .res 2                          ; Menu_Test: strip of item 0
ls_row:         .res 2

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
        lda #TILES_BYTES                ; all cells transparent
        ldx #.loword(Zero)
        ldy #.loword(menu_tiles)
        jsr Fill
        ldx #0                          ; tilemap: cell n = tile n, palette 1
@map:
        txa
        lsr a
        cmp #COLUMNS * ROWS
        bcc :+
        lda #0
        bra :++
:       ora #ATTR | PAL_WINDOW << PAL_SHIFT
:       sta f:menu_map, x
        inx
        inx
        cpx #MAP_BYTES
        bne @map
        ldx #ROWS - 1
        A8
:       stz mn_dirty, x
        stz mn_map_dirty, x
        dex
        bpl :-
        lda #(VRAM_MENU_MAP >> 10) << 2
        sta BG3SC
        lda #VRAM_MENU_CHR >> 12
        sta BG34NBA
        lda shadow_tm
        sta mn_saved_tm
        lda #TM_MENU
        sta shadow_tm
        A16
        lda shadow_bg_scroll + 8
        sta mn_saved_h
        stz shadow_bg_scroll + 8
        A8
        lda #$80                        ; the asset tables are in bank $80
        sta core_arg_bank
        A16
        lda #16
        ldx AssetMenu + MENU_PALETTES
        ldy #CGRAM_MENU
        jsl Core_CgramNow
        rts
.endproc

; Upload the whole canvas (forced blank) and fade in.
.proc Menu_Show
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
        stz core_lag_frames
        stz core_perf_max
        jmp Main_FadeIn
.endproc

; Fade out, give BG3 back to the map screen, fade in.
.proc Menu_Leave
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
        stz core_lag_frames
        stz core_perf_max
        jmp Main_FadeIn
.endproc

; Queue the changed rows for upload (once per frame). Rows that do not fit
; into the DMA queue stay marked for the next frame.
.proc Menu_Update
        .a16
        .i16
        A8
        lda #^menu_tiles
        sta core_arg_bank
        A16
        stz mn_row
@row:
        ldx mn_row
        lda mn_dirty, x
        and #$00FF
        beq @map
        txa                             ; row * 512
        xba
        asl a
        pha
        clc
        adc #.loword(menu_tiles)
        tax
        pla
        lsr a                           ; VRAM words: row * 256
        clc
        adc #VRAM_MENU_CHR
        tay
        lda #ROW_BYTES
        jsl Core_QueueVram
        bcs @done
        ldx mn_row
        A8
        stz mn_dirty, x
        A16
@map:
        ldx mn_row
        lda mn_map_dirty, x
        and #$00FF
        beq @next
        txa                             ; row * 64
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        pha
        clc
        adc #.loword(menu_map)
        tax
        pla
        lsr a                           ; VRAM words: row * 32
        clc
        adc #VRAM_MENU_MAP
        tay
        lda #MAP_ROW_BYTES
        jsl Core_QueueVram
        bcs @done
        ldx mn_row
        A8
        stz mn_map_dirty, x
        A16
@next:
        inc mn_row
        lda mn_row
        cmp #ROWS
        bne @row
@done:
        rts
.endproc

; --- drawing ----------------------------------------------------------------------------

; A window at (mn_x, mn_y), mn_w x mn_h cells: skin frame, color 3 inside, palette 1.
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
        jsr MarkRow
        stz mn_col
@col:
        lda mn_row                      ; kind of row: 0 top, 1 middle, 2 bottom
        ldx mn_h
        jsr EdgeKind
        sta mn_tmp
        asl a
        clc
        adc mn_tmp                      ; × 3
        sta mn_tmp
        lda mn_col                      ; kind of column: 0 left, 1 middle, 2 right
        ldx mn_w
        jsr EdgeKind
        clc
        adc mn_tmp
        asl a
        tax
        lda SkinTiles, x
        pha
        lda mn_x
        clc
        adc mn_col
        tax
        lda mn_y
        clc
        adc mn_row
        jsr CellOffset                  ; X = column, A = row -> X = offset
        pla
        bmi @inside
        asl a                           ; skin tile × 16
        asl a
        asl a
        asl a
        tay
        lda #TILE_BYTES / 2
        sta mn_tmp + 2
:       lda [mn_src], y
        sta f:menu_tiles, x
        inx
        inx
        iny
        iny
        dec mn_tmp + 2
        bne :-
        bra @next
@inside:
        lda #$FFFF
        ldy #TILE_BYTES / 2
:       sta f:menu_tiles, x
        inx
        inx
        dey
        bne :-
@next:
        inc mn_col
        lda mn_col
        cmp mn_w
        bne @col
        inc mn_row
        lda mn_row
        cmp mn_h
        beq :+
        jmp @row
:       lda #PAL_WINDOW
        sta mn_pal
        jmp Menu_Palette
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
        jsr MarkRow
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
        jsr MarkRow
        lda mn_y
        inc a
        jsr MarkRow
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
        stx mn_tmp                      ; n digits
        A8
        lda AssetMenu + MENU_DIGITS + 2
        sta mn_src + 2
        A16
        lda AssetMenu + MENU_DIGITS
        sta mn_src
        lda mn_y
        jsr MarkRow
        lda mn_y
        inc a
        jsr MarkRow
        lda mn_x                        ; first cell of the field
        sec
        sbc mn_w
        inc a
        sta mn_col
        lda mn_tmp                      ; j = n - w + i
        sec
        sbc mn_w
        sta mn_tmp + 2
@cell:
        lda mn_tmp + 2
        bmi @space
        tax
        lda mn_digits, x
        and #$00FF
        bra @copy
@space:
        lda #DIGIT_SPACE
@copy:
        jsr DigitCell
        inc mn_col
        inc mn_tmp + 2
        lda mn_x
        cmp mn_col
        bcs @cell
        rts
.endproc

; Digit cell A to column mn_col, rows mn_y and mn_y + 1.
.proc DigitCell
        .a16
        .i16
        asl a                           ; × 32
        asl a
        asl a
        asl a
        asl a
        pha
        ldx mn_col
        lda mn_y
        jsr CellOffset
        ply
        jsr CopyTile
        ldx mn_col
        lda mn_y
        inc a
        jsr CellOffset
        jmp CopyTile                    ; Y continues with the lower tile
.endproc

; 16 bytes from [mn_src], Y to menu_tiles, X. Out: Y advanced by 16.
.proc CopyTile
        .a16
        .i16
        lda [mn_src], y
        sta f:menu_tiles + 0, x
        iny
        iny
        lda [mn_src], y
        sta f:menu_tiles + 2, x
        iny
        iny
        lda [mn_src], y
        sta f:menu_tiles + 4, x
        iny
        iny
        lda [mn_src], y
        sta f:menu_tiles + 6, x
        iny
        iny
        lda [mn_src], y
        sta f:menu_tiles + 8, x
        iny
        iny
        lda [mn_src], y
        sta f:menu_tiles + 10, x
        iny
        iny
        lda [mn_src], y
        sta f:menu_tiles + 12, x
        iny
        iny
        lda [mn_src], y
        sta f:menu_tiles + 14, x
        iny
        iny
        rts
.endproc

; Palette mn_pal for mn_w x mn_h cells at (mn_x, mn_y). Cell n always shows
; tile n, so the tilemap words are written without reading them.
.proc Menu_Palette
        .a16
        .i16
        lda mn_pal
        xba
        asl a
        asl a
        ora #ATTR
        sta mn_tmp                      ; priority, palette << 10
        stz mn_row
@row:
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
        asl a
        tax
        lda mn_cell
        ora mn_tmp
        ldy mn_w
:       sta f:menu_map, x
        inc a
        inx
        inx
        dey
        bne :-
        inc mn_row
        lda mn_row
        cmp mn_h
        bne @row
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

; Mark cell row A for upload.
.proc MarkRow
        .a16
        .i16
        tax
        A8
        lda #1
        sta mn_dirty, x
        A16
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

; Draw the visible rows of the list and its cursor.
.proc Menu_ListDraw
        .a16
        .i16
        stz ls_row
@row:
        lda ls_x
        sta mn_x
        lda ls_row
        asl a
        clc
        adc ls_y
        sta mn_y
        lda ls_w
        dec a
        sta mn_w
        lda #2
        sta mn_h
        jsr Menu_Clear
        lda ls_top
        clc
        adc ls_row
        cmp ls_count
        bcs :+
        ldx #0
        jsr (ls_draw, x)
:       inc ls_row
        lda ls_row
        cmp ls_rows
        bne @row
        lda ls_x                        ; all rows: window palette
        dec a
        sta mn_x
        lda ls_y
        sta mn_y
        lda ls_w
        sta mn_w
        lda ls_rows
        asl a
        sta mn_h
        lda #PAL_WINDOW
        sta mn_pal
        jsr Menu_Palette
        lda #PAL_CURSOR
        jmp CursorPalette
.endproc

; Palette A for the cursor row.
.proc CursorPalette
        .a16
        .i16
        sta mn_pal
        lda ls_x
        dec a
        sta mn_x
        lda ls_cursor
        sec
        sbc ls_top
        asl a
        clc
        adc ls_y
        sta mn_y
        lda ls_w
        sta mn_w
        lda #2
        sta mn_h
        jmp Menu_Palette
.endproc

; Handle the pad for the list. Out: A = LIST_NONE, LIST_MOVED, LIST_CONFIRM or
; LIST_CANCEL. Up and down repeat while held.
.proc Menu_ListInput
        .a16
        .i16
        lda joy1_pressed
        bit #PAD_A
        beq :+
        lda AssetSystemSounds + SYSSND_CONFIRM
        jsr PlaySound
        lda #LIST_CONFIRM
        rts
:       bit #PAD_B
        beq :+
        lda AssetSystemSounds + SYSSND_CANCEL
        jsr PlaySound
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
        jsr PlaySound
        lda #LIST_MOVED
        rts
@none:
        lda #LIST_NONE
        rts
.endproc

; Play system sound A (byte, SOUND_NONE = nothing).
.proc PlaySound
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
        jsr Menu_Update
        jsr Sound_Update
        jsl Core_WaitFrame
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
