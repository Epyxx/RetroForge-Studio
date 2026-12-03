; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; S-SMP and S-DSP registers (developer manual Book I, Section 3 and Appendix B).
; Assembled with RetroForge's own SPC700 assembler (editor/RetroForge.Asm/Spc700).

; --- S-SMP I/O in page 0 ----------------------------------------------------------------
TEST        = $F0       ; never write (hardware test register)
CONTROL     = $F1       ; bits 0-2 timer enable, 4: clear ports 0/1, 5: clear ports 2/3, 7: IPL ROM
DSPADDR     = $F2
DSPDATA     = $F3
CPUIO0      = $F4       ; read: written by the S-CPU at $2140; write: read by the S-CPU
CPUIO1      = $F5
CPUIO2      = $F6
CPUIO3      = $F7
T0TARGET    = $FA       ; timers 0/1: 8 kHz base, timer 2: 64 kHz
T1TARGET    = $FB
T2TARGET    = $FC
T0OUT       = $FD       ; 4-bit counters, cleared when read
T1OUT       = $FE
T2OUT       = $FF

IPL_ROM     = $FFC0

; --- S-DSP registers (through DSPADDR / DSPDATA) ------------------------------------------
; per voice: register + voice * $10
DSP_VOLL    = $00
DSP_VOLR    = $01
DSP_PITCHL  = $02
DSP_PITCHH  = $03       ; 14-bit pitch, $1000 = the sample's own rate
DSP_SRCN    = $04       ; sample number in the directory
DSP_ADSR1   = $05
DSP_ADSR2   = $06
DSP_GAIN    = $07
DSP_ENVX    = $08
DSP_OUTX    = $09
; global
DSP_MVOLL   = $0C
DSP_MVOLR   = $1C
DSP_EVOLL   = $2C
DSP_EVOLR   = $3C
DSP_KON     = $4C
DSP_KOFF    = $5C
DSP_FLG     = $6C       ; bit 7 soft reset, 6 mute, 5 echo writes off, 0-4 noise clock
DSP_ENDX    = $7C
DSP_EFB     = $0D
DSP_PMON    = $2D
DSP_NON     = $3D
DSP_EON     = $4D
DSP_DIR     = $5D       ; sample directory page
DSP_ESA     = $6D       ; echo buffer page
DSP_EDL     = $7D       ; echo delay: buffer = EDL * 2 KB (4 bytes when 0)
DSP_FIR     = $0F       ; FIR coefficients at $0F, $1F, ... $7F
