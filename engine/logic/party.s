; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Party, inventory and gold. The database tables in ROM are described in
; assets.inc (AssetDatabase, AssetLevelTables); the game state lives in bank
; $7E:
;
; - game_gold: 0-999,999 (dword)
; - game_party: actor ids of up to 4 members in order, then zeros;
;   game_party_size: their number
; - game_items: count per item id (byte, 0-99)
; - game_actors: 64 bytes per actor (index = id - 1), see ACT_* below
;
; An actor's level follows its EXP: the level table holds the total EXP of
; every level. When the level changes, HP and MP change by as much as their
; maximum; HP stays at least 1 (there are no knock-outs outside battles).
; pt_steps counts the levels gained or lost by the last EXP or level change,
; so the event VM can charge them.
;
; All routines: AXY16, D = $0000, DBR = $80.

.p816
.smart -

.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "party.inc"

.export Party_NewGame, Party_Gold, Party_Items, Party_Join, Party_Leave, Party_InParty
.export Party_ChangeExp, Party_ChangeLevel, Party_ChangeHp, Party_ChangeMp, Party_Recover
.export Party_Equip, Party_SetName, Party_ActorOffset

MAX_GOLD        = 999999
MAX_COUNT       = 99
MAX_EXP         = 9999999
OP_ADD          = 0

.segment "ZEROPAGE"
pt_rec:         .res 3                  ; actor or item record
pt_ptr:         .res 3                  ; level table entry

.segment "BSS"
pt_amount:      .res 4                  ; argument: amount (unsigned, 24 bits used)
pt_steps:       .res 2                  ; levels gained or lost by the last change
pt_id:          .res 2                  ; actor id being changed
pt_state:       .res 2                  ; its offset in game_actors
pt_op:          .res 2                  ; 0 add, 1 remove
pt_tmp:         .res 4
pt_old:         .res 2                  ; level before a change
pt_index:       .res 2                  ; party slot while looping over members
pt_field:       .res 2                  ; state offset of the value being changed
pt_max:         .res 2
pt_old_hp:      .res 2                  ; Max HP and Max MP before a level change
pt_old_mp:      .res 2

.segment "BSS7E" : far
game_gold:      .res 4
game_party:     .res MAX_PARTY
game_party_size: .res 2
game_items:     .res 256
game_actors:    .res MAX_ACTORS * ACTOR_SIZE

; Run routine one for actor A, or for every party member if A = 0 (pt_id set).
.macro EACH_TARGET one
        .local all, member, done
        cmp #0
        beq all
        sta pt_id
        jmp one
all:
        stz pt_index
member:
        ldx pt_index
        cpx #MAX_PARTY
        bcs done
        lda f:game_party, x
        and #$00FF
        beq done
        sta pt_id
        jsr one
        inc pt_index
        bra member
done:
        rts
.endmacro

.segment "CODE"

; A new game: clear the state, give the start gold, set every actor up from
; its record and form the start party.
.proc Party_NewGame
        .a16
        .i16
        lda #0
        ldx #MAX_ACTORS * ACTOR_SIZE - 2
:       sta f:game_actors, x
        dex
        dex
        bpl :-
        ldx #256 - 2
:       sta f:game_items, x
        dex
        dex
        bpl :-
        sta f:game_party
        sta f:game_party + 2
        sta f:game_party_size
        lda AssetDatabase + DB_START_GOLD
        sta f:game_gold
        lda AssetDatabase + DB_START_GOLD + 2
        sta f:game_gold + 2

        lda #1
@actor:
        cmp AssetDatabase + DB_ACTOR_COUNT
        beq :+
        bcs @party
:       pha
        jsr InitActor
        pla
        inc a
        bra @actor
@party:
        ldx #0
:       lda AssetDatabase + DB_START_PARTY, x
        and #$00FF
        beq :+
        phx
        jsr Party_Join
        plx
:       inx
        cpx #MAX_PARTY
        bne :--
        rts
.endproc

; Actor A from its record: initial level, its EXP total, full HP and MP,
; initial equipment and name.
.proc InitActor
        .a16
        .i16
        sta pt_id
        jsr Party_ActorOffset
        sta pt_state
        jsr ActorRecord
        ldx pt_state
        ldy #ACTR_INIT_LEVEL
        lda [pt_rec], y
        and #$00FF
        sta f:game_actors + ACT_LEVEL, x
        A8
        ldy #ACTR_EQUIP                 ; equipment: 5 bytes
