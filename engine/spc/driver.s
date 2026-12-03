; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; RetroForge sound driver for the SPC700.
; Assembled with RetroForge's SPC700 assembler; the build uploads it with the
; IPL ROM protocol, then the sample directory, the instrument table and the
; samples through the driver's own upload command.
;
; ARAM: $0000-$00EF variables, $00F0-$00FF I/O, $0100-$01FF stack, $0200 driver;
; then, as the build's ARAM planner places them (see Layout below): sample
; directory (on a page), instrument table, samples, song, sound effects, free
; space, echo buffer, IPL ROM ($FFC0).
;
; DSP start (sound cautions): soft reset + mute first, all voices
; keyed off, echo off (FLG echo writes disabled AND echo volume 0), then reset
; and mute are released.

        .include "spc.inc"
        .include "../include/apu_protocol.inc"

DRIVER_VERSION  = 2

; --- direct page ---------------------------------------------------------------
last            = $00           ; port 0 value handled last
ptr             = $02           ; upload address (word)
count           = $04           ; upload bytes left (word)

        .org $0200
Start:
        clrp
        mov x, #$FF
        mov sp, x
        mov a, #0
        mov x, a
@clear: mov (x)+, a             ; variables $00-$EF
        cmp x, #$F0
        bne @clear
        mov CONTROL, #$B0       ; IPL ROM stays readable, timers off, input ports cleared
        call DspInit
        mov CPUIO2, #0
        mov CPUIO3, #0
        mov CPUIO1, #APU_READY1
        mov CPUIO0, #APU_READY0

Main:
        mov a, CPUIO0
        cmp a, last
        beq Main
        mov last, a
        and a, #$7F
        cmp a, #APU_COMMANDS
        bcs Ack                 ; unknown command: only answer
        asl a
        mov x, a
        jmp [!Commands+x]

Ack:
        mov CPUIO0, last
        bra Main

Commands:
        .word Ack, CmdPing, CmdTone, CmdKeyOff, CmdAddress, CmdUpload, CmdIpl

CmdPing:
        mov CPUIO1, #DRIVER_VERSION
        bra Ack

; Voice 0: pitch CPUIO1/CPUIO2, sample CPUIO3, volume $7F, ADSR attack at once.
CmdTone:
        mov DSPADDR, #DSP_KOFF
        mov DSPDATA, #0
        mov DSPADDR, #DSP_VOLL
        mov DSPDATA, #$7F
        mov DSPADDR, #DSP_VOLR
        mov DSPDATA, #$7F
        mov DSPADDR, #DSP_PITCHL
        mov DSPDATA, CPUIO1
        mov DSPADDR, #DSP_PITCHH
        mov DSPDATA, CPUIO2
        mov DSPADDR, #DSP_SRCN
        mov DSPDATA, CPUIO3
        mov DSPADDR, #DSP_ADSR1
        mov DSPDATA, #$8F       ; ADSR on, decay rate 0, attack rate 15
        mov DSPADDR, #DSP_ADSR2
        mov DSPDATA, #$E0       ; sustain level 7, sustain rate 0 (held)
        mov y, #16              ; KOFF -> KON at least 2 Ts (62.5 us) apart
@wait:  dbnz y, @wait
        mov DSPADDR, #DSP_KON
        mov DSPDATA, #$01
        bra Ack

CmdKeyOff:
        mov DSPADDR, #DSP_KOFF
        mov DSPDATA, #$01
        bra Ack

CmdAddress:
        mov ptr, CPUIO1
        mov ptr+1, CPUIO2
        bra Ack

; CPUIO1/2 = byte count; then 3 bytes per step until the count is reached.
; Y runs through the page at ptr; ptr+1 advances when it wraps.
CmdUpload:
        mov count, CPUIO1
        mov count+1, CPUIO2
        mov CPUIO0, last
        mov y, #0
@step:  mov a, count+1
        bne @full               ; 256 or more left
        mov a, count
        beq @done
        cmp a, #3
        bcc @tail
@full:  call Poll
        mov a, CPUIO1
        call Put
        mov a, CPUIO2
        call Put
        mov a, CPUIO3
        call Put
        mov CPUIO0, last
        setc
        mov a, count
        sbc a, #3
        mov count, a
        mov a, count+1
        sbc a, #0
        mov count+1, a
        bra @step
@tail:  call Poll               ; 1 or 2 bytes
        mov a, CPUIO1
        call Put
        mov a, count
        cmp a, #2
        bne @last
        mov a, CPUIO2
        call Put
@last:  mov CPUIO0, last
@done:  jmp !Main

; Wait for the next step (port 0 changes).
Poll:   mov a, CPUIO0
        cmp a, last
        beq Poll
        mov last, a
        ret

; Store A at ptr + Y and advance.
Put:    mov [ptr]+y, a
        inc y
        bne @same
        inc ptr+1
@same:  ret

CmdIpl:
        mov CPUIO0, last
        jmp !IPL_ROM

DspInit:
        mov DSPADDR, #DSP_FLG
        mov DSPDATA, #$E0       ; soft reset, mute, echo writes off
        mov DSPADDR, #DSP_KOFF
        mov DSPDATA, #$FF
        mov y, #0               ; voice registers $x0-$x7 = 0
@voice: mov a, y
        and a, #$0F
        cmp a, #8
        bcs @next
        mov DSPADDR, y
        mov DSPDATA, #0
@next:  inc y
        bpl @voice
        mov x, #0
@regs:  mov a, !DspTable+x
        mov DSPADDR, a
        inc x
        mov a, !DspTable+x
        mov DSPDATA, a
        inc x
        cmp x, #DspTableEnd - DspTable
        bne @regs
        mov DSPADDR, #DSP_DIR
        mov a, !LayoutDir
        mov DSPDATA, a
        mov DSPADDR, #DSP_ESA
        mov a, !LayoutEcho
        mov DSPDATA, a
        mov DSPADDR, #DSP_KOFF
        mov DSPDATA, #0
        mov DSPADDR, #DSP_FLG
        mov DSPDATA, #$20       ; reset and mute off, echo writes stay off
        ret

DspTable:
        .byte DSP_MVOLL, $60, DSP_MVOLR, $60
        .byte DSP_EVOLL, 0, DSP_EVOLR, 0, DSP_EFB, 0, DSP_EON, 0
        .byte DSP_PMON, 0, DSP_NON, 0
        .byte DSP_EDL, 0
        .byte $0F, $7F, $1F, 0, $2F, 0, $3F, 0, $4F, 0, $5F, 0, $6F, 0, $7F, 0
DspTableEnd:

; Filled in by the build (AudioCompiler.LayoutSymbols, from the ARAM plan).
Layout:
LayoutDir:              .byte 0         ; sample directory page (DSP DIR)
LayoutEcho:             .byte $FF       ; echo buffer page (DSP ESA)
LayoutEchoDelay:        .byte 0         ; echo delay reserved for it (EDL)
LayoutInstruments:      .word 0         ; instrument table, 8 bytes per instrument
LayoutSongs:            .word 0         ; song data
LayoutEffects:          .word 0         ; sound effect data

DriverEnd:
