; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Map engine.
;
; - The start map's layers and collision are copied to WRAM bank $7F, the
;   metatile table (4 tilemap words per metatile) to bank $7E.
; - BG1 (lower layer) and BG2 (upper layer) use 64×32 tilemaps = 32×16
;   metatiles. That is the "window": metatile columns win_mx0 .. win_mx0+31 and
;   rows win_my0 .. win_my0+15 are present in VRAM. Tilemap position of world
;   metatile (mx, my) = ((mx & 31) * 2, (my & 15) * 2).
; - The window keeps 8 columns left of the camera and 1 row above it, so every
;   visible cell (17 columns, 15 rows) is always inside the window.
; - When the camera crosses a metatile boundary, one column or row is built in
;   low WRAM and queued for the next V-blank (column uploads use VRAM step 32).
;   At most one column and one row per frame (camera moves <= 16 px per frame).

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"

.export Map_Init, Map_Load, Map_FillWindow, Camera_Update, Map_CellIndex
.exportzp map_w, map_h, map_index, map_tileset, map_info, cam_x, cam_y, win_mx0, win_my0, mt_mx, mt_my
.export map_lower, map_upper, map_collision, meta_table
.export Map_RestoreTileset, Map_ReloadTileset, unpack_buf

.import Effects_Base: far, fx_shake: far
.importzp pl_px, pl_py

VRAM_MAP_CHR        = $0000             ; BG1/BG2 4bpp tiles
CGRAM_MAP           = 16                ; BG palettes 1-7
BG1_MAP             = $5000             ; word address, 64×32
BG2_MAP             = $5800
SCREEN_STRIDE       = $0400             ; words between the two 32×32 screens
WINDOW_COLS         = 32
WINDOW_ROWS         = 16
WINDOW_LEFT_MARGIN  = 8
WINDOW_TOP_MARGIN   = 1
SCREEN_WIDTH        = 256
SCREEN_HEIGHT       = 224
CAMERA_OFFSET_X     = SCREEN_WIDTH / 2 - 8
CAMERA_OFFSET_Y     = SCREEN_HEIGHT / 2 - 8

.segment "ZEROPAGE"
map_index:      .res 2                  ; loaded map
map_tileset:    .res 2                  ; tileset in VRAM ($FFFF = none)
map_info:       .res 2                  ; descriptor of the loaded map (bank $80)
tileset_info:   .res 2
map_w:          .res 2
map_h:          .res 2
cam_x:          .res 2
cam_y:          .res 2
cam_max_x:      .res 2
cam_max_y:      .res 2
win_mx0:        .res 2                  ; signed
win_my0:        .res 2                  ; signed
mt_mx:          .res 2                  ; metatile column being built (signed)
mt_my:          .res 2                  ; metatile row being built (signed)
mt_i:           .res 2
mt_t:           .res 2                  ; byte offset in the build buffer
mt_cell:        .res 2
mt_immediate:   .res 2                  ; non-zero: write VRAM now (forced blank)
fill_row:       .res 2                  ; Map_FillWindow's own row counter

.segment "BSS"
map_chr_size:   .res 2                  ; bytes of the tileset graphics at VRAM $0000
; Build buffers in low WRAM (bank $00 mirror, reachable with DBR = $80).
col_buf_lower:  .res 128                ; left tile column (32 words), right column (32 words)
col_buf_upper:  .res 128
row_buf_lower:  .res 256                ; top tile row (64 words), bottom tile row (64 words)
row_buf_upper:  .res 256

.segment "BSS7E" : far
meta_table:     .res 256 * 8
row_offset:     .res 256 * 2            ; row_offset[y] = y * map_w
unpack_buf:     .res $8000              ; tileset graphics on their way to VRAM

.segment "BSS7F" : far
map_lower:      .res MAP_MAX_CELLS
map_upper:      .res MAP_MAX_CELLS
map_collision:  .res MAP_MAX_CELLS

.segment "CODE"

; Unpack the RFLZ blob whose far address is at (info) + offset into target
; (WRAM label). Returns A = decoded length. A16, I16.
.macro UNPACK info, offset, target
        A8
        ldy #offset + 2
        lda (info), y
        sta core_arg_bank
        lda #^target
        sta core_arg_mode
        A16
        ldy #offset
        lda (info), y
        tax
        ldy #.loword(target)
        jsl Core_Decompress