:       lda [pt_rec], y
        sta f:game_actors + ACT_EQUIP, x
        inx
        iny
        cpy #ACTR_EQUIP + 5
        bne :-
        ldx pt_state                    ; name: 16 bytes, then $00
        ldy #ACTR_NAME
:       lda [pt_rec], y
        sta f:game_actors + ACT_NAME, x
        inx
        iny
        cpy #ACTR_NAME + NAME_LENGTH
        bne :-
        lda #0
        sta f:game_actors + ACT_NAME, x
        A16
        ldx pt_state
        ldy #ACTR_NAME_STRIP
        lda [pt_rec], y
        sta f:game_actors + ACT_NAME_STRIP, x
        lda f:game_actors + ACT_LEVEL, x
        jsr LevelEntry
        ldx pt_state
        ldy #LEVEL_EXP
        lda [pt_ptr], y
        sta f:game_actors + ACT_EXP, x
        ldy #LEVEL_EXP + 2
        lda [pt_ptr], y
        and #$00FF
        sta f:game_actors + ACT_EXP + 2, x
        jmp Recover
.endproc

; A = actor id -> A = offset of its state in game_actors.
.proc Party_ActorOffset
        .a16
        .i16
        dec a
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        rts
.endproc

; pt_rec = record of actor pt_id.
.proc ActorRecord
        .a16
        .i16
        lda pt_id
        dec a
        asl a
        asl a
        asl a
        asl a
        asl a
        clc
        adc AssetDatabase + DB_ACTORS
        sta pt_rec
        A8
        lda AssetDatabase + DB_ACTORS + 2
        sta pt_rec + 2
        A16
        rts
.endproc

; pt_ptr = level table entry of actor pt_id for level A.
.proc LevelEntry
        .a16
        .i16
        dec a
        asl a
        asl a
        asl a
        asl a
        sta pt_tmp
        lda pt_id
        dec a
        sta pt_tmp + 2
        asl a
        clc
        adc pt_tmp + 2                  ; (id - 1) * 3
        tax
        lda AssetLevelTables, x
        clc
        adc pt_tmp
        sta pt_ptr
        A8
        lda AssetLevelTables + 2, x
        sta pt_ptr + 2
        A16
        rts
.endproc

; --- gold, items, members ---------------------------------------------------------

; Gold +/- pt_amount (A = 0 add, 1 remove), kept within 0-999,999.
.proc Party_Gold
        .a16
        .i16
        cmp #OP_ADD
        bne @remove
        lda f:game_gold
        clc
        adc pt_amount
        sta pt_tmp
        lda f:game_gold + 2
        adc pt_amount + 2
        sta pt_tmp + 2
        cmp #^MAX_GOLD                  ; more than the maximum?
        bcc @store
        bne @max
        lda pt_tmp
        cmp #.loword(MAX_GOLD)
        bcc @store
        beq @store
@max:
        lda #.loword(MAX_GOLD)
        sta pt_tmp
        lda #^MAX_GOLD
        sta pt_tmp + 2
        bra @store
@remove:
        lda f:game_gold
        sec
        sbc pt_amount
        sta pt_tmp
        lda f:game_gold + 2
        sbc pt_amount + 2
        sta pt_tmp + 2
        bcs @store
        stz pt_tmp                      ; below zero
        stz pt_tmp + 2
@store:
        lda pt_tmp
        sta f:game_gold
        lda pt_tmp + 2
        sta f:game_gold + 2
        rts
.endproc

; Count of item X +/- pt_amount (A = 0 add, 1 remove), kept within 0-99.
.proc Party_Items
        .a16
        .i16
        sta pt_op
        lda pt_amount + 2               ; amounts above 99 count as 99
        bne @big
        lda pt_amount
        cmp #MAX_COUNT
        bcc :+
@big:
        lda #MAX_COUNT
:       sta pt_tmp
        lda f:game_items, x
        and #$00FF
        ldy pt_op
        bne @remove
        clc
        adc pt_tmp
        cmp #MAX_COUNT
        bcc @store
        lda #MAX_COUNT
        bra @store
@remove:
        sec
        sbc pt_tmp
        bcs @store
        lda #0
