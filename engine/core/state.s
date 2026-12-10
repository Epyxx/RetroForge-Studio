; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Core variables (direct page and low WRAM) and their initialization.
; WRAM is already zeroed by the reset code; only non-zero defaults are set here.

.p816
.smart -

.include "macros.inc"

.exportzp core_frame, core_lag_frames, core_nmi_ready, core_tmp
.exportzp core_dma_budget, core_soft_reset
.exportzp core_arg_bank, core_arg_mode
.exportzp core_perf_last, core_perf_max, core_perf_frame, core_perf_start, core_perf_tmp
.exportzp joy1_held, joy1_pressed, joy2_held, joy2_pressed
.export shadow_inidisp, shadow_tm, shadow_mosaic, shadow_bg_scroll, core_time
.export shadow_wobjsel, shadow_cgwsel, shadow_hdmaen, shadow_hdma, shadow_ts, shadow_cgadsub
.export oam_buffer
.export Core_InitState

OAM_SPRITES     = 128
OAM_LOW_SIZE    = OAM_SPRITES * 4
OAM_HIGH_SIZE   = OAM_SPRITES / 4
OAM_SIZE        = OAM_LOW_SIZE + OAM_HIGH_SIZE
OAM_HIDDEN_Y    = 240

.segment "ZEROPAGE"
core_frame:         .res 2      ; increments every NMI
core_lag_frames:    .res 2      ; NMIs that found the frame unfinished
core_nmi_ready:     .res 1      ; set by Core_WaitFrame, cleared by NMI
core_soft_reset:    .res 2      ; non-zero: soft reset combination detected
core_dma_budget:    .res 2      ; remaining DMA bytes in the current V-blank
core_tmp:           .res 4      ; scratch, NMI/core only
core_arg_bank:      .res 1      ; argument: source bank
core_arg_mode:      .res 1      ; argument: transfer mode
joy1_held:          .res 2
joy1_pressed:       .res 2
joy2_held:          .res 2
joy2_pressed:       .res 2
; logic time per frame, measured with the H/V counters in Core_WaitFrame
; (units of 16 master clocks: one scanline = 85.25 units)
core_perf_last:     .res 2      ; last frame: from the end of the NMI to Core_WaitFrame
core_perf_max:      .res 2      ; largest value since the last reset (map load)
core_perf_frame:    .res 2      ; units per frame: 22336 (NTSC) or 26598 (PAL)
core_perf_start:    .res 2      ; beam position when the logic started
core_perf_tmp:      .res 6

.segment "BSS"
core_time:          .res 4      ; 32-bit, increments every NMI (play time)
shadow_inidisp:     .res 1      ; INIDISP, applied every V-blank
shadow_tm:          .res 1      ; TM, applied every V-blank
shadow_mosaic:      .res 1      ; MOSAIC, applied every V-blank
shadow_wobjsel:     .res 1      ; WOBJSEL, applied every V-blank (the color window: transitions)
shadow_cgwsel:      .res 1      ; CGWSEL, applied every V-blank (black outside the window)
shadow_hdmaen:      .res 1      ; HDMAEN, applied every V-blank (channel 7: window 1 per line)
shadow_hdma:        .res 2      ; HDMA table of channel 7 (bank $7E), applied every V-blank
shadow_ts:          .res 1      ; TS, applied every V-blank (the sub screen of translucent OBJs)
shadow_cgadsub:     .res 1      ; CGADSUB, applied every V-blank (non-zero: CGWSEL adds the sub screen)
shadow_bg_scroll:   .res 16     ; BG1H, BG1V, BG2H, BG2V, BG3H, BG3V, BG4H, BG4V

.segment "OAMBUF"
oam_buffer:         .res OAM_SIZE

.segment "CODE"

; Called once from ResetHandler (JSL). A8, I16, D = $0000, DBR = $80.
.proc Core_InitState
        .a8
        .i16
        lda #$80
        sta shadow_inidisp      ; stay in forced blank until the logic enables it

        ; hide all sprites in the shadow OAM
        ldx #0
        lda #OAM_HIDDEN_Y
@hide:
        sta oam_buffer + 1, x
        inx
        inx
        inx
        inx
        cpx #OAM_LOW_SIZE
        bne @hide
        rtl
.endproc
