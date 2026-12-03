; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Joypad input, read once per frame in the NMI.
;
; - Waits until the automatic joypad read has finished ($4212 bit 0, I 2-13).
; - Accepts data only from standard controllers (signature %0000, I 2-24 #8),
;   checked every frame so unplugging/replugging is safe.
; - Provides edge-detected "pressed" bits; game logic should act on edges only,
;   because some controllers repeat stale data after a read pause (I 2-24 #16).
; - Flags the soft reset combination only for exactly Start+Select+L+R with a
;   valid signature, i.e. the full 16-bit value $3030 (I 2-24 #12).

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"

.importzp core_tmp, core_soft_reset
.importzp joy1_held, joy1_pressed, joy2_held, joy2_pressed

.export Input_Update

SOFT_RESET_COMBO = PAD_START | PAD_SELECT | PAD_L | PAD_R

.segment "CODE"

; A8, I16, D = $0000, DBR = $80. Clobbers A, X.
.proc Input_Update
        .a8
        .i16
@wait:
        lda HVBJOY
        and #$01
        bne @wait

        A16
        lda JOY1L
        bit #PAD_SIGNATURE_MASK
        beq :+
        lda #$0000              ; not a standard controller
:       tax
        eor joy1_held
        sta core_tmp            ; changed bits
        txa
        and core_tmp            ; changed and now down = newly pressed
        sta joy1_pressed
        stx joy1_held

        lda JOY2L
        bit #PAD_SIGNATURE_MASK
        beq :+
        lda #$0000
:       tax
        eor joy2_held
        sta core_tmp
        txa
        and core_tmp
        sta joy2_pressed
        stx joy2_held

        lda joy1_held
        cmp #SOFT_RESET_COMBO
        bne :+
        sta core_soft_reset
:       A8
        rts
.endproc
