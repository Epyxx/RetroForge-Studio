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
; - game_actors: 64 bytes per actor (index = id - 1), see ACT_* in party.inc;
;   besides level, EXP, HP, MP, equipment and name an actor has its states (a
;   bit mask) and the skills it knows (in the order learned: a new game knows
;   those up to the initial level, a battle's level-ups teach more)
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

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "party.inc"

.export Party_NewGame, Party_Gold, Party_Items, Party_Join, Party_Leave, Party_InParty
.export Party_ChangeExp, Party_ChangeLevel, Party_ChangeHp, Party_ChangeMp, Party_Recover
.export Party_Equip, Party_SetName, Party_ActorOffset, Party_Parameter, Party_UseItem, Party_ItemRecord
.export Party_ExpToNext, Party_Learn, Party_ChangeState, Party_HasState, Party_ChangeSkill, Party_KnowsSkill
.export Party_TopState, Party_Step, Party_UseSkill, Party_SkillRecord
.exportzp pt_rec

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
pt_item:        .res 2                  ; item being used
pt_used:        .res 2                  ; non-zero once the item changed something
pt_param:       .res 2
pt_base:        .res 2                  ; fixed amount of a recovery

.segment "BSS7E" : far
game_gold:      .res 4
game_party:     .res MAX_PARTY
game_party_size: .res 2
game_items:     .res 256
game_actors:    .res MAX_ACTORS * ACTOR_SIZE
game_flags:     .res 2                  ; FLAG_NO_MENU, FLAG_NO_SAVE
game_time:      .res 4                  ; play time in frames (save.s keeps it up to date)
pt_learned:     .res MAX_SKILLS             ; skills learned by the last Party_Learn
pt_learned_n:   .res 2
game_steps:     .res 2                  ; the player's steps (map effects of states)
ps_member:      .res 2                  ; Party_Step, Party_UseSkill
ps_state:       .res 2
ps_user:        .res 2
ps_skill:       .res 2                  ; offset of the skill's record
ps_target:      .res 2
ps_amount:      .res 2
ps_used:        .res 2
ps_best:        .res 2                  ; Party_TopState
ps_rank:        .res 2
ps_has:         .res 2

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
        sta f:game_flags
        sta f:game_steps
        lda AssetHud + HUD_FLAGS        ; a HUD hidden at the start
        and #HUDF_HIDDEN
        beq :+
        lda #FLAG_NO_HUD
        sta f:game_flags
        lda #0
:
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
        lda 1, s                        ; the skills up to its initial level
        jsr Party_ActorOffset
        tax
        lda f:game_actors + ACT_LEVEL, x
        tay
        ldx #0
        lda 1, s
        jsr Party_Learn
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

; Actor A learns the skills of the levels above X up to Y (its list in
; AssetBattleData, in list order); skills it knows are skipped, and it knows at
; most MAX_SKILLS. The new ones are listed in pt_learned (pt_learned_n of them).
.proc Party_Learn
        .a16
        .i16
        stx pt_tmp                      ; from
        sty pt_tmp + 2                  ; to
        pha
        jsr Party_ActorOffset
        sta pt_state
        lda #0
        sta f:pt_learned_n
        pla
        dec a
        asl a
        clc
        adc f:AssetBattleData + BD_LEARN
        tax
        lda f:AssetBattleData, x        ; its (level, skill) pairs
        tax
@pair:
        lda f:AssetBattleData, x
        and #$00FF
        beq @done
        cmp pt_tmp
        beq @next
        bcc @next                       ; level <= from
        cmp pt_tmp + 2
        beq :+
        bcs @next                       ; level > to
:       lda f:AssetBattleData + 1, x
        and #$00FF
        phx
        jsr Know
        plx
@next:  inx
        inx
        bra @pair
@done:  rts
.endproc

; Actor pt_state learns skill A unless it knows it or MAX_SKILLS already.
.proc Know
        .a16
        .i16
        sta pt_param
        ldx pt_state
        ldy #0
@scan:
        lda f:game_actors + ACT_SKILLS, x
        and #$00FF
        beq @add
        cmp pt_param
        beq @done
        inx
        iny
        cpy #MAX_SKILLS
        bne @scan
@done:  rts
@add:
        A8
        lda pt_param
        sta f:game_actors + ACT_SKILLS, x
        A16
        lda f:pt_learned_n
        tax
        inc a
        sta f:pt_learned_n
        A8
        lda pt_param
        sta f:pt_learned, x
        A16
        rts
.endproc

; --- states and skills ---------------------------------------------------------------

; Actor A (0 = every member) gets (X = 0) or loses (X = 1) state Y.
.proc Party_ChangeState
        .a16
        .i16
        sty pt_param
        stx pt_op
        EACH_TARGET StateOne
.endproc

.proc StateOne
        .a16
        .i16
        lda pt_param
        jsr StateMask
        lda pt_id
        jsr Party_ActorOffset
        tax
        lda pt_op
        bne @remove
        lda f:game_actors + ACT_STATES, x
        ora pt_tmp
        sta f:game_actors + ACT_STATES, x
        lda f:game_actors + ACT_STATES + 2, x
        ora pt_tmp + 2
        sta f:game_actors + ACT_STATES + 2, x
        rts
@remove:
        lda pt_tmp
        eor #$FFFF
        and f:game_actors + ACT_STATES, x
        sta f:game_actors + ACT_STATES, x
        lda pt_tmp + 2
        eor #$FFFF
        and f:game_actors + ACT_STATES + 2, x
        sta f:game_actors + ACT_STATES + 2, x
        rts
.endproc

; pt_tmp (dword) = the bit of state A (1-32).
.proc StateMask
        .a16
        .i16
        dec a
        tax
        lda #1
        sta pt_tmp
        stz pt_tmp + 2
:       cpx #0
        beq :+
        asl pt_tmp
        rol pt_tmp + 2
        dex
        bra :-
:       rts
.endproc

; Carry set if actor A has state X.
.proc Party_HasState
        .a16
        .i16
        pha
        txa
        jsr StateMask
        pla
        jsr Party_ActorOffset
        tax
        lda f:game_actors + ACT_STATES, x
        and pt_tmp
        bne @yes
        lda f:game_actors + ACT_STATES + 2, x
        and pt_tmp + 2
        bne @yes
        clc
        rts
@yes:   sec
        rts
.endproc

; A = the state of actor A with the highest priority (the lower id on ties), 0 if
; it has none.
.proc Party_TopState
        .a16
        .i16
        sta pt_id
        lda #0
        sta f:ps_best
        sta f:ps_rank                   ; priority + 1 of the best so far (0 = none)
        lda #1
        sta f:ps_state
@state:
        lda f:ps_state
        cmp f:AssetBattleData + BD_STATE_COUNT
        beq :+
        bcs @done
:       tax
        lda pt_id
        jsr Party_HasState
        bcc @next
        lda f:ps_state
        jsr StateRecord
        lda f:AssetBattleData + STS_PRIORITY, x
        and #$00FF
        inc a
        cmp f:ps_rank
        beq @next
        bcc @next                       ; not higher: the lower id stays
        sta f:ps_rank
        lda f:ps_state
        sta f:ps_best
@next:  lda f:ps_state
        inc a
        sta f:ps_state
        bra @state
@done:  lda f:ps_best
        rts
.endproc

; A = state id -> X = offset of its record in AssetBattleData.
.proc StateRecord
        .a16
        .i16
        dec a
        asl a
        asl a
        asl a
        asl a
        asl a
        clc
        adc f:AssetBattleData + BD_STATES
        tax
        rts
.endproc

; A = skill id -> X = offset of its record in AssetBattleData.
.proc Party_SkillRecord
        .a16
        .i16
        dec a
        asl a
        asl a
        asl a
        asl a
        asl a                           ; × SKILL_SIZE (32)
        clc
        adc f:AssetBattleData + BD_SKILLS
        tax
        rts
.endproc

; Actor A learns (X = 0) or forgets (X = 1) skill Y. It learns a skill only if it
; does not know it and knows fewer than MAX_SKILLS; a forgotten skill leaves no
; gap (the later ones move up).
.proc Party_ChangeSkill
        .a16
        .i16
        sta pt_id
        sty pt_param
        cpx #0
        bne @forget
        jsr Party_ActorOffset
        sta pt_state
        lda #0
        sta f:pt_learned_n
        lda pt_param
        jmp Know
@forget:
        jsr Party_ActorOffset
        tax
        ldy #0
@scan:
        cpy #MAX_SKILLS
        bcs @done
        lda f:game_actors + ACT_SKILLS, x
        and #$00FF
        beq @done
        cmp pt_param
        beq @shift
        inx
        iny
        bra @scan
@shift:
        iny
        cpy #MAX_SKILLS
        bcs @last
        A8
        lda f:game_actors + ACT_SKILLS + 1, x
        sta f:game_actors + ACT_SKILLS, x
        A16
        inx
        bra @shift
@last:  A8
        lda #0
        sta f:game_actors + ACT_SKILLS, x
        A16
@done:  rts
.endproc

; Carry set if actor A knows skill X.
.proc Party_KnowsSkill
        .a16
        .i16
        stx pt_param
        jsr Party_ActorOffset
        tax
        ldy #0
@scan:
        lda f:game_actors + ACT_SKILLS, x
        and #$00FF
        beq @no
        cmp pt_param
        beq @yes
        inx
        iny
        cpy #MAX_SKILLS
        bne @scan
@no:    clc
        rts
@yes:   sec
        rts
.endproc

; One step of the player: every member's states with an HP change on the map
; (every STS_STEPS steps, STS_HP_MAP percent of Max HP, at least 1; damage leaves
; at least 1 HP), members in party order, states in id order.
.proc Party_Step
        .a16
        .i16
        lda f:game_steps
        inc a
        sta f:game_steps
        lda #0
        sta f:ps_member
@member:
        lda f:ps_member
        cmp f:game_party_size
        bcc :+
        rts
:       lda #1
        sta f:ps_state
@state:
        lda f:ps_state
        cmp f:AssetBattleData + BD_STATE_COUNT
        beq :+
        bcs @next
:       jsr StateRecord
        lda f:AssetBattleData + STS_HP_MAP, x
        and #$00FF
        beq @skip
        lda f:AssetBattleData + STS_STEPS, x
        beq @skip
        sta pt_tmp + 2                  ; every n steps
        lda f:game_steps
        jsr Remainder
        bne @skip
        lda f:ps_member                 ; the member has it?
        tax
        lda f:game_party, x
        and #$00FF
        sta pt_base
        lda f:ps_state
        tax
        lda pt_base
        jsr Party_HasState
        bcc @skip
        jsr MapEffect
@skip:  lda f:ps_state
        inc a
        sta f:ps_state
        bra @state
@next:  lda f:ps_member
        inc a
        sta f:ps_member
        bra @member
.endproc

; A mod pt_tmp + 2 (16 bits, unsigned, not 0) -> A; Z set if 0.
.proc Remainder
        .a16
        .i16
        sta pt_tmp
        lda #0
        ldx #16
@bit:   asl pt_tmp
        rol a
        cmp pt_tmp + 2
        bcc :+
        sbc pt_tmp + 2
:       dex
        bne @bit
        cmp #0
        rts
.endproc

; State ps_state changes the HP of actor pt_base by its map percentage.
.proc MapEffect
        .a16
        .i16
        lda f:ps_state
        jsr StateRecord
        lda f:AssetBattleData + STS_HP_MAP, x
        and #$00FF
        sta pt_op                       ; bit 7: damage
        bit #$0080
        beq :+
        eor #$00FF
        inc a
:       and #$00FF
        pha                             ; |percent| (Party_Parameter uses pt_tmp)
        lda pt_base
        ldx #0
        jsr Party_Parameter             ; Max HP
        plx
        jsr Percent
        bne :+
        lda #1
:       sta pt_amount
        stz pt_amount + 2
        ldx #0
        lda pt_op
        and #$0080
        beq :+
        ldx #1
:       lda pt_base
        jmp Party_ChangeHp
.endproc

; A × X / 100 (A up to 9999, X up to 255) -> A, through the hardware multiplier
; (two 8 × 8 products) and a 24 / 8-bit division by 100.
.proc Percent
        .a16
        .i16
        sta pt_tmp
        A8
        lda pt_tmp
        sta f:WRMPYA
        txa
        sta f:WRMPYB
        nop
        nop
        nop
        nop
        A16
        lda f:RDMPYL
        sta pt_tmp + 2                  ; low byte × X
        A8
        lda pt_tmp + 1
        sta f:WRMPYA
        txa
        sta f:WRMPYB
        nop
        nop
        nop
        nop
        A16
        lda f:RDMPYL                    ; high byte × X, × 256
        xba
        pha
        and #$FF00
        clc
        adc pt_tmp + 2
        sta pt_tmp + 2                  ; low 16 bits of the product
        pla
        and #$00FF
        adc #0
        sta pt_tmp                      ; bits 16-23
        ldx #32                         ; (pt_tmp:pt_tmp+2) / 100, shift and subtract
        lda #0
@bit:   asl pt_tmp + 2
        rol pt_tmp
        rol a
        cmp #100
        bcc :+
        sbc #100
        inc pt_tmp + 2
:       dex
        bne @bit
        lda pt_tmp + 2
        rts
.endproc

; Actor A uses skill X on actor Y (0 = every member) in the menu: recovery skills
; restore power + Attack × AI / 20 + Mind × MI / 40 HP or MP (the actor's
; parameters with equipment, no variance, at most 9999); then the skill's states
; are added (id order) and removed (id order). It pays the MP only if this
; changed something. Out: carry set if it did.
.proc Party_UseSkill
        .a16
        .i16
        sta f:ps_user
        tya
        sta f:ps_target
        txa
        jsr Party_SkillRecord
        txa
        sta f:ps_skill
        lda #0
        sta f:ps_used
        sta f:ps_amount
        lda f:AssetBattleData + SK_KIND, x
        and #$00FF
        cmp #SKILL_RECOVERY
        bne @targets
        lda f:AssetBattleData + SK_POWER, x
        sta f:ps_amount
        ldx #2                          ; Attack × AI / 20
        ldy #SK_ATTACK
        lda #20
        jsr Influence
        ldx #4                          ; Mind × MI / 40
        ldy #SK_MIND
        lda #40
        jsr Influence
        lda f:ps_amount
        cmp #10000
        bcc @targets
        lda #9999
        sta f:ps_amount
@targets:
        lda f:ps_target
        beq @party
        jsr SkillOn
        bra @pay
@party:
        lda #0
        sta f:ps_member
@member:
        lda f:ps_member
        cmp f:game_party_size
        bcs @pay
        tax
        lda f:game_party, x
        and #$00FF
        jsr SkillOn
        lda f:ps_member
        inc a
        sta f:ps_member
        bra @member
@pay:
        lda f:ps_used
        bne :+
        clc
        rts
:       lda f:ps_skill
        tax
        lda f:AssetBattleData + SK_MP, x
        sta pt_tmp + 2
        lda f:ps_user
        jsr Party_ActorOffset
        tax
        lda f:game_actors + ACT_MP, x
        sec
        sbc pt_tmp + 2
        bcs :+
        lda #0
:       sta f:game_actors + ACT_MP, x
        sec
        rts
.endproc

; ps_amount + parameter X of the user × the skill's byte at field Y / A.
.proc Influence
        .a16
        .i16
        pha                             ; divisor
        phy                             ; field
        lda f:ps_user
        jsr Party_Parameter
        sta pt_tmp
        pla
        clc
        adc f:ps_skill
        tax
        lda f:AssetBattleData, x
        and #$00FF
        tax
        lda pt_tmp
        jsr Times
        plx
        jsr Over
        clc
        adc f:ps_amount
        sta f:ps_amount
        rts
.endproc

; A × X (X a byte, the product within 16 bits) through the hardware multiplier.
.proc Times
        .a16
        .i16
        sta pt_tmp
        A8
        lda pt_tmp
        sta f:WRMPYA
        txa
        sta f:WRMPYB
        nop
        nop
        nop
        nop
        A16
        lda f:RDMPYL
        sta pt_tmp + 2
        A8
        lda pt_tmp + 1
        sta f:WRMPYA
        txa
        sta f:WRMPYB
        nop
        nop
        nop
        nop
        A16
        lda f:RDMPYL
        xba
        and #$FF00
        clc
        adc pt_tmp + 2
        rts
.endproc

; A / X (X a byte, not 0) through the hardware divider.
.proc Over
        .a16
        .i16
        sta f:WRDIVL
        A8
        txa
        sta f:WRDIVB
        A16
        nop                             ; 16 cycles
        nop
        nop
        nop
        nop
        nop
        nop
        lda f:RDDIVL
        rts
.endproc

; Skill ps_skill on actor A: the recovery, then the states. ps_used = 1 if
; anything changed.
.proc SkillOn
        .a16
        .i16
        sta pt_base
        lda f:ps_skill
        tax
        lda f:AssetBattleData + SK_KIND, x
        and #$00FF
        cmp #SKILL_RECOVERY
        bne @states
        lda f:AssetBattleData + SK_STAT, x
        and #$00FF
        asl a
        sta pt_op                       ; 0 HP, 2 MP
        lda pt_base
        jsr Party_ActorOffset
        clc
        adc pt_op
        tax
        lda f:game_actors + ACT_HP, x
        pha
        lda f:ps_amount
        sta pt_amount
        stz pt_amount + 2
        ldx #0
        lda pt_op
        bne :+
        lda pt_base
        jsr Party_ChangeHp
        bra :++
:       lda pt_base
        jsr Party_ChangeMp
:       lda f:ps_skill                  ; (Party_ChangeHp/Mp clobber pt_op)
        tax
        lda f:AssetBattleData + SK_STAT, x
        and #$00FF
        asl a
        sta pt_op
        lda pt_base
        jsr Party_ActorOffset
        clc
        adc pt_op
        tax
        pla
        cmp f:game_actors + ACT_HP, x
        beq @states
        lda #1
        sta f:ps_used
@states:
        lda #SK_ADD                     ; first the states to add, then those to remove
        jsr ChangeStates
        lda #SK_REMOVE
        ; fall through
.endproc

; The states in the skill's mask at field A (SK_ADD or SK_REMOVE) are added or
; removed for actor pt_base (id order); ps_used = 1 for each change.
.proc ChangeStates
        .a16
        .i16
        sta f:ps_rank
        lda #1
        sta f:ps_state
@state:
        lda f:ps_state
        cmp f:AssetBattleData + BD_STATE_COUNT
        beq :+
        bcs @done
:       jsr StateMask
        lda f:ps_skill
        clc
        adc f:ps_rank
        tax
        lda f:AssetBattleData, x
        and pt_tmp
        bne @in
        lda f:AssetBattleData + 2, x
        and pt_tmp + 2
        beq @next
@in:    lda f:ps_state
        tax
        lda pt_base
        jsr Party_HasState
        lda #0
        rol a
        sta f:ps_has                    ; 1: it has the state
        lda f:ps_rank
        cmp #SK_ADD
        bne @remove
        lda f:ps_has
        bne @next                       ; has it already
        ldx #0
        bra @change
@remove:
        lda f:ps_has
        beq @next                       ; does not have it
        ldx #1
@change:
        lda f:ps_state
        tay
        lda pt_base
        jsr Party_ChangeState
        lda #1
        sta f:ps_used
@next:  lda f:ps_state
        inc a
        sta f:ps_state
        bra @state
@done:  rts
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
        lda #0                          ; and no states
        sta f:game_actors + ACT_STATES, x
        sta f:game_actors + ACT_STATES + 2, x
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

; --- parameters and items -----------------------------------------------------------

; pt_rec = record of item A (from 1).
.proc Party_ItemRecord
        .a16
        .i16
        dec a
        asl a
        asl a
        asl a
        asl a
        asl a
        clc
        adc AssetDatabase + DB_ITEMS
        sta pt_rec
        A8
        lda AssetDatabase + DB_ITEMS + 2
        sta pt_rec + 2
        A16
        rts
.endproc

; Parameter X (0 Max HP .. 5 Agility) of actor A: the level's value plus the
; bonuses of its equipment (Attack to Agility), kept within 0-999 (Max HP 1-9999).
.proc Party_Parameter
        .a16
        .i16
        sta pt_id
        stx pt_param
        jsr Party_ActorOffset
        sta pt_state
        tax
        lda f:game_actors + ACT_LEVEL, x
        jsr LevelEntry
        lda pt_param
        asl a
        clc
        adc #LEVEL_MAX_HP
        tay
        lda [pt_ptr], y
        sta pt_max                      ; the value so far
        lda pt_param
        cmp #2
        bcc @done                       ; Max HP and Max MP have no bonuses
        stz pt_index                    ; slot
@slot:
        lda pt_state
        clc
        adc pt_index
        tax
        lda f:game_actors + ACT_EQUIP, x
        and #$00FF
        beq @next
        jsr Party_ItemRecord
        lda pt_param                    ; ITEM_BONUSES + (parameter - 2) × 2
        asl a
        clc
        adc #ITEM_BONUSES - 4
        tay
        lda [pt_rec], y
        clc
        adc pt_max
        sta pt_max
@next:
        inc pt_index
        lda pt_index
        cmp #5
        bne @slot
        lda pt_max                      ; within 0-999
        bpl :+
        lda #0
:       cmp #1000
        bcc :+
        lda #999
:       sta pt_max
@done:
        lda pt_max
        rts
.endproc

; Use item A on actor X (0 = every member). Medicine restores HP and MP
; (amount + percent of the maximum); the item is used up unless reusable and
; only if it changed something. Out: carry set if it was used.
.proc Party_UseItem
        .a16
        .i16
        sta pt_item
        stz pt_used
        txa
        bne @one
        stz pt_index                    ; every member
@member:
        ldx pt_index
        cpx #MAX_PARTY
        bcs @done
        lda f:game_party, x
        and #$00FF
        beq @done
        jsr UseOn
        inc pt_index
        bra @member
@one:
        jsr UseOn
@done:
        lda pt_used
        beq @none
        lda pt_item
        jsr Party_ItemRecord
        ldy #ITEM_FLAGS
        lda [pt_rec], y
        and #ITEMFLAG_REUSABLE
        bne :+
        ldx pt_item                     ; used up
        lda #1
        sta pt_amount
        stz pt_amount + 2
        lda #1
        jsr Party_Items
:       sec
        rts
@none:
        clc
        rts
.endproc

; The item pt_item on actor A: HP, then MP.
.proc UseOn
        .a16
        .i16
        sta pt_id
        lda pt_index                    ; (kept: the member loop uses it)
        pha
        jsr Select
        lda f:game_actors + ACT_HP, x
        pha
        lda f:game_actors + ACT_MP, x
        pha
        lda pt_item
        jsr Party_ItemRecord
        ldy #ITEM_HP
        lda [pt_rec], y
        sta pt_base
        ldy #ITEM_HP_PERCENT
        lda [pt_rec], y
        and #$00FF
        ldy #LEVEL_MAX_HP
        jsr Restore
        jsr HpOne
        lda pt_item
        jsr Party_ItemRecord
        ldy #ITEM_MP
        lda [pt_rec], y
        sta pt_base
        ldy #ITEM_MP_PERCENT
        lda [pt_rec], y
        and #$00FF
        ldy #LEVEL_MAX_MP
        jsr Restore
        jsr MpOne
        ldx pt_state
        pla
        cmp f:game_actors + ACT_MP, x
        beq :+
        inc pt_used
:       pla
        cmp f:game_actors + ACT_HP, x
        beq :+
        inc pt_used
:       pla
        sta pt_index
        rts
.endproc

; pt_amount = pt_base (amount) + percent A of the level table word Y
; (Max HP or Max MP) of actor pt_id; pt_op = add.
.proc Restore
        .a16
        .i16
        sta pt_param                    ; percent
        phy
        ldx pt_state
        lda f:game_actors + ACT_LEVEL, x
        jsr LevelEntry
        ply
        lda [pt_ptr], y                 ; maximum × percent / 100
        sta pt_max
        stz pt_tmp                      ; product: pt_tmp (low), pt_old (high)
        stz pt_old
        lda pt_param                    ; the percent's 8 bits, highest first
        xba
        sta pt_param
        ldx #8
@mul:
        asl pt_tmp
        rol pt_old
        asl pt_param
        bcc :+
        lda pt_tmp
        clc
        adc pt_max
        sta pt_tmp
        lda pt_old
        adc #0
        sta pt_old
:       dex
        bne @mul
        stz pt_amount                   ; quotient
        ldx #14 * 2
@div:
        lda pt_tmp
        sec
        sbc Hundreds, x
        sta pt_max
        lda pt_old
        sbc HundredsHigh, x
        bcc :+
        sta pt_old
        lda pt_max
        sta pt_tmp
        lda pt_amount
        ora Bits, x
        sta pt_amount
:       dex
        dex
        bpl @div
        lda pt_amount
        clc
        adc pt_base
        sta pt_amount
        stz pt_amount + 2
        stz pt_op
        rts
.endproc

.segment "RODATA"
Hundreds:       .repeat 15, i
                .word .loword(100 << i)
                .endrepeat
HundredsHigh:   .repeat 15, i
                .word ^(100 << i)
                .endrepeat
Bits:           .repeat 15, i
                .word 1 << i
                .endrepeat
.segment "CODE"

; pt_amount = EXP actor A still needs for the next level (0 at its maximum level).
.proc Party_ExpToNext
        .a16
        .i16
        sta pt_id
        jsr Select
        stz pt_amount
        stz pt_amount + 2
        lda f:game_actors + ACT_LEVEL, x
        jsr MaxLevel
        bcs @done
        inc a
        jsr LevelEntry
        ldx pt_state
        ldy #LEVEL_EXP
        lda [pt_ptr], y
        sec
        sbc f:game_actors + ACT_EXP, x
        sta pt_amount
        ldy #LEVEL_EXP + 2
        lda [pt_ptr], y
        and #$00FF
        sbc f:game_actors + ACT_EXP + 2, x
        sta pt_amount + 2
@done:
        rts
.endproc
