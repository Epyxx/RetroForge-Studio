; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Random encounters. On a map with encounters (MAPINFO_ENCOUNTER steps) the
; player meets one of its troops (MAPINFO_TROOPS, drawn by Battle_Run) after a
; wait of steps - steps / 4 + steps * r / 100 steps, r a random number 0-50
; (75-125 %, at least 1 step); the party may escape. Steps taken while an event
; runs do not count (a touch event at the step goes first). Every map entered
; and every encounter draws a new wait.
;
; Routines: AXY16, D = $0000, DBR = $80.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "party.inc"

.export Encounter_Reset, Encounter_Step
.importzp map_info
.import Random, Events_Busy

ENCOUNTER_RANGE = 51                    ; r = a random number modulo this

.segment "BSS"
enc_left:       .res 2                  ; steps to the next encounter, 0 = none on this map
enc_steps:      .res 2                  ; the map's steps between encounters

.segment "CODE"

; A new wait for the loaded map's encounters (none: enc_left = 0).
.proc Encounter_Reset
        .a16
        .i16
        ldx map_info
        lda a:MAPINFO_ENCOUNTER, x
        sta enc_steps
        bne :+
        stz enc_left
        rts
:       jsr Random                      ; r = random mod 51
        sta WRDIVL
        A8
        lda #ENCOUNTER_RANGE
        sta WRDIVB
        A16                             ; 16 cycles until the result
        nop
        nop
        nop
        nop
        nop
        nop
        nop
        lda RDMPYL
        tay
        lda #0                          ; steps * r (at most 999 * 50)
@multiply:
        cpy #0
        beq @divide
        clc
        adc enc_steps
        dey
        bra @multiply
@divide:
        sta WRDIVL                      ; / 100
        A8
        lda #100
        sta WRDIVB
        A16
        lda enc_steps                   ; steps - steps / 4 (meanwhile)
        lsr a
        lsr a
        eor #$FFFF
        sec
        adc enc_steps
        nop
        nop
        clc
        adc RDDIVL
        bne :+
        inc a
:       sta enc_left
        rts
.endproc

; After a step of the player: one step closer to an encounter (not while an
; event runs); at 0 the battle is requested and a new wait drawn.
.proc Encounter_Step
        .a16
        .i16
        lda enc_left
        beq @done
        jsr Events_Busy
        bcs @done
        dec enc_left
        bne @done
        lda #0
        sta f:req_fight
        lda #FREQ_ON | FREQ_ESCAPE
        sta f:req_flags
        jmp Encounter_Reset
@done:  rts
.endproc