@store:
        A8
        sta f:game_items, x
        A16
        rts
.endproc

; Carry set if actor A is in the party (X = its slot).
.proc Party_InParty
        .a16
        .i16
        sta pt_tmp
        ldx #0
:       lda f:game_party, x
        and #$00FF
        cmp pt_tmp
        beq @yes
        inx
        cpx #MAX_PARTY
        bne :-
        clc
        rts
@yes:
        sec
        rts
.endproc

; Actor A joins the party unless it is a member already or the party is full.
.proc Party_Join
        .a16
        .i16
        jsr Party_InParty               ; keeps the actor id in pt_tmp
        bcs @done
        lda f:game_party_size
        cmp #MAX_PARTY
        bcs @done
        tax
        lda pt_tmp
        A8
        sta f:game_party, x
        A16
        inx
        txa
        sta f:game_party_size
@done:
        rts
.endproc

; Actor A leaves the party; the members behind it move up.
.proc Party_Leave
        .a16
        .i16
        jsr Party_InParty
        bcc @done
        A8
@shift:
        cpx #MAX_PARTY - 1
        bcs @last
        lda f:game_party + 1, x
        sta f:game_party, x
        inx
        bra @shift
@last:
        lda #0
        sta f:game_party + MAX_PARTY - 1
        A16
        lda f:game_party_size
        dec a
        sta f:game_party_size
@done:
        rts
.endproc

; --- EXP, level, HP, MP -----------------------------------------------------------

; EXP of actor A (0 = every member) +/- pt_amount (X = 0 add, 1 remove),
; kept within 0-9,999,999; the level follows.
.proc Party_ChangeExp
        .a16
        .i16
        stx pt_op
        stz pt_steps
        EACH_TARGET ExpOne
.endproc

.proc ExpOne
        .a16
        .i16
        jsr Select
        lda pt_op
        bne @remove
        lda f:game_actors + ACT_EXP, x
        clc
        adc pt_amount
        sta pt_tmp
        lda f:game_actors + ACT_EXP + 2, x
        adc pt_amount + 2
        sta pt_tmp + 2
        cmp #^MAX_EXP
        bcc @store
        bne @max
        lda pt_tmp
        cmp #.loword(MAX_EXP)
        bcc @store
        beq @store
@max:
        lda #.loword(MAX_EXP)
        sta pt_tmp
        lda #^MAX_EXP
        sta pt_tmp + 2
        bra @store
@remove:
        lda f:game_actors + ACT_EXP, x
        sec
        sbc pt_amount
        sta pt_tmp
        lda f:game_actors + ACT_EXP + 2, x
        sbc pt_amount + 2
        sta pt_tmp + 2
        bcs @store
        stz pt_tmp
        stz pt_tmp + 2
@store:
        lda pt_tmp
        sta f:game_actors + ACT_EXP, x
        lda pt_tmp + 2
        sta f:game_actors + ACT_EXP + 2, x
        lda f:game_actors + ACT_LEVEL, x
        sta pt_old
@up:                                    ; up while the next level's total is reached
        ldx pt_state
        lda f:game_actors + ACT_LEVEL, x
        jsr MaxLevel
        bcs @down
        inc a
        jsr ExpReached
        bcc @down
        ldx pt_state
        sta f:game_actors + ACT_LEVEL, x
        inc pt_steps
        bra @up
@down:                                  ; down while the level's total is not reached
        ldx pt_state
        lda f:game_actors + ACT_LEVEL, x
        cmp #2
        bcc @done
        jsr ExpReached
        bcs @done
        dec a
        ldx pt_state
        sta f:game_actors + ACT_LEVEL, x
        inc pt_steps
        bra @down
@done:
        jmp AdjustToLevel
.endproc

; Carry set if level A is the actor's maximum level or above (pt_tmp = the
; maximum). Keeps A.
.proc MaxLevel
        .a16
        .i16
        pha
        ldy #ACTR_MAX_LEVEL
        lda [pt_rec], y
        and #$00FF
        sta pt_tmp
        pla
        cmp pt_tmp
        rts
.endproc

