; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Faces in messages (C# reference: Compiler/Graphics/FaceConverter.cs, the layout in
; Compiler/Text/Font.cs TextLayout).
;
; - A face is 48 × 48 pixels, opaque on the window's background color, shown as nine
;   16 × 16 OBJs (tiles 416-501: image tile (x, y) at 416 + x + 16 y) in the map's face
;   palette (MAPINFO_FACE_PALETTE) at OAM entries 0-8, in front of every other OBJ. It
;   covers text columns 0-5 (left) or 19-24 (right) of inner rows 1-6 of the window.
; - The window (BG3) has tilemap priority, which puts it in front of all OBJs; the 36
;   cells under the face lose that priority once the face is up, so the face shows.
; - Order (no frame shows a hole or a face without a window): Face_Show queues the tiles
;   and colors before the text and the window map. Once the window map was sent
;   (Core_QueueSent), the face's OBJs are drawn and the cells' new tilemap words queued:
;   until they arrive the window still hides the face. Closing goes backwards: Face_Hide
;   queues the cells with priority again; once they were sent the OBJs go (face_state 0),
;   and only then does text.s queue the empty window map.
; - Faces are not tinted (like the window): Effects_KeepFace copies the face colors into
;   every rebuilt sprite half.
;
; Code: segment CODE1 (bank $81), entries called with JSL. AXY16, D = $0000, DBR = $80.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"

.export Face_Show: far, Face_Hide: far, Face_Draw: far, Face_Reset: far
.export face_state, face_x, face_y
.export Face_Palette: far
.import Effects_Base: far
.importzp map_info, ch_oam, ch_obj
.import oam_buffer, text_map: far

FIRST_TILE      = 416
TILE_LOW        = FIRST_TILE & $FF      ; name table 1
VRAM_TILES      = $6000 + FIRST_TILE * 16
ROW_BYTES       = 6 * 32                ; one row of 6 tiles
TILE_BYTES      = 6 * ROW_BYTES
WIN_COL         = 2                     ; text.s: window column, rows of the frame
FACE_COL_LEFT   = WIN_COL + 1           ; first tilemap column of a face on the left
FACE_COL_RIGHT  = WIN_COL + 1 + 19
FACE_ROW        = 2                     ; tilemap row below the window's first row
PRIORITY        = $2000
OAM_HIGH        = 512

STATE_OFF       = 0
STATE_OPENING   = 2                     ; waiting for the window map
STATE_SHOWN     = 4
STATE_CLOSING   = 6                     ; waiting for the cells with priority

.segment "BSS7E" : far
face_state:     .res 2
face_mark:      .res 2                  ; queue mark to wait for
face_ptr:       .res 3                  ; the face's data
face_attr:      .res 2                  ; OAM attribute: priority 3, palette, name table 1
face_x:         .res 2
face_y:         .res 2                  ; OAM y of the top row
face_vram:      .res 2                  ; tilemap word address of the first face cell
face_cells:     .res 6 * 6 * 2          ; the cells' tilemap words without priority
face_k:         .res 2
face_n:         .res 2
face_pri:       .res 2

.segment "CODE1"

; A message with a face opens: A = face number | $8000 on the right, X = the window's
; tilemap word address (VRAM). Queues the tiles and colors (call before the window).
.proc Face_Show
        .a16
        .i16
        pha
        txa
        clc
        adc #FACE_ROW * 32 + FACE_COL_LEFT
        sta f:face_vram
        and #$03FF                      ; tilemap row × 32 + column -> OAM y of the face's top
        lsr a
        lsr a
        and #$00F8                      ; row × 8 (BG3 is not scrolled: OBJ y = BG line)
        sta f:face_y
        lda #FACE_COL_LEFT * 8
        sta f:face_x
        lda 1, s
        bpl :+
        lda #FACE_COL_RIGHT * 8
        sta f:face_x
        lda f:face_vram
        clc
        adc #FACE_COL_RIGHT - FACE_COL_LEFT
        sta f:face_vram
:       pla
        and #$00FF
        sta f:face_k
        asl a                           ; × 3: far pointer
        adc f:face_k
        tax
        lda f:AssetFaceTable, x
        sta f:face_ptr
        lda f:AssetFaceTable + 1, x
        sta f:face_ptr + 1

        ldy #MAPINFO_FACE_PALETTE       ; attribute: palette, priority 3, name table 1
        lda (map_info), y
        and #$0007
        asl a
        ora #$31
        sta f:face_attr

        A8
        lda f:face_ptr + 2
        sta core_arg_bank
        A16
        lda #0                          ; tiles: 6 rows of 6
@row:   pha
        sta f:face_k
        xba                             ; VRAM: + row × 16 tiles × 16 words
        clc
        adc #VRAM_TILES
        tay
        lda f:face_k                    ; source: + row × 192
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        sta f:face_k
        asl a
        adc f:face_k
        adc f:face_ptr
        tax
        lda #ROW_BYTES
        jsl Core_QueueVram
        pla
        inc a
        cmp #6
        bne @row

        ldy #MAPINFO_FACE_PALETTE       ; colors: also the palettes' own (the tint keeps them)
        lda (map_info), y
        and #$0007
        asl a
        asl a
        asl a
        asl a
        clc
        adc #128
        tay
        lda f:face_ptr
        clc
        adc #TILE_BYTES
        tax
        lda #32
        jsl Effects_Base
        jsl Core_QueueCgram

        lda f:face_state
        cmp #STATE_CLOSING              ; (a window that has not closed yet: no face meanwhile)
        bne :+
        lda #STATE_OFF
        sta f:face_state
