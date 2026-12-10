; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Message window with variable-width text.
;
; - Window on BG3, rows 17-26 and columns 2-29, palette 1 (window skin colors),
;   tilemap priority set. Inside are 25 × 8 text tiles, one unique tile per
;   cell: inner rows 0-3 use BG3 tiles 128-227, rows 4-7 tiles 384-483 (VRAM
;   $4C00, the reserve area between the BG3 map and the BG1 map). Inner column
;   25 holds the blinking "next" arrow.
; - Glyphs are drawn into text_tiles (WRAM) by clearing bit planes on a
;   background of color 3: text pixels become color 1, shadow pixels color 2.
;   Changed lines are uploaded through the DMA queue (800 bytes per line).
; - Message bytes (encoded by TextEncoder.cs): $20-$FF characters, $0A new
;   line, $0C new page (wait for A), $00 end (wait for A, close, then wait
;   until A and B are released so the press does not trigger anything else).
; - Values (MessageCodes in TextEncoder.cs): $01 lo hi variable (id = lo & $7F
;   | (hi - 1) << 7), $02 n actor name (n - 1, 0 = party leader), $03 gold.
;   The value is written as text into text_insert, ended by CODE_RETURN, and
;   typed from there; the build reserved its widest width in the line.
; - Choices: 2-4 one-line options with the skin's cursor drawn into the text
;   tiles; up/down move, A selects, B cancels if allowed. text_choice holds
;   the result once text_state is 0 again. The options are drawn like fast
;   text, FAST_CHARS per frame, so long options never stall a frame.
; - The window tilemap is built once (Text_Init); closing uploads an empty
;   copy (text_blank), so opening a window costs little CPU time.
; - Position: text_position (0 bottom, 1 middle, 2 top) places the next window
;   (rows 17-26, 9-18 or 2-11; row 1 is the debug line); opening resets it to
;   the bottom, closing clears the rows the window used.
; - Layout constants match editor/RetroForge.Compiler/Text/Font.cs (TextLayout)
;   and the reference renderer VwfRenderer.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "party.inc"

.import Sound_PlaySfx, Menu_MarkRow, Menu_Yield, mn_x, mn_y
.import game_vars: far, unpack_buf: far
.export Text_Init, Text_Show, Text_Choices, Text_Update, Text_Canvas
.exportzp text_state, text_choice
.export text_position, text_face
.export text_tiles, text_map, text_blank
.import Hud_Hide: far
.import Face_Show: far, Face_Opened: far, Face_Hide: far, face_state: far

TEXT_COLS       = 25
TEXT_TILE_ROWS  = 8
TILE_BYTES      = 16                    ; 2bpp
TEXT_BYTES      = TEXT_COLS * TEXT_TILE_ROWS * TILE_BYTES
LINE_BYTES      = TEXT_COLS * 2 * TILE_BYTES
LINE_HEIGHT     = 16
CANVAS_COLS     = 32                    ; menu canvas: cells per row (512 bytes)
GLYPH_TOP       = 2
GLYPH_BYTES     = 24                    ; 12 rows × (text mask, shadow mask)
PEN_START       = 1
FACE_PEN        = PEN_START + 48 + 4    ; beside a face on the left (TextLayout, FaceConverter.Gap)
CHOICE_PEN      = 12                    ; option text starts after the cursor
CURSOR_TOP      = 4                     ; cursor rows within a line
FAST_CHARS      = 4                     ; characters per frame when fast

CODE_END        = $00
CODE_VARIABLE   = $01
CODE_NAME       = $02
CODE_GOLD       = $03
CODE_NEWLINE    = $0A
CODE_PAGE       = $0C
CODE_RETURN     = $1F                   ; end of an inserted value
INSERT_SIZE     = 20

