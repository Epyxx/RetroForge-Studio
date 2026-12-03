; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: GPL-3.0-or-later
;
; SPC700 encoding check: uploaded instead of the sound driver; runs
; instructions from every opcode family and writes the results to R ($0800). The test
; (EngineBuildTests.Spc700_encodings_execute_correctly_in_mesen) compares them with the
; values in the comments. Afterwards it answers the S-CPU like the driver (ready, then it
; echoes port 0), so the engine's uploads finish.

CONTROL = $F1
CPUIO0  = $F4
CPUIO1  = $F5
R       = $0800                 ; results (behind the program)

        .org $0200
Start:  clrp
        mov x, #$FF
        mov sp, x
        mov CONTROL, #$B0
        ; MOV dp,#imm / MOV dp,dp (operands in hardware order)
        mov $10, #$5A
        mov $11, $10
        mov a, $11
        mov !R+0, a             ; $5A
        mov $12, #$0F
        or $12, $10
        mov a, $12
        mov !R+1, a             ; $5F
        mov $13, #$F0
        and $13, #$3C
        mov a, $13
        mov !R+2, a             ; $30
        ; EOR A,#imm / ADC A,(X)
        mov a, #$FF
        eor a, #$0F
        mov x, #$10
        clrc
        adc a, (x)
        mov !R+3, a             ; $F0 + $5A = $4A
        ; SBC A,[dp]+Y
        mov $20, #<Table
        mov $21, #>Table
        mov y, #1
        setc
        mov a, #$80
        sbc a, [$20]+y
        mov !R+4, a             ; $80 - $11 = $6F
        ; CMP / BEQ
        mov a, #5
        cmp a, #5
        beq @eq
        mov a, #$EE
        bra @w6
@eq:    mov a, #$01
@w6:    mov !R+5, a             ; $01
        ; ASL / ROL dp
        mov $14, #$81
        asl $14
        rol $14
        mov a, $14
        mov !R+6, a             ; $05
        ; INC / DEC dp
        mov $15, #$FF
        inc $15
        dec $15
        dec $15
        mov a, $15
        mov !R+7, a             ; $FE
        ; SET1 / CLR1
        mov $16, #0
        set1 $16.7
        set1 $16.0
        clr1 $16.7
        mov a, $16
        mov !R+8, a             ; $01
        ; BBS / BBC
        mov $17, #$08
        mov a, #0
        bbs $17.3, @b1
        bra @b2
@b1:    or a, #$01
@b2:    bbc $17.2, @b3
        bra @b4
@b3:    or a, #$02
@b4:    bbs $17.2, @b5
        bra @b6
@b5:    or a, #$80
@b6:    mov !R+9, a             ; $03
        ; CBNE dp
        mov a, #3
        mov $18, #4
        mov y, #0
        cbne $18, @c1
        bra @c2
@c1:    mov y, #1
@c2:    mov a, y
        mov !R+10, a            ; $01
        ; DBNZ dp / DBNZ Y
        mov $19, #3
        mov a, #0
@d1:    inc a
        dbnz $19, @d1
        mov !R+11, a            ; $03
        mov y, #4
        mov a, #0
@d2:    inc a
        dbnz y, @d2
        mov !R+12, a            ; $04
        ; MUL YA / DIV YA,X
        mov y, #$12
        mov a, #$34
        mul ya
        mov !R+13, a            ; $A8
        mov a, y
        mov !R+14, a            ; $03
        mov y, #$01
        mov a, #$23
        mov x, #$10
        div ya, x
        mov !R+15, a            ; $12
        mov a, y
        mov !R+16, a            ; $03
        ; INCW / MOVW / ADDW / DECW / SUBW / CMPW / MOVW dp,YA
        mov $1A, #$FF
        mov $1B, #$00
        incw $1A
        mov a, $1B
        mov !R+17, a            ; $01
        movw ya, $1A
        addw ya, $1A
        mov a, y
        mov !R+18, a            ; $02
        movw ya, $1A
        decw $1A
        subw ya, $1A
        mov !R+19, a            ; $01
        cmpw ya, $1A
        mov a, #0
        bcs @w1
        mov a, #$01
