; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Crash handler for BRK, COP, ABORT and any interrupt in emulation mode.
; Phase 0: shows a solid backdrop color per cause and halts.
; Later phases add a register dump using the debug font.
;
; Entry (from the vector stubs): native mode, A16 = crash code,
; the original A is on the stack.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"

.export CrashHandler, Core_SoftReset
.import ResetHandler

.segment "RODATA"
; BGR555 backdrop color per crash code
CrashColors:
        .word $0000             ; 0 unused
        .word $001F             ; 1 BRK       red
        .word $7C1F             ; 2 COP       magenta
        .word $029F             ; 3 ABORT     orange
        .word $7FE0             ; 4 emulation cyan
CRASH_CODE_COUNT = (* - CrashColors) / 2

.segment "CODE"

.proc CrashHandler
        sei
        AXY16
        SET_DP $0000
        SET_DBR $80
        cmp #CRASH_CODE_COUNT
        bcc :+
        lda #0
:       asl a
        tax

        A8
        lda #$8F
        sta INIDISP             ; forced blank
        stz NMITIMEN
        stz HDMAEN
        stz TM                  ; backdrop only
        stz CGADD
        lda CrashColors, x
        sta CGDATA
        lda CrashColors + 1, x
        sta CGDATA
        lda #$0F
        sta INIDISP
@halt:
        bra @halt
.endproc

; Restart the game (soft reset). JML from any bank, any register state.
.proc Core_SoftReset
        sei
        A8
        lda #$8F
        sta f:INIDISP
        lda #$00
        sta f:NMITIMEN
        jml ResetHandler
.endproc
