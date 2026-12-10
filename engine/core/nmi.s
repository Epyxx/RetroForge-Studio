; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; NMI (V-blank) and IRQ handlers, frame synchronization.
;
; Interrupts in native mode set PBR = $00 and clear D, but leave M/X, DBR and
; the D register untouched (CPU 3-9.11/9.12). The handler therefore saves all
; registers at full width and sets D and DBR itself.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"

.importzp core_nmi_ready, core_perf_start, core_perf_tmp
.import DmaQueue_Flush, Input_Update

.export NmiHandler, IrqHandler          ; Core_WaitFrame: see core_api.inc

; Busy-wait iterations so the auto-joypad read has started (~18 us after the
; start of V-blank, I 2-13) when the frame had no DMA work to do.
JOYPAD_START_DELAY = 24

.segment "CODE"

.proc NmiHandler
        AXY16
        pha
        phx
        phy
        phb
        phd
        SET_DP $0000
        SET_DBR $80

        A8
        lda RDNMI               ; acknowledge NMI
        lda core_nmi_ready
        beq @lag

        jsr DmaQueue_Flush      ; OAM + queued VRAM/CGRAM uploads
        jsr Ppu_Commit
        stz core_nmi_ready
        bra @input

@lag:
        A16
        inc core_lag_frames
        A8
        ldx #JOYPAD_START_DELAY
:       dex
        bne :-

@input:
        jsr Input_Update
        A16
        inc core_frame
        inc core_time
        bne :+
        inc core_time + 2
:

        AXY16
        pld
        plb
        ply
        plx
        pla
        rti
.endproc

; Copy shadow registers to the PPU. A8, I16, DBR = $80.
.proc Ppu_Commit
        .a8
        .i16
        lda shadow_inidisp
        sta INIDISP
        lda shadow_tm
        sta TM
        lda shadow_mosaic
        sta MOSAIC
        lda shadow_wobjsel
        sta WOBJSEL
        lda shadow_cgadsub      ; CGWSEL: clipping (transitions), no color math where clipped,
        beq :+                  ; the sub screen for translucent OBJs
        lda #$02
:       ora shadow_cgwsel
        pha
        lda shadow_cgwsel
        lsr a
        lsr a
        and #$30
        ora 1, s
        sta CGWSEL
        pla
        lda shadow_ts
        sta TS
        lda shadow_cgadsub
        sta CGADSUB
        lda #$41                ; channel 7: indirect HDMA of two registers, table and lines in bank $7E
        sta DMAP0 + $70
        lda #<WH0               ; window 1 left (WH0), right (WH1)
        sta BBAD0 + $70
        lda #$7E
        sta A1B0 + $70
        sta DASB0 + $70
        ldx shadow_hdma
        stx A1T0L + $70
        lda shadow_hdmaen
        sta HDMAEN
        ; scroll registers are write-twice: low byte, then high byte (I 2-24 #1)
.repeat 8, i
        lda shadow_bg_scroll + i * 2
        sta BG1HOFS + i
        lda shadow_bg_scroll + i * 2 + 1
        sta BG1HOFS + i
.endrepeat
        rts
.endproc

; IRQs are not used yet. Acknowledge and return without touching any state.
.proc IrqHandler
        A16
        pha
        A8
        lda f:TIMEUP            ; long address: DBR is unknown here
        A16
        pla
        rti                     ; restores the interrupted P (incl. M/X)
.endproc

; Mark the frame as complete and wait until the next NMI has run. Measures
; the logic time of the frame (end of the last NMI to this call) with the H/V
; counters: core_perf_last / core_perf_max.
; JSL, clobbers A. Preserves X, Y, D, DBR, P.
.proc Core_WaitFrame
        php
        phd
        SET_DP $0000
        A16
        jsr PerfBeam
        sec
        sbc core_perf_start
        bcs :+
        adc core_perf_frame             ; the beam wrapped into the next frame
:       sta core_perf_last
        cmp core_perf_max
        bcc :+
        sta core_perf_max
:       A8
        lda #$01
        sta core_nmi_ready
        A16
        lda core_frame
@wait:
        wai
        cmp core_frame
        beq @wait
        jsr PerfBeam
        sta core_perf_start
        pld
        plp
        rtl
.endproc

; A (16) = beam position in units of 16 master clocks: line * 85.25 + dot / 4
; (a line is 1364 master clocks, 340 dots). Also sets core_perf_frame.
; Needs WRIO bit 7 = 1 (set at boot). A16, D = 0, any DBR.
.proc PerfBeam
        .a16
        A8
        lda f:STAT78                    ; resets the OPHCT/OPVCT read flip-flops
        sta core_perf_tmp + 2           ; bit 4: PAL
        lda f:SLHV                      ; latch H and V
        lda f:OPHCT
        sta core_perf_tmp
        lda f:OPHCT
        and #$01
        sta core_perf_tmp + 1           ; dot (9 bits)
        lda f:OPVCT
        xba
        lda f:OPVCT
        and #$01
        xba
        A16                             ; A = line (9 bits)
        pha
        lsr a
        lsr a
        sta core_perf_tmp + 4           ; line / 4
        lda core_perf_tmp
        lsr a
        lsr a
        clc
        adc core_perf_tmp + 4
        sta core_perf_tmp + 4           ; + dot / 4
        lda 1, s
        asl a
        asl a
        adc 1, s                        ; line * 5 (no carry: line < 512)
        sta 1, s
        asl a
        asl a
        asl a
        asl a
        adc 1, s                        ; line * 80 + line * 5
        adc core_perf_tmp + 4
        sta core_perf_tmp + 4
        pla
        lda core_perf_tmp + 2
        and #$0010
        beq :+
        lda #26598 - 22336
:       clc
        adc #22336
        sta core_perf_frame
        lda core_perf_tmp + 4
        rts
.endproc