; Carry set if the actor's EXP reach the total of level A. Keeps A.
.proc ExpReached
        .a16
        .i16
        pha
        jsr LevelEntry
        ldx pt_state
        ldy #LEVEL_EXP + 2
        lda [pt_ptr], y
        and #$00FF
        sta pt_tmp
        lda f:game_actors + ACT_EXP + 2, x
        cmp pt_tmp
        bne :+
        ldy #LEVEL_EXP
        lda f:game_actors + ACT_EXP, x
        cmp [pt_ptr], y
:       pla
        rts
.endproc

; Level of actor A (0 = every member) +/- pt_amount (X = 0 add, 1 remove),
; kept within 1 and the maximum level; EXP become the new level's total.
.proc Party_ChangeLevel
        .a16
        .i16
        stx pt_op
        stz pt_steps
        EACH_TARGET LevelOne
.endproc

.proc LevelOne
        .a16
        .i16
        jsr Select
        lda f:game_actors + ACT_LEVEL, x
        sta pt_old
        lda pt_amount + 2               ; more than 98 levels count as 98
        bne @big
        lda pt_amount
        cmp #98
        bcc :+
@big:
        lda #98
:       sta pt_tmp + 2
        lda pt_op
        bne @remove
        lda pt_old
        clc
        adc pt_tmp + 2
        jsr MaxLevel
        bcc @store
        lda pt_tmp                      ; the maximum level
        bra @store
@remove:
        lda pt_old
        sec
        sbc pt_tmp + 2
        beq :+
        bpl @store
:       lda #1
@store:
        ldx pt_state
        sta f:game_actors + ACT_LEVEL, x
        sec                             ; steps += |new - old|
        sbc pt_old
        bpl :+
        eor #$FFFF
        inc a
:       clc
        adc pt_steps
        sta pt_steps
        lda f:game_actors + ACT_LEVEL, x
        jsr LevelEntry
        ldx pt_state
        ldy #LEVEL_EXP
        lda [pt_ptr], y
        sta f:game_actors + ACT_EXP, x
        ldy #LEVEL_EXP + 2
        lda [pt_ptr], y
        and #$00FF
        sta f:game_actors + ACT_EXP + 2, x
        jmp AdjustToLevel
.endproc

; After a level change from pt_old: HP and MP change by as much as their
; maximum and stay within 1 (HP) or 0 (MP) and the new maximum.
.proc AdjustToLevel
        .a16
        .i16
        ldx pt_state
        lda f:game_actors + ACT_LEVEL, x
        cmp pt_old
        beq @done
        lda pt_old
        jsr LevelEntry
        ldy #LEVEL_MAX_HP
        lda [pt_ptr], y
        sta pt_old_hp
        ldy #LEVEL_MAX_MP
        lda [pt_ptr], y
        sta pt_old_mp
        ldx pt_state
        lda f:game_actors + ACT_LEVEL, x
        jsr LevelEntry
        ldx pt_state
        ldy #LEVEL_MAX_HP
        lda [pt_ptr], y
        sec
        sbc pt_old_hp
        clc
        adc f:game_actors + ACT_HP, x
        bmi @hp1
        bne :+
@hp1:
        lda #1
:       cmp [pt_ptr], y
        bcc :+
        lda [pt_ptr], y
:       sta f:game_actors + ACT_HP, x
        ldy #LEVEL_MAX_MP
        lda [pt_ptr], y
        sec
        sbc pt_old_mp
        clc
        adc f:game_actors + ACT_MP, x
        bpl :+
        lda #0
:       cmp [pt_ptr], y
        bcc :+
        lda [pt_ptr], y
:       sta f:game_actors + ACT_MP, x
@done:
        rts
.endproc

; HP of actor A (0 = every member) +/- pt_amount (X = 0 add, 1 remove),
; kept within 1 and Max HP.
.proc Party_ChangeHp
        .a16
        .i16
        stx pt_op
        EACH_TARGET HpOne
.endproc

.proc HpOne
        .a16
        .i16
        lda #ACT_HP
        ldy #LEVEL_MAX_HP
        jsr ChangeValue
        cmp #0
        bne :+
        inc a                           ; at least 1 HP
:       sta f:game_actors + ACT_HP, x
        rts
.endproc

; MP of actor A (0 = every member) +/- pt_amount (X = 0 add, 1 remove),
; kept within 0 and Max MP.
.proc Party_ChangeMp
        .a16
        .i16
        stx pt_op
        EACH_TARGET MpOne
