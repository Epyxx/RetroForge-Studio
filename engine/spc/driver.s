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
;
; Sequencer: timer 0 counts every 2 ms; each step adds the song's tempo value to
; a 16-bit counter and every carry plays one tick. Per tick each of the six
; tracks (voices 0-5) counts down its key-off and its wait and then reads
; commands up to the next note or rest (format: SequenceCompiler.cs). Key-offs
; of a tick are written first, then key-ons, 2 Ts apart (sound cautions). The
; arithmetic is mirrored in DriverModel.cs.
;
; Sound effects play on voices 6 and 7 (tracks 6 and 7), each with its own tempo
; counter. A new effect takes a free effect voice, else the one with the lower
; priority if that is not higher than its own. Music fades by scaling the volumes
; of voices 0-5.

        .include "spc.inc"
        .include "../include/apu_protocol.inc"

DRIVER_VERSION  = 5
SONG_VERSION    = 1
TRACKS          = 6             ; music tracks (voices 0-5)
ALL_TRACKS      = 8             ; plus the two effect tracks (voices 6-7)
TIMER_DIVIDER   = 16            ; 8 kHz / 16 = 500 Hz
ECHO_STEPS      = 121           ; 240 ms in 2 ms steps, plus one: the first step may come at once
FL_ACTIVE       = $01           ; track flags
FL_SLUR         = $02           ; the next note is held into the one after it
FL_LEGATO       = $04           ; the current note continues the previous one

; --- direct page ---------------------------------------------------------------
last            = $00           ; port 0 value handled last
ptr             = $02           ; upload address (word)
count           = $04           ; upload bytes left (word)
rp              = $06           ; sequence read pointer (word)
tmp             = $08           ; scratch, 4 bytes
playing         = $0C           ; non-zero while a song plays
tempo           = $0D           ; tempo value (word)
tacc            = $0F           ; tempo counter (word)
tick            = $11           ; ticks since the song started (word)
kon             = $13           ; voices to key on in this tick
kof             = $14           ; voices to key off in this tick
eon             = $15           ; echo voices
flg             = $16           ; copy of the FLG register
echowait        = $17           ; timer steps until echo writes start (word)
steps           = $19           ; timer steps still to handle
track           = $1A           ; current track 0-5
bit             = $1B           ; its voice bit
vbase           = $1C           ; its voice register base (track * $10)
inst            = $1D           ; instrument table entry of the note (word)
pitch           = $1F           ; pitch of the note (word)
instbase        = $21           ; instrument table (word)
key             = $23           ; MIDI note of the note
evoll           = $24           ; echo volume after the echo wait
evolr           = $25
; per-track values, ALL_TRACKS bytes each, indexed by X = track
T_PTRL          = $30           ; read position
T_PTRH          = $38
T_WAITL         = $40           ; ticks until the next command
T_WAITH         = $48
T_OFFL          = $50           ; ticks until key-off (0 = none)
T_OFFH          = $58
T_DURL          = $60           ; current length
T_DURH          = $68
T_INST          = $70
T_VOL           = $78
T_PAN           = $80
T_GATE          = $88
T_FLAGS         = $90
T_LSP           = $98           ; loop depth 0-4
T_VL            = $A0           ; volume of the last attack (left, right), for fades
T_VR            = $A8
; effect voices 6 and 7 (index = track - 6)
E_PRIO          = $B0           ; priority of the playing effect
E_TEMPOL        = $B2           ; tempo value
E_TEMPOH        = $B4
E_ACCL          = $B6           ; tempo counter
E_ACCH          = $B8
fade            = $BA           ; music volume while fading, high byte = factor (word)
fadespeed       = $BC           ; subtracted every 2 ms (word)
fading          = $BE           ; non-zero while the music fades out
eprio           = $BF           ; priority of the effect being started

        .org $0200
Start:
        clrp
        mov x, #$FF
        mov sp, x
        call Init
        mov CPUIO2, #0
        mov CPUIO3, #0
        mov CPUIO1, #APU_READY1
        mov CPUIO0, #APU_READY0

