; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Sound for the game logic (songs and sound effects follow).
;
; - Sound_Init starts the driver (IPL upload) and sends the data blocks of
;   AssetAudioUploads through the driver. Forced blank, NMI off.
; - Sound_Update sends one queued request per frame: snd_request holds a
;   driver command (0 = none) and its three parameter bytes. Failed requests
;   count in snd_errors.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"

.export Sound_Init, Sound_Update
.exportzp snd_request, snd_errors

.segment "ZEROPAGE"
snd_request:    .res 4
snd_errors:     .res 2
snd_index:      .res 2

.segment "CODE"

; AXY16, D = 0, DBR = $80.
.proc Sound_Init
        .a16
        .i16
        stz snd_request
        stz snd_request + 2
        stz snd_errors
        A8
        lda AssetAudio + 2
        sta core_arg_bank
        A16
        ldx AssetAudio
        jsl Core_ApuBoot
        bcs @failed
        ldx #0
@upload:
        txa
        cmp AssetAudioUploads
        bcs @done
        stx snd_index
        txa                             ; entry = 2 + index * 7
        asl a
        asl a
        asl a
        sec
        sbc snd_index
        tay
        A8
        lda AssetAudioUploads + 2 + AUDIO_UP_DATA + 2, y
        sta core_arg_bank
        A16
        lda AssetAudioUploads + 2 + AUDIO_UP_DATA, y
        tax
        lda AssetAudioUploads + 2 + AUDIO_UP_ADDRESS, y
        pha
        lda AssetAudioUploads + 2 + AUDIO_UP_LENGTH, y
        ply
        jsl Core_ApuUpload
        bcs @failed
        ldx snd_index
        inx
        bra @upload
@failed:
        inc snd_errors
@done:  rts
.endproc

; One frame: send the queued request. AXY16, D = 0.
.proc Sound_Update
        .a16
        .i16
        lda snd_request
        and #$00FF
        beq @done
        ldx snd_request + 1
        ldy snd_request + 3
        jsl Core_ApuCommand
        bcc :+
        inc snd_errors
:       stz snd_request
@done:  rts
.endproc