.endmacro

; Forget the loaded tileset (call once at reset). AXY16.
.proc Map_Init
        .a16
        .i16
        lda #$FFFF
        sta map_tileset
        sta map_index
        rts
.endproc

; Load map A (index into AssetMapTable) into WRAM and set up the camera limits.
; The tileset is uploaded only if it differs from the one in VRAM.
; Forced blank only. AXY16, D = $0000, DBR = $80.
.proc Map_Load
        .a16
        .i16
        sta map_index
        asl a
        tax
        lda AssetMapTable, x
        sta map_info
        ldy #MAPINFO_WIDTH
        lda (map_info), y
        sta map_w
        ldy #MAPINFO_HEIGHT
        lda (map_info), y
        sta map_h
        ldy #MAPINFO_TILESET
        lda (map_info), y
        cmp map_tileset
        beq :+
        sta map_tileset
        jsr LoadTileset
:
        UNPACK map_info, MAPINFO_LOWER, map_lower
        UNPACK map_info, MAPINFO_UPPER, map_upper
        UNPACK map_info, MAPINFO_COLLISION, map_collision

        ; row offsets (256 entries, enough for any map height)
        ldx #0
        lda #0
@rows:
        sta f:row_offset, x
        clc
        adc map_w
        inx
        inx
        cpx #256 * 2
        bne @rows

        ; camera limits: map size in pixels minus screen size, at least 0
        lda map_w
        asl a
        asl a
        asl a
        asl a
        sec
        sbc #SCREEN_WIDTH
        bpl :+
        lda #0
:       sta cam_max_x
        lda map_h
        asl a
        asl a
        asl a
        asl a
        sec
        sbc #SCREEN_HEIGHT
        bpl :+
        lda #0
:       sta cam_max_y
        rts
.endproc

; Upload the graphics of the loaded map's tileset again if a menu screen used
; VRAM $2000 and up (tilesets with more than 512 tiles). Forced blank only. AXY16.
.proc Map_RestoreTileset
        .a16
        .i16
        lda map_chr_size
        cmp #$4000 + 1
        bcc :+
        lda map_tileset
        jmp LoadTileset
:       rts
.endproc

; Upload the loaded map's tileset again: graphics, palettes and metatile table (after
; a battle used the map's VRAM and palettes). Forced blank only. AXY16.
.proc Map_ReloadTileset
        .a16
        .i16
        lda map_tileset
        jmp LoadTileset
.endproc