Main:
        mov a, T0OUT            ; timer 0 steps since the last read (reading clears it)
        beq @commands
        mov steps, a
@step:  call TimerStep
        dbnz steps, @step
@commands:
        mov a, CPUIO0           ; read twice: a port read while the S-CPU writes the port
        cmp a, CPUIO0           ; can return a wrong value on the console
        bne Main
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
        jmp !Main

Commands:
        .word Ack, CmdPing, CmdTone, CmdKeyOff, CmdAddress, CmdUpload, CmdIpl, CmdPlay, CmdStop
        .word CmdSfx, CmdFade

CmdPing:
        mov CPUIO1, #DRIVER_VERSION
        jmp !Ack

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
        jmp !Ack

CmdKeyOff:
        mov DSPADDR, #DSP_KOFF
        mov DSPDATA, #$01
        jmp !Ack

CmdAddress:
        mov ptr, CPUIO1
        mov ptr+1, CPUIO2
        jmp !Ack

; CPUIO1/2 = byte count; then 3 bytes per step until the count is reached.
; Y runs through the page at ptr; ptr+1 advances when it wraps. The loop is unrolled
; (about 90 cycles per step): the S-CPU waits for every step. A step is the expected
; port 0 value (the previous one + 1), not just a change: a port read while the S-CPU
; writes the port can return a wrong value on the console, never the expected one.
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
@full:  mov a, last             ; wait for the next step
        inc a
@poll:  cmp a, CPUIO0
        bne @poll
        mov last, a
        mov a, CPUIO1
        mov [ptr]+y, a
        inc y
        bne @b2
        inc ptr+1
@b2:    mov a, CPUIO2
        mov [ptr]+y, a
        inc y
        bne @b3
        inc ptr+1
@b3:    mov a, CPUIO3
        mov [ptr]+y, a
        inc y
        bne @ack
        inc ptr+1
@ack:   mov CPUIO0, last
        mov a, count
        setc
        sbc a, #3
        mov count, a
        bcs @step
        dec count+1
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

; Wait for the next step (port 0 = the previous value + 1).
Poll:   mov a, last
        inc a
@wait:  cmp a, CPUIO0
        bne @wait
        mov last, a
        ret

; Store A at ptr + Y and advance.
Put:    mov [ptr]+y, a
        inc y
        bne @same
        inc ptr+1
@same:  ret

CmdIpl:
        mov DSPADDR, #DSP_FLG
        mov DSPDATA, #$E0       ; silent while the IPL ROM receives the new data
        mov CPUIO0, last
        jmp !IPL_ROM

; --- song start and stop ----------------------------------------------------------

; Start the song at LayoutSongs (uploaded before). Its first tick plays at once.
; Entry point of exported SPC files: everything is in place, no S-CPU talks to the
; driver; the song plays at once (the input ports read 0 = no command).
SpcStart:
        clrp
        mov x, #$FF
        mov sp, x
        call Init
        call PlaySong
        jmp !Main

; Variables, DSP and timer 0.
Init:
        mov a, #0
        mov x, a
@clear: mov (x)+, a             ; variables $00-$EF
        cmp x, #$F0
        bne @clear
        mov CONTROL, #$B0       ; IPL ROM stays readable, timers off, input ports cleared
        call DspInit
        mov flg, #$20
        mov T0TARGET, #TIMER_DIVIDER
        mov CONTROL, #$81       ; timer 0 on (the ports stay as they are)
        ret

CmdPlay:
        mov CPUIO0, last        ; answer first: the song start (echo set-up, first tick) takes
        call PlaySong           ; milliseconds the S-CPU need not wait for
        jmp !Main

PlaySong:
        call StopSong
        mov a, !LayoutSongs
        mov rp, a
        mov a, !LayoutSongs+1
        mov rp+1, a
        mov y, #0
        mov a, [rp]+y
        cmp a, #SONG_VERSION
        beq @ok
        ret                     ; not a song of this format: stay silent
