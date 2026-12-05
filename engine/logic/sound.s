; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Sound for the game logic.
;
; - Sound_Init starts the driver (IPL upload) and sends the data blocks of
;   AssetAudioUploads through the driver (samples, instruments, sound effects).
;   Forced blank, NMI off.
; - Requests wait in snd_request (SND_QUEUE slots: driver command, 0 = free, and
;   its three parameter bytes); Sound_Update sends them once per frame. Failed
;   requests count in snd_errors.
; - Sound_PlaySong changes the song: the driver stops, the song is uploaded from
;   ROM in pieces of SND_CHUNK bytes per frame (no lag frames), then it plays.
; - Sound_PlaySfx plays a sound effect, Sound_FadeSong fades the music out,
;   Sound_MapMusic applies the music setting of a map.
; - Sound_Reset sends the driver back to the IPL ROM (silent), so that a restart
;   can upload everything again.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "apu_protocol.inc"

.export Sound_Init, Sound_Update, Sound_PlaySong, Sound_PlaySfx, Sound_FadeSong, Sound_MapMusic, Sound_Reset
.export snd_request, snd_errors, snd_song, snd_up_state

SND_QUEUE       = 4
SND_CHUNK       = 64
UP_IDLE         = 0
UP_STOP         = 1
UP_DATA         = 2
UP_PLAY         = 3

.segment "BSS"
snd_request:    .res 4 * SND_QUEUE      ; command (0 = free), port 1, port 2, port 3
snd_errors:     .res 2
snd_index:      .res 2
snd_song:       .res 2                  ; song that plays or is being uploaded ($FFFF = none)
snd_up_state:   .res 2                  ; song upload: UP_IDLE, UP_STOP, UP_DATA, UP_PLAY
snd_up_entry:   .res 2                  ; offset of the song in AssetSongs
snd_up_offset:  .res 2                  ; bytes uploaded so far

.segment "CODE"

; AXY16, D = 0, DBR = $80.
.proc Sound_Init
        .a16
        .i16
        ldx #SND_QUEUE * 4 - 2
:       stz snd_request, x
        dex
        dex
        bpl :-
        stz snd_errors
        stz snd_up_state
        lda #$FFFF
        sta snd_song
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

; One frame: send the queued requests, then one step of a song change. AXY16, D = 0.
.proc Sound_Update
        .a16
        .i16
        ldx #0
@slot:  lda snd_request, x
        and #$00FF
        beq @next
        stx snd_index
        lda snd_request + 3, x          ; port 3 (low byte)
        tay
        lda snd_request + 1, x          ; ports 1-2
        pha
        lda snd_request, x
        plx
        jsl Core_ApuCommand
        bcc :+
        inc snd_errors
:       ldx snd_index
        stz snd_request, x
@next:  inx
        inx
        inx
        inx
        cpx #SND_QUEUE * 4
        bne @slot

        lda snd_up_state
        beq @done
        cmp #UP_DATA
        beq Upload
        bcs @play
        lda #APU_STOP                   ; UP_STOP: the old song must not play while it is overwritten
        jsl Core_ApuCommand
        bcs @failed
        lda #UP_DATA
        sta snd_up_state
@done:  rts
@play:  lda #APU_PLAY
        jsl Core_ApuCommand
        bcs @failed
        stz snd_up_state
        rts
@failed:
        inc snd_errors
        stz snd_up_state
        lda #$FFFF
        sta snd_song
        rts
.endproc

; Upload the next SND_CHUNK bytes of the song. AXY16.
.proc Upload
        .a16
        .i16
        ldx snd_up_entry
        lda AssetSongs + 2 + SONG_SIZE, x
        sec
        sbc snd_up_offset               ; bytes left
        cmp #SND_CHUNK
        bcc :+
        lda #SND_CHUNK