VRAM_BG3_CHR    = $4000
VRAM_BG3_MAP    = $4800
SKIN_TILE       = 96                    ; window skin after the 96 debug font glyphs
SKIN_TL         = SKIN_TILE + 0         ; tiles in image order, 4 per row
SKIN_T          = SKIN_TILE + 1
SKIN_TR         = SKIN_TILE + 2
SKIN_ARROW      = SKIN_TILE + 3
SKIN_CURSOR     = 7                     ; tile 7 of the skin image
SKIN_L          = SKIN_TILE + 4
SKIN_FILL       = SKIN_TILE + 5
SKIN_R          = SKIN_TILE + 6
SKIN_BL         = SKIN_TILE + 8
SKIN_B          = SKIN_TILE + 9
SKIN_BR         = SKIN_TILE + 10
TEXT_TILE_LOW   = 128
TEXT_TILE_HIGH  = 384
ATTR            = $2000 | (1 << 10)     ; priority, palette 1
CGRAM_WINDOW    = 4                     ; BG3 palette 1

WIN_COL         = 2
WIN_ROW         = 17
WIN_ROWS        = 10
MAP_BYTES       = WIN_ROWS * 32 * 2
ARROW_OFFSET    = TEXT_TILE_ROWS * 32 + WIN_COL + 1 + TEXT_COLS   ; from the window's first row

STATE_CLOSED    = 0
STATE_TYPING    = 2
STATE_PAGE      = 4
STATE_END       = 6
STATE_RELEASE   = 8
STATE_CHOICE    = 10
STATE_OPTIONS   = 12                    ; drawing the options of a choice
STATE_UNFACE    = 14                    ; closing: waiting until a face has gone

.segment "ZEROPAGE"
text_state:     .res 2
text_ptr:       .res 3                  ; next message byte
text_font:      .res 3                  ; glyph data
text_adv:       .res 3                  ; advance table
text_glyph:     .res 3                  ; rows of the glyph being drawn
text_line:      .res 2
text_pen:       .res 2                  ; x in pixels
text_delay:     .res 2
text_fast:      .res 2
text_budget:    .res 2
text_dirty:     .res 2                  ; bit n: line n changed
text_blink:     .res 2
text_arrow:     .res 2                  ; tilemap word for the arrow cell (DMA source)
text_y:         .res 2
text_col:       .res 2                  ; first tile column of the glyph
text_colofs:    .res 2                  ; text_col * 16
text_shift:     .res 2
text_cnt:       .res 2
text_tbits:     .res 2
text_sbits:     .res 2
text_tmp:       .res 2
text_skip:      .res 2                  ; ignore input on the frame the window opens
text_choice:    .res 2                  ; cursor while choosing, then the result
text_ccount:    .res 2
text_ccancel:   .res 2                  ; $FF: B does nothing
text_cursor:    .res 3                  ; cursor tile in the skin (ROM)

.segment "BSS"
text_position:  .res 2                  ; where the next window opens: 0 bottom, 1 middle, 2 top
text_face:      .res 2                  ; the next message's face: 0 none, else number + 1 | $8000 on the right
text_penstart:  .res 2                  ; x where lines start (beside a face on the left: after it)
text_vram:      .res 2                  ; VRAM address of the open window's first tilemap row
text_saved:     .res 3                  ; message position while a value is typed
text_number:    .res 4                  ; number being written

.segment "BSS7E" : far
text_tiles:     .res TEXT_BYTES
text_map:       .res MAP_BYTES
text_blank:     .res MAP_BYTES              ; stays zero (WRAM is cleared at reset)
text_insert:    .res INSERT_SIZE            ; an inserted value as text

.segment "RODATA"
WindowVram:     .word VRAM_BG3_MAP + WIN_ROW * 32, VRAM_BG3_MAP + 9 * 32, VRAM_BG3_MAP + 2 * 32
RowOffset:      .repeat TEXT_TILE_ROWS, i
                .word i * TEXT_COLS * TILE_BYTES
                .endrepeat
LineBits:       .word 1, 2, 4, 8
LineSrc:        .repeat 4, i
                .word .loword(text_tiles) + i * LINE_BYTES
                .endrepeat
LineVram:       .word VRAM_BG3_CHR + (TEXT_TILE_LOW + 0 * TEXT_COLS) * 8
                .word VRAM_BG3_CHR + (TEXT_TILE_LOW + 2 * TEXT_COLS) * 8
                .word VRAM_BG3_CHR + (TEXT_TILE_HIGH + 0 * TEXT_COLS) * 8
                .word VRAM_BG3_CHR + (TEXT_TILE_HIGH + 2 * TEXT_COLS) * 8