@ok:    mov a, !LayoutInstruments
        mov instbase, a
        mov a, !LayoutInstruments+1
        mov instbase+1, a
        mov y, #1
        mov a, [rp]+y
        mov tempo, a
        inc y
        mov a, [rp]+y
        mov tempo+1, a
        call EchoSetup
        mov x, #0
        mov y, #15              ; track addresses in the header
@track: mov a, [rp]+y
        mov T_PTRL+x, a
        inc y
        mov a, [rp]+y
        mov T_PTRH+x, a
        inc y
        or a, T_PTRL+x
        beq @unused
        mov a, #FL_ACTIVE
@unused:
        mov T_FLAGS+x, a
        call ResetTrack
        inc x
        cmp x, #TRACKS
        bne @track
        mov tacc, #0
        mov tacc+1, #0
        mov tick, #0
        mov tick+1, #0
        mov playing, #1
        jmp !Tick               ; the first tick plays at once

; Defaults of track X before its first command (keeps the read position and the flags).
ResetTrack:
        mov a, #1
        mov T_WAITL+x, a
        mov a, #48
        mov T_DURL+x, a
        mov a, #0
        mov T_WAITH+x, a
        mov T_OFFL+x, a
        mov T_OFFH+x, a
        mov T_DURH+x, a
        mov T_INST+x, a
        mov T_LSP+x, a
        mov a, #100             ; DriverModel.DefaultVolume
        mov T_VOL+x, a
        mov a, #64
        mov T_PAN+x, a
        mov a, #8
        mov T_GATE+x, a
        ret

CmdStop:
        call StopSong
        jmp !Ack

; CPUIO1/2 = fade speed: the music volume falls by this much (of $FF00) every 2 ms,
; then the song stops.
CmdFade:
        mov a, playing
        beq @done
        mov fadespeed, CPUIO1
        mov fadespeed+1, CPUIO2
        mov a, fading
        bne @done
        mov fade, #$00
        mov fade+1, #$FF
        mov fading, #1
@done:  jmp !Ack

; CPUIO1 = effect number. LayoutEffects: count, then one address per effect; an effect
; starts with priority, tempo value (word) and the addresses of its 1 or 2 tracks.
CmdSfx:
        mov a, !LayoutEffects
        mov rp, a
        mov a, !LayoutEffects+1
        mov rp+1, a
        mov a, CPUIO1
        mov tmp, a
SfxNumber:                      ; tests watch this point (tmp = the effect number)
        mov y, #0
        cmp a, [rp]+y
        bcc @known
        jmp !Ack                ; no such effect
@known: asl a
        inc a
        mov y, a
        mov a, [rp]+y
        mov tmp+2, a
        inc y
        mov a, [rp]+y
        mov rp+1, a
        mov rp, tmp+2           ; rp = the effect
        mov y, #0
        mov a, [rp]+y
        mov eprio, a
        mov y, #5
        mov a, [rp]+y
        inc y
        or a, [rp]+y
        beq @one
        ; two tracks: both effect voices must be free or play nothing more important
        mov x, #6
        call Available
        bcs @done
        mov x, #7
        call Available
        bcs @done
        mov x, #6
        mov y, #3
        call StartEffect
        mov x, #7
        mov y, #5
        call StartEffect
        jmp !Ack
@one:   mov x, #6
        mov a, T_FLAGS+6
        and a, #FL_ACTIVE
        beq @start
        mov x, #7
        mov a, T_FLAGS+7
        and a, #FL_ACTIVE
        beq @start
        mov x, #6               ; both busy: the one with the lower priority
        mov a, E_PRIO
        cmp a, E_PRIO+1
        bcc @lower
        beq @lower
        mov x, #7
@lower: call Available
        bcs @done
@start: mov y, #3
        call StartEffect
@done:  jmp !Ack

; Carry clear if effect voice X is free or plays nothing more important than eprio.
Available:
        mov a, T_FLAGS+x
        and a, #FL_ACTIVE
        beq @yes
        mov a, eprio
        cmp a, E_PRIO-6+x       ; carry set: new priority >= playing one
        bcc @no
@yes:   clrc
        ret
