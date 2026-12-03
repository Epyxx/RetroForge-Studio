; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Communication with the sound CPU.
;
; - Core_ApuBoot sends the sound driver and its data with the IPL ROM protocol
;   (Book I, Appendix D): blocks of length (word), ARAM address (word), data;
;   a block with length 0 holds the start address. Interrupts must be off
;   during the handshake (sound caution #9), so it runs before NMIs are enabled.
; - Core_ApuCommand / Core_ApuUpload use the driver's own protocol
;   (include/apu_protocol.inc). All port writes are 8-bit (sound caution #10).
; - Every wait has a time limit, so a missing or hanging APU cannot freeze the
;   game; the routines then return with carry set.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "apu_protocol.inc"

.importzp core_arg_bank
.export Core_ApuBoot, Core_ApuCommand, Core_ApuUpload
.exportzp core_apu_ok

APU_WAIT        = 8000                  ; wait loops per answer (about 30 ms)
APU_BOOT_WAIT   = 60000                 ; for the IPL ROM after reset

.segment "ZEROPAGE"
apu_ptr:        .res 3                  ; source data
apu_last:       .res 1                  ; last value written to port 0
apu_toggle:     .res 1                  ; bit 7 for the next command
apu_kick:       .res 1                  ; IPL: port 0 value that starts the next block
apu_len:        .res 2
apu_tmp:        .res 2
core_apu_ok:    .res 1                  ; non-zero once the driver answered

.segment "CODE"

; Upload the IPL stream at X (16) in bank core_arg_bank and start the driver.
; JSL, interrupts off. Carry set if the APU did not answer.
.proc Core_ApuBoot
        php
        phd
        phb
        AXY16
        SET_DP $0000
        SET_DBR $80
        stx apu_ptr
        A8
        lda core_arg_bank
        sta apu_ptr + 2
        stz core_apu_ok
        A16
        ldx #APU_BOOT_WAIT              ; IPL ROM ready: port 0 = $AA, port 1 = $BB
@ipl:   lda APUIO0
        cmp #$BBAA
        beq :+
        dex
        bne @ipl
        jmp Fail
:       A8
        lda #$CC                        ; the first block starts with $CC
        sta apu_kick
        ldy #0

@block: A16
        lda [apu_ptr], y                ; length
        sta apu_len
        iny
        iny
        lda [apu_ptr], y                ; ARAM address (or start address)
        iny
        iny
        A8
        sta APUIO2
        xba
        sta APUIO3
        lda apu_len
        ora apu_len + 1
        sta APUIO1                      ; 0: start the program, else: data follows
        lda apu_kick
        sta APUIO0
        jsr WaitEcho
        bcs Fail
        A16
        lda apu_len
        beq @started
        A8
        ldx apu_len                     ; data: port 0 counts from 0
        stz apu_tmp
@byte:  lda [apu_ptr], y
        iny
        sta APUIO1
        lda apu_tmp
        sta APUIO0
        jsr WaitEcho
        bcs Fail
        inc apu_tmp
        dex
        bne @byte
        lda apu_tmp                     ; next block: counter + 1 (never 0)
        inc a
        bne :+
        inc a
:       sta apu_kick
        bra @block

@started:                               ; the driver clears its ports and reports ready
        .a16
        ldx #APU_BOOT_WAIT
@ready: lda APUIO0
        cmp #APU_READY1 << 8 | APU_READY0
        beq :+
        dex
        bne @ready
        bra Fail
:       A8
        stz apu_last
        stz apu_toggle
        lda #1
        sta core_apu_ok
        plb
        pld
        plp
        clc
        rtl
.endproc

.proc Fail
        plb
        pld
        plp
        sec
        rtl
.endproc

; Wait until port 0 reads back A (8). Carry set on timeout. A8, X saved.
.proc WaitEcho
        .a8
        phx
        ldx #APU_WAIT
:       cmp APUIO0
        beq @ok
        dex
        bne :-
        plx
        sec
        rts
@ok:    plx
        clc
        rts
.endproc

; Send command A (8 bits used) with parameters X low (port 1), X high (port 2)
; and Y low (port 3); wait for the driver's answer. JSL with A/X/Y 16-bit.
; Preserves D, DBR and P except carry (set if the driver did not answer).
.proc Core_ApuCommand
        php
        phd
        phb
        AXY16
        SET_DP $0000
        SET_DBR $80
        stx apu_tmp
        A8
        ora apu_toggle                  ; differ from the previous port 0 value
        cmp apu_last
        bne :+
        eor #$80
:       pha
        lda apu_tmp
        sta APUIO1
        lda apu_tmp + 1
        sta APUIO2
        tya
        sta APUIO3
        pla
        sta APUIO0
        sta apu_last
        lda apu_toggle
        eor #$80
        sta apu_toggle
        lda apu_last
        jsr WaitEcho
        bcs @fail
        plb
        pld
        plp
        clc
        rtl
@fail:  jmp Fail
.endproc

; Copy A (16) bytes from X (16) in bank core_arg_bank to ARAM address Y (16)
; through the driver. JSL with A/X/Y 16-bit; carry set on timeout.
.proc Core_ApuUpload
        php
        phd
        phb
        AXY16
        SET_DP $0000
        SET_DBR $80
        sta apu_len
        stx apu_ptr
        A8
        lda core_arg_bank
        sta apu_ptr + 2
        A16
        tyx
        lda #APU_ADDRESS
        jsl Core_ApuCommand
        bcs @fail
        ldx apu_len
        lda #APU_UPLOAD
        jsl Core_ApuCommand
        bcs @fail
        ldy #0
        A8
@step:  ldx apu_len                     ; 3 bytes per step; the driver stores only apu_len
        beq @done
        lda [apu_ptr], y
        sta APUIO1
        iny
        lda [apu_ptr], y
        sta APUIO2
        iny
        lda [apu_ptr], y
        sta APUIO3
        iny
        lda apu_last
        inc a
        sta APUIO0
        sta apu_last
        jsr WaitEcho
        bcs @fail
        A16
        lda apu_len
        sec
        sbc #3
        bcs :+
        lda #0
:       sta apu_len
        A8
        bra @step
@done:  plb
        pld
        plp
        clc
        rtl
@fail:  jmp Fail
.endproc