; first text tile of each inner row
RowTile:        .repeat TEXT_TILE_ROWS, i
                .if i < 4
                .word TEXT_TILE_LOW + i * TEXT_COLS
                .else
                .word TEXT_TILE_HIGH + (i - 4) * TEXT_COLS
                .endif
                .endrepeat

.segment "CODE"

; Upload the window skin and its palette, reset the state. Forced blank.
; AXY16, D = $0000, DBR = $80.
.proc Text_Init
        .a16
        .i16
        lda AssetText + TEXT_GLYPHS
        sta text_font
        lda AssetText + TEXT_ADVANCES
        sta text_adv
        lda AssetText + TEXT_WINDOW_TILES
        clc
        adc #SKIN_CURSOR * TILE_BYTES
        sta text_cursor
        A8
        lda AssetText + TEXT_GLYPHS + 2
        sta text_font + 2
        lda AssetText + TEXT_ADVANCES + 2
        sta text_adv + 2
        lda AssetText + TEXT_WINDOW_TILES + 2
        sta text_cursor + 2

        lda AssetText + TEXT_WINDOW_TILES + 2
        sta core_arg_bank
        stz core_arg_mode
        A16
        lda AssetText + TEXT_WINDOW_TILES_SIZE
        ldx AssetText + TEXT_WINDOW_TILES
        ldy #VRAM_BG3_CHR + SKIN_TILE * 8
        jsl Core_VramNow

        A8
        lda AssetText + TEXT_WINDOW_PALETTE + 2
        sta core_arg_bank
        A16
        lda #8
        ldx AssetText + TEXT_WINDOW_PALETTE
        ldy #CGRAM_WINDOW
        jsl Core_CgramNow

        jsr BuildMap
        stz text_state
        rts
.endproc

; Open the window and start message X (address) in bank core_arg_bank. AXY16.
.proc Text_Show
        .a16
        .i16
        lda #PEN_START
        ldy text_face
        beq :+
        bmi :+
        lda #FACE_PEN
:       sta text_penstart
        stx text_ptr
        A8
        lda core_arg_bank
        sta text_ptr + 2
        A16
        jsr ClearTiles
        jsr StartPage
        jsr OpenWindow
        lda #STATE_TYPING
        sta text_state
        rts
.endproc

; Show choices: X = address of the first option (options follow each other,
; each $00-terminated) in bank core_arg_bank, A = count (2-4), Y = option
; chosen by B ($FF = none). AXY16.
.proc Text_Choices
        .a16
        .i16
        sta text_ccount
        sty text_ccancel
        stx text_ptr
        A8
        lda core_arg_bank
        sta text_ptr + 2
        A16
        stz text_choice
        stz text_face
        lda #PEN_START
        sta text_penstart
        jsr ClearTiles
        jsr StartPage
        lda #CHOICE_PEN
        sta text_pen
        jsr OpenWindow
        lda #STATE_OPTIONS
        sta text_state
        rts
.endproc

; Draw up to FAST_CHARS characters of the options; then show the cursor and
; let the player choose. AXY16.
.proc DrawOptions
        .a16
        .i16
        lda #FAST_CHARS
        sta text_budget
@char:
        A8
        lda [text_ptr]
        A16
        and #$00FF
        inc text_ptr
        cmp #0
        beq @next
        jsr DrawGlyph
        dec text_budget
        bne @char
        jmp UploadDirty
@next:
        inc text_line
        lda #CHOICE_PEN
        sta text_pen
        lda text_line
        cmp text_ccount
        bne @char
        lda #0
        jsr DrawCursor
        lda #STATE_CHOICE
        sta text_state
        jmp UploadDirty
.endproc

; Queue all text lines and the window tilemap at text_position (then reset to
; the bottom); input is ignored for one frame. AXY16.
.proc OpenWindow
        .a16
        .i16
        jsl Hud_Hide                    ; the HUD's rows are cleared before the window comes
        lda text_position
        cmp #3
        bcc :+
        lda #0
:       asl a
        tax
        lda WindowVram, x
        sta text_vram
        stz text_position
        lda text_face                   ; its tiles and colors before the window
        beq :+
        dec a
        tax
        lda text_vram
        txy
        tax
        tya
        jsl Face_Show