@no:    setc
        ret

; Start the effect track whose address is at rp+Y on voice X (6 or 7) and play its first tick.
StartEffect:
        mov a, [rp]+y
        mov T_PTRL+x, a
        inc y
        mov a, [rp]+y
        mov T_PTRH+x, a
        mov a, #FL_ACTIVE
        mov T_FLAGS+x, a
        call ResetTrack
        mov a, eprio
        mov E_PRIO-6+x, a
        mov y, #1
        mov a, [rp]+y
        mov E_TEMPOL-6+x, a
        inc y
        mov a, [rp]+y
        mov E_TEMPOH-6+x, a
        mov a, #0
        mov E_ACCL-6+x, a
        mov E_ACCH-6+x, a
        movw ya, rp             ; EffectTick reads with rp
        push a
        push y
        call EffectTick
        pop y
        pop a
        movw rp, ya
        ret

StopSong:
        mov playing, #0
        mov fading, #0
        mov x, #0
        mov a, #0
@tracks:
        mov T_FLAGS+x, a
        inc x
        cmp x, #TRACKS
        bne @tracks
        mov DSPADDR, #DSP_KOFF
        mov DSPDATA, #$3F       ; voices 6 and 7 are kept for sound effects
        call Wait2Ts
        mov DSPADDR, #DSP_KOFF
        mov DSPDATA, #0
        mov echowait, #0
        mov echowait+1, #0
        ; echo off: writes off and echo volume 0
        or flg, #$20
        mov DSPADDR, #DSP_FLG
        mov DSPDATA, flg
        mov DSPADDR, #DSP_EVOLL
        mov DSPDATA, #0
        mov DSPADDR, #DSP_EVOLR
        mov DSPDATA, #0
        mov eon, #0
        mov DSPADDR, #DSP_EON
        mov DSPDATA, #0
        ret

; Echo registers from the song header at rp. The DSP takes a new EDL only when its echo
; position reaches the end of the old buffer: up to 240 ms later (EDL 15; after power-on
; EDL can hold any value). Echo writes start only then, the echo volume is set last.
EchoSetup:
        mov y, #3
        mov a, [rp]+y
        mov DSPADDR, #DSP_EDL
        mov DSPDATA, a
        mov tmp, a
        mov a, !LayoutEcho
        mov DSPADDR, #DSP_ESA
        mov DSPDATA, a
        inc y
        mov a, [rp]+y
        mov DSPADDR, #DSP_EFB
        mov DSPDATA, a
        inc y
        mov a, [rp]+y
        mov evoll, a
        inc y
        mov a, [rp]+y
        mov evolr, a
        inc y
        mov x, #DSP_FIR
@fir:   mov a, [rp]+y
        mov DSPADDR, x
        mov DSPDATA, a
        inc y
        mov a, x
        clrc
        adc a, #$10
        mov x, a
        cmp x, #DSP_FIR + $80
        bne @fir
        mov a, tmp
        beq @done               ; no echo: writes stay off
        mov echowait, #ECHO_STEPS
        mov echowait+1, #0
@done:  ret

EchoStart:
        and flg, #$DF           ; echo writes on
        mov DSPADDR, #DSP_FLG
        mov DSPDATA, flg
        mov DSPADDR, #DSP_EVOLL
        mov DSPDATA, evoll
        mov DSPADDR, #DSP_EVOLR
        mov DSPDATA, evolr
        ret

; At least 2 Ts (64 SPC700 cycles) between key-off and key-on writes.
Wait2Ts:
        mov y, #16
@w:     dbnz y, @w
        ret

; --- timer and ticks ---------------------------------------------------------------

TimerStep:
        mov a, echowait
        or a, echowait+1
        beq @tempo
        decw echowait
        bne @tempo
        call EchoStart
@tempo: mov a, fading
        beq @music
        setc
        mov a, fade
        sbc a, fadespeed
        mov fade, a
        mov a, fade+1
        sbc a, fadespeed+1
        mov fade+1, a
        bcc @faded
        bne @scale
