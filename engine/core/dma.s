; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; DMA queue: the logic layer queues uploads at any time, the NMI performs them
; during V-blank (VRAM/OAM only in V-blank or forced blank, I 2-24 #2).
;
; - Ring buffer with DMAQ_SIZE entries, single producer (logic) / single
;   consumer (NMI). The producer publishes the new tail last.
; - Byte budget per V-blank (I 2-17: ~6 KB max for 224 lines). Entries that
;   do not fit wait for the next frame; an oversized entry is still sent alone.
; - General DMA only runs inside V-blank, which also avoids the S-CPU v1
;   DMA/HDMA collision bug (I 2-25 #1). Channel 0 is used; HDMA gets 6-7.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"

.importzp core_dma_budget, core_tmp, core_arg_bank, core_arg_mode
.import oam_buffer

.export DmaQueue_Flush, Core_QueueVram, Core_QueueVramColumn, Core_QueueCgram
.export Core_VramNow, Core_CgramNow, Core_CopyToWram, Core_FillWram
.export Core_QueueMark, Core_QueueSent

DMAQ_SIZE       = 64                    ; entries, power of two (sprite frames need 4 each)
DMAQ_BYTES      = DMAQ_SIZE * 2         ; entries are word-indexed
DMA_BUDGET      = 4096                  ; bytes per V-blank besides OAM
; Each queue entry is also charged this many bytes for the time the NMI needs to
; set it up (about 1000 master clocks, the time of 128 DMA bytes), so OAM, the
; transfers and their set-up always end within the V-blank.
DMAQ_ENTRY_COST = 128
OAM_SIZE        = 544

DMAQ_KIND_VRAM  = 0                     ; word writes, VRAM address +1
DMAQ_KIND_CGRAM = 2
DMAQ_KIND_VRAM_COLUMN = 4               ; word writes, VRAM address +32 (tilemap columns)

.segment "BSS"
dmaq_kind:  .res DMAQ_BYTES
dmaq_dest:  .res DMAQ_BYTES
dmaq_src:   .res DMAQ_BYTES
dmaq_bank:  .res DMAQ_BYTES
dmaq_size:  .res DMAQ_BYTES
dmaq_head:  .res 2                      ; byte offset of the next entry to send
dmaq_tail:  .res 2                      ; byte offset of the next free entry

.segment "CODE"

; Queue a VRAM upload. JSL with A/X/Y 16-bit:
;   A = byte count, X = source address, Y = VRAM word address,
;   core_arg_bank = source bank. Carry set on return if the queue was full.
.proc Core_QueueVram
        php
        phd
        phb
        AXY16
        pha
        lda #DMAQ_KIND_VRAM
        bra QueueEntry
.endproc

; Queue a VRAM column upload: like Core_QueueVram, but the VRAM address
; advances by 32 words after each word (one tilemap column of a 32-wide screen).
.proc Core_QueueVramColumn
        php
        phd
        phb
        AXY16
        pha
        lda #DMAQ_KIND_VRAM_COLUMN
        bra QueueEntry
.endproc

; Queue a CGRAM upload. Same as Core_QueueVram, Y = CGRAM color index.
.proc Core_QueueCgram
        php
        phd
        phb
        AXY16
        pha
        lda #DMAQ_KIND_CGRAM
        bra QueueEntry
.endproc

; A = a mark for everything queued so far (the queue's tail). AXY16.
.proc Core_QueueMark
        .a16
        .i16
        lda f:dmaq_tail
        rtl
.endproc

; Carry set if every entry queued before mark A (Core_QueueMark) has been sent. Ask
; again each frame: a mark is only meaningful while fewer than DMAQ_SIZE entries
; were queued after it. AXY16, keeps X and Y.
.proc Core_QueueSent
        .a16
        .i16
        sec
        sbc f:dmaq_head                 ; entries from the head to the mark
        and #DMAQ_BYTES - 1
        beq @sent                       ; the head reached the mark
        pha
        lda f:dmaq_tail                 ; still waiting: the mark is within head..tail
        sec
        sbc f:dmaq_head
        and #DMAQ_BYTES - 1
        cmp 1, s
        pla
        bcs @waiting
@sent:  sec
        rtl
@waiting:
        clc
        rtl
.endproc

; Shared tail of the queue routines. Stack: P, D, DBR, size. A = kind.
; Works on the stack only: the NMI may interrupt at any point and uses the
; core scratch variables itself.
.proc QueueEntry
        .a16
        .i16
        phx                     ; source
        pha                     ; kind
        SET_DP $0000
        SET_DBR $80
        ldx dmaq_tail
        txa
        inc a
        inc a
        and #DMAQ_BYTES - 1
        cmp dmaq_head
        beq @full
        pha                     ; new tail
        ; stack: 1 new tail, 3 kind, 5 source, 7 size
        tya
        sta dmaq_dest, x
        lda 3, s
        sta dmaq_kind, x
        lda 5, s
        sta dmaq_src, x
        lda 7, s
        sta dmaq_size, x
        lda core_arg_bank
        and #$00FF
        sta dmaq_bank, x
        pla
        sta dmaq_tail           ; publish last: the NMI may run at any time
        pla                     ; kind
        pla                     ; source
        pla                     ; size
        plb
        pld
        plp
        clc
        rtl
@full:
        pla                     ; kind
        pla                     ; source
        pla                     ; size
        plb
        pld
        plp
        sec
        rtl
.endproc

; Called by the NMI. A8, I16, D = $0000, DBR = $80.
.proc DmaQueue_Flush
        .a8
        .i16
        ; --- OAM, every frame ---
        stz OAMADDL
        stz OAMADDH
        lda #DMAP_1REG
        sta DMAP0
        lda #<OAMDATA
        sta BBAD0
        ldx #.loword(oam_buffer)
        stx A1T0L
        stz A1B0                ; low WRAM mirror in bank $00
        ldx #OAM_SIZE
        stx DAS0L
        lda #$01
        sta MDMAEN

        ; --- queued uploads within the budget ---
        A16
        lda #DMA_BUDGET
        sta core_dma_budget
@next:
        ldx dmaq_head
        cpx dmaq_tail
        bne :+
        jmp @done
:       lda dmaq_size, x
        clc
        adc #DMAQ_ENTRY_COST
        cmp core_dma_budget
        bcc @fits
        beq @fits
        lda core_dma_budget     ; too big: only allowed as the first entry
        cmp #DMA_BUDGET
        bne @done
        stz core_dma_budget
        bra @send
@fits:
        lda core_dma_budget
        sec
        sbc dmaq_size, x
        sec
        sbc #DMAQ_ENTRY_COST
        sta core_dma_budget
@send:
        lda dmaq_kind, x
        cmp #DMAQ_KIND_CGRAM
        beq @cgram

        ; VRAM: word writes to VMDATAL/VMDATAH, increment after high byte,
        ; by 1 word (rows, tiles) or by 32 words (tilemap columns)
        A8
        lda dmaq_kind, x                ; low byte: $00 = rows, $04 = columns
        beq :+
        lda #$01                        ; VMAIN step 32 words
:       ora #$80                        ; increment after VMDATAH
        sta VMAIN
        A16
        lda dmaq_dest, x
        sta VMADDL
        lda #(<VMDATAL << 8) | DMAP_2REG
        sta DMAP0               ; DMAP0 + BBAD0
        bra @start

@cgram:
        A8
        lda dmaq_dest, x
        sta CGADD
        A16
        lda #(<CGDATA << 8) | DMAP_1REG
        sta DMAP0

@start:
        lda dmaq_src, x
        sta A1T0L
        lda dmaq_size, x
        sta DAS0L
        A8
        lda dmaq_bank, x
        sta A1B0
        lda #$01
        sta MDMAEN
        A16
        txa
        inc a
        inc a
        and #DMAQ_BYTES - 1
        sta dmaq_head
        jmp @next
@done:
        A8
        rts
.endproc

; Immediate VRAM upload, forced blank only. JSL with A/X/Y 16-bit:
;   A = byte count, X = source address, Y = VRAM word address,
;   core_arg_bank = source bank,
;   core_arg_mode = 0: words, 1: low bytes only (e.g. 1bpp font into 2bpp tiles).
.proc Core_VramNow
        php
        phd
        phb
        AXY16
        pha
        SET_DP $0000
        SET_DBR $80
        sty VMADDL
        stx A1T0L
        pla
        sta DAS0L
        A8
        lda core_arg_bank
        sta A1B0
        lda #<VMDATAL
        sta BBAD0
        lda core_arg_mode
        bne @low_bytes
        lda #$80
        sta VMAIN               ; increment after VMDATAH
        lda #DMAP_2REG
        bra @go
@low_bytes:
        stz VMAIN               ; increment after VMDATAL
        lda #DMAP_1REG
@go:
        sta DMAP0
        lda #$01
        sta MDMAEN
        lda #$80
        sta VMAIN               ; back to the default
        plb
        pld
        plp
        rtl
.endproc

; Immediate copy from ROM to WRAM through WMDATA (the hardware cannot DMA from
; WRAM to WRAM). Uses DMA channel 1, which the NMI never touches, so it is safe
; while the display is on. JSL with A/X/Y 16-bit:
;   A = byte count, X = source address, core_arg_bank = source bank,
;   Y = destination address, core_arg_mode = destination bank ($7E or $7F).
.proc Core_CopyToWram
        php
        phd
        phb
        AXY16
        pha
        SET_DP $0000
        SET_DBR $80
        sty WMADDL                      ; WMADDL/WMADDM
        stx A1T0L + $10
        pla
        sta DAS0L + $10
        A8
        lda core_arg_mode
        and #$01                        ; $7E -> 0, $7F -> 1
        sta WMADDH
        lda core_arg_bank
        sta A1B0 + $10
        lda #DMAP_1REG
        sta DMAP0 + $10
        lda #<WMDATA
        sta BBAD0 + $10
        lda #$02                        ; channel 1: the NMI never uses it
        sta MDMAEN
        plb
        pld
        plp
        rtl
.endproc

; Immediate WRAM fill with one byte value. Uses DMA channel 1, which the NMI
; never touches, so it is safe while the display is on. JSL with A/X/Y 16-bit:
;   A = byte count, X = address of the fill byte, core_arg_bank = its bank,
;   Y = destination address, core_arg_mode = destination bank ($7E/$7F).
.proc Core_FillWram
        php
        phd
        phb
        AXY16
        pha
        SET_DP $0000
        SET_DBR $80
        sty WMADDL                      ; WMADDL/WMADDM
        stx A1T0L + $10
        pla
        sta DAS0L + $10
        A8
        lda core_arg_mode
        and #$01                        ; $7E -> 0, $7F -> 1
        sta WMADDH
        lda core_arg_bank
        sta A1B0 + $10
        lda #DMAP_1REG | DMAP_FIXED
        sta DMAP0 + $10
        lda #<WMDATA
        sta BBAD0 + $10
        lda #$02                        ; channel 1
        sta MDMAEN
        plb
        pld
        plp
        rtl
.endproc

; Immediate CGRAM upload, forced blank or V-blank. JSL with A/X/Y 16-bit:
;   A = byte count, X = source address, Y = first color index,
;   core_arg_bank = source bank.
.proc Core_CgramNow
        php
        phd
        phb
        AXY16
        pha
        SET_DP $0000
        SET_DBR $80
        stx A1T0L
        pla
        sta DAS0L
        A8
        tya
        sta CGADD
        lda core_arg_bank
        sta A1B0
        lda #DMAP_1REG
        sta DMAP0
        lda #<CGDATA
        sta BBAD0
        lda #$01
        sta MDMAEN
        plb
        pld
        plp
        rtl
.endproc