:       lda #$000F
        sta text_dirty                  ; all lines (tiles before the map)
        jsr UploadDirty
        A8
        lda #^text_map
        sta core_arg_bank
        A16
        lda #MAP_BYTES
        ldx #.loword(text_map)
        ldy text_vram
        jsl Core_QueueVram
        lda text_face                   ; the face shows once the window is there
        beq :+
        jsl Face_Opened
        stz text_face
:       lda #1
        sta text_skip
        rts
.endproc

; Draw (DrawCursor) or erase (EraseCursor) the cursor in front of option A. AXY16.
.proc DrawCursor
        .a16
        .i16
        ldx #0                          ; X = 0: draw
        bra CursorRows
.endproc

.proc EraseCursor
        .a16
        .i16
        ldx #1
        ; fall through
.endproc

.proc CursorRows
        .a16
        .i16
        stx text_tmp                    ; 0 = draw, 1 = erase
        pha
        asl a
        tax
        lda LineBits, x
        tsb text_dirty
        pla
        asl a
        asl a
        asl a
        asl a
        clc
        adc #CURSOR_TOP
        sta text_y
        ldy #0                          ; byte offset in the cursor tile
@row:
        lda text_y
        lsr a
        lsr a
        lsr a
        asl a
        tax
        lda text_y
        and #7
        asl a
        clc
        adc RowOffset, x
        tax
        lda text_tmp
        bne :+
        lda [text_cursor], y            ; plane 0, plane 1
        bra :++
:       lda #$FFFF                      ; background
:       sta f:text_tiles, x
        inc text_y
        iny
        iny
        cpy #TILE_BYTES
        bne @row
        rts
.endproc

; One frame of the message window. AXY16.
.proc Text_Update
        .a16
        .i16
        lda text_state
        beq @done
        cmp #STATE_TYPING
        bne :+
        jmp Typing
:       cmp #STATE_RELEASE
        bne :+
        lda joy1_held
        bit #PAD_A | PAD_B
        bne @done
        stz text_state
@done:
        rts
:       cmp #STATE_CHOICE
        bne :+
        jmp Choosing
:       cmp #STATE_OPTIONS
        bne :+
        jmp DrawOptions
:       cmp #STATE_UNFACE
        bne @waiting
        lda f:face_state
        bne @done
        jmp CloseWindow

@waiting:                               ; page or message end: wait for A
        jsr Blink
        lda joy1_pressed
        bit #PAD_A
        beq @done
        lda #ATTR | SKIN_FILL
        jsr SetArrow
        lda text_state
        cmp #STATE_END
        beq @close
        jsr ClearTiles
        jsr StartPage
        lda #$000F
        sta text_dirty
        jsr UploadDirty
        lda #STATE_TYPING
        sta text_state
        rts

@close:
        jmp CloseWindow
.endproc

; Cursor movement and selection. AXY16.
.proc Choosing
        .a16
        .i16
        lda text_skip
        beq :+
        stz text_skip
        rts
:       lda joy1_pressed
        bit #PAD_UP
        beq @down
        lda text_choice
        beq @keys
        jsr EraseCursor
        dec text_choice
        bra @moved
@down:
        bit #PAD_DOWN
        beq @keys
        lda text_choice
        inc a
        cmp text_ccount
        bcs @keys
        lda text_choice
        jsr EraseCursor
        inc text_choice
@moved:
        lda AssetSystemSounds + SYSSND_CURSOR
        jsr Sound_PlaySfx
        lda text_choice
        jsr DrawCursor
        jmp UploadDirty
@keys:
        lda joy1_pressed
        bit #PAD_A
        bne @confirm
        bit #PAD_B
        beq @done
        lda text_ccancel
        cmp #$FF
        beq @done
        sta text_choice
        lda AssetSystemSounds + SYSSND_CANCEL
        jsr Sound_PlaySfx
        jmp CloseWindow
@confirm:
        lda AssetSystemSounds + SYSSND_CONFIRM
        jsr Sound_PlaySfx
        jmp CloseWindow
@done:
        rts
.endproc

; Clear the window tilemap and wait for the buttons to be released. AXY16.
.proc CloseWindow
        .a16
        .i16
        jsl Face_Hide                   ; a face goes first (face.s)
        bcc :+
        lda #STATE_UNFACE
        sta text_state
        rts