@faded: call StopSong           ; faded out
        bra @effects
@scale: call FadeVolumes
@music: mov a, playing
        beq @effects
        clrc
        mov a, tacc
        adc a, tempo
        mov tacc, a
        mov a, tacc+1
        adc a, tempo+1
        mov tacc+1, a
        bcc @effects
        call Tick
@effects:
        mov x, #6
        call EffectStep
        mov x, #7
        ; fall through

; Tempo counter of effect track X; plays a tick on each carry.
EffectStep:
        mov a, T_FLAGS+x
        and a, #FL_ACTIVE
        beq @done
        clrc
        mov a, E_ACCL-6+x
        adc a, E_TEMPOL-6+x
        mov E_ACCL-6+x, a
        mov a, E_ACCH-6+x
        adc a, E_TEMPOH-6+x
        mov E_ACCH-6+x, a
        bcc @done
        call EffectTick
@done:  ret

; One tick of effect track X (6 or 7).
EffectTick:
        mov kon, #0
        mov kof, #0
        mov track, x
        mov a, x
        xcn a
        mov vbase, a
        mov a, #$40
        cmp x, #7
        bne @bit
        mov a, #$80
@bit:   mov bit, a
        call TrackTick
        call WriteKeys
EffectDone:                     ; tests watch this point (kon, voices 6 and 7)
        ret

; Music volumes of voices 0-5 scaled by the fade factor.
FadeVolumes:
        mov x, #0
@voice: mov a, T_FLAGS+x
        and a, #FL_ACTIVE
        beq @next
        mov a, x
        xcn a
        mov DSPADDR, a          ; DSP_VOLL of the voice
        mov a, T_VL+x
        mov y, fade+1
        mul ya
        mov DSPDATA, y
        inc DSPADDR             ; DSP_VOLR
        mov a, T_VR+x
        mov y, fade+1
        mul ya
        mov DSPDATA, y
@next:  inc x
        cmp x, #TRACKS
        bne @voice
        ret

Tick:
        mov kon, #0
        mov kof, #0
        mov x, #0
        mov bit, #1
@track: mov track, x
        mov a, x
        xcn a
        mov vbase, a
        call TrackTick
        mov x, track
        asl bit
        inc x
        cmp x, #TRACKS
        bne @track
        call WriteKeys
TickDone:                       ; tests watch this point (tick, kon, kof, DSP registers)
        incw tick
        ret

; Key-offs of the tick, then its key-ons, 2 Ts apart (sound cautions).
WriteKeys:
        mov a, kof
        beq @on
        mov DSPADDR, #DSP_KOFF
        mov DSPDATA, a
        call Wait2Ts
        mov DSPADDR, #DSP_KOFF
        mov DSPDATA, #0
@on:    mov a, kon
        beq @done
        call Wait2Ts
        mov DSPADDR, #DSP_KON
        mov DSPDATA, kon
@done:  ret

; One tick of track X (= track).
TrackTick:
        mov a, T_FLAGS+x
        and a, #FL_ACTIVE
        bne @active
        ret
@active:
        mov a, T_OFFL+x         ; key-off countdown, 0 = none
        or a, T_OFFH+x
        beq @wait
        mov a, T_OFFL+x
        bne @offlo
        dec T_OFFH+x
@offlo: dec T_OFFL+x
        mov a, T_OFFL+x
        or a, T_OFFH+x
        bne @wait
        or kof, bit
@wait:  mov a, T_WAITL+x
        bne @waitlo
        dec T_WAITH+x
@waitlo:
        dec T_WAITL+x
        mov a, T_WAITL+x
        or a, T_WAITH+x
        beq @read
        ret
@read:  mov a, T_PTRL+x
        mov rp, a
        mov a, T_PTRH+x
        mov rp+1, a
        ; fall through

; Read commands up to the next note or rest.
NextCommand:
        call Fetch
        bne @notend
        jmp !TrackEnd
@notend:
        bmi @high
        mov x, track            ; $01-$7F: length
        mov T_DURL+x, a
        mov a, #0
        mov T_DURH+x, a
        bra NextCommand