:       pha
        A8
        lda AssetSongs + 2 + SONG_DATA + 2, x
        sta core_arg_bank
        A16
        lda AssetSongs + 2 + SONG_DATA, x
        clc
        adc snd_up_offset               ; songs never cross a bank
        tax
        lda AssetSongAddress
        clc
        adc snd_up_offset
        tay
        pla
        pha
        jsl Core_ApuUpload
        pla
        bcs @failed
        clc
        adc snd_up_offset
        sta snd_up_offset
        ldx snd_up_entry
        cmp AssetSongs + 2 + SONG_SIZE, x
        bcc @done
        lda #UP_PLAY
        sta snd_up_state
@done:  rts
@failed:
        inc snd_errors
        stz snd_up_state
        lda #$FFFF
        sta snd_song
        rts
.endproc

; Queue driver command A (8 bits) with ports 1-2 = X and port 3 = Y. A full queue drops
; the request (counted in snd_errors). AXY16, D = 0, DBR = $80.
.proc Queue
        .a16
        .i16
        phx
        pha
        ldx #0
@find:  lda snd_request, x
        and #$00FF
        beq @free
        inx
        inx
        inx
        inx
        cpx #SND_QUEUE * 4
        bne @find
        pla
        plx
        inc snd_errors
        rts
@free:  pla                             ; command
        A8
        sta snd_request, x
        A16
        pla                             ; ports 1-2
        sta snd_request + 1, x
        tya
        A8
        sta snd_request + 3, x
        A16
        rts
.endproc

; Play sound effect A (number in the project, SOUND_NONE = none). AXY16, D = 0.
.proc Sound_PlaySfx
        .a16
        .i16
        and #$00FF
        cmp #SOUND_NONE
        beq @done
        tax
        ldy #0
        lda #APU_SFX
        jmp Queue
@done:  rts
.endproc

; Fade the music out with driver speed A (DriverModel.FadeSpeed); it stops at the end.
; AXY16, D = 0.
.proc Sound_FadeSong
        .a16
        .i16
        tax
        lda #$FFFF                      ; nothing plays afterwards
        sta snd_song
        lda snd_up_state
        beq :+
        stz snd_up_state                ; still uploading: just stop
        lda #APU_STOP
        bra @queue
:       lda #APU_FADE
@queue: ldy #0
        jmp Queue
.endproc

; Play song A (number in AssetSongs) from its start, unless it already plays. Any number
; beyond the songs (MUSIC_STOP, $FF, ...) stops the music. AXY16, D = 0.
.proc Sound_PlaySong
        .a16
        .i16
        cmp AssetSongs
        bcs @stop
        cmp snd_song
        beq @done
        sta snd_song
        sta snd_index                   ; entry offset = number * 5
        asl a
        asl a
        clc
        adc snd_index
        sta snd_up_entry
        stz snd_up_offset
        lda #UP_STOP
        sta snd_up_state
@done:  rts
@stop:  lda snd_song
        cmp #$FFFF
        beq @done
        lda #$FFFF
        sta snd_song
        stz snd_up_state
        lda #APU_STOP
        ldy #0
        jmp Queue
.endproc

; The driver goes back to the IPL ROM (before a restart). Every song upload step
; is complete between two frames, so the driver waits for a command. AXY16, D = 0.
.proc Sound_Reset
        .a16
        .i16
        lda #APU_IPL
        ldx #0
        ldy #0
        jsl Core_ApuCommand
        rts
.endproc

; Music of map A (MAPINFO_MUSIC: song, MUSIC_KEEP or MUSIC_STOP). AXY16, D = 0.
.proc Sound_MapMusic
        .a16
        .i16
        asl a
        tax
        lda AssetMapTable, x
        clc
        adc #MAPINFO_MUSIC
        tax
        lda a:0, x                      ; descriptors are in bank $80
        cmp #MUSIC_KEEP
        beq @keep
        jmp Sound_PlaySong
@keep:  rts
.endproc