:       A8
        lda #^text_blank
        sta core_arg_bank
        A16
        lda #MAP_BYTES
        ldx #.loword(text_blank)
        ldy text_vram
        jsl Core_QueueVram
        lda #STATE_RELEASE
        sta text_state
        rts
.endproc

; Type characters at the project's speed; A makes the rest of the page fast. AXY16.
.proc Typing
        .a16
        .i16
        lda text_skip
        beq :+
        stz text_skip                   ; the press that opened the window does not count
        bra :++
:       lda joy1_pressed
        bit #PAD_A
        beq :+
        lda #1
        sta text_fast
:       lda text_fast
        bne @fast
        lda AssetText + TEXT_SPEED
        beq @fast
        lda text_delay
        beq :+
        dec text_delay
        bra @upload
:       lda AssetText + TEXT_SPEED
        dec a
        sta text_delay
        lda #1
        bra @run
@fast:
        lda #FAST_CHARS
@run:
        sta text_budget
@next:
        jsr NextChar
        bcs @upload                     ; page or message end
        dec text_budget
        bne @next
@upload:
        jmp UploadDirty
.endproc

; Handle one message byte. Carry set if typing stops (page or message end). AXY16.
.proc NextChar
        .a16
        .i16
        A8
        lda [text_ptr]
        A16
        and #$00FF
        inc text_ptr
        cmp #$20
        bcs @glyph
        cmp #CODE_RETURN
        bne :+
        lda text_saved                  ; the value is done: back to the message
        sta text_ptr
        A8
        lda text_saved + 2
        sta text_ptr + 2
        A16
        clc
        rts
:       cmp #CODE_GOLD + 1
        bcs :+
        cmp #CODE_END
        beq :+
        jsr InsertValue
        clc
        rts
:       cmp #CODE_END
        bne :+
        lda #STATE_END
        bra @stop
:       cmp #CODE_PAGE
        bne :+
        lda #STATE_PAGE
@stop:
        sta text_state
        lda #$000F                      ; the arrow appears on the next frame
        sta text_blink
        sec
        rts
:       cmp #CODE_NEWLINE
        bne @skip
        inc text_line
        lda text_penstart
        sta text_pen
@skip:
        clc
        rts
@glyph:
        jsr DrawGlyph
        clc
        rts
.endproc

; Write the value of code A (text_ptr after the code) into text_insert and
; continue typing there; text_saved holds where the message goes on. AXY16.
.proc InsertValue
        .a16
        .i16
        ldx #0                          ; output position
        cmp #CODE_GOLD
        beq @gold
        cmp #CODE_NAME
        beq @name
        lda [text_ptr]                  ; variable: lo, hi
        inc text_ptr
        inc text_ptr
        sta text_tmp
        and #$007F
        sta text_number
        lda text_tmp
        xba
        and #$00FF
        dec a
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        ora text_number
        asl a
        tax
        lda f:game_vars, x
        ldx #0
        stz text_number + 2
        cmp #0
        bpl :+
        eor #$FFFF                      ; negative: "-" and the magnitude
        inc a
        sta text_number
        A8
        lda #'-'
        sta f:text_insert
        A16
        inx
        bra @number
:       sta text_number
        bra @number
@gold:
        lda f:game_gold
        sta text_number
        lda f:game_gold + 2
        sta text_number + 2
@number:
        jsr WriteNumber
        bra @done
@name:
        stz text_tmp                    ; output position
        A8
        lda [text_ptr]
        A16
        inc text_ptr
        and #$00FF
        dec a                           ; actor id, 0 = leader
        bne :+
        lda f:game_party
        and #$00FF
        beq @done                       ; no party: nothing
:       dec a
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        tay                             ; state offset
        A8
:       tyx
        lda f:game_actors + ACT_NAME, x
        beq :+
        ldx text_tmp
        sta f:text_insert, x
        inx
        stx text_tmp
        iny
        bra :-
:       A16
        ldx text_tmp
@done:
        A8
        lda #CODE_RETURN
        sta f:text_insert, x
        A16
        lda text_ptr                    ; continue in the buffer
        sta text_saved
        A8
        lda text_ptr + 2
        sta text_saved + 2
        lda #^text_insert
        sta text_ptr + 2
        A16
        lda #.loword(text_insert)
        sta text_ptr
        rts