.endproc

.proc MpOne
        .a16
        .i16
        lda #ACT_MP
        ldy #LEVEL_MAX_MP
        jsr ChangeValue
        sta f:game_actors + ACT_MP, x
        rts
.endproc

; The value at state offset A of actor pt_id +/- pt_amount, kept within 0 and
; the level table word at Y. Out: A = new value, X = state offset of the actor.
.proc ChangeValue
        .a16
        .i16
        sta pt_field
        phy
        jsr Select
        lda f:game_actors + ACT_LEVEL, x
        jsr LevelEntry
        ply
        lda [pt_ptr], y
        sta pt_max
        lda pt_state
        clc
        adc pt_field
        tax
        lda pt_op
        bne @remove
        lda pt_amount + 2
        bne @max
        lda f:game_actors, x
        clc
        adc pt_amount
        bcs @max
        cmp pt_max
        bcc @done
@max:
        lda pt_max
        bra @done
@remove:
        lda pt_amount + 2
        bne @zero
        lda f:game_actors, x
        sec
        sbc pt_amount
        bcs @done
@zero:
        lda #0
@done:
        ldx pt_state
        rts
.endproc

; Actor A (0 = every member) gets back all HP and MP.
.proc Party_Recover
        .a16
        .i16
        EACH_TARGET Recover
.endproc

; HP and MP of actor pt_id to their maximum.
.proc Recover
        .a16
        .i16
        jsr Select
        lda f:game_actors + ACT_LEVEL, x
        jsr LevelEntry
        ldx pt_state
        ldy #LEVEL_MAX_HP
        lda [pt_ptr], y
        sta f:game_actors + ACT_HP, x
        ldy #LEVEL_MAX_MP
        lda [pt_ptr], y
        sta f:game_actors + ACT_MP, x
        rts
.endproc

; pt_state and X = state offset, pt_rec = record of actor pt_id.
.proc Select
        .a16
        .i16
        jsr ActorRecord
        lda pt_id
        jsr Party_ActorOffset
        sta pt_state
        tax
        rts
.endproc

; --- equipment and name -----------------------------------------------------------

; Actor A puts item Y (0 = nothing) into slot X. The new item leaves the
; inventory if it is there, the old one goes into it (at most 99).
.proc Party_Equip
        .a16
        .i16
        sty pt_tmp                      ; new item
        stx pt_tmp + 2                  ; slot
        jsr Party_ActorOffset
        clc
        adc pt_tmp + 2
        sta pt_state                    ; offset of the slot
        tax
        lda f:game_actors + ACT_EQUIP, x
        and #$00FF
        cmp pt_tmp
        beq @done
        tay                             ; old item
        lda pt_tmp
        beq @off
        tax
        lda f:game_items, x
        and #$00FF
        beq @off
        dec a
        A8
        sta f:game_items, x
        A16
@off:
        tya
        beq @store
        tax
        lda f:game_items, x
        and #$00FF
        cmp #MAX_COUNT
        bcs @store
        inc a
        A8
        sta f:game_items, x
        A16
@store:
        ldx pt_state
        A8
        lda pt_tmp
        sta f:game_actors + ACT_EQUIP, x
        A16
@done:
        rts
.endproc

; Actor A takes the name at X (bank core_arg_bank, $00-terminated, at most 16
; characters, followed by the word of its menu strip). Out: A = bytes read
; including the $00 and the strip.
.proc Party_SetName
        .a16
        .i16
        stx pt_ptr
        sta pt_id
        tax
        A8
        lda core_arg_bank
        sta pt_ptr + 2
        A16
        txa
        jsr Party_ActorOffset
        tax
        ldy #0
        A8
@copy:
        lda [pt_ptr], y
        sta f:game_actors + ACT_NAME, x
        beq @end
        inx
        iny
        cpy #NAME_LENGTH
        bne @copy
        lda #0
        sta f:game_actors + ACT_NAME, x
@skip:                                  ; up to the $00 (names have at most 16 characters)
        lda [pt_ptr], y
        beq @end
        iny
        bra @skip
@end:
        A16
        iny
        lda pt_id
        jsr Party_ActorOffset
        tax
        lda [pt_ptr], y
        sta f:game_actors + ACT_NAME_STRIP, x
        iny
        iny
        tya
        rts
.endproc
