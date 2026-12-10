; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Public interface of the hardware core (engine/core) for the game logic layer.
;
; Calling convention: all Core_* routines are called with JSL,
; return with RTL, preserve D, DBR and P, and set up their own D/DBR.
; Arguments are passed in registers as documented per routine.

.ifndef RF_CORE_API_INC
RF_CORE_API_INC = 1

; --- Routines --------------------------------------------------------------

; Mark the frame as complete and wait for the next NMI.
.global Core_WaitFrame

; Queue a VRAM upload for the next V-blank.
;   A (16) = byte count, X (16) = source address (low 16 bits),
;   Y (16) = VRAM word address, core_arg_bank = source bank.
;   Returns carry set if the queue was full (nothing queued).
.global Core_QueueVram

; Same as Core_QueueVram, but the VRAM address advances by 32 words per word
; written: uploads one column of a 32×32 tilemap screen.
.global Core_QueueVramColumn

; Queue a CGRAM upload (A = bytes, X = source, Y = color index, core_arg_bank).
.global Core_QueueCgram

; A = a mark after everything queued so far; Core_QueueSent (A = mark) returns carry
; set once all of it was sent (ask each frame while the mark is recent).
.global Core_QueueMark, Core_QueueSent

; Immediate DMA into WRAM (DMA channel 1, safe while the display is on; the source
; must not be WRAM).
;   A = bytes, X = source address, core_arg_bank = source bank,
;   Y = destination address, core_arg_mode = destination bank ($7E/$7F).
.global Core_CopyToWram

; Fill WRAM with one byte value (DMA channel 1, also during display).
;   A = bytes, X = address of the fill byte, core_arg_bank = its bank,
;   Y = destination address, core_arg_mode = destination bank ($7E/$7F).
.global Core_FillWram

; Unpack RFLZ data into WRAM.
;   X = source address, core_arg_bank = source bank,
;   Y = destination address, core_arg_mode = destination bank ($7E/$7F).
;   Returns A = decoded length.
.global Core_Decompress

; Immediate VRAM upload. Only valid during forced blank.
;   Same arguments as Core_QueueVram; core_arg_mode selects the pattern:
;   0 = words (VMDATAL+H), 1 = low bytes only (VMDATAL, e.g. 2bpp fonts).
.global Core_VramNow

; Immediate CGRAM upload. Only valid during forced blank or V-blank.
;   A (16) = byte count, X (16) = source address, Y (8 used) = CGRAM index,
;   core_arg_bank = source bank.
.global Core_CgramNow

; Sound CPU (protocol in apu_protocol.inc). All return with
; carry set if the APU did not answer in time.
;   Core_ApuBoot:    X (16) = IPL stream address, core_arg_bank = its bank.
;                    Uploads and starts the driver; interrupts must be off.
;   Core_ApuCommand: A (8 used) = command, X = parameters 1 (low) and 2 (high),
;                    Y (8 used) = parameter 3.
;   Core_ApuUpload:  A (16) = byte count, X (16) = source, core_arg_bank = its
;                    bank, Y (16) = ARAM address.
.global Core_Call80, core_far_target   ; far calls from CODE1 into bank $80 (CALL80 in macros.inc)

.global Core_ApuBoot
.global Core_ApuCommand
.global Core_ApuUpload
.globalzp core_apu_ok           ; 8-bit, non-zero once the driver answered

; --- Shared state ------------------------------------------------------------

.globalzp core_frame            ; 16-bit, increments every NMI
.globalzp core_lag_frames       ; 16-bit, NMIs that found the frame unfinished
.global core_time               ; 32-bit, increments every NMI (also lag frames)
.globalzp joy1_held             ; 16-bit, buttons currently held (pad 1)
.globalzp joy1_pressed          ; 16-bit, buttons pressed since last frame
.globalzp joy2_held
.globalzp joy2_pressed
.globalzp core_arg_bank         ; 8-bit argument (source bank)
.globalzp core_arg_mode         ; 8-bit argument (transfer mode)
.globalzp core_perf_last        ; 16-bit, logic time of the last frame (units of 16 master clocks)
.globalzp core_perf_max         ; 16-bit, largest logic time since the last map load
.globalzp core_perf_frame       ; 16-bit, units per frame (22336 NTSC, 26598 PAL)

.global shadow_inidisp          ; 8-bit, copied to INIDISP every V-blank
.global shadow_tm               ; 8-bit, copied to TM every V-blank
.global shadow_mosaic           ; 8-bit, copied to MOSAIC every V-blank
.global shadow_wobjsel, shadow_cgwsel, shadow_hdmaen ; 8-bit, copied to WOBJSEL, CGWSEL, HDMAEN every V-blank
.global shadow_hdma             ; 16-bit: HDMA table of channel 7 (bank $7E, window 1 left/right per line)
.global shadow_ts, shadow_cgadsub ; 8-bit, copied to TS and CGADSUB every V-blank (CGWSEL then adds the sub screen)
.global shadow_bg_scroll        ; 8 x 16-bit: BG1H, BG1V, BG2H, BG2V, ... BG4V

; --- Entry point implemented by the logic layer -------------------------------

.global Logic_Main              ; entered with JML after core init

.endif