:       rtl
.endproc

; The window map was queued (after Face_Show): wait for it, then show the face.
.proc Face_Opened
        .a16
        .i16
        jsl Core_QueueMark
        sta f:face_mark
        lda #STATE_OPENING
        sta f:face_state
        rtl
.endproc
.export Face_Opened: far

; The window is to close: carry set if a face is up, then the cells get their priority back
; and the face goes (face_state becomes 0; close the window after that). Carry clear: no face.
.proc Face_Hide
        .a16
        .i16
        lda f:face_state
        cmp #STATE_SHOWN
        beq @shown
        cmp #STATE_CLOSING
        beq @busy
        lda #STATE_OFF                  ; (opening: the window still hides it)
        sta f:face_state
        clc
        rtl
@shown: lda #PRIORITY
        jsr QueueCells
        jsl Core_QueueMark
        sta f:face_mark
        lda #STATE_CLOSING
        sta f:face_state
@busy:  sec
        rtl
.endproc

; A map was loaded: no face.
.proc Face_Reset
        .a16
        .i16
        lda #STATE_OFF
        sta f:face_state
        rtl
.endproc

; From Chars_Draw before the characters (the high table is clear): steps the face state and
; writes the face's nine OBJs to OAM entries 0-8 while it is shown. AXY16, D = 0, DBR = $80.
.proc Face_Draw
        .a16
        .i16
        lda f:face_state
        cmp #STATE_OPENING
        bne @closing
        lda f:face_mark
        jsl Core_QueueSent
        bcs :+
        rtl
:       lda #0
        jsr QueueCells
        lda #STATE_SHOWN
        sta f:face_state
        bra @draw
@closing:
        cmp #STATE_CLOSING
        bne @shown
        lda f:face_mark
        jsl Core_QueueSent
        bcc @draw                       ; the cells still have no priority
        lda #STATE_OFF
        sta f:face_state
        rtl
@shown: cmp #STATE_SHOWN
        beq @draw
        rtl

@draw:  ldx #0                          ; OBJ k (X) at OAM byte 4 k (Y)
        ldy #0
@obj:   A8
        lda f:face_x
        clc
        adc f:Col16, x
        sta oam_buffer + 0, y
        lda f:face_y
        clc
        adc f:Row16, x
        sta oam_buffer + 1, y
        lda #TILE_LOW
        clc
        adc f:TileOfs, x
        sta oam_buffer + 2, y
        lda f:face_attr
        sta oam_buffer + 3, y
        A16
        iny
        iny
        iny
        iny
        inx
        cpx #9
        bne @obj
        A8
        lda #$AA                        ; OBJs 0-8 large, x below 256
        sta oam_buffer + OAM_HIGH
        sta oam_buffer + OAM_HIGH + 1
        lda #$02
        sta oam_buffer + OAM_HIGH + 2
        A16
        lda #9 * 4
        sta ch_oam
        lda #9
        sta ch_obj
        rtl

Col16:  .byte 0, 16, 32, 0, 16, 32, 0, 16, 32
Row16:  .byte 0, 0, 0, 16, 16, 16, 32, 32, 32
TileOfs: .byte 0, 2, 4, 32, 34, 36, 64, 66, 68
.endproc

; Queue the tilemap words of the 36 cells under the face (6 rows) with the priority bit A
; (0: the face shows, PRIORITY: the window hides it).
.proc QueueCells
        .a16
        .i16
        sta f:face_pri
        phb
        pea $7E7E
        plb
        plb
        lda .loword(face_vram)          ; text_map offset: (row FACE_ROW, the face's column) × 2
        and #$001F
        clc
        adc #FACE_ROW * 32
        asl a
        tax
        ldy #0
        lda #6
        sta .loword(face_n)
@row:   lda #6
        sta .loword(face_k)
@cell:  lda .loword(text_map), x
        and #.loword(~PRIORITY)
        ora .loword(face_pri)
        sta .loword(face_cells), y
        inx
        inx
        iny
        iny
        dec .loword(face_k)
        bne @cell
        txa
        clc
        adc #(32 - 6) * 2
        tax
        dec .loword(face_n)
        bne @row
        plb

        A8
        lda #^face_cells
        sta core_arg_bank
        A16
        lda #0
@queue: pha
        sta f:face_k                    ; source + row × 12 bytes, VRAM + row × 32
        asl a
        adc f:face_k
        asl a
        asl a
        clc
        adc #.loword(face_cells)
        tax
        lda f:face_k
        asl a
        asl a
        asl a
        asl a
        asl a
        clc
        adc f:face_vram
        tay
        lda #12
        jsl Core_QueueVram
        pla
        inc a
        cmp #6
        bne @queue
        rts
.endproc

; Carry set while a face is up (or about to be): A = its OBJ palette × 32. DBR = $80.
.proc Face_Palette
        .a16
        .i16
        lda f:face_state                ; A = OBJ palette of the face × 32, or carry clear: none
        beq @none
        phy
        ldy #MAPINFO_FACE_PALETTE
        lda (map_info), y
        ply
        and #$0007
        beq @none
        xba
        lsr a
        lsr a
        lsr a
        sec
        rtl
@none:  clc
        rtl
.endproc
