; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Power-on / reset initialization of the hardware core.
;
;   1. CPU state: native mode, stack, D = $0000, DBR = $80, FastROM
;   2. Clear all 128 KB of WRAM via DMA (I 2-24 #9) - before any JSR
;   3. Register init per the recommended table (I 2-26)
;   4. Clear VRAM, CGRAM and OAM
;   5. Hand over to the logic layer (Logic_Main)

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"

.export ResetHandler
.import Core_InitState

STACK_TOP = $1FFF

.segment "RODATA"
ZeroByte:
        .byte $00

.segment "CODE"

; Entered from ResetStub in native mode, bank $80.
.proc ResetHandler
        sei
        AXY16
        ldx #STACK_TOP
        txs
        SET_DP $0000
        SET_DBR $80
        cld

        A8
        lda #$8F
        sta INIDISP             ; forced blank first
        stz NMITIMEN            ; no NMI/IRQ/auto-joypad yet
        stz HDMAEN
        lda #$01
        sta MEMSEL              ; FastROM

        ; --- Clear WRAM ($7E0000-$7FFFFF) with a fixed-source DMA to WMDATA.
        ; Inline on purpose: the stack lives in WRAM and is cleared too.
        stz WMADDL
        stz WMADDM
        stz WMADDH
        lda #DMAP_1REG | DMAP_FIXED
        sta DMAP0
        lda #<WMDATA
        sta BBAD0
        I16
        ldx #.loword(ZeroByte)
        stx A1T0L
        lda #^ZeroByte
        sta A1B0
        ldx #$0000              ; 0 = 65536 bytes
        stx DAS0L
        lda #$01
        sta MDMAEN              ; first 64 KB
        stx DAS0L               ; DAS was counted down to 0 again
        sta MDMAEN              ; second 64 KB

        jsr InitRegisters
        jsr ClearVideoMemory
        jsl Core_InitState

        jml Logic_Main
.endproc

; Recommended register initialization (I 2-26). A8, I16, DBR = $80.
.proc InitRegisters
        .a8
        .i16
        lda #$8F
        sta INIDISP
        stz OBJSEL
        stz OAMADDL
        stz OAMADDH
        stz BGMODE
        stz MOSAIC
        stz BG1SC
        stz BG2SC
        stz BG3SC
        stz BG4SC
        stz BG12NBA
        stz BG34NBA

        ; scroll registers: write twice (I 2-24 #1)
        ldx #$0000
@scroll:
        stz BG1HOFS,x
        stz BG1HOFS,x
        inx
        cpx #8
        bne @scroll

        lda #$80
        sta VMAIN               ; increment after VMDATAH
        stz VMADDL
        stz VMADDH
        stz M7SEL

        ; Mode 7 matrix = identity (A = D = $0100), write twice
        stz M7A
        lda #$01
        sta M7A
        stz M7B
        stz M7B
        stz M7C
        stz M7C
        stz M7D
        sta M7D
        stz M7X
        stz M7X
        stz M7Y
        stz M7Y

        stz CGADD
        stz W12SEL
        stz W34SEL
        stz WOBJSEL
        stz WH0
        stz WH1
        stz WH2
        stz WH3
        stz WBGLOG
        stz WOBJLOG
        stz TM
        stz TS
        stz TMW
        stz TSW
        lda #$30
        sta CGWSEL              ; color math disabled
        stz CGADSUB
        lda #$E0
        sta COLDATA             ; fixed color = black
        stz SETINI

        stz NMITIMEN
        lda #$FF
        sta WRIO
        stz WRMPYA
        stz WRMPYB
        stz WRDIVL
        stz WRDIVH
        stz WRDIVB
        stz HTIMEL
        stz HTIMEH
        stz VTIMEL
        stz VTIMEH
        stz MDMAEN
        stz HDMAEN
        rts
.endproc

; Clear VRAM (64 KB), CGRAM (512 bytes) and hide all sprites. Forced blank.
.proc ClearVideoMemory
        .a8
        .i16
        ; VRAM: fixed zero word via DMA pattern 1 (VMDATAL/H)
        lda #$80
        sta VMAIN
        stz VMADDL
        stz VMADDH
        lda #DMAP_2REG | DMAP_FIXED
        sta DMAP0
        lda #<VMDATAL
        sta BBAD0
        ldx #.loword(ZeroByte)
        stx A1T0L
        lda #^ZeroByte
        sta A1B0
        ldx #$0000              ; 65536 bytes
        stx DAS0L
        lda #$01
        sta MDMAEN

        ; CGRAM: 512 bytes
        stz CGADD
        lda #DMAP_1REG | DMAP_FIXED
        sta DMAP0
        lda #<CGDATA
        sta BBAD0
        ldx #.loword(ZeroByte)
        stx A1T0L
        ldx #512
        stx DAS0L
        lda #$01
        sta MDMAEN

        ; OAM: all sprites at Y = 240 (off screen), X = 0, small size
        stz OAMADDL
        stz OAMADDH
        ldx #128
@oam:
        stz OAMDATA             ; X
        lda #240
        sta OAMDATA             ; Y
        stz OAMDATA             ; tile
        stz OAMDATA             ; attributes
        dex
        bne @oam
        ldx #32
@oam_high:
        stz OAMDATA             ; X bit 8 = 0, small size
        dex
        bne @oam_high
        rts
.endproc