.endproc

; Decimal digits of text_number (unsigned, below 1,000,000) into text_insert
; from X on, without leading zeros. Out: X after the last digit. AXY16.
.proc WriteNumber
        .a16
        .i16
        ldy #0                          ; power of ten (× 2)
        stz text_tmp                    ; digits written
@power:
        lda #'0'
        sta text_cnt
@subtract:
        lda text_number
        sec
        sbc PowersLow, y
        sta text_tbits
        lda text_number + 2
        sbc PowersHigh, y
        bcc @digit
        sta text_number + 2
        lda text_tbits
        sta text_number
        inc text_cnt
        bra @subtract
@digit:
        lda text_cnt
        cmp #'0'
        bne @write
        lda text_tmp
        bne @write                      ; a zero after other digits
        cpy #(POWERS - 1) * 2
        bne @next                       ; a leading zero
@write:
        lda text_cnt
        A8
        sta f:text_insert, x
        A16
        inx
        inc text_tmp
@next:
        iny
        iny
        cpy #POWERS * 2
        bne @power
        rts
.endproc

.segment "RODATA"
PowersLow:      .word .loword(100000), .loword(10000), 1000, 100, 10, 1
PowersHigh:     .word ^100000, 0, 0, 0, 0, 0
POWERS          = 6
.segment "CODE"

; Draw the $00-terminated text at X (bank core_arg_bank) into the menu canvas
; (unpack_buf, cell n = tile n) with its pen at the left edge of cell (mn_x, mn_y),
; glyph rows like a strip (2 cell rows, GLYPH_TOP); the cells hold the window
; background. Glyphs are cut at the screen's right edge. Marks both cell rows.
; A message's position (text_ptr) is kept. AXY16.
.proc Text_Canvas
        .a16
        .i16
        lda text_ptr
        pha
        lda text_ptr + 1
        pha
        stx text_ptr
        A8
        lda core_arg_bank
        sta text_ptr + 2
        A16
        stz text_pen
@char:
        jsr Menu_Yield                  ; a long line waits for the next frame instead of lagging
        lda [text_ptr]
        and #$00FF
        beq @done
        jsr CanvasGlyph
        inc text_ptr
        bra @char
@done:
        lda mn_y
        jsr Menu_MarkRow
        lda mn_y
        inc a
        jsr Menu_MarkRow
        pla
        sta text_ptr + 1
        pla
        sta text_ptr
        rts
.endproc

; Draw character A at text_pen of the canvas line at (mn_x, mn_y). AXY16.
.proc CanvasGlyph
        .a16
        .i16
        tay
        A8
        lda [text_adv], y
        A16
        and #$00FF
        pha                             ; advance
        tya
        jsr GlyphAddress
        lda mn_y
        asl a
        asl a
        asl a
        clc
        adc #GLYPH_TOP
        sta text_y
        lda text_pen
        and #7
        sta text_shift
        lda text_pen
        lsr a
        lsr a
        lsr a
        clc
        adc mn_x
        sta text_col                    ; screen column
        asl a
        asl a
        asl a
        asl a
        sta text_colofs

        ldy #0
@row:
        lda text_y                      ; X = (y / 8) × 512 + (y & 7) × 2 + column × 16
        and #$FFF8
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        sta text_tmp
        lda text_y
        and #7
        asl a
        clc
        adc text_tmp
        adc text_colofs
        tax
        jsr GlyphBits
        A8
        lda text_col
        cmp #CANVAS_COLS
        bcs @done_row                   ; beyond the screen
        lda text_sbits + 1              ; left cell
        eor #$FF
        and f:unpack_buf, x
        sta f:unpack_buf, x
        lda text_tbits + 1
        eor #$FF
        and f:unpack_buf + 1, x
        sta f:unpack_buf + 1, x
        lda text_col
        cmp #CANVAS_COLS - 1
        bcs @done_row
        lda text_sbits                  ; right cell
        eor #$FF
        and f:unpack_buf + TILE_BYTES, x
        sta f:unpack_buf + TILE_BYTES, x
        lda text_tbits
        eor #$FF
        and f:unpack_buf + TILE_BYTES + 1, x
        sta f:unpack_buf + TILE_BYTES + 1, x
