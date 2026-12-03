; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; RFLZ decompressor (format and encoder: editor/RetroForge.Compiler/
; Compression/Rflz.cs).
;
; - Literal runs of LZ_DMA_MIN bytes or more are copied from ROM by DMA (channel 1)
;   to WMDATA ($2180): 8 master clocks per byte. Shorter runs use a CPU loop.
; - Back references are copied with MVN inside the output bank: 7 CPU cycles per
;   byte. MVN copies forward one byte at a time, so overlapping references (a
;   distance shorter than the length) repeat the pattern as the format requires.
; - DBR is the destination bank, so hardware registers are written with long
;   addresses. The NMI handler does not use channel 1 or the WRAM port.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"

.export Core_Decompress
.importzp core_arg_bank, core_arg_mode

LZ_DMA_MIN      = 4                     ; shorter literal runs are copied by the CPU

.segment "ZEROPAGE"
lz_src:         .res 3                  ; source pointer (long)
lz_end:         .res 2                  ; output address after the last byte
lz_count:       .res 2                  ; current run length
lz_dist:        .res 2
lz_bank7f:      .res 2                  ; $8000 if the output is in bank $7F, else 0

.segment "CODE"

; Decompress RFLZ data into WRAM. JSL with A/X/Y 16-bit:
;   X = source address, core_arg_bank = source bank,
;   Y = destination address, core_arg_mode = destination bank ($7E/$7F).
; Returns A = decoded length. Clobbers X and Y. No PPU access; uses DMA
; channel 1 and the WRAM port, so it must not run inside the NMI handler.
.proc Core_Decompress
        php
        phd
        phb
        AXY16
        SET_DP $0000
        stx lz_src
        stz lz_bank7f
        A8
        lda core_arg_bank
        sta lz_src + 2
        sta f:A1B0 + $10                ; literal DMA: source bank, 1 register, to WMDATA
        lda #DMAP_1REG
        sta f:DMAP0 + $10
        lda #<WMDATA
        sta f:BBAD0 + $10
        lda core_arg_mode
        and #$01                        ; WMADDH bit 0: bank $7F
        sta f:WMADDH
        beq :+
        lda #$80
        sta lz_bank7f + 1
:       lda core_arg_mode
        pha
        plb                             ; DBR = destination bank
        A16
        tyx                             ; X = output address
        ldy #0
        lda [lz_src], y                 ; decoded length
        pha                             ; result
        stx lz_end
        clc
        adc lz_end
        sta lz_end
        iny
        iny

@token:
        .a16
        cpx lz_end
        bne :+
        jmp @done
:       A8
        lda [lz_src], y
        A16
        iny
        and #$00FF
        cmp #$80
        bcc :+
        jmp @match

        ; literal run: token + 1 bytes
:       inc a
        sta lz_count
        cmp #LZ_DMA_MIN
        bcc @short
        sta f:DAS0L + $10
        tya
        clc
        adc lz_src
        sta f:A1T0L + $10
        txa
        sta f:WMADDL                    ; WMADDL + WMADDM
        A8
        lda #$02                        ; channel 1
        sta f:MDMAEN
        A16
        txa
        clc
        adc lz_count
        tax
        tya
        clc
        adc lz_count
        tay
        bra @token

@short:
        A8
@literal:
        lda [lz_src], y
        sta a:0, x
        iny
        inx
        dec lz_count
        bne @literal
        A16
        bra @token

@match:
        ; copy (token & $7F) + 3 bytes from distance bytes back
        and #$007F
        clc
        adc #3
        sta lz_count
        lda [lz_src], y                 ; distance
        iny
        iny
        sta lz_dist
        phy
        txy                             ; Y = destination
        txa
        sec
        sbc lz_dist
        tax                             ; X = source in the output
        lda lz_count
        dec a                           ; MVN moves A + 1 bytes
        bit lz_bank7f
        bmi @bank7f
        mvn #$7E, #$7E
        bra @copied
@bank7f:
        mvn #$7F, #$7F
@copied:
        tyx                             ; X = output after the copy
        ply
        jmp @token

@done:
        pla                             ; decoded length
        plb
        pld
        plp
        rtl
.endproc
