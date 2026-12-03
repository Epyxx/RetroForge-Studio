; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Interrupt vector table and vector stubs.
;
; The CPU always fetches vectors from bank $00 and runs the handler with
; PBR = $00 (CPU 3-9.11). Bank $00 only runs at 2.68 MHz, so every stub jumps
; into bank $80+ first to get FastROM speed (I 2-24 #15). The stubs are linked
; in bank $80; in LoROM the same ROM bytes are visible at $00:8000-$FFFF.

.p816
.smart -

.include "macros.inc"

.import ResetHandler, NmiHandler, IrqHandler, CrashHandler

.export ResetStub

CRASH_BRK       = 1
CRASH_COP       = 2
CRASH_ABORT     = 3
CRASH_EMULATION = 4

.segment "CODE"

; --- Reset (always starts in emulation mode) ---------------------------------
ResetStub:
        sei
        clc
        xce                     ; native mode (I 2-24 #14)
        jml ResetHandler        ; leave bank $00 (I 2-24 #15)

; --- Native mode stubs ---------------------------------------------------------
NmiStub:
        jml NmiHandler

IrqStub:
        jml IrqHandler

BrkStub:
        rep #$30
        pha
        lda #CRASH_BRK
        jml CrashHandler

CopStub:
        rep #$30
        pha
        lda #CRASH_COP
        jml CrashHandler

AbortStub:
        rep #$30
        pha
        lda #CRASH_ABORT
        jml CrashHandler

; --- Emulation mode stubs (must never fire after reset) ------------------------
EmuInterruptStub:
        clc
        xce
        rep #$30
        pha
        lda #CRASH_EMULATION
        jml CrashHandler

; --- Vector table ($FFE0-$FFFF) -----------------------------------------------
.segment "VECTORS"
        ; native mode
        .word 0, 0                      ; $FFE0 reserved
        .word .loword(CopStub)          ; $FFE4 COP
        .word .loword(BrkStub)          ; $FFE6 BRK
        .word .loword(AbortStub)        ; $FFE8 ABORT
        .word .loword(NmiStub)          ; $FFEA NMI
        .word 0                         ; $FFEC reserved
        .word .loword(IrqStub)          ; $FFEE IRQ
        ; emulation mode
        .word 0, 0                      ; $FFF0 reserved
        .word .loword(EmuInterruptStub) ; $FFF4 COP
        .word 0                         ; $FFF6 reserved
        .word .loword(EmuInterruptStub) ; $FFF8 ABORT
        .word .loword(EmuInterruptStub) ; $FFFA NMI
        .word .loword(ResetStub)        ; $FFFC RESET
        .word .loword(EmuInterruptStub) ; $FFFE IRQ/BRK