@done_row:
        A16
        inc text_y
        iny
        iny
        cpy #GLYPH_BYTES
        bne @row
        pla
        clc
        adc text_pen
        sta text_pen
        rts
.endproc

; text_glyph = glyph data of character A. AXY16.
.proc GlyphAddress
        .a16
        .i16
        sec                             ; glyph index: $20-$7F -> 0-95, $A0-$FF -> 96-191
        sbc #$20
        cmp #$60
        bcc :+
        sbc #$20                        ; carry is set
:       asl a
        asl a
        asl a
        sta text_tmp                    ; × 8
        asl a
        clc
        adc text_tmp                    ; × 24
        clc
        adc text_font
        sta text_glyph
        A8
        lda text_font + 2
        sta text_glyph + 2
        A16
        rts
.endproc

; Row Y of text_glyph shifted right by text_shift: text_tbits, text_sbits (text and
; shadow << 8). Keeps X and Y. AXY16.
.proc GlyphBits
        .a16
        .i16
        lda [text_glyph], y             ; low byte = text mask, high byte = shadow mask
        sta text_tmp
        and #$00FF
        xba
        sta text_tbits
        lda text_tmp
        and #$FF00
        sta text_sbits
        lda text_shift
        beq @done
        sta text_cnt
:       lsr text_tbits
        lsr text_sbits
        dec text_cnt
        bne :-
@done:  rts
.endproc

; Draw character A at (text_pen, text_line) into text_tiles. AXY16.
.proc DrawGlyph
        .a16
        .i16
        tay
        A8
        lda [text_adv], y
        A16
        and #$00FF
        pha                             ; advance

        tya                             ; glyph index: $20-$7F -> 0-95, $A0-$FF -> 96-191
        sec
        sbc #$20
        cmp #$60
        bcc :+
        sbc #$20                        ; carry is set
:       asl a
        asl a
        asl a
        sta text_tmp                    ; × 8
        asl a
        clc
        adc text_tmp                    ; × 24
        clc
        adc text_font
        sta text_glyph
        A8
        lda text_font + 2
        sta text_glyph + 2
        A16

        lda text_line
        asl a
        asl a
        asl a
        asl a
        clc
        adc #GLYPH_TOP
        sta text_y
        lda text_pen
        and #7
        sta text_shift
        lda text_pen
        lsr a
        lsr a
        lsr a
        sta text_col
        asl a
        asl a
        asl a
        asl a
        sta text_colofs

        ldy #0                          ; byte offset in the glyph
@row:
        lda text_y                      ; X = plane 0 byte of the left tile
        lsr a
        lsr a
        lsr a
        asl a
        tax
        lda RowOffset, x
        clc
        adc text_colofs
        sta text_tmp
        lda text_y
        and #7
        asl a
        clc
        adc text_tmp
        tax

        lda [text_glyph], y             ; low byte = text mask, high byte = shadow mask
        sta text_tmp
        and #$00FF
        xba
        sta text_tbits                  ; text << 8
        lda text_tmp
        and #$FF00
        sta text_sbits                  ; shadow << 8
        lda text_shift
        beq @shifted
        sta text_cnt
:       lsr text_tbits
        lsr text_sbits
        dec text_cnt
        bne :-
@shifted:
        A8
        lda text_sbits + 1              ; left tile
        eor #$FF
        and f:text_tiles, x
        sta f:text_tiles, x
        lda text_tbits + 1
        eor #$FF
        and f:text_tiles + 1, x
        sta f:text_tiles + 1, x
        lda text_col
        cmp #TEXT_COLS - 1
        bcs @right_done                 ; no tile to the right
        lda text_sbits                  ; right tile
        eor #$FF
        and f:text_tiles + TILE_BYTES, x
        sta f:text_tiles + TILE_BYTES, x
        lda text_tbits
        eor #$FF
        and f:text_tiles + TILE_BYTES + 1, x
        sta f:text_tiles + TILE_BYTES + 1, x
@right_done:
        A16
        inc text_y
        iny
        iny
        cpy #GLYPH_BYTES
        bne @row

        pla
        clc
        adc text_pen
        sta text_pen
        lda text_line
        and #3
        asl a
        tax
        lda LineBits, x
        tsb text_dirty
        rts
