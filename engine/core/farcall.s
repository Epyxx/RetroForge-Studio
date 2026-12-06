; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Calls from the second code bank (segment CODE1, ROM bank $81) into bank $80.
; The engine's routines in bank $80 end with RTS, so code in another bank
; cannot JSR them; the macro CALL80 (macros.inc) stores the routine's address
; in core_far_target and calls Core_Call80 with JSL, which calls the routine
; with JSR and returns with RTL. A, X, Y, the carry and the routine's results
; pass through unchanged.

.p816
.smart -

.export Core_Call80, core_far_target

.segment "BSS"
core_far_target: .res 2                 ; routine in bank $80 (read in bank 0 by JMP (a))

.segment "CODE"

.proc Core_Call80
        jsr Jump
        rtl
Jump:   jmp (core_far_target)
.endproc
