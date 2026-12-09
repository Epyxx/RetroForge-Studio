; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Screen transitions (C# reference: Compiler/Effects/Transitions.cs): the screen hides (black)
; or shows again with a shape. Window 1 gets its left and right edge per line by indirect
; HDMA on channel 7 (two line buffers in bank $7E, one built while the other is shown); the color
; window clips the picture to black outside it (CGWSEL $40). A hidden screen stays black
; (CGWSEL $C0, no HDMA) until it is shown again, also across menus and map changes:
; Main_FadeOut clears the shadows at its end, Effects_Apply restores them.
;
; Code: segment CODE1 (bank $81), entries called with JSL. AXY16, D = $0000, DBR = $80
; (the tables are built with DBR = $7E; the hardware registers are reached long).

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"

.export Transition_Start: far, Transition_Step: far, Transition_Restore: far, Transition_Reset: far
.export tr_active, tr_hidden, tr_cx, tr_cy, tr_rmax, tr_lines, tr_indirect
.import fx_arg: far
.importzp pl_px, pl_py, cam_x, cam_y

LINES           = 224
LINE_BYTES      = 2 + LINES * 2                         ; scanline 0 (before the picture), lines 0-223
INDIRECT_BYTES  = 7                                     ; 113 lines, 112 lines, end
HIDDEN          = $00FF                                 ; left 255, right 0
SHOWN           = $FF00                                 ; left 0, right 255
STRIPE          = 16
SHAPE_IRIS      = 0
SHAPE_WIPE_LEFT = 1
SHAPE_WIPE_RIGHT = 2
SHAPE_WIPE_UP   = 3
SHAPE_WIPE_DOWN = 4
FLAG_SHOW       = 1
FLAG_CENTER     = 2
CLIP_OUTSIDE    = $40                                   ; CGWSEL: black outside the color window
CLIP_ALWAYS     = $C0
COLOR_W1        = $20                                   ; WOBJSEL: window 1 for the color window
HDMA_CH7        = $80

.segment "BSS7E" : far
tr_lines:       .res LINE_BYTES * 2     ; two line buffers: one shown, one being built
tr_indirect:    .res INDIRECT_BYTES * 2 ; their indirect HDMA tables
tr_back:        .res 2                  ; the buffer being built (0 or LINE_BYTES)
tr_shape:       .res 2
tr_flags:       .res 2
tr_n:           .res 2
tr_t:           .res 2
tr_cx:          .res 2
tr_cy:          .res 2
tr_rmax:       .res 2
tr_r:           .res 2                  ; iris: this frame's radius
tr_k:           .res 2                  ; wipes: this frame's edge; blinds: visible rows
tr_active:      .res 2
tr_hidden:      .res 2
tr_end:         .res 2
tr_left:        .res 2
tr_second:      .res 2
tr_split:       .res 2
tr_stop:        .res 2
tr_w:           .res 2                  ; iris: the half width at this distance
tr_e:           .res 2                  ; iris: r² - w² - dy²
tr_tdy:         .res 2                  ; iris: 2 dy + 1
tr_full:        .res 2                  ; iris: from this half width on, a line is shown whole
tr_below:       .res 2                  ; iris: the lines below the center
tr_count:       .res 2                  ; iris: distances left in this part
tr_done:        .res 2                  ; iris: distances with both lines

.segment "CODE1"

; At the start of a game: nothing hidden, nothing running.
.proc Transition_Reset
        .a16
        .i16
        lda #0
        sta f:tr_active
        sta f:tr_hidden
        rtl
.endproc

; fx_arg: shape, flags, frames. The center: the player's cell or the screen's middle.
.proc Transition_Start
        .a16
        .i16
        lda f:fx_arg
        sta f:tr_shape
        lda f:fx_arg + 2
        sta f:tr_flags
        lda f:fx_arg + 4
        sta f:tr_n
        lda #0
        sta f:tr_t
        lda f:tr_flags
        and #FLAG_CENTER
        beq @player
        lda #128
        sta f:tr_cx
        lda #112
        sta f:tr_cy
        bra @radius
@player:
        lda pl_px
        sec
        sbc cam_x
        clc
        adc #8
        jsr Clamp255
        sta f:tr_cx
        lda pl_py
        sec
        sbc cam_y
        clc
        adc #8
        cmp #$8000
        bcc :+
        lda #0
:       cmp #LINES
        bcc :+
        lda #LINES - 1
:       sta f:tr_cy
@radius:                                ; max(dx, dy) + min(dx, dy) / 2 + 1 >= the farthest corner
        lda #256                        ; (dx = max(cx, 256 - cx), dy = max(cy, 224 - cy))
        sec
        sbc f:tr_cx
        cmp f:tr_cx
        bcs :+
        lda f:tr_cx
:       sta f:tr_rmax
        lda #LINES
        sec
        sbc f:tr_cy
        cmp f:tr_cy
        bcs :+
        lda f:tr_cy
:       cmp f:tr_rmax                   ; A = dy
        bcc :+
        pha                             ; dy is the larger: swap
        lda f:tr_rmax
        sta f:tr_r
        pla
        sta f:tr_rmax
        lda f:tr_r
:       lsr a                           ; tr_rmax = the larger, A = the smaller
        sec
        adc f:tr_rmax
        sta f:tr_rmax
        ldx #0                          ; the indirect tables: 113 lines (scanline 0 and lines
        lda #.loword(tr_lines)          ; 0-111), 112 lines (112-223), end; one per buffer
        pha
@table: A8
        lda #$80 | 113
        sta f:tr_indirect, x
        lda #$80 | 112
        sta f:tr_indirect + 3, x
        lda #0
        sta f:tr_indirect + 6, x
        A16
        pla
        pha
        sta f:tr_indirect + 1, x
        clc
        adc #2 + 112 * 2
        sta f:tr_indirect + 4, x
        pla
        clc
        adc #LINE_BYTES
        pha
        txa
        clc
        adc #INDIRECT_BYTES
        tax
        cpx #INDIRECT_BYTES * 2
        bne @table
        pla
        lda #0
        sta f:tr_back
        lda #1
        sta f:tr_active
        rtl
.endproc

; One frame of a running transition: the next table, or the end.
.proc Transition_Step
        .a16
        .i16
        lda f:tr_active
        bne :+
        rtl
:       lda f:tr_t
        inc a
        sta f:tr_t
        cmp f:tr_n
        bcc @build
        lda #0                          ; the end: shown, or hidden for good
        sta f:tr_active
        A8
        stz shadow_hdmaen
        stz shadow_wobjsel
        stz shadow_cgwsel
        A16
        lda f:tr_flags
        and #FLAG_SHOW
        beq @hidden
        lda #0
        sta f:tr_hidden
        rtl
@hidden:
        lda #1
        sta f:tr_hidden
        A8
        lda #CLIP_ALWAYS
        sta shadow_cgwsel
        A16
        rtl
@build:
        jsr Build
        lda f:tr_back                   ; show it, build the other one next
        beq :+
        lda #INDIRECT_BYTES
:       clc
        adc #.loword(tr_indirect)
        sta shadow_hdma
        lda f:tr_back
        eor #LINE_BYTES
        sta f:tr_back
        A8
        lda #COLOR_W1
        sta shadow_wobjsel
        lda #CLIP_OUTSIDE
        sta shadow_cgwsel
        lda #HDMA_CH7
        sta shadow_hdmaen
        A16
        rtl
.endproc

; Back on the map (Effects_Apply): a hidden screen stays black, a running transition goes on.
.proc Transition_Restore
        .a16
        .i16
        A8
        lda f:tr_hidden
        beq :+
        lda #CLIP_ALWAYS
        sta shadow_cgwsel
:       lda f:tr_active
        beq :+
        lda #COLOR_W1
        sta shadow_wobjsel
        lda #CLIP_OUTSIDE
        sta shadow_cgwsel
        lda #HDMA_CH7
        sta shadow_hdmaen
:       A16
        rtl
.endproc

; A (signed) -> A within 0-255.
.proc Clamp255
        .a16
        .i16
        cmp #$8000
        bcc :+
        lda #0
:       cmp #256
        bcc :+
        lda #255
:       rts
.endproc

; A × B (8 bits each) / tr_n -> A, with the hardware multiplier and divider.
.macro MULDIV_N
        A8
        sta f:WRMPYA
        xba
        sta f:WRMPYB
        nop
        nop
        nop
        nop
        A16
        lda f:RDMPYL
        sta f:WRDIVL
        A8
        lda f:tr_n
        sta f:WRDIVB
        A16
        nop
        nop
        nop
        nop
        nop
        nop
        nop
        lda f:RDDIVL
.endmacro

; The lines of frame tr_t into the back buffer.
.proc Build
        .a16
        .i16
        lda f:tr_flags                  ; this frame's size
        and #FLAG_SHOW
        bne :+
        lda f:tr_n                      ; hiding: n - t
        sec
        sbc f:tr_t
        bra :++
:       lda f:tr_t
:       xba                             ; B = the factor (high byte)
        pha
        lda f:tr_shape
        bne :+
        jmp @iris
:
        cmp #SHAPE_WIPE_UP
        bcs @vertical
        pla                             ; sideways wipes: 256 × t / n (t: showing or not, see below)
        lda f:tr_t
        xba
        and #$FF00
        sta f:WRDIVL
        A8
        lda f:tr_n
        sta f:WRDIVB
        A16
        nop
        nop
        nop
        nop
        nop
        nop
        nop
        lda f:RDDIVL
        brl @k
@vertical:
        cmp #SHAPE_WIPE_DOWN + 1
        bcs @blinds
        pla
        lda f:tr_t                      ; 224 × t / n
        xba
        ora #LINES
        MULDIV_N
        bra @k
@blinds:
        pla
        lda f:tr_t                      ; 16 × t / n
        xba
        ora #STRIPE
        MULDIV_N
        sta f:tr_k
        lda f:tr_flags
        and #FLAG_SHOW
        bne @lines
        lda #STRIPE
        sec
        sbc f:tr_k
@k:     sta f:tr_k
        bra @lines
@iris:  pla                             ; f = 256 × (t or n - t) / n, r = rmax × f / 256
        and #$FF00
        sta f:WRDIVL
        A8
        lda f:tr_n
        sta f:WRDIVB
        A16
        nop
        nop
        nop
        nop
        nop
        nop
        nop
        lda f:RDDIVL
        A8
        sta f:WRMPYA
        lda f:tr_rmax                   ; (low byte)
        sta f:WRMPYB
        nop
        nop
        nop
        nop
        A16
        lda f:RDMPYL
        xba
        and #$00FF
        sta f:tr_r
        A8
        lda f:tr_rmax + 1               ; (high byte; the multiplicand stays)
        sta f:WRMPYB
        nop
        nop
        nop
        nop
        A16
        lda f:RDMPYL
        clc
        adc f:tr_r
        sta f:tr_r
@lines:
        phb                             ; the shape's fill (DBR = $7E inside)
        pea $7E7E
        plb
        plb
        ldx .loword(tr_back)            ; scanline 0, before the picture: hidden
        lda #HIDDEN
        sta .loword(tr_lines), x
        lda .loword(tr_shape)
        asl a
        tax
        jsr (Fills, x)
        plb
        rts
Fills:  .addr FillIris, FillSide, FillSide, FillVertical, FillVertical, FillBlinds
.endproc

; A = the value of lines from offset X up to offset Y (exclusive; offsets: the buffer + 2 × line).
; X = Y afterwards if any line was set.
.proc Fill
        .a16
        .i16
        sty .loword(tr_stop)
        cpx .loword(tr_stop)
        bcs @done
@loop:  sta .loword(tr_lines) + 2, x
        inx
        inx
        cpx .loword(tr_stop)
        bcc @loop
@done:  rts
.endproc

; All lines with A.
.proc FillAll
        .a16
        .i16
        pha
        lda .loword(tr_back)
        tax
        clc
        adc #LINES * 2
        tay
        pla
        jmp Fill
.endproc

; Sideways wipes: one span for every line.
.proc FillSide
        .a16
        .i16
        lda .loword(tr_shape)
        cmp #SHAPE_WIPE_RIGHT
        beq @right
        jsr WipeLeft
        jmp FillAll
@right: jsr WipeRight
        jmp FillAll
.endproc

; Up and down: the lines before the edge (down: k, up: 224 - k) and after it. Shown first:
; down when showing, up when hiding.
.proc FillVertical
        .a16
        .i16
        lda .loword(tr_k)
        ldx .loword(tr_shape)
        cpx #SHAPE_WIPE_DOWN
        beq :+
        lda #LINES
        sec
        sbc .loword(tr_k)
:       asl a
        clc
        adc .loword(tr_back)
        sta .loword(tr_split)
        lda .loword(tr_flags)
        and #FLAG_SHOW
        cpx #SHAPE_WIPE_DOWN
        beq :+
        eor #FLAG_SHOW
:       cmp #0
        beq @hidden
        lda #HIDDEN
        sta .loword(tr_second)
        lda #SHOWN
        bra @fill
@hidden:
        lda #SHOWN
        sta .loword(tr_second)
        lda #HIDDEN
@fill:  ldx .loword(tr_back)
        ldy .loword(tr_split)
        jsr Fill
        ldx .loword(tr_split)
        lda .loword(tr_back)
        clc
        adc #LINES * 2
        tay
        lda .loword(tr_second)
        jmp Fill
.endproc

; Blinds: line y shows if y mod 16 < k; every row of the stripes at once.
.proc FillBlinds
        .a16
        .i16
        ldy #0
@row:   tya
        cmp .loword(tr_k)
        lda #HIDDEN
        bcs :+
        lda #SHOWN
:       sta .loword(tr_second)
        tya
        asl a
        clc
        adc .loword(tr_back)
        tax
        lda .loword(tr_second)
.repeat 14, i                          ; (224 lines / 16)
        sta .loword(tr_lines) + 2 + i * STRIPE * 2, x
.endrepeat
        iny
        cpy #STRIPE
        bne @row
        rts
.endproc

; The iris: line y = cy ± dy gets w = ⌊√(r² − dy²)⌋, left = cx − w (at least 0), right =
; cx + w − 1 (at most 255); hidden if dy >= r. w follows dy incrementally (e = r² − w² − dy²
; stays at least 0: each line e -= 2 dy + 1, then w goes down while e < 0). X walks down the
; screen from line cy, Y up: first both (while both lines are on the screen), then the side
; that is left; the lines beyond r are hidden with Fill.
.macro IRIS_SPAN                        ; A = this distance's span
.local narrow, wide, left, right, done
        lda .loword(tr_e)
        bpl wide
narrow: dec .loword(tr_w)               ; e += 2 w + 1 (the new w)
        clc
        adc .loword(tr_w)
        clc
        adc .loword(tr_w)
        inc a
        bmi narrow
        sta .loword(tr_e)
wide:   lda .loword(tr_w)               ; as wide as the screen: shown
        cmp .loword(tr_full)
        lda #SHOWN
        bcs done
        lda .loword(tr_cx)
        sec
        sbc .loword(tr_w)
        bcs left
        lda #0
left:   sta .loword(tr_second)
        lda .loword(tr_w)
        clc
        adc .loword(tr_cx)
        dec a
        cmp #256
        bcc right
        lda #255
right:  xba
        ora .loword(tr_second)
done:
.endmacro

.macro IRIS_NEXT                        ; e -= 2 dy + 1 for the next distance
        lda .loword(tr_e)
        sec
        sbc .loword(tr_tdy)
        sta .loword(tr_e)
        lda .loword(tr_tdy)
        inc a
        inc a
        sta .loword(tr_tdy)
.endmacro

.proc FillIris
        .a16
        .i16
        lda .loword(tr_r)
        bne :+
        lda #HIDDEN
        jmp FillAll
:       sta .loword(tr_w)
        lda #0
        sta .loword(tr_e)
        lda #1
        sta .loword(tr_tdy)
        lda #256                        ; the half width of a whole line: max(cx, 256 - cx)
        sec
        sbc .loword(tr_cx)
        cmp .loword(tr_cx)
        bcs :+
        lda .loword(tr_cx)
:       sta .loword(tr_full)
        lda #LINES - 1                  ; distances with both lines: min(cy, 223 - cy) + 1, at most r
        sec
        sbc .loword(tr_cy)
        sta .loword(tr_below)
        cmp .loword(tr_cy)
        bcc :+
        lda .loword(tr_cy)
:       inc a
        cmp .loword(tr_r)
        bcc :+
        lda .loword(tr_r)
:       sta .loword(tr_count)
        sta .loword(tr_done)
        lda .loword(tr_cy)
        asl a
        clc
        adc .loword(tr_back)
        tax
        tay
both:  IRIS_SPAN
        sta .loword(tr_lines) + 2, x
        sta .loword(tr_lines) + 2, y
        inx
        inx
        dey
        dey
        IRIS_NEXT
        dec .loword(tr_count)
        beq :+
        jmp both
:       lda .loword(tr_below)           ; the side with more lines: up to min(its lines, r)
        cmp .loword(tr_cy)
        bcc up
        inc a
        jsr OneSide
        bne down
        jmp hide
down:  IRIS_SPAN
        sta .loword(tr_lines) + 2, x
        inx
        inx
        IRIS_NEXT
        dec .loword(tr_count)
        bne down
        bra hide
up:    lda .loword(tr_cy)
        inc a
        jsr OneSide
        beq hide
upline:   IRIS_SPAN
        sta .loword(tr_lines) + 2, y
        dey
        dey
        IRIS_NEXT
        dec .loword(tr_count)
        bne upline
hide:  sty .loword(tr_split)           ; the rest: hidden (below X, above Y)
        lda .loword(tr_back)
        clc
        adc #LINES * 2
        tay
        lda #HIDDEN
        jsr Fill
        lda .loword(tr_split)
        clc
        adc #2
        tay
        cmp .loword(tr_back)
        beq done
        bcc done
        ldx .loword(tr_back)
        lda #HIDDEN
        jmp Fill
done:  rts
.endproc

; A = the lines on one side + 1 -> tr_count = min(A, r) - the distances done (Z: none left).
.proc OneSide
        .a16
        .i16
        cmp .loword(tr_r)
        bcc :+
        lda .loword(tr_r)
:       sec
        sbc .loword(tr_done)
        sta .loword(tr_count)
        rts
.endproc

; A = left, X = right (signed) -> A = left (low byte), right (high byte); hidden
; if left > right or the span is off the screen.
.proc Span
        .a16
        .i16
        stx .loword(tr_end)
        cmp #$8000
        bcc :+
        lda #0
:       sta .loword(tr_left)
        lda .loword(tr_end)
        cmp #$8000
        bcs @hidden
        cmp #256
        bcc :+
        lda #255
        sta .loword(tr_end)
:       lda .loword(tr_left)
        cmp #256
        bcs @hidden
        cmp .loword(tr_end)
        beq :+
        bcs @hidden
:       lda .loword(tr_end)
        xba
        ora .loword(tr_left)
        rts
@hidden:
        lda #HIDDEN
        rts
.endproc

.proc WipeLeft                          ; hiding: 0 .. 255 - k, showing: 256 - k .. 255
        .a16
        .i16
        lda .loword(tr_flags)
        and #FLAG_SHOW
        bne @show
        lda #255
        sec
        sbc .loword(tr_k)
        tax
        lda #0
        jmp Span
@show:  lda #256
        sec
        sbc .loword(tr_k)
        ldx #255
        jmp Span
.endproc

.proc WipeRight                         ; hiding: k .. 255, showing: 0 .. k - 1
        .a16
        .i16
        lda .loword(tr_flags)
        and #FLAG_SHOW
        bne @show
        lda .loword(tr_k)
        ldx #255
        jmp Span
@show:  lda .loword(tr_k)
        dec a
        tax
        lda #0
        jmp Span
.endproc