.endproc

; Queue the changed lines (all bits of text_dirty that fit into the queue). AXY16.
.proc UploadDirty
        .a16
        .i16
        A8
        lda #^text_tiles
        sta core_arg_bank
        A16
        ldx #0
@line:
        lda text_dirty
        and LineBits, x
        beq @next
        phx
        lda LineSrc, x
        pha
        ldy LineVram, x
        plx
        lda #LINE_BYTES
        jsl Core_QueueVram
        plx
        bcs @next                       ; queue full: try again next frame
        lda LineBits, x
        trb text_dirty
@next:
        inx
        inx
        cpx #8
        bne @line
        rts
.endproc

; Empty page: background color 3 everywhere (DMA fill, cheap). AXY16.
.proc ClearTiles
        .a16
        .i16
        A8
        lda #^FillByte
        sta core_arg_bank
        lda #^text_tiles
        sta core_arg_mode
        A16
        lda #TEXT_BYTES
        ldx #.loword(FillByte)
        ldy #.loword(text_tiles)
        jsl Core_FillWram
        rts
.endproc

.segment "RODATA"
FillByte:       .byte $FF
.segment "CODE"

.proc StartPage
        .a16
        .i16
        stz text_line
        lda text_penstart
        sta text_pen
        stz text_delay
        stz text_fast
        rts
.endproc

; Fill text_map with the window: frame, text tiles, arrow column. AXY16.
.proc BuildMap
        .a16
        .i16
        ldx #0
        lda #ATTR | SKIN_TL
        sta text_tmp
        lda #ATTR | SKIN_T
        ldy #ATTR | SKIN_TR
        jsr EdgeRow

        lda #0                          ; inner rows
@inner:
        pha
        jsr BlankPair                   ; columns 0-1
        lda #ATTR | SKIN_L
        sta f:text_map, x
        inx
        inx
        lda 1, s
        asl a
        tay
        lda RowTile, y
        ora #ATTR
        ldy #TEXT_COLS
:       sta f:text_map, x
        inc a
        inx
        inx
        dey
        bne :-
        lda #ATTR | SKIN_FILL           ; arrow column
        sta f:text_map, x
        inx
        inx
        lda #ATTR | SKIN_R
        sta f:text_map, x
        inx
        inx
        jsr BlankPair                   ; columns 30-31
        pla
        inc a
        cmp #TEXT_TILE_ROWS
        bne @inner

        lda #ATTR | SKIN_BL
        sta text_tmp
        lda #ATTR | SKIN_B
        ldy #ATTR | SKIN_BR
        ; fall through
.endproc

; One frame row at text_map + X: text_tmp left, A in the middle, Y right. AXY16.
.proc EdgeRow
        .a16
        .i16
        pha
        jsr BlankPair
        lda text_tmp
        sta f:text_map, x
        inx
        inx
        pla
        phy
        ldy #TEXT_COLS + 1
:       sta f:text_map, x
        inx
        inx
        dey
        bne :-
        pla
        sta f:text_map, x
        inx
        inx
        ; fall through
.endproc

; Two empty tilemap entries at text_map + X. AXY16.
.proc BlankPair
        .a16
        .i16
        pha
        lda #0
        sta f:text_map, x
        sta f:text_map + 2, x
        inx
        inx
        inx
        inx
        pla
        rts
.endproc

; Arrow blinks every 16 frames while waiting for A. AXY16.
.proc Blink
        .a16
        .i16
        inc text_blink
        lda text_blink
        and #$000F
        bne @done
        lda text_blink
        and #$0010
        beq :+
        lda #ATTR | SKIN_ARROW
        bra SetArrow
:       lda #ATTR | SKIN_FILL
        bra SetArrow
@done:
        rts
.endproc

; Write tilemap word A into the arrow cell (next V-blank). AXY16.
.proc SetArrow
        .a16
        .i16
        sta text_arrow
        A8
        stz core_arg_bank
        A16
        lda text_vram
        clc
        adc #ARROW_OFFSET
        tay
        lda #2
        ldx #text_arrow
        jsl Core_QueueVram
        rts
.endproc