@high:  cmp a, #$E0
        bcs @command
        jmp !NoteEvent
@command:
        bne @notrest
        jmp !RestEvent
@notrest:
        sbc a, #$E1             ; carry is set: A >= $E1
        cmp a, #(SeqCommandsEnd - SeqCommands) / 2
        bcc @known
        jmp !TrackEnd           ; unknown byte: stop the track
@known: asl a
        mov x, a
        jmp [!SeqCommands+x]

SeqCommands:
        .word SeqLength, SeqInstrument, SeqVolume, SeqPan, SeqGate, SeqSlur, SeqTempo
        .word SeqLoop, SeqLoopEnd, SeqLoopBreak, SeqEchoOn, SeqEchoOff, SeqJump
SeqCommandsEnd:

; A = next byte at rp, rp advances; N and Z follow the byte. X is kept.
Fetch:  mov y, #0
        mov a, [rp]+y
        incw rp
        mov y, a
        ret

SeqLength:
        mov x, track
        call Fetch
        mov T_DURL+x, a
        call Fetch
        mov T_DURH+x, a
        jmp !NextCommand

SeqInstrument:
        mov x, track
        call Fetch
        mov T_INST+x, a
        jmp !NextCommand

SeqVolume:
        mov x, track
        call Fetch
        mov T_VOL+x, a
        jmp !NextCommand

SeqPan:
        mov x, track
        call Fetch
        mov T_PAN+x, a
        jmp !NextCommand

SeqGate:
        mov x, track
        call Fetch
        mov T_GATE+x, a
        jmp !NextCommand

SeqSlur:
        mov x, track
        mov a, T_FLAGS+x
        or a, #FL_SLUR
        mov T_FLAGS+x, a
        jmp !NextCommand

SeqTempo:
        mov x, track
        cmp x, #TRACKS
        bcs @effect
        call Fetch
        mov tempo, a
        call Fetch
        mov tempo+1, a
        jmp !NextCommand
@effect:
        call Fetch              ; an effect's own tempo
        mov E_TEMPOL-6+x, a
        call Fetch
        mov E_TEMPOH-6+x, a
        jmp !NextCommand

; Loop stacks: LoopAddrL/H and LoopCount at track * 4 + depth.
LoopIndex:                      ; Y = track * 4 + depth (X = track)
        mov a, track
        asl a
        asl a
        clrc
        adc a, T_LSP+x
        mov y, a
        ret

SeqLoop:
        mov x, track
        call Fetch              ; passes
        mov tmp, a
        mov a, T_LSP+x
        cmp a, #4
        bcc @room
        jmp !TrackEnd           ; nested too deep (the compiler prevents this)
@room:  call LoopIndex
        mov a, tmp
        mov !LoopCount+y, a
        mov a, rp
        mov !LoopAddrL+y, a
        mov a, rp+1
        mov !LoopAddrH+y, a
        inc T_LSP+x
        jmp !NextCommand

SeqLoopEnd:
        mov x, track
        dec T_LSP+x
        call LoopIndex          ; the innermost loop
        mov a, !LoopCount+y
        dec a
        beq @done
        mov !LoopCount+y, a
        mov a, !LoopAddrL+y
        mov rp, a
        mov a, !LoopAddrH+y
        mov rp+1, a
        inc T_LSP+x             ; still open
@done:  jmp !NextCommand

SeqLoopBreak:
        mov x, track
        call Fetch
        mov tmp, a
        call Fetch
        mov tmp+1, a
        dec T_LSP+x
        call LoopIndex
        mov a, !LoopCount+y
        cmp a, #1
        beq @leave
        inc T_LSP+x             ; not the last pass: go on in the loop
        jmp !NextCommand
@leave: mov a, tmp
        mov rp, a
        mov a, tmp+1
        mov rp+1, a
        jmp !NextCommand

SeqEchoOn:
        or eon, bit
        bra WriteEon

SeqEchoOff:
        mov a, bit
        eor a, #$FF
        and a, eon
        mov eon, a