@w1:    mov !R+20, a            ; $01
        movw $1C, ya
        mov a, $1C
        mov !R+21, a            ; $01
        ; XCN / DAA
        mov a, #$A5
        xcn a
        mov !R+22, a            ; $5A
        mov a, #$09
        clrc
        adc a, #$01
        daa a
        mov !R+23, a            ; $10
        ; MOV1 / NOT1 / OR1 / AND1 / EOR1 (bit << 13 | address)
        mov $1E, #$00
        setc
        mov1 $001E.3, c
        not1 $001E.0
        clrc
        or1 c, $001E.3
        mov1 $001E.7, c
        clrc
        or1 c, /$001E.1
        and1 c, $001E.0
        eor1 c, $001E.3
        mov1 $001E.6, c
        mov a, $1E
        mov !R+24, a            ; $89
        ; TSET1 / TCLR1
        mov a, #$30
        mov !Scratch, a
        mov a, #$03
        tset1 !Scratch
        mov a, #$10
        tclr1 !Scratch
        mov a, !Scratch
        mov !R+25, a            ; $23
        ; JMP [!abs+X]
        mov x, #2
        jmp [!Jumps+x]
J0:     mov a, #$EE
        bra J9
J1:     mov a, #$22
J9:     mov !R+26, a            ; $22
        ; CALL / RET / PUSH / POP
        mov a, #$11
        push a
        call Sub
        pop a
        clrc
        adc a, $1F
        mov !R+27, a            ; $88
        ; PCALL / TCALL (IPL ROM off for the RAM vector at $FFC0)
        pcall $80
        mov !R+28, a            ; $44
        mov CONTROL, #$30
        tcall 15
        mov CONTROL, #$B0
        mov !R+29, a            ; $66
        ; MOV (X)+,A / MOV A,(X)+
        mov x, #$40
        mov a, #$11
        mov (x)+, a
        mov a, #$22
        mov (x)+, a
        mov a, x
        mov !R+30, a            ; $42
        mov x, #$40
        mov a, (x)+
        mov a, (x)+
        mov !R+31, a            ; $22
        ; MOV [dp+X],A / MOV A,!abs+Y
        mov $22, #<(R+33)
        mov $23, #>(R+33)
        mov x, #2
        mov a, #$5C
        mov [$20+x], a          ; R+33 = $5C
        mov y, #1
        mov a, !Table+y
        mov !R+32, a            ; $11
        ; SETP / CLRP (direct page 1)
        setp
        mov $00, #$99
        clrp
        mov a, !$0100
        mov !R+34, a            ; $99
        ; branches on C, N, V
        mov a, #0
        setc
        bcc @f1
        or a, #$01
@f1:    clrc
        bcs @f2
        or a, #$02
@f2:    mov x, #$80
        bpl @f3
        or a, #$04
@f3:    mov x, #$01
        bmi @f4
        or a, #$08
@f4:    clrv
        bvs @f5
        or a, #$10
@f5:    push a
        mov a, #$7F
        clrc
        adc a, #$01
        pop a
        bvc @f6
        or a, #$20
@f6:    mov !R+35, a            ; $3F
        ; MOV X,SP / NOTC
        mov x, sp
        mov a, x
        mov !R+36, a            ; $FF
        clrc
        notc
        mov a, #0
        adc a, #0
        mov !R+37, a            ; $01
        ; CMP X,dp
        mov $24, #$07
        mov x, #$07
        cmp x, $24
        mov a, #0
        bne @g1
        mov a, #$01
@g1:    mov !R+38, a            ; $01
        ; LSR !abs / ROR A / OR A,!abs+X / MOV X,dp+Y / MOV dp+X,Y
        mov a, #$06
        mov !Scratch, a
        lsr !Scratch
        mov a, !Scratch
        mov !R+39, a            ; $03
        clrc
        mov a, #$81
        ror a
        mov !R+40, a            ; $40
        mov x, #1
        mov a, #0
        or a, !Table+x
        mov !R+41, a            ; $11
        mov y, #2
        mov x, $20+y
        mov a, x
        mov !R+42, a            ; $21 (low byte of R+33)
        mov x, #1
        mov y, #$7E
        mov $30+x, y
        mov a, $31
        mov !R+43, a            ; $7E
        ; done: marker, then answer like the driver
        mov a, #$A5
        mov !R+63, a
        mov CPUIO1, #$D5
        mov CPUIO0, #$00
Echo:   mov CPUIO0, CPUIO0
        bra Echo

Sub:    mov $1F, #$77
        ret
Table:  .byte $01, $11, $21
Jumps:  .word J0, J1
Scratch: .byte 0
        .assert * <= R, "the program reaches the results area"

        .org $FF80
        mov a, #$44
        ret

        .org $FFC0
        .word Tcall15
Tcall15:
        mov a, #$66
        ret
