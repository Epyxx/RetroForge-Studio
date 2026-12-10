; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Screen effects of the map screen (C# reference: Compiler/Effects/ScreenEffects.cs).
;
; - Tint and flash change the map's palettes (CGRAM 16-255: tiles and characters, not
;   the windows' colors 0-15): every channel of every color gets the tint plus the
;   flash × frames left / frames added, clamped to 0-31. The palettes' own colors are
;   kept in fx_base (Effects_Base copies every map palette upload there). While the
;   amounts change, each frame rebuilds one half (BG palettes 16-127 or OBJ palettes
;   128-255) into fx_out and queues it; on a fade-in to the map (Main_FadeIn with
;   fx_map set) both halves are written at once. Color math is not used: it would
;   reach only OBJ palettes 4-7.
; - Transitions (tint, mosaic) step once a frame: start + (target - start) × t / n,
;   truncated toward zero. The shake moves the BG1/BG2 scroll and the characters
;   (fx_shake, read by Camera_Update and Chars_Draw). The mosaic goes to
;   shadow_mosaic (BG1 and BG2).
; - Entering a map sets its tint (MAPINFO_TINT) and ends flash, shake and mosaic.
;
; Code: segment CODE1 (bank $81), entries called with JSL; bank $80 routines through
; CALL80. AXY16, D = $0000, DBR = $80 (the colors are rebuilt with DBR = $7E).

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"

.import Face_Palette: far, Face_Reset: far
.export Effects_EnterMap: far, Effects_Frame: far, Effects_Apply: far, Effects_Base: far
.export Effects_Tint: far, Effects_Flash: far, Effects_Shake: far, Effects_Mosaic: far
.export fx_shake, fx_map, fx_arg, fx_cur, fx_amount, fx_used, fx_mosaic, fx_base
.importzp map_info
.import Transition_Step: far, Transition_Restore: far
.import Weather_EnterMap: far, Weather_Restore: far

BG_COLORS       = 112                   ; CGRAM 16-127
OBJ_COLORS      = 128                   ; CGRAM 128-255
BG_BYTES        = BG_COLORS * 2
OBJ_BYTES       = OBJ_COLORS * 2
FIRST_COLOR     = 16
DIRTY_BG        = 1
DIRTY_OBJ       = 2

.segment "BSS7E" : far
fx_base:        .res BG_BYTES + OBJ_BYTES       ; the palettes' own colors (CGRAM 16-255)
fx_out:         .res BG_BYTES + OBJ_BYTES       ; with the effects
fx_tab_r:       .res 64                         ; per value 0-31: the channel with its amount, in place
fx_tab_g:       .res 64
fx_tab_b:       .res 64
fx_cur:         .res 6                          ; tint now: red, green, blue (signed)
fx_from:        .res 6
fx_to:          .res 6
fx_t:           .res 2
fx_n:           .res 2
fx_flash:       .res 6                          ; flash color
fx_fleft:       .res 2                          ; its frames left, of fx_fn
fx_fn:          .res 2
fx_amount:      .res 6                          ; what each channel gets now
fx_used:        .res 12                         ; amounts the BG and the OBJ half were last built with
fx_dirty:       .res 2
fx_half:        .res 2                          ; the half to build next (0 BG, 1 OBJ)
fx_shake:       .res 2                          ; pixels the picture moves to the right
fx_sstr:        .res 2
fx_sspd:        .res 2
fx_sdir:        .res 2
fx_sleft:       .res 2
fx_mosaic:      .res 2                          ; size 0-15
fx_mfrom:       .res 2
fx_mto:         .res 2
fx_mt:          .res 2
fx_mn:          .res 2
fx_map:         .res 2                          ; non-zero while the map screen is up
fx_arg:         .res 8                          ; arguments from the event VM
fx_c:           .res 2
fx_v:           .res 2
fx_st:          .res 2                          ; Step: t and n of the transition
fx_sn:          .res 2

.segment "CODE1"

; --- entries -------------------------------------------------------------------------

; A map was loaded: its tint at once, no flash, shake or mosaic (Main_FadeIn applies it).
.proc Effects_EnterMap
        .a16
        .i16
        jsl Face_Reset
        ldy #MAPINFO_TINT
        ldx #0
@channel:
        lda (map_info), y
        and #$00FF
        cmp #$80
        bcc :+
        ora #$FF00                      ; sign-extended
:       sta f:fx_cur, x
        sta f:fx_from, x
        sta f:fx_to, x
        iny
        inx
        inx
        cpx #6
        bne @channel
        lda #0
        sta f:fx_t
        sta f:fx_n
        sta f:fx_fleft
        sta f:fx_fn
        sta f:fx_shake
        sta f:fx_sleft
        sta f:fx_mosaic
        sta f:fx_mt
        sta f:fx_mn
        sta f:fx_dirty
        lda #1
        sta f:fx_sdir
        jsl Weather_EnterMap            ; its weather
        rtl
.endproc

; fx_arg: red, green, blue (signed words), frames.
.proc Effects_Tint
        .a16
        .i16
        ldx #0
:       lda f:fx_cur, x
        sta f:fx_from, x
        lda f:fx_arg, x
        sta f:fx_to, x
        inx
        inx
        cpx #6
        bne :-
        lda #0
        sta f:fx_t
        lda f:fx_arg + 6
        sta f:fx_n
        bne @dirty
        ldx #4                          ; at once
:       lda f:fx_to, x
        sta f:fx_cur, x
        dex
        dex
        bpl :-
@dirty: lda #DIRTY_BG | DIRTY_OBJ
        sta f:fx_dirty
        rtl
.endproc

; fx_arg: red, green, blue (0-31), frames (1-255).
.proc Effects_Flash
        .a16
        .i16
        ldx #4
:       lda f:fx_arg, x
        sta f:fx_flash, x
        dex
        dex
        bpl :-
        lda f:fx_arg + 6
        sta f:fx_fleft
        sta f:fx_fn
        lda #DIRTY_BG | DIRTY_OBJ
        sta f:fx_dirty
        rtl
.endproc

; fx_arg: strength, speed, frames.
.proc Effects_Shake
        .a16
        .i16
        lda f:fx_arg
        sta f:fx_sstr
        lda f:fx_arg + 2
        sta f:fx_sspd
        lda f:fx_arg + 4
        sta f:fx_sleft
        lda #1
        sta f:fx_sdir
        rtl
.endproc

; fx_arg: size, frames.
.proc Effects_Mosaic
        .a16
        .i16
        lda f:fx_mosaic
        sta f:fx_mfrom
        lda f:fx_arg
        sta f:fx_mto
        lda #0
        sta f:fx_mt
        lda f:fx_arg + 2
        sta f:fx_mn
        bne :+
        lda f:fx_mto
        sta f:fx_mosaic
:       jsr MosaicShadow
        rtl
.endproc

; One map frame: the transitions step, a changed half of the palettes is rebuilt
; and queued, the mosaic goes to its shadow.
.proc Effects_Frame
        .a16
        .i16
        jsl Transition_Step             ; (a running screen transition)
        lda f:fx_t                      ; tint
        cmp f:fx_n
        bcs @flash
        inc a
        sta f:fx_t
        sta f:fx_st
        lda f:fx_n
        sta f:fx_sn
        ldx #4
:       lda f:fx_to, x
        sec
        sbc f:fx_from, x
        jsr Step
        clc
        adc f:fx_from, x
        sta f:fx_cur, x
        dex
        dex
        bpl :-
        lda #DIRTY_BG | DIRTY_OBJ
        sta f:fx_dirty
@flash:
        lda f:fx_fleft
        beq @shake
        dec a
        sta f:fx_fleft
        lda #DIRTY_BG | DIRTY_OBJ
        sta f:fx_dirty
@shake:
        jsr ShakeStep
        lda f:fx_mt                     ; mosaic
        cmp f:fx_mn
        bcs @colors
        inc a
        sta f:fx_mt
        sta f:fx_st
        lda f:fx_mn
        sta f:fx_sn
        lda f:fx_mto
        sec
        sbc f:fx_mfrom
        jsr Step
        clc
        adc f:fx_mfrom
        sta f:fx_mosaic
        jsr MosaicShadow
@colors:
        lda f:fx_dirty
        beq @done
        jsr Amounts
        lda f:fx_half                   ; the half to build: its turn, else the other one
        and #1
        tax
        lda f:fx_dirty
        and f:Halves, x
        bne :+
        txa
        eor #1
        tax
:       txa
        sta f:fx_half
        jsr Build
        jsr KeepFace
        lda f:fx_half                   ; queue it (if the queue is full, it stays dirty)
        bne @obj
        A8
        lda #^fx_out
        sta core_arg_bank
        A16
        lda #BG_BYTES
        ldx #.loword(fx_out)
        ldy #FIRST_COLOR
        jsl Core_QueueCgram
        bcs @done
        lda f:fx_dirty
        and #.loword(~DIRTY_BG)
        bra @queued
@obj:   A8
        lda #^fx_out
        sta core_arg_bank
        A16
        lda #OBJ_BYTES
        ldx #.loword(fx_out) + BG_BYTES
        ldy #FIRST_COLOR + BG_COLORS
        jsl Core_QueueCgram
        bcs @done
        lda f:fx_dirty
        and #.loword(~DIRTY_OBJ)
@queued:
        sta f:fx_dirty
        lda f:fx_half
        eor #1
        sta f:fx_half
@done:  rtl
Halves: .word DIRTY_BG, DIRTY_OBJ
.endproc

; Fade-in to the map screen (forced blank): the mosaic shadow, and if the colors
; differ from the palettes' own both halves at once.
.proc Effects_Apply
        .a16
        .i16
        jsl Transition_Restore          ; a hidden screen stays black
        jsl Weather_Restore             ; particle tiles and colors (before the tint is built), translucency
        jsr MosaicShadow
        jsr Amounts
        lda f:fx_amount
        ora f:fx_amount + 2
        ora f:fx_amount + 4
        beq @done
        lda #0
        sta f:fx_half
        jsr Build
        lda #1
        sta f:fx_half
        jsr Build
        jsr KeepFace
        lda #0
        sta f:fx_half
        A8
        lda #^fx_out
        sta core_arg_bank
        A16
        lda #BG_BYTES + OBJ_BYTES
        ldx #.loword(fx_out)
        ldy #FIRST_COLOR
        jsl Core_CgramNow
@done:  lda #0
        sta f:fx_dirty
        rtl
.endproc

; A map palette upload (A = bytes, X = source outside WRAM, Y = first color,
; core_arg_bank = its bank) is also copied to fx_base. Keeps A, X, Y.
.proc Effects_Base
        .a16
        .i16
        pha
        phx
        phy
        cpy #FIRST_COLOR
        bcc @done
        tya
        sec
        sbc #FIRST_COLOR
        asl a
        clc
        adc #.loword(fx_base)
        tay
        A8
        lda #^fx_base
        sta core_arg_mode
        A16
        lda 5, s
        jsl Core_CopyToWram
@done:  ply
        plx
        pla
        rtl
.endproc

; --- helpers -----------------------------------------------------------------------

; While a face shows, its colors in fx_out stay its own (untinted, like the window).
.proc KeepFace
        .a16
        .i16
        jsl Face_Palette
        bcc @done
        clc
        adc #BG_BYTES                   ; OBJ palette p: colors 128 + 16 p at (112 + 16 p) × 2
        tax
        ldy #16
:       lda f:fx_base, x
        sta f:fx_out, x
        inx
        inx
        dey
        bne :-
@done:  rts
.endproc

; A = d (signed) -> A = d × fx_st / fx_sn, truncated toward zero. Keeps X.
.proc Step
        .a16
        .i16
        phx
        cmp #$8000
        bcs @minus
        jsr Scale
        plx
        rts
@minus: eor #$FFFF
        inc a
        jsr Scale
        eor #$FFFF
        inc a
        plx
        rts
.endproc

; A (0-255) × fx_st (0-255) / fx_sn (1-255) with the hardware multiplier and divider.
.proc Scale
        .a16
        .i16
        A8
        sta WRMPYA
        lda f:fx_st
        sta WRMPYB
        nop
        nop
        nop
        nop
        A16
        lda RDMPYL
        sta WRDIVL
        A8
        lda f:fx_sn
        sta WRDIVB
        A16                             ; 16 cycles
        nop
        nop
        nop
        nop
        nop
        nop
        nop
        lda RDDIVL
        rts
.endproc

; The shake moves by its speed and turns at twice its strength; at its end it is 0.
.proc ShakeStep
        .a16
        .i16
        lda f:fx_sleft
        bne :+
        rts
:       dec a
        sta f:fx_sleft
        lda f:fx_sdir
        bmi @left
        lda f:fx_shake
        clc
        adc f:fx_sspd
        bra @limit
@left:  lda f:fx_shake
        sec
        sbc f:fx_sspd
@limit: sta f:fx_shake
        lda f:fx_sstr
        asl a
        sta f:fx_v                      ; limit
        lda f:fx_shake
        bmi @low
        cmp f:fx_v
        bcc @end
        lda f:fx_v
        sta f:fx_shake
        lda #$FFFF
        sta f:fx_sdir
        bra @end
@low:   eor #$FFFF
        inc a
        cmp f:fx_v
        bcc @end
        lda f:fx_v
        eor #$FFFF
        inc a
        sta f:fx_shake
        lda #1
        sta f:fx_sdir
@end:   lda f:fx_sleft
        bne :+
        sta f:fx_shake                  ; (A = 0)
:       rts
.endproc

; shadow_mosaic = size << 4 | BG1 and BG2 (0 when sharp).
.proc MosaicShadow
        .a16
        .i16
        lda f:fx_mosaic
        beq :+
        asl a
        asl a
        asl a
        asl a
        ora #3
:       A8
        sta shadow_mosaic
        A16
        rts
.endproc

; fx_amount = tint + flash × frames left / frames, per channel.
.proc Amounts
        .a16
        .i16
        ldx #4
@channel:
        lda f:fx_fn
        beq @none
        A8
        lda f:fx_flash, x
        sta WRMPYA
        lda f:fx_fleft
        sta WRMPYB
        nop
        nop
        nop
        nop
        A16
        lda RDMPYL
        sta WRDIVL
        A8
        lda f:fx_fn
        sta WRDIVB
        A16
        nop
        nop
        nop
        nop
        nop
        nop
        nop
        lda RDDIVL
        bra @add
@none:  lda #0
@add:   clc
        adc f:fx_cur, x
        sta f:fx_amount, x
        dex
        dex
        bpl @channel
        rts
.endproc

; The tables for fx_amount, then half fx_half of fx_base into fx_out; the amounts
; used go to fx_used. DBR = $7E inside.
.proc Build
        .a16
        .i16
        lda f:fx_half                   ; fx_used + half × 6
        asl a
        sta f:fx_v
        asl a
        clc
        adc f:fx_v
        tax
        lda f:fx_amount
        sta f:fx_used, x
        lda f:fx_amount + 2
        sta f:fx_used + 2, x
        lda f:fx_amount + 4
        sta f:fx_used + 4, x
        phb
        pea $7E7E
        plb
        plb
        ldx #0                          ; tables: value 0-31 per channel
@value:
        txa
        lsr a
        sta .loword(fx_c)
        clc
        adc .loword(fx_amount)
        jsr Clamp
        sta .loword(fx_tab_r), x
        lda .loword(fx_c)
        clc
        adc .loword(fx_amount + 2)
        jsr Clamp
        asl a
        asl a
        asl a
        asl a
        asl a
        sta .loword(fx_tab_g), x
        lda .loword(fx_c)
        clc
        adc .loword(fx_amount + 4)
        jsr Clamp
        xba
        asl a
        asl a
        sta .loword(fx_tab_b), x
        inx
        inx
        cpx #64
        bne @value
        lda .loword(fx_half)                     ; the half: offsets X .. fx_v
        bne @obj
        ldx #0
        lda #BG_BYTES
        bra @set
@obj:   ldx #BG_BYTES
        lda #BG_BYTES + OBJ_BYTES
@set:   sta .loword(fx_v)
@color:
        lda .loword(fx_base), x                  ; red
        and #$001F
        asl a
        tay
        lda .loword(fx_tab_r), y
        pha
        lda .loword(fx_base), x                  ; green: bits 5-9
        lsr a
        lsr a
        lsr a
        lsr a
        and #$003E
        tay
        lda .loword(fx_tab_g), y
        ora 1, s
        sta 1, s
        lda .loword(fx_base), x                  ; blue: bits 10-14
        xba
        lsr a
        and #$003E
        tay
        pla
        ora .loword(fx_tab_b), y
        sta .loword(fx_out), x
        inx
        inx
        cpx .loword(fx_v)
        bne @color
        plb
        rts
.endproc

; A (signed) -> A clamped to 0-31.
.proc Clamp
        .a16
        .i16
        cmp #$8000
        bcs @zero
        cmp #32
        bcc @done
        lda #31
        rts
@zero:  lda #0
@done:  rts
.endproc
