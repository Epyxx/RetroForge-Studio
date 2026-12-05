; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Command protocol between the S-CPU (engine/core/apu.s) and the sound driver
; (engine/spc/driver.s). Only "NAME = value" lines, so
; both ca65 and RetroForge's SPC700 assembler can include this file.
;
; - After its start the driver writes APU_READY0 to port 0 and APU_READY1 to
;   port 1 and clears its input ports.
; - A command: the S-CPU writes the parameters to ports 1-3 (8-bit writes
;   only, sound caution #10), then port 0 = command | toggle (bit 7). The value
;   always differs from the previous port 0 value. The driver answers by
;   writing the same value to port 0.
; - APU_UPLOAD: after the answer, the S-CPU sends 3 bytes per step in ports 1-3
;   and the previous port 0 value + 1 in port 0; the driver stores the bytes
;   (only as many as announced) and answers each step the same way.
; - On the console a port read at the moment the other side writes the port can
;   return a wrong value. So both sides wait for an expected value (an answer, an
;   upload step), and the driver takes a new command only when two reads of
;   port 0 agree.

APU_READY0      = $00
APU_READY1      = $D5
APU_PING        = $01   ; answer: port 1 = driver version
APU_TONE        = $02   ; ports 1-2 = pitch, port 3 = sample (voice 0, volume $7F)
APU_KEYOFF      = $03   ; voice 0
APU_ADDRESS     = $04   ; ports 1-2 = ARAM address for APU_UPLOAD
APU_UPLOAD      = $05   ; ports 1-2 = byte count, then the data steps
APU_IPL         = $06   ; the driver jumps back to the IPL ROM (complete reload)
APU_PLAY        = $07   ; play the song at the driver's song address from its start
APU_STOP        = $08   ; stop the song (voices 0-5 off, echo off)
APU_SFX         = $09   ; port 1 = sound effect number (voices 6-7)
APU_FADE        = $0A   ; ports 1-2 = fade speed: the music fades out, then stops
APU_COMMANDS    = $0B
