; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Register width macros. Each macro switches the CPU state *and* tells ca65
; about it, so code and assembler can never disagree.

.ifndef RF_MACROS_INC
RF_MACROS_INC = 1

.macro A8
        sep #$20
        .a8
.endmacro

.macro A16
        rep #$20
        .a16
.endmacro

.macro I8
        sep #$10
        .i8
.endmacro

.macro I16
        rep #$10
        .i16
.endmacro

.macro AXY8
        sep #$30
        .a8
        .i8
.endmacro

.macro AXY16
        rep #$30
        .a16
        .i16
.endmacro

; Set D to an absolute value (clobbers nothing but D).
.macro SET_DP value
        pea value
        pld
.endmacro

; Set DBR to an 8-bit bank value via the stack (clobbers nothing but DBR).
; 257 * bank = (bank << 8) | bank; written without a leading parenthesis so
; ca65 does not parse it as an indirect operand.
; Call a routine in bank $80 (ending with RTS) from code in another bank
; (engine/core/farcall.s). A must be 16 bits wide; A, X, Y and the carry pass
; through to the routine and back.
.macro CALL80 routine
        .assert .asize = 16, error, "CALL80 needs A16"
        pha
        lda #.loword(routine)
        sta core_far_target
        pla
        jsl Core_Call80
.endmacro

.macro SET_DBR bank
        pea 257 * (bank)
        plb
        plb
.endmacro

.endif