WriteEon:
        mov DSPADDR, #DSP_EON
        mov DSPDATA, eon
        jmp !NextCommand

SeqJump:
        call Fetch
        mov tmp, a
        call Fetch
        mov rp+1, a
        mov rp, tmp
        jmp !NextCommand

TrackEnd:
        mov x, track
        mov a, #0
        mov T_FLAGS+x, a
        or kof, bit             ; a held note ends with the track
        cmp x, #TRACKS
        bcc @done
        mov E_PRIO-6+x, a       ; an effect voice is free again
@done:  ret

RestEvent:
        mov x, track
        mov a, T_FLAGS+x
        and a, #FL_ACTIVE       ; a rest ends a slur
        mov T_FLAGS+x, a
        jmp !Wait

; A = note byte ($80-$DF).
NoteEvent:
        setc
        sbc a, #$74             ; MIDI note = byte - $80 + 12
        mov key, a
        mov x, track
        mov a, T_INST+x
        mov y, #8
        mul ya
        addw ya, instbase
        movw inst, ya
        call CalcPitch
        mov a, #DSP_PITCHL
        mov y, pitch
        call SetVoiceReg
        mov a, #DSP_PITCHH
        mov y, pitch+1
        call SetVoiceReg
        mov x, track
        mov a, T_FLAGS+x
        mov tmp+3, a            ; flags before this note
        and a, #FL_LEGATO
        bne @flags              ; slurred from the previous note: no new attack
        mov y, #0
        mov a, [inst]+y
        mov y, a
        mov a, #DSP_SRCN
        call SetVoiceReg
        mov y, #2               ; ADSR2 and GAIN before ADSR1: the DSP may otherwise
        mov a, [inst]+y         ; still use the old ADSR2/GAIN with the new ADSR1
        mov y, a
        mov a, #DSP_ADSR2
        call SetVoiceReg
        mov y, #3
        mov a, [inst]+y
        mov y, a
        mov a, #DSP_GAIN
        call SetVoiceReg
        mov y, #1
        mov a, [inst]+y
        mov y, a
        mov a, #DSP_ADSR1
        call SetVoiceReg
        call CalcVolume
        mov a, #DSP_VOLL
        mov y, tmp
        call SetVoiceReg
        mov a, #DSP_VOLR
        mov y, tmp+1
        call SetVoiceReg
        or kon, bit
@flags: mov x, track
        mov a, tmp+3
        and a, #FL_SLUR
        beq @gate
        mov a, #FL_ACTIVE | FL_LEGATO   ; held into the next note: no key-off
        mov T_FLAGS+x, a
        mov a, #0
        mov T_OFFL+x, a
        mov T_OFFH+x, a
        bra Wait
@gate:  mov a, #FL_ACTIVE
        mov T_FLAGS+x, a
        call GateTicks
Wait:   mov x, track            ; wait for the length, keep the read position
        mov a, T_DURL+x
        mov T_WAITL+x, a
        mov a, T_DURH+x
        mov T_WAITH+x, a
        mov a, rp
        mov T_PTRL+x, a
        mov a, rp+1
        mov T_PTRH+x, a
        ret

; A = voice register, Y = value, for the voice of the current track.
SetVoiceReg:
        or a, vbase
        mov DSPADDR, a
        mov DSPDATA, y
        ret

; T_OFF = max(1, length * gate / 8) for track X (DriverModel.GateTicks).
GateTicks:
        mov a, T_GATE+x
        mov tmp+3, a
        mov a, T_DURL+x
        mov y, tmp+3
        mul ya
        mov tmp, a
        mov tmp+1, y
        mov a, T_DURH+x
        mov y, tmp+3
        mul ya
        clrc
        adc a, tmp+1
        mov tmp+1, a
        mov a, y
        adc a, #0
        mov tmp+2, a
        mov y, #3
@shift: lsr tmp+2
        ror tmp+1
        ror tmp
        dbnz y, @shift
        mov a, tmp
        or a, tmp+1
        bne @set
        inc tmp