; Upload tileset A: graphics to VRAM, palettes to CGRAM, metatile table to
; WRAM. Forced blank only. AXY16.
.proc LoadTileset
        .a16
        .i16
        asl a
        tax
        lda AssetTilesetTable, x
        sta tileset_info

        UNPACK tileset_info, TSINFO_CHR, unpack_buf
        sta map_chr_size
        pha                             ; decoded size
        A8
        lda #^unpack_buf
        sta core_arg_bank
        stz core_arg_mode
        A16
        pla
        ldx #.loword(unpack_buf)
        ldy #VRAM_MAP_CHR
        jsl Core_VramNow

        A8
        ldy #TSINFO_PALETTES + 2
        lda (tileset_info), y
        sta core_arg_bank
        A16
        ldy #TSINFO_PALETTES
        lda (tileset_info), y
        tax
        ldy #TSINFO_PALETTES_SIZE
        lda (tileset_info), y
        ldy #CGRAM_MAP
        jsl Effects_Base                ; (the palettes' own colors for the effects)
        jsl Core_CgramNow

        UNPACK tileset_info, TSINFO_METATILES, meta_table
        rts
.endproc

; Cell index of (mt_mx, mt_my). A16, I16.
; Out: X = index and carry clear, or carry set if the cell is outside the map.
.proc Map_CellIndex
        .a16
        .i16
        lda mt_mx
        bmi @outside
        cmp map_w
        bcs @outside
        lda mt_my
        bmi @outside
        cmp map_h
        bcs @outside
        asl a
        tax
        lda f:row_offset, x
        clc
        adc mt_mx
        tax
        clc
        rts
@outside:
        sec
        rts
.endproc

; Camera follows the player and streams at most one column and one row. AXY16.
.proc Camera_Update
        .a16
        .i16
        jsr Camera_Compute
        jmp Camera_Stream
.endproc

; Compute the camera from the player position, keep it inside the map and
; update the scroll shadows. AXY16.
.proc Camera_Compute
        .a16
        .i16
        lda pl_px
        sec
        sbc #CAMERA_OFFSET_X
        bpl :+
        lda #0
:       cmp cam_max_x
        bcc :+
        lda cam_max_x
:       sta cam_x

        lda pl_py
        sec
        sbc #CAMERA_OFFSET_Y
        bpl :+
        lda #0
:       cmp cam_max_y
        bcc :+
        lda cam_max_y
:       sta cam_y

        ; scroll shadows; vertical is -1 because the first visible line shows
        ; BG row VOFS + 1 (OBJ Y has the same offset, so both stay aligned)
        lda cam_x
        sec
        sbc f:fx_shake                  ; (the screen shake)
        sta shadow_bg_scroll + 0        ; BG1 H
        sta shadow_bg_scroll + 4        ; BG2 H
        lda cam_y
        dec a
        sta shadow_bg_scroll + 2        ; BG1 V
        sta shadow_bg_scroll + 6        ; BG2 V
        rts
.endproc

; Move the window towards the camera by at most one column and one row and
; queue the new data for the next V-blank. AXY16.
.proc Camera_Stream
        .a16
        .i16
        stz mt_immediate

        ; --- horizontal window ---
        lda cam_x
        lsr a
        lsr a
        lsr a
        lsr a
        sec
        sbc #WINDOW_LEFT_MARGIN
        sec
        sbc win_mx0
        beq @vertical
        bmi @left
        inc win_mx0                     ; window moves right: new right column
        lda win_mx0
        clc
        adc #WINDOW_COLS - 1
        bra @column
@left:
        dec win_mx0                     ; window moves left: new left column
        lda win_mx0
@column:
        sta mt_mx
        jsr BuildColumn
        jsr PushColumn

@vertical:
        lda cam_y
        lsr a
        lsr a
        lsr a
        lsr a
        sec
        sbc #WINDOW_TOP_MARGIN
        sec
        sbc win_my0
        beq @done
        bmi @up
        inc win_my0                     ; new bottom row
        lda win_my0
        clc
        adc #WINDOW_ROWS - 1
        bra @row
@up:
        dec win_my0                     ; new top row
        lda win_my0
@row:
        sta mt_my
        jsr BuildRow
        jsr PushRow
@done:
        rts
.endproc

; Position the camera and window around the player and write the whole window
; to VRAM. Forced blank only. AXY16.
.proc Map_FillWindow
        .a16
        .i16
        jsr Camera_Compute              ; camera only; the window is set below
        lda cam_x
        lsr a
        lsr a
        lsr a
        lsr a
        sec
        sbc #WINDOW_LEFT_MARGIN
        sta win_mx0
        lda cam_y
        lsr a
        lsr a
        lsr a
        lsr a
        sec
        sbc #WINDOW_TOP_MARGIN
        sta win_my0

        lda #1
        sta mt_immediate
        stz fill_row
@row:
        lda win_my0
        clc
        adc fill_row
        sta mt_my
        jsr BuildRow
        jsr PushRow
        inc fill_row
        lda fill_row
        cmp #WINDOW_ROWS
        bne @row
        stz mt_immediate
        rts
.endproc

; Writes the 4 tilemap words of the cell in X (or empty if carry set) for one
; layer. DEST is a buffer label; OFF_TL..OFF_BR are byte offsets from mt_t.
.macro STORE_METATILE layer, dest, off_tl, off_tr, off_bl, off_br
        .local empty, done
        bcs empty
        lda f:layer, x
        and #$00FF
        asl a
        asl a
        asl a
        tax
        lda f:meta_table + 0, x
        sta dest + off_tl, y
        lda f:meta_table + 2, x
        sta dest + off_tr, y
        lda f:meta_table + 4, x
        sta dest + off_bl, y
        lda f:meta_table + 6, x
        sta dest + off_br, y
        bra done
empty:
        lda #0
        sta dest + off_tl, y
        sta dest + off_tr, y
        sta dest + off_bl, y
        sta dest + off_br, y
done:
.endmacro

; Build both layers of metatile column mt_mx for the rows of the window.
; Buffer layout: words 0-31 = left tile column, 32-63 = right tile column,
; ordered by tilemap row. AXY16.
.proc BuildColumn
        .a16
        .i16
        stz mt_i
loop:
        lda win_my0
        clc
        adc mt_i
        sta mt_my
        and #WINDOW_ROWS - 1
        asl a
        asl a
        sta mt_t                        ; (my & 15) * 2 tiles * 2 bytes
        jsr Map_CellIndex
        php
        stx mt_cell
        ldy mt_t
        plp
        php
        STORE_METATILE map_lower, col_buf_lower, 0, 64, 2, 66
        ldx mt_cell
        plp
        STORE_METATILE map_upper, col_buf_upper, 0, 64, 2, 66
        inc mt_i
        lda mt_i
        cmp #WINDOW_ROWS
        bcs :+
        jmp loop                        ; body too long for a relative branch
:       rts
.endproc

; Build both layers of metatile row mt_my for the columns of the window.
; Buffer layout: words 0-63 = top tile row, 64-127 = bottom tile row,
; ordered by tilemap column. AXY16.
.proc BuildRow
        .a16
        .i16
        stz mt_i
loop:
        lda win_mx0
        clc
        adc mt_i
        sta mt_mx
        and #WINDOW_COLS - 1
        asl a
        asl a
        sta mt_t                        ; (mx & 31) * 2 tiles * 2 bytes
        jsr Map_CellIndex
        php
        stx mt_cell
        ldy mt_t
        plp
        php
        STORE_METATILE map_lower, row_buf_lower, 0, 2, 128, 130
        ldx mt_cell
        plp
        STORE_METATILE map_upper, row_buf_upper, 0, 2, 128, 130
        inc mt_i
        lda mt_i
        cmp #WINDOW_COLS
        bcs :+
        jmp loop                        ; body too long for a relative branch
:       rts
.endproc

; Queue one 32-word tile column (VRAM step 32). A = VRAM address, X = source.
; Columns are only streamed during display; the initial fill writes rows.
.proc UploadColumn
        .a16
        .i16
        tay
        lda #64
        jsl Core_QueueVramColumn
        rts
.endproc

; Upload one 32-word tile row segment. A = VRAM address, X = source.
.proc UploadRow
        .a16
        .i16
        tay
        lda mt_immediate
        bne @now
        lda #64
        jsl Core_QueueVram
        rts
@now:
        lda #64
        jsl Core_VramNow
        rts
.endproc

; Queue the column built for mt_mx (both layers, both tile columns). AXY16.
.proc PushColumn
        .a16
        .i16
        lda #0
        sta core_arg_bank               ; build buffers are in low WRAM
        ; tile column tx = (mx & 31) * 2; screen = tx >> 5; column in screen = tx & 31
        lda mt_mx
        and #WINDOW_COLS - 1
        asl a
        cmp #32
        bcc :+
        adc #SCREEN_STRIDE - 32 - 1     ; carry set: + SCREEN_STRIDE - 32
:       sta mt_t                        ; word offset inside the 64×32 map
.repeat 2, layer
        lda mt_t
        clc
        adc #(layer = 0) * BG1_MAP + (layer = 1) * BG2_MAP
        ldx #.loword(col_buf_lower) + layer * 128
        jsr UploadColumn
        lda mt_t
        clc
        adc #(layer = 0) * BG1_MAP + (layer = 1) * BG2_MAP + 1
        ldx #.loword(col_buf_lower) + layer * 128 + 64
        jsr UploadColumn
.endrepeat
        rts
.endproc

; Queue (or write) the row built for mt_my: 2 tile rows × 2 screens × 2 layers.
.proc PushRow
        .a16
        .i16
        lda #0
        sta core_arg_bank
        stz core_arg_mode               ; Core_VramNow: word writes
        lda mt_my
        and #WINDOW_ROWS - 1
        asl a                           ; tile row ty
        asl a
        asl a
        asl a
        asl a
        asl a                           ; ty * 32 words
        sta mt_t
.repeat 2, layer
  .repeat 2, half
    .repeat 2, screen
        lda mt_t
        clc
        adc #(layer = 0) * BG1_MAP + (layer = 1) * BG2_MAP + half * 32 + screen * SCREEN_STRIDE
        ldx #.loword(row_buf_lower) + layer * 256 + half * 128 + screen * 64
        jsr UploadRow
    .endrepeat
  .endrepeat
.endrepeat
        rts
.endproc