@set:   mov a, tmp
        mov T_OFFL+x, a
        mov a, tmp+1
        mov T_OFFH+x, a
        ret

; pitch = the pitch register for key with the instrument at inst (DriverModel.Pitch).
CalcPitch:
        mov y, #4
        mov a, [inst]+y         ; transpose, signed
        mov tmp+1, #0
        cmp a, #$80
        bcc @positive
        mov tmp+1, #$FF
@positive:
        clrc
        adc a, key
        mov tmp+2, a
        mov a, tmp+1
        adc a, #0
        mov tmp+3, a            ; note + transpose
        clrc
        mov a, tmp+2
        adc a, #132
        mov tmp+2, a
        mov a, tmp+3
        adc a, #0
        bmi @zero
        mov y, a                ; YA = u
        mov a, tmp+2
        mov x, #12
        div ya, x               ; A = octave, Y = semitone
        mov tmp+3, a
        mov a, y
        asl a
        mov x, a
        mov a, !PitchTable+x
        mov pitch, a
        mov a, !PitchTable+1+x
        mov pitch+1, a
        mov y, #5
        mov a, [inst]+y         ; fine tuning
        mov tmp, a
        mov a, !PitchStep+x
        mov y, tmp
        mul ya
        mov tmp+2, y            ; (step low * fine) >> 8
        mov a, !PitchStep+1+x
        mov y, tmp
        mul ya                  ; step high * fine
        clrc
        adc a, tmp+2
        bcc @sum
        inc y
@sum:   addw ya, pitch
        movw pitch, ya
        mov a, #18
        setc
        sbc a, tmp+3            ; shift = 18 - octave
        bcc @max
        beq @max
        cmp a, #16
        bcs @zero
        mov x, a
@shift: lsr pitch+1
        ror pitch
        dec x
        bne @shift
        ret
@max:   mov pitch, #$FF
        mov pitch+1, #$3F
        ret
@zero:  mov pitch, #0
        mov pitch+1, #0
        ret

; tmp = left, tmp+1 = right volume for track X with the instrument at inst (DriverModel.Volume).
CalcVolume:
        mov x, track
        mov y, #6
        mov a, [inst]+y
        mov y, a
        mov a, T_VOL+x
        mul ya
        asl a
        mov a, y
        rol a                   ; (volume * instrument volume) >> 7
        mov tmp+2, a
        mov a, #127
        setc
        sbc a, T_PAN+x
        asl a
        bcs @leftmax
        cmp a, #127
        bcc @left
@leftmax:
        mov a, #127
@left:  mov y, tmp+2
        mul ya
        asl a
        mov a, y
        rol a
        mov tmp, a
        mov a, T_PAN+x
        asl a
        bcs @rightmax
        cmp a, #127
        bcc @right
@rightmax:
        mov a, #127
@right: mov y, tmp+2
        mul ya
        asl a
        mov a, y
        rol a
        mov tmp+1, a
        mov T_VR+x, a
        mov a, tmp
        mov T_VL+x, a
        cmp x, #TRACKS          ; music while fading: scaled by the fade factor
        bcs @done
        mov a, fading
        beq @done
        mov a, tmp
        mov y, fade+1
        mul ya
        mov tmp, y
        mov a, tmp+1
        mov y, fade+1
        mul ya
        mov tmp+1, y
@done:  ret

; 16384 * 2^(i/12) and the step to the next semitone (DriverModel.SemitoneTable).
PitchTable:
        .word 16384, 17358, 18390, 19484, 20643, 21870, 23170, 24548, 26008, 27554, 29193, 30929, 32768
PitchStep:
        .word 17358-16384, 18390-17358, 19484-18390, 20643-19484, 21870-20643, 23170-21870
        .word 24548-23170, 26008-24548, 27554-26008, 29193-27554, 30929-29193, 32768-30929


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

; Loop stacks: 4 levels per track (address after the loop start, passes left).
LoopAddrL:              .res ALL_TRACKS * 4
LoopAddrH:              .res ALL_TRACKS * 4
LoopCount:              .res ALL_TRACKS * 4

DriverEnd:
