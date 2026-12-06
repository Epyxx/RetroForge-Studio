; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Battle flow: the party's commands and the turns, by the rules of the C#
; reference editor/RetroForge.Compiler/Battle/BattleModel.cs (ENGINE_ABI 19).
; The same random numbers in the same order give the same battle, action by
; action.
;
; - Battlers 0-3 are the party's members (party order), 4-11 the troop's
;   enemies. Each has HP, MP, their maxima, Attack/Defense/Mind/Agility before
;   states (actors with their equipment), a critical hit chance, its states (a
;   bit mask, bit n - 1 = state n, and a turn count per state) and this turn's
;   plan. Everything lives in bank $7E (long addressing).
; - Battle_Fight (A = troop id, the battle screen open): the enemies appear,
;   then every turn the party command (Fight / Escape), each member's command
;   (Attack, Skill, Defend, Item) with its skill or item and target, and the
;   actions by speed with their messages; then the rewards, the defeat or the
;   escape. The actors' HP, MP and states go back to game_actors.
; - Battle events: at the start of every turn each of the troop's pages whose
;   conditions hold (turn, an enemy's HP, a switch) runs its commands (Pages):
;   text in the message window (until A is pressed), switches, variables,
;   battlers' HP and states (with the actions' numbers and messages), the end
;   of the battle. After each page the battle may be over.
; - Battle_Run: the battle the map loop was asked for (req_fight, req_flags):
;   escape allowed or not, a defeat ends the game unless the event has
;   branches; the outcome in fight_result.
; - Messages: one line each in the message window (4 lines; every action starts
;   a new page), from the templates in AssetBattleData with the names, the
;   number, the skill and the item filled in; each line stays LINE_FRAMES frames.
; - Windows: the command windows stand on the left above the status window;
;   skill and item lists replace the status window, with the description in a
;   help window at the top. A window that closes leaves transparent cells.
;   While the party chooses, game_actors holds the battle's HP and MP, so the
;   status window shows them.
; - Test hooks: Battle_Snapshot runs after every action and after the end of a
;   turn, Battle_Finished when the battle is over (the state back in
;   game_actors), Battle_Said when a line is in fb_text; fb_input is non-zero
;   while the battle waits for the pad.
;
; Code: segment CODE1 (bank $81); bank $80 routines through CALL80.
; Routines: AXY16, D = $0000, DBR = $80. The variables are in bank $7E: LDX,
; STX, INC and the shifts have no long mode, so they go through A.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "party.inc"

.import Battle_Open, Battle_Close, Battle_Frame, Battle_Status, Battle_Messages, Battle_Line
.import Battle_Cursor, Battle_Number, Battle_Flash, Battle_Erase, Battle_Center, bt_paused: far
.import bt_foes: far, bt_rec: far
.import Menu_Window, Menu_Clear, Menu_Strip, Menu_Number, Menu_Char, Menu_MarkRow
.import Menu_ListDraw, Menu_ListInput, Menu_PlaySound, Menu_Yield
.import mn_x, mn_y, mn_w, mn_h, mn_value
.import ls_x, ls_y, ls_w, ls_rows, ls_count, ls_top, ls_cursor, ls_draw, ls_step, ls_pal
.import Buzzer, Confirm, GameOver_Run
.import Random, Events_SwitchOn, game_switches: far, game_vars: far, ev_refresh, Sound_PlaySfx, Sound_PlaySong, oam_buffer
.importzp map_info
.import Party_ActorOffset, Party_Parameter, Party_ChangeExp, Party_Gold, Party_Items, Party_ItemRecord, Party_Learn
.importzp pt_rec
.import unpack_buf: far

.export Battle_Fight, Battle_Run: far, Battle_Snapshot, Battle_Finished, Battle_Said
.export fb_input, fb_text, fb_hp, fb_mp, fb_states, fb_outcome, fb_party, fb_enemies
.export Battle_Animate, fa_hold

NB              = 12                    ; battlers
FIRST_ENEMY     = 4
NAME_SIZE       = 20
TEXT_SIZE       = 64
NONE            = $FFFF

F_EXISTS        = 1                     ; fb_flags
F_ESCAPED       = 2
F_DEFEND        = 4

PLAN_ATTACK     = 0                     ; fb_plan (actors: the C# command kinds)
PLAN_SKILL      = 1
PLAN_DEFEND     = 2
PLAN_ITEM       = 3
PLAN_RUN        = 4                     ; an enemy runs away
PLAN_WAIT       = 5

; fb_outcome: FIGHT_VICTORY, FIGHT_DEFEAT, FIGHT_ESCAPED (party.inc)

PARAM_ATTACK    = 0                     ; Value
PARAM_DEFENSE   = 1
PARAM_MIND      = 2
PARAM_AGILITY   = 3

MAX_DAMAGE      = 9999
ESCAPE_STEP     = 15
LINE_FRAMES     = 30                    ; a message line stays this long

TERM_ITEMS      = 18                    ; Terms.Catalog
TERM_FIGHT      = 45
TERM_ESCAPE     = 46
TERM_ATTACK     = 47
TERM_SKILL      = 48
TERM_DEFEND     = 49

LIST_MOVED      = 1                     ; Menu_ListInput
LIST_CONFIRM    = 2
LIST_CANCEL     = 3
PAL_WINDOW      = 1
PAL_DIMMED      = 3

; windows (cells)
CMD_X           = 0
CMD_W           = 10
PARTY_Y         = 12                    ; Fight / Escape
PARTY_H         = 6
ACTOR_Y         = 8                     ; Attack, Skill, Defend, Item
ACTOR_H         = 10
LIST_Y          = 18                    ; skills and items, over the status window
LIST_H          = 10
LIST_ROWS       = 4
LIST_RIGHT      = 29                    ; MP cost and count end here
COLON_X         = 27
HELP_Y          = 0
HELP_H          = 4

KIND_PARTY      = 0                     ; fb_list
KIND_ACTOR      = 1
KIND_SKILLS     = 2
KIND_ITEMS      = 3

.segment "BSS7E" : far
fb_flags:       .res NB * 2
fb_id:          .res NB * 2             ; actor id or enemy id
fb_hp:          .res NB * 2
fb_mp:          .res NB * 2
fb_maxhp:       .res NB * 2
fb_maxmp:       .res NB * 2
fb_param:       .res NB * 8             ; Attack, Defense, Mind, Agility before states
fb_crit:        .res NB * 2
fb_states:      .res NB * 4             ; bit n - 1 = state n
fb_turns:       .res NB * 32            ; turns per state (bytes)
fb_plan:        .res NB * 2
fb_target:      .res NB * 2             ; chosen target (actors)
fb_arg:         .res NB * 2             ; skill or item
fb_speed:       .res NB * 2
fb_rec:         .res NB * 2             ; enemies: offset of the record in AssetBattleData
fb_names:       .res NB * NAME_SIZE
fb_party:       .res 2                  ; members
fb_enemies:     .res 2                  ; enemies (from battler 4 on)
fb_turn:        .res 2                  ; from 1
fb_failed:      .res 2                  ; failed escapes
fb_outcome:     .res 2
fb_escape:      .res 2                  ; the party tries to escape this turn
fb_restrict:    .res 4                  ; states that keep a battler from acting
fb_after:       .res 4                  ; states that end after the battle
fb_order:       .res NB * 2             ; battlers by speed
fb_norder:      .res 2
fb_user:        .res 2                  ; message codes: the acting battler,
fb_who:         .res 2                  ;   the target,
fb_value:       .res 4                  ;   the number,
fb_skill:       .res 2                  ;   the skill,
fb_item:        .res 2                  ;   the item
fb_line:        .res 2                  ; next message line (4: a new page first)
fb_text:        .res TEXT_SIZE          ; the line being shown
fb_input:       .res 2                  ; test hook: waiting for the pad
fb_wait:        .res 2
fb_list:        .res 2                  ; KIND_*
fb_slot:        .res 2                  ; the member choosing
fb_entries:     .res 256                ; skill or item ids of the list
fb_nentries:    .res 2
fb_lcur:        .res 2                  ; the list's cursor and top row, kept for its next showing
fb_ltop:        .res 2
fb_sel:         .res 2                  ; target choice
fb_base:        .res 2                  ; battlers fb_base .. fb_base + fb_span - 1: one side
fb_span:        .res 2
fb_cur:         .res 2                  ; the battler acting or being set up
fb_tgt:         .res 2                  ; its target
fb_i:           .res 2
fb_j:           .res 2
fb_t:           .res 4
fb_exp:         .res 4                  ; rewards
fb_gold:        .res 4
fb_level:       .res 2
fb_nlearn:      .res 2
fc_k:           .res 2                  ; side walks (Chosen, Drawn, NextSel, PrevSel)
fc_end:         .res 2
fc_n:           .res 2
fv_b:           .res 2                  ; Value
fv_p:           .res 2
fv_id:          .res 2
fv_mask:        .res 4
fs_mask:        .res 4                  ; walks through a battler's states (NextState)
fs_id:          .res 2
fs_rec:         .res 2                  ; a skill's record
fs_kind:        .res 2
fs_list:        .res NB                 ; its targets
fs_n:           .res 2
fs_k:           .res 2
fs_effect:      .res 2
fs_amount:      .res 2
fs_add:         .res 4
fs_remove:      .res 4
fs_turns:       .res 2
fi_hp:          .res 2                  ; the item being used
fi_mp:          .res 2
fi_hpp:         .res 2
fi_mpp:         .res 2
fi_anim:        .res 2
fa_t:           .res 2                  ; Attack, Damage, Restore
fa_crit:        .res 2
fa_dmg:         .res 2
fr_stat:        .res 2
fr_gain:        .res 2
fy_amount:      .res 2                  ; Vary
fy_v:           .res 2
fe_src:         .res 2                  ; message expansion
fe_dst:         .res 2
fn_v:           .res 4                  ; numbers as text
fn_p:           .res 2
fn_d:           .res 2
fn_any:         .res 2
fa_rec:         .res 2                  ; the animation's record (offset in AssetBattleData)
fa_x:           .res 2                  ; its middle on the screen
fa_y:           .res 2
fa_frame:       .res 2
fa_ptr:         .res 2                  ; the next frame's data
fa_timings:     .res 2                  ; offset of its timings
fa_count:       .res 2
fa_i:           .res 2
fa_wait:        .res 2
fa_flash_t:     .res 2                  ; screen flash: frames left, of fa_flash_n
fa_flash_n:     .res 2
fa_rgb:         .res 6
fa_hold:        .res 2                  ; test hook: frame + 1 at which the animation pauses
fa_src:         .res 4
req_fight:      .res 2                  ; battle request: troop id, 0 = one of the map's
req_flags:      .res 2                  ; FREQ_*, 0 = no request
fight_result:   .res 2                  ; the last battle's outcome
fb_troop:       .res 2
fb_noescape:    .res 2                  ; non-zero: the party cannot escape
fp_base:        .res 2                  ; the troop's battle events (offset in AssetBattleData, 0 = none)
fp_count:       .res 2
fp_page:        .res 2
fp_rec:         .res 2                  ; the page's record
fp_flags:       .res 2
fp_pc:          .res 2                  ; the next command byte
fp_b:           .res 2                  ; battler byte of a command
fp_op:          .res 2
fp_kind:        .res 2
fp_amount:      .res 2
fp_t:           .res 4
fp_k:           .res 2                  ; targets fp_k .. fp_end - 1
fp_end:         .res 2
fh_b:           .res 2                  ; HpAtMost
fh_t:           .res 4
fm_a:           .res 4                  ; arithmetic
fm_b:           .res 2
fm_r:           .res 2
fm_x:           .res 4

.macro INCL var                         ; var + 1 (bank $7E); clobbers A
        lda f:var
        inc a
        sta f:var
.endmacro

.segment "CODE"

; List callbacks: Menu_ListDraw calls them with JSR in bank $80.
.proc FightRowStub
        jsl FightRow
        rts
.endproc

.proc FightPalStub
        jsl FightPal
        rts
.endproc

.segment "CODE1"

; --- entry points -------------------------------------------------------------------

; The battle the map loop was asked for (req_flags non-zero; called with JSL):
; troop req_fight (0 = one of the map's encounter troops, drawn), escape allowed
; by req_flags; the screen, the fight, the map again. A defeat ends in the game
; over screen unless FREQ_BRANCHES is set. Out: fight_result = the outcome,
; req_flags = 0.
.proc Battle_Run
        .a16
        .i16
        lda f:req_fight
        bne @troop
        lda map_info                    ; the map's troops: count, ids
        tax
        lda a:MAPINFO_TROOPS, x
        tax
        lda a:0, x
        beq @none
        phx
        jsr Below
        asl a
        clc
        adc 1, s
        tax
        pla
        lda a:2, x
@troop:
        sta f:fb_troop
        lda f:req_flags
        and #FREQ_ESCAPE
        eor #FREQ_ESCAPE
        sta f:fb_noescape
        lda f:fb_troop
        jsr Battle_Open
        lda f:fb_troop
        jsr Battle_Fight
        sta f:fight_result
        cmp #FIGHT_DEFEAT
        bne @close
        lda f:req_flags
        and #FREQ_BRANCHES
        bne @close
        lda #0                          ; no request left for the next game
        sta f:req_flags
        sta f:fb_noescape
        CALL80 GameOver_Run             ; (does not return)
@close:
        jsr Battle_Close
        bra @done
@none:  lda #FIGHT_VICTORY              ; no troop: no battle
        sta f:fight_result
@done:  lda #0
        sta f:fb_noescape
        sta f:req_flags
        rtl
.endproc

; The battle against troop A on the open battle screen. Out: A = FIGHT_VICTORY,
; FIGHT_DEFEAT or FIGHT_ESCAPED.
.proc Battle_Fight
        .a16
        .i16
        pha
        dec a                           ; the troop's battle events
        asl a
        clc
        adc f:AssetBattleData + BD_TROOP_EVENTS
        tax
        lda f:AssetBattleData, x
        sta f:fp_base
        pla
        jsr Setup
        jsr Appear
@turn:
        jsr Pages
        lda f:fb_outcome
        bne @over
        jsr Commands
        jsr PlayTurn
        lda f:fb_outcome
        beq @turn
@over:
        jsr Finish
        jsr Battle_Finished
        jsr WaitKey
        lda f:fb_outcome
        rts
.endproc

; Test hooks (the Mesen test breaks on them).
.proc Battle_Snapshot
        rts
.endproc

.proc Battle_Finished
        rts
.endproc

.proc Battle_Said
        rts
.endproc

; --- setup -----------------------------------------------------------------------------

.proc Setup
        .a16
        .i16
        lda #0
        ldx #NB * 2 - 2
:       sta f:fb_flags, x
        sta f:fb_plan, x
        dex
        dex
        bpl :-
        ldx #NB * 4 - 2
:       sta f:fb_states, x
        dex
        dex
        bpl :-
        ldx #NB * 32 - 2
:       sta f:fb_turns, x
        dex
        dex
        bpl :-
        sta f:fb_outcome
        sta f:fb_failed
        sta f:fb_escape
        sta f:fb_restrict
        sta f:fb_restrict + 2
        sta f:fb_after
        sta f:fb_after + 2
        sta f:fb_lcur
        sta f:fb_ltop
        lda #1
        sta f:fb_turn
        jsr StateMasks
        jsr SetupActors
        jmp SetupEnemies
.endproc

; fb_restrict and fb_after from the state records.
.proc StateMasks
        .a16
        .i16
        lda #1
        sta f:fs_id
@state:
        lda f:fs_id
        cmp f:AssetBattleData + BD_STATE_COUNT
        beq :+
        bcs @done
:       jsr StateRecord
        lda f:AssetBattleData + STS_RESTRICT, x
        and #$00FF
        beq :+
        lda f:fs_id
        ldx #.loword(fb_restrict)
        jsr SetBit
        lda f:fs_id
        jsr StateRecord
:       lda f:AssetBattleData + STS_AFTER, x
        and #$00FF
        beq :+
        lda f:fs_id
        ldx #.loword(fb_after)
        jsr SetBit
:       INCL fs_id
        bra @state
@done:  rts
.endproc

; The party's members: HP, MP and states from game_actors, the parameters with
; the equipment (Party_Parameter), the critical hit chance, the name.
.proc SetupActors
        .a16
        .i16
        lda f:game_party_size
        sta f:fb_party
        lda #0
        sta f:fb_cur
@actor:
        lda f:fb_cur
        cmp f:fb_party
        bcc :+
        rts
:       tax
        lda f:game_party, x
        and #$00FF
        sta f:fb_i                      ; actor id
        lda f:fb_cur
        asl a
        tax
        lda #F_EXISTS
        sta f:fb_flags, x
        lda f:fb_i
        sta f:fb_id, x
        lda f:fb_i
        CALL80 Party_ActorOffset
        sta f:fb_j                      ; its state in game_actors
        tax
        lda f:game_actors + ACT_HP, x
        pha
        lda f:game_actors + ACT_MP, x
        pha
        lda f:game_actors + ACT_STATES + 2, x
        pha
        lda f:game_actors + ACT_STATES, x
        pha
        lda f:fb_cur
        asl a
        asl a
        tax
        pla
        sta f:fb_states, x
        pla
        sta f:fb_states + 2, x
        lda f:fb_cur
        asl a
        tax
        pla
        sta f:fb_mp, x
        pla
        sta f:fb_hp, x
        lda #0                          ; Max HP, Max MP
        jsr ActorParam
        sta f:fb_maxhp, x
        lda #1
        jsr ActorParam
        sta f:fb_maxmp, x
        lda #2                          ; Attack .. Agility: fb_param + battler × 8 + (p - 2) × 2
@param:
        pha
        jsr ActorParam
        lda f:fb_cur
        asl a
        asl a
        asl a
        sta f:fb_t
        lda 1, s
        dec a
        dec a
        asl a
        clc
        adc f:fb_t
        tax
        lda f:fb_t + 2
        sta f:fb_param, x
        pla
        inc a
        cmp #6
        bne @param
        lda f:fb_i                      ; critical hit chance
        dec a
        clc
        adc f:AssetBattleData + BD_CRITICAL
        tax
        lda f:AssetBattleData, x
        and #$00FF
        pha
        lda f:fb_cur
        asl a
        tax
        pla
        sta f:fb_crit, x
        lda f:fb_cur                    ; the name
        jsr NameOffset
        tay
        lda f:fb_j
        tax
        lda #NAME_LENGTH
        sta f:fb_t
:       lda f:game_actors + ACT_NAME, x
        jsr PutNameByte
        beq :+
        inx
        iny
        lda f:fb_t
        dec a
        sta f:fb_t
        bne :-
        lda #0
        jsr PutNameByte
:       INCL fb_cur
        jmp @actor
.endproc

; The troop's enemies: values from their records, no states, the names with
; their letters (FOE_NAME).
.proc SetupEnemies
        .a16
        .i16
        lda f:bt_foes
        sta f:fb_enemies
        lda #0
        sta f:fb_i                      ; troop slot
@enemy:
        lda f:fb_i
        cmp f:fb_enemies
        bcc :+
        rts
:       clc
        adc #FIRST_ENEMY
        sta f:fb_cur
        lda f:fb_i                      ; TROOP_FOES + slot × FOE_SIZE
        asl a
        asl a
        asl a
        clc
        adc f:bt_rec
        tax
        lda a:TROOP_FOES + FOE_NAME, x
        sta f:fb_t + 2                  ; the name (bank $80)
        lda a:TROOP_FOES + FOE_ENEMY, x
        pha
        lda f:fb_cur
        asl a
        tax
        lda #F_EXISTS
        sta f:fb_flags, x
        pla
        sta f:fb_id, x
        dec a
        asl a
        clc
        adc f:AssetBattleData + BD_ENEMIES
        tax
        lda f:AssetBattleData, x        ; the record
        pha
        lda f:fb_cur
        asl a
        tax
        pla
        sta f:fb_rec, x
        tax
        lda f:AssetBattleData + EN_CRITICAL, x
        and #$00FF
        pha
        lda f:AssetBattleData + EN_MP, x
        pha
        lda f:AssetBattleData + EN_HP, x
        pha
        lda f:fb_cur
        asl a
        tax
        pla
        sta f:fb_hp, x
        sta f:fb_maxhp, x
        pla
        sta f:fb_mp, x
        sta f:fb_maxmp, x
        pla
        sta f:fb_crit, x
        lda #0                          ; Attack .. Agility
@param:
        pha
        asl a
        sta f:fb_t
        lda f:fb_cur
        asl a
        tax
        lda f:fb_rec, x
        clc
        adc f:fb_t
        tax
        lda f:AssetBattleData + EN_PARAMS, x
        pha
        lda f:fb_cur
        asl a
        asl a
        asl a
        clc
        adc f:fb_t
        tax
        pla
        sta f:fb_param, x
        pla
        inc a
        cmp #4
        bne @param
        lda f:fb_cur                    ; the name
        jsr NameOffset
        tay
        lda f:fb_t + 2
        tax
        lda #NAME_SIZE - 1
        sta f:fb_t
:       lda a:0, x
        jsr PutNameByte
        beq :+
        inx
        iny
        lda f:fb_t
        dec a
        sta f:fb_t
        bne :-
        lda #0
        jsr PutNameByte
:       INCL fb_i
        jmp @enemy
.endproc

; Byte A to fb_names + Y. Keeps X and Y; Z set if the byte is 0.
.proc PutNameByte
        .a16
        .i16
        phx
        tyx
        A8
        sta f:fb_names, x
        A16
        plx
        and #$00FF
        rts
.endproc

; A = battler -> A = offset of its name in fb_names (× 20).
.proc NameOffset
        .a16
        .i16
        asl a
        asl a
        pha
        asl a
        asl a
        clc
        adc 1, s
        plx
        rts
.endproc

; Parameter A of the actor fb_i (Party_Parameter). Out: fb_t + 2 = A = value,
; X = fb_cur × 2.
.proc ActorParam
        .a16
        .i16
        tax
        lda f:fb_i
        CALL80 Party_Parameter
        sta f:fb_t + 2
        lda f:fb_cur
        asl a
        tax
        lda f:fb_t + 2
        rts
.endproc

; The enemies appear: a line each.
.proc Appear
        .a16
        .i16
        jsr NewPage
        lda #FIRST_ENEMY
        sta f:fb_i
@enemy:
        lda f:fb_i
        sec
        sbc #FIRST_ENEMY
        cmp f:fb_enemies
        bcs @done
        lda f:fb_i
        sta f:fb_who
        lda #MSG_ENCOUNTER
        jsr Say
        INCL fb_i
        bra @enemy
@done:  rts
.endproc

; --- states ------------------------------------------------------------------------

; A = state id -> X = offset of its record in AssetBattleData (STS_SIZE = 32).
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

; A = state id -> A = its bit, Y = 0 (states 1-16) or 2 (17-32). Clobbers X.
.proc BitOf
        .a16
        .i16
        dec a
        ldy #0
        cmp #16
        bcc :+
        sbc #16
        ldy #2
:       asl a
        tax
        lda f:Bits, x
        rts
.endproc

; The bit of state A in the dword at X (bank $7E) on.
.proc SetBit
        .a16
        .i16
        phx
        jsr BitOf
        sta f:fm_x
        tya
        clc
        adc 1, s
        tax
        pla
        lda f:fm_x
        ora f:$7E0000, x
        sta f:$7E0000, x
        rts
.endproc

; A = battler -> X = address (bank $7E) of its states.
.proc StatesOf
        .a16
        .i16
        asl a
        asl a
        clc
        adc #.loword(fb_states)
        tax
        rts
.endproc

; A = battler, fs_id = state -> X = address of the word with its bit, A = the bit.
.proc StateWord
        .a16
        .i16
        jsr StatesOf
        phx
        lda f:fs_id
        jsr BitOf
        sta f:fm_x
        tya
        clc
        adc 1, s
        tax
        pla
        lda f:fm_x
        rts
.endproc

; Carry set if battler A has state fs_id. Keeps A.
.proc HasState
        .a16
        .i16
        pha
        jsr StateWord
        and f:$7E0000, x
        beq :+
        pla
        sec
        rts
:       pla
        clc
        rts
.endproc

; Battler A gets state fs_id (turn count 0). Carry set if it did not have it.
.proc AddState
        .a16
        .i16
        jsr HasState
        bcc :+
        clc
        rts
:       pha
        jsr StateWord
        ora f:$7E0000, x
        sta f:$7E0000, x
        pla
        jsr TurnSlot
        A8
        lda #0
        sta f:fb_turns, x
        A16
        sec
        rts
.endproc

; Battler A loses state fs_id. Carry set if it had it.
.proc RemoveState
        .a16
        .i16
        jsr HasState
        bcs :+
        rts
:       jsr StateWord
        eor #$FFFF
        and f:$7E0000, x
        sta f:$7E0000, x
        sec
        rts
.endproc

; A = battler -> X = offset of its turn count of state fs_id in fb_turns.
.proc TurnSlot
        .a16
        .i16
        asl a
        asl a
        asl a
        asl a
        asl a
        clc
        adc f:fs_id
        dec a
        tax
        rts
.endproc

; Battler A loses all its states.
.proc ClearStates
        .a16
        .i16
        jsr StatesOf
        lda #0
        sta f:$7E0000, x
        sta f:$7E0002, x
        rts
.endproc

; Start walking through the states of battler A in id order (NextState).
.proc FirstState
        .a16
        .i16
        jsr StatesOf
        lda f:$7E0000, x
        sta f:fs_mask
        lda f:$7E0002, x
        sta f:fs_mask + 2
        lda #0
        sta f:fs_id
        rts
.endproc

; The next state of the walk: carry set and fs_id = it, X = its record; carry
; clear at the end.
.proc NextState
        .a16
        .i16
@bit:
        lda f:fs_mask
        ora f:fs_mask + 2
        bne :+
        clc
        rts
:       INCL fs_id
        lda f:fs_mask + 2
        lsr a
        sta f:fs_mask + 2
        lda f:fs_mask
        ror a
        sta f:fs_mask
        bcc @bit
        lda f:fs_id
        jsr StateRecord
        sec
        rts
.endproc

; A = battler, X = parameter (PARAM_*) -> A = its value: the base value with the
; percentage of each state applied (id order), within 0-999.
.proc Value
        .a16
        .i16
        pha
        CALL80 Menu_Yield               ; long battle logic never makes a lag frame
        pla
        sta f:fv_b
        txa
        sta f:fv_p
        lda f:fv_b
        asl a
        asl a
        asl a
        clc
        adc f:fv_p
        adc f:fv_p
        tax
        lda f:fb_param, x
        sta f:fm_a
        lda #0
        sta f:fm_a + 2
        sta f:fv_id
        lda f:fv_b
        jsr StatesOf
        lda f:$7E0000, x
        sta f:fv_mask
        lda f:$7E0002, x
        sta f:fv_mask + 2
@state:
        lda f:fv_mask
        ora f:fv_mask + 2
        beq @clamp
        INCL fv_id
        lda f:fv_mask + 2
        lsr a
        sta f:fv_mask + 2
        lda f:fv_mask
        ror a
        sta f:fv_mask
        bcc @state
        lda f:fv_id
        jsr StateRecord
        txa
        clc
        adc f:fv_p
        tax
        lda f:AssetBattleData + STS_PERCENT, x
        and #$00FF
        jsr MulWord
        lda #100
        jsr DivWord
        bra @state
@clamp:
        lda f:fm_a + 2
        bne @max
        lda f:fm_a
        cmp #1000
        bcc :+
@max:   lda #999
:       rts
.endproc

; --- arithmetic and random numbers --------------------------------------------------

; fm_a (32 bits) × A (16 bits) -> fm_a (the low 32 bits). Clobbers Y. A 16-bit
; value times a byte goes through the hardware multiplier (two 8 × 8 products).
.proc MulWord
        .a16
        .i16
        sta f:fm_b
        cmp #256
        bcs @slow
        lda f:fm_a + 2
        bne @slow
        A8
        lda f:fm_a                      ; low byte × m
        sta WRMPYA
        lda f:fm_b
        sta WRMPYB
        nop                             ; 8 cycles
        nop
        nop
        nop
        A16
        lda RDMPYL
        sta f:fm_x
        A8
        lda f:fm_a + 1                  ; high byte × m, × 256
        sta WRMPYA
        lda f:fm_b
        sta WRMPYB
        nop
        nop
        nop
        nop
        A16
        lda RDMPYL
        pha
        xba
        and #$FF00
        clc
        adc f:fm_x
        sta f:fm_a
        pla
        xba
        and #$00FF
        adc #0
        sta f:fm_a + 2
        rts
@slow:
        lda f:fm_a
        sta f:fm_x
        lda f:fm_a + 2
        sta f:fm_x + 2
        lda #0
        sta f:fm_a
        sta f:fm_a + 2
        ldy #16
@bit:
        lda f:fm_a
        asl a
        sta f:fm_a
        lda f:fm_a + 2
        rol a
        sta f:fm_a + 2
        lda f:fm_b
        asl a
        sta f:fm_b
        bcc @next
        lda f:fm_a
        clc
        adc f:fm_x
        sta f:fm_a
        lda f:fm_a + 2
        adc f:fm_x + 2
        sta f:fm_a + 2
@next:  dey
        bne @bit
        rts
.endproc

; fm_a (32 bits) / A (16 bits, not 0) -> fm_a = quotient, fm_r = remainder.
; Clobbers Y. 16 bits by a byte go through the hardware divider.
.proc DivWord
        .a16
        .i16
        sta f:fm_b
        cmp #256
        bcs @slow
        lda f:fm_a + 2
        bne @slow
        lda f:fm_a
        sta WRDIVL
        A8
        lda f:fm_b
        sta WRDIVB
        A16
        nop                             ; 16 cycles
        nop
        nop
        nop
        nop
        nop
        nop
        lda RDDIVL
        sta f:fm_a
        lda RDMPYL
        sta f:fm_r
        rts
@slow:
        lda #0
        sta f:fm_r
        ldy #32
@bit:
        lda f:fm_a
        asl a
        sta f:fm_a
        lda f:fm_a + 2
        rol a
        sta f:fm_a + 2
        lda f:fm_r
        rol a
        bcs @sub                        ; 17 bits: larger than the divisor
        cmp f:fm_b
        bcc @keep
@sub:   sec
        sbc f:fm_b
        sta f:fm_r
        lda f:fm_a
        ora #1
        sta f:fm_a
        bra @next
@keep:  sta f:fm_r
@next:  dey
        bne @bit
        rts
.endproc

; A × X / Y (unsigned, 32-bit product) -> A = the quotient's low word.
.proc MulDiv
        .a16
        .i16
        sta f:fm_a
        lda #0
        sta f:fm_a + 2
        phy
        txa
        jsr MulWord
        pla
        jsr DivWord
        lda f:fm_a
        rts
.endproc

; A / X (16 bits, unsigned) -> A = quotient, X = remainder.
.proc Divide
        .a16
        .i16
        sta f:fm_a
        lda #0
        sta f:fm_a + 2
        txa
        jsr DivWord
        lda f:fm_r
        tax
        lda f:fm_a
        rts
.endproc

; A × X (16 bits) -> A (the low 16 bits).
.proc Multiply
        .a16
        .i16
        sta f:fm_a
        lda #0
        sta f:fm_a + 2
        txa
        jsr MulWord
        lda f:fm_a
        rts
.endproc

; Signed A / 4, truncated toward zero (like C#).
.proc Quarter
        .a16
        .i16
        cmp #0
        bpl @plus
        eor #$FFFF
        inc a
        lsr a
        lsr a
        eor #$FFFF
        inc a
        rts
@plus:  lsr a
        lsr a
        rts
.endproc

; A = n -> A = a number below n. Nothing is drawn for n <= 1 (A = 0).
.proc Below
        .a16
        .i16
        cmp #2
        bcs :+
        lda #0
        rts
:       pha
        CALL80 Random
        plx
        jsr Divide
        txa
        rts
.endproc

; Carry set with a chance of A percent (0-100). Nothing is drawn for 0 or 100.
.proc Chance
        .a16
        .i16
        cmp #100
        bcs @yes
        cmp #1
        bcc @no
        pha
        CALL80 Random
        ldx #100
        jsr Divide                      ; X = number modulo 100
        txa
        sta f:fm_x
        pla
        cmp f:fm_x
        beq @no
        bcc @no
@yes:   sec
        rts
@no:    clc
        rts
.endproc

; An amount A varied by X percent: v = A × X / 100, then A − v + a number below
; 2v + 1 (no change for v = 0).
.proc Vary
        .a16
        .i16
        sta f:fy_amount
        ldy #100
        jsr MulDiv
        sta f:fy_v
        beq @same
        asl a
        inc a
        jsr Below
        clc
        adc f:fy_amount
        sec
        sbc f:fy_v
        rts
@same:  lda f:fy_amount
        rts
.endproc

; --- battlers ---------------------------------------------------------------------

; Carry set if battler A is in the fight (there, HP above 0, not run away). Keeps A.
.proc Present
        .a16
        .i16
        pha
        asl a
        tax
        lda f:fb_flags, x
        and #F_EXISTS | F_ESCAPED
        cmp #F_EXISTS
        bne @no
        lda f:fb_hp, x
        beq @no
        pla
        sec
        rts
@no:    pla
        clc
        rts
.endproc

; Carry set if battler A can act: present and no state keeps it from acting. Keeps A.
.proc CanAct
        .a16
        .i16
        jsr Present
        bcc @no
        pha
        asl a
        asl a
        tax
        lda f:fb_states, x
        and f:fb_restrict
        bne @restricted
        lda f:fb_states + 2, x
        and f:fb_restrict + 2
        bne @restricted
        pla
        sec
        rts
@restricted:
        pla
@no:    clc
        rts
.endproc

; fb_base / fb_span = the other side of battler A (Opponents) or its own (Allies).
.proc Opponents
        .a16
        .i16
        cmp #FIRST_ENEMY
        bcc Enemies
        bra Actors
.endproc

.proc Allies
        .a16
        .i16
        cmp #FIRST_ENEMY
        bcc Actors
        ; fall through
.endproc

.proc Enemies
        .a16
        .i16
        lda #FIRST_ENEMY
        sta f:fb_base
        lda f:fb_enemies
        sta f:fb_span
        rts
.endproc

.proc Actors
        .a16
        .i16
        lda #0
        sta f:fb_base
        lda f:fb_party
        sta f:fb_span
        rts
.endproc

; A = an actor's chosen target -> A = it if it is present on the side, else the
; side's first present battler (NONE if there is none).
.proc Chosen
        .a16
        .i16
        sta f:fc_k
        sec
        sbc f:fb_base
        cmp f:fb_span
        bcs FirstPresent
        lda f:fc_k
        jsr Present
        bcc FirstPresent
        rts
.endproc

; A = the side's first present battler, NONE.
.proc FirstPresent
        .a16
        .i16
        lda f:fb_base
        sta f:fc_k
        clc
        adc f:fb_span
        sta f:fc_end
@try:
        lda f:fc_k
        cmp f:fc_end
        bcs @none
        jsr Present
        bcs @done
        INCL fc_k
        bra @try
@none:  lda #NONE
@done:  rts
.endproc

; A = an enemy's target: a number below the count of the side's present
; battlers picks one (NONE if there is none).
.proc Drawn
        .a16
        .i16
        jsr CountPresent
        lda f:fc_n
        bne :+
        lda #NONE
        rts
:       jsr Below
        sta f:fc_n                      ; the n-th present one
        lda f:fb_base
        sta f:fc_k
@try:
        lda f:fc_k
        jsr Present
        bcc @next
        lda f:fc_n
        beq @found
        dec a
        sta f:fc_n
@next:  INCL fc_k
        bra @try
@found: lda f:fc_k
        rts
.endproc

; fc_n = present battlers of the side; A = their count.
.proc CountPresent
        .a16
        .i16
        lda #0
        sta f:fc_n
        lda f:fb_base
        sta f:fc_k
        clc
        adc f:fb_span
        sta f:fc_end
@try:
        lda f:fc_k
        cmp f:fc_end
        bcs @done
        jsr Present
        bcc :+
        INCL fc_n
:       INCL fc_k
        bra @try
@done:  lda f:fc_n
        rts
.endproc

; --- messages --------------------------------------------------------------------------

; An empty message window; the next line is the first.
.proc NewPage
        .a16
        .i16
        jsr Battle_Messages
        lda #0
        sta f:fb_line
        rts
.endproc

; Message A (MSG_*) as the next line, with fb_user, fb_who, fb_value, fb_skill
; and fb_item filled in (nothing if the message is empty).
.proc Say
        .a16
        .i16
        asl a
        clc
        adc f:AssetBattleData + BD_MESSAGES
        tax
        lda f:AssetBattleData, x
        ; fall through
.endproc

; The text at offset A of AssetBattleData as the next line (0 = none).
.proc SayText
        .a16
        .i16
        cmp #0
        bne :+
        rts
:       pha
        CALL80 Menu_Yield
        pla
        jsr Expand
        jsr Battle_Said
        lda f:fb_line
        cmp #4
        bcc :+
        jsr NewPage
:       A8
        lda #^fb_text
        sta core_arg_bank
        A16
        ldx #.loword(fb_text)
        lda f:fb_line
        jsr Battle_Line
        INCL fb_line
        lda #LINE_FRAMES
        ; fall through
.endproc

; A battle frames.
.proc Wait
        .a16
        .i16
        sta f:fb_wait
@frame:
        jsr Battle_Frame
        lda f:fb_wait
        dec a
        sta f:fb_wait
        bne @frame
        rts
.endproc

; Frames until A is pressed (fb_input set meanwhile).
.proc WaitKey
        .a16
        .i16
@frame:
        lda #1
        sta f:fb_input
        jsr Battle_Frame
        lda joy1_pressed
        bit #PAD_A
        beq @frame
        lda #0
        sta f:fb_input
        rts
.endproc

; The text at offset A of AssetBattleData into fb_text, with the codes filled in.
.proc Expand
        .a16
        .i16
        sta f:fe_src
        lda #0
        sta f:fe_dst
@char:
        lda f:fe_src
        tax
        inc a
        sta f:fe_src
        lda f:AssetBattleData, x
        and #$00FF
        beq @end
        cmp #MSGCODE_ITEM + 1
        bcs @plain
        cmp #MSGCODE_USER
        beq @user
        cmp #MSGCODE_TARGET
        beq @target
        cmp #MSGCODE_VALUE
        beq @value
        cmp #MSGCODE_SKILL
        beq @skill
        lda f:fb_item                   ; MSGCODE_ITEM
        dec a
        asl a
        clc
        adc f:AssetBattleData + BD_ITEM_NAMES
        tax
        lda f:AssetBattleData, x
        jsr PutData
        bra @char
@skill: lda f:fb_skill
        jsr SkillRecord
        lda f:AssetBattleData + SK_NAME, x
        jsr PutData
        bra @char
@value: jsr PutNumber
        bra @char
@user:  lda f:fb_user
        jsr PutName
        bra @char
@target:
        lda f:fb_who
        jsr PutName
        bra @char
@plain: jsr Put
        bra @char
@end:   lda f:fe_dst
        tax
        A8
        lda #0
        sta f:fb_text, x
        A16
        rts
.endproc

; Character A to fb_text (at most TEXT_SIZE - 1). Keeps X.
.proc Put
        .a16
        .i16
        phx
        pha
        lda f:fe_dst
        cmp #TEXT_SIZE - 1
        bcs @full
        tax
        inc a
        sta f:fe_dst
        pla
        A8
        sta f:fb_text, x
        A16
        plx
        rts
@full:  pla
        plx
        rts
.endproc

; The text at offset A of AssetBattleData (0 = none) to fb_text.
.proc PutData
        .a16
        .i16
        tax
        beq @done
@char:  lda f:AssetBattleData, x
        and #$00FF
        beq @done
        jsr Put
        inx
        bra @char
@done:  rts
.endproc

; The name of battler A to fb_text.
.proc PutName
        .a16
        .i16
        jsr NameOffset
        tax
@char:  lda f:fb_names, x
        and #$00FF
        beq @done
        jsr Put
        inx
        bra @char
@done:  rts
.endproc

; fb_value (0-99,999,999) in decimal digits to fb_text.
.proc PutNumber
        .a16
        .i16
        lda f:fb_value
        sta f:fn_v
        lda f:fb_value + 2
        sta f:fn_v + 2
        lda #0
        sta f:fn_any
        sta f:fn_p
@power:
        lda #'0'
        sta f:fn_d
@sub:
        lda f:fn_p
        tax
        lda f:fn_v
        sec
        sbc f:Powers, x
        sta f:fm_x
        lda f:fn_v + 2
        sbc f:Powers + 2, x
        bcc @digit
        sta f:fn_v + 2
        lda f:fm_x
        sta f:fn_v
        INCL fn_d
        bra @sub
@digit:
        lda f:fn_d
        cmp #'0'
        bne @put
        lda f:fn_any
        bne @put
        lda f:fn_p
        cmp #(POWERS - 1) * 4           ; the ones are always written
        bne @next
@put:   lda #1
        sta f:fn_any
        lda f:fn_d
        jsr Put
@next:  lda f:fn_p
        clc
        adc #4
        sta f:fn_p
        cmp #POWERS * 4
        bne @power
        rts
.endproc

POWERS          = 8
Powers:         .dword 10000000, 1000000, 100000, 10000, 1000, 100, 10, 1
Bits:           .repeat 16, i
                .word 1 << i
                .endrep
Zero:           .byte 0

; --- animations ------------------------------------------------------------------

ANIM_OAM        = 65                    ; OAM entries 65-80 (after the cursor and the numbers)
ANIM_CELLS      = 16
ANIM_BLOCK      = 2048                  ; bytes of 4 cells (4 rows of the OBJ name table)
VRAM_ANIM       = $6000 + ANIM_FIRST_TILE * 16
SCREEN_X        = 128                   ; the enemies' middle
ENEMIES_Y       = 72
ACTORS_Y        = 112                   ; the members' middle (above the status window)
CGRAM_ANIM      = 144                   ; OBJ palette 1
FLASH_TARGET    = 1
FLASH_SCREEN    = 2
OAM_HIGH        = 512

; Animation A (0 = none) on battler Y (NONE = the enemies' middle); test hook.
.proc Battle_Animate
        .a16
        .i16
        pha
        lda #0
        sta f:fs_n
        tya
        cmp #NONE
        beq :+
        jsr AddTarget
:       pla
        ; fall through
.endproc

; Animation A (0 = none) on the targets fs_list (fs_n of them): on the only one,
; else in the middle of their side (the enemies' middle for screen animations).
; The cells go to OBJ tiles 128+ (a 2 KB block per frame), the palette to OBJ
; palette 1; then every frame stays ANR_SPEED frames with its sound effects and
; flashes.
.proc PlayOn
        .a16
        .i16
        cmp #0
        bne :+
        rts
:       dec a
        pha
        asl a
        clc
        adc f:AssetBattleData + BD_ANIMS
        tax
        lda f:AssetBattleData, x
        bne :+
        pla                             ; not built
        rts
:       sta f:fa_rec
        jsr Place
        pla                             ; the cells' far address
        sta f:fa_i
        asl a
        clc
        adc f:fa_i
        tax
        lda AssetAnimations, x
        sta f:fa_src
        lda AssetAnimations + 2, x
        and #$00FF
        sta f:fa_src + 2
        lda #0
        sta f:fa_i
@block:
        lda f:fa_rec
        tax
        lda f:AssetBattleData + ANR_BLOCKS, x
        and #$00FF
        cmp f:fa_i
        beq @palette
        bcc @palette
@queue:
        A8
        lda f:fa_src + 2
        sta core_arg_bank
        A16
        lda f:fa_i                      ; source + block × 2 KB, VRAM + block × $400 words
        xba
        asl a
        asl a
        asl a
        pha
        clc
        adc f:fa_src
        tax
        pla
        lsr a
        clc
        adc #VRAM_ANIM
        tay
        lda #ANIM_BLOCK
        jsl Core_QueueVram
        bcc :+
        jsr Battle_Frame                ; the queue is full: again next frame
        bra @queue
:       jsr Battle_Frame
        INCL fa_i
        bra @block
@palette:
        A8
        lda #^AssetBattleData
        sta core_arg_bank
        A16
        lda f:fa_rec
        clc
        adc #.loword(AssetBattleData) + ANR_PALETTE
        tax
        ldy #CGRAM_ANIM
        lda #32
        jsl Core_QueueCgram
        jsr Battle_Frame                ; everything is in VRAM now
        lda f:fa_rec                    ; the timings follow the frames
        clc
        adc #ANR_DATA
        sta f:fa_ptr
        lda #0
        sta f:fa_i
@skip:
        lda f:fa_rec
        tax
        lda f:AssetBattleData + ANR_FRAMES, x
        and #$00FF
        cmp f:fa_i
        beq @skipped
        bcc @skipped
        lda f:fa_ptr
        tax
        lda f:AssetBattleData, x        ; 1 + cells × 4 bytes
        and #$00FF
        asl a
        asl a
        inc a
        clc
        adc f:fa_ptr
        sta f:fa_ptr
        INCL fa_i
        bra @skip
@skipped:
        lda f:fa_ptr
        sta f:fa_timings
        lda f:fa_rec
        clc
        adc #ANR_DATA
        sta f:fa_ptr
        lda #0
        sta f:fa_frame
@frame:
        lda f:fa_rec
        tax
        lda f:AssetBattleData + ANR_FRAMES, x
        and #$00FF
        cmp f:fa_frame
        beq @done
        bcc @done
        jsr Timings
        jsr WriteCells
        lda f:fa_hold                   ; (test hook: pause at this frame)
        dec a
        cmp f:fa_frame
        bne :+
        jsr Hold
:       lda f:fa_rec
        tax
        lda f:AssetBattleData + ANR_SPEED, x
        and #$00FF
        sta f:fa_wait
:       jsr Battle_Frame
        jsr FlashStep
        lda f:fa_wait
        dec a
        sta f:fa_wait
        bne :-
        INCL fa_frame
        bra @frame
@done:
        jsr HideCells
@fade:  lda f:fa_flash_t                ; a screen flash may outlast the frames
        bne :+
        rts
:       jsr Battle_Frame
        jsr FlashStep
        bra @fade
.endproc

; fa_x / fa_y = where animation fa_rec plays (see PlayOn).
.proc Place
        .a16
        .i16
        lda #SCREEN_X
        sta f:fa_x
        lda #ENEMIES_Y
        sta f:fa_y
        lda f:fa_rec
        tax
        lda f:AssetBattleData + ANR_POSITION, x
        and #$00FF
        bne @done                       ; the enemies' middle
        lda f:fs_n
        beq @done
        cmp #1
        beq @one
        lda f:fs_list                   ; all members: their middle
        and #$00FF
        cmp #FIRST_ENEMY
        bcs @done
        lda #ACTORS_Y
        sta f:fa_y
@done:  rts
@one:   lda f:fs_list
        and #$00FF
        jsr Battle_Center
        txa
        sta f:fa_x
        tya
        sta f:fa_y
        rts
.endproc

; Test hook: the frame stays until the test clears bt_paused.
.proc Hold
        .a16
        .i16
        lda #1
        sta f:bt_paused
:       jsr Battle_Frame
        lda f:bt_paused
        bne :-
        rts
.endproc

; The sound effects and flashes of frame fa_frame.
.proc Timings
        .a16
        .i16
        lda #0
        sta f:fa_i
@timing:
        lda f:fa_rec
        tax
        lda f:AssetBattleData + ANR_TIMINGS, x
        and #$00FF
        cmp f:fa_i
        bne @far2
        jmp @done
@far2:
        bcs @far1
        jmp @done
@far1:
        lda f:fa_i                      ; timing i: fa_timings + i × ANT_SIZE (7)
        asl a
        asl a
        asl a
        sec
        sbc f:fa_i
        clc
        adc f:fa_timings
        tax
        lda f:AssetBattleData + ANT_FRAME, x
        and #$00FF
        cmp f:fa_frame
        bne @next
        lda f:AssetBattleData + ANT_SOUND, x
        and #$00FF
        cmp #$FF
        beq :+
        phx
        CALL80 Sound_PlaySfx
        plx
:       lda f:AssetBattleData + ANT_FLASH, x
        and #$00FF
        cmp #FLASH_TARGET
        bne :+
        jsr BlinkTargets
        bra @next
:       cmp #FLASH_SCREEN
        bne @next
        lda f:AssetBattleData + ANT_RED, x
        and #$00FF
        sta f:fa_rgb
        lda f:AssetBattleData + ANT_GREEN, x
        and #$00FF
        sta f:fa_rgb + 2
        lda f:AssetBattleData + ANT_BLUE, x
        and #$00FF
        sta f:fa_rgb + 4
        lda f:AssetBattleData + ANT_DURATION, x
        and #$00FF
        sta f:fa_flash_n
        sta f:fa_flash_t
@next:  INCL fa_i
        jmp @timing
@done:  rts
.endproc

; The enemies among the targets blink.
.proc BlinkTargets
        .a16
        .i16
        lda #0
        sta f:fs_k
@target:
        lda f:fs_k
        cmp f:fs_n
        bcs @done
        tax
        lda f:fs_list, x
        and #$00FF
        cmp #FIRST_ENEMY
        bcc :+
        sec
        sbc #FIRST_ENEMY
        jsr Battle_Flash
:       INCL fs_k
        bra @target
@done:  rts
.endproc

; One frame of a screen flash: the fixed color, added to the whole picture, fades
; from the timing's color to black over its duration. Called right after a
; Battle_Frame (the V-blank).
.proc FlashStep
        .a16
        .i16
        lda f:fa_flash_t
        bne :+
        rts
:       A8
        stz CGWSEL                      ; the fixed color, always
        lda #$3F                        ; added to every layer and the backdrop
        sta CGADSUB
        A16
        lda #$20                        ; COLDATA: red, then green, then blue
        sta f:fa_i
        ldx #0
@channel:
        phx
        lda f:fa_flash_n
        tay
        lda f:fa_flash_t
        pha
        lda f:fa_rgb, x
        plx
        jsr MulDiv                      ; color × frames left / duration
        ora f:fa_i
        A8
        sta COLDATA
        A16
        lda f:fa_i
        asl a
        sta f:fa_i
        plx
        inx
        inx
        cpx #6
        bne @channel
        lda f:fa_flash_t
        dec a
        sta f:fa_flash_t
        bne :+
        A8
        stz CGADSUB
        lda #$E0
        sta COLDATA
        A16
:       rts
.endproc

; OAM entries ANIM_OAM.. for the cells of the frame at fa_ptr (fa_ptr moves past
; it): large sprites, the unused entries hidden.
.proc WriteCells
        .a16
        .i16
        lda #0                          ; size and X bit 8 of entries 64-83
        sta oam_buffer + OAM_HIGH + 16
        sta oam_buffer + OAM_HIGH + 18
        A8
        sta oam_buffer + OAM_HIGH + 20
        A16
        lda f:fa_ptr
        tax
        lda f:AssetBattleData, x
        and #$00FF
        sta f:fa_count
        inx
        txa
        sta f:fa_ptr
        lda #0
        sta f:fa_i
@cell:
        lda f:fa_i
        cmp #ANIM_CELLS
        bcc :+
        rts
:       cmp f:fa_count
        bcc @cell_data
        jsr HideEntry
        jmp @next
@cell_data:
        lda f:fa_ptr
        tax
        lda f:AssetBattleData + 2, x    ; x from the middle (signed byte)
        jsr Signed
        clc
        adc f:fa_x
        sta f:fm_x
        lda f:AssetBattleData + 3, x    ; y
        jsr Signed
        clc
        adc f:fa_y
        sta f:fm_x + 2
        lda f:fm_x                      ; on the screen? -32 < x < 256, -32 < y < 224
        clc
        adc #32
        beq @hide
        cmp #288
        bcs @hide
        lda f:fm_x + 2
        clc
        adc #32
        beq @hide
        cmp #256
        bcs @hide
        lda f:fa_i
        clc
        adc #ANIM_OAM
        asl a
        asl a
        tay
        lda f:fm_x
        A8
        sta oam_buffer, y
        A16
        lda f:fm_x + 2
        dec a                           ; (the PPU shows a sprite a line lower)
        A8
        sta oam_buffer + 1, y
        A16
        lda f:AssetBattleData, x        ; tile (low byte), attributes
        sta oam_buffer + 2, y
        lda f:fm_x + 1                  ; X bit 8 and the large size
        and #$0001
        ora #$0002
        jsr HighBits
        bra @advance
@hide:  jsr HideEntry
@advance:
        lda f:fa_ptr
        clc
        adc #4
        sta f:fa_ptr
@next:  INCL fa_i
        jmp @cell
.endproc

; A = a signed byte (low 8 bits) as a word.
.proc Signed
        .a16
        .i16
        and #$00FF
        cmp #$0080
        bcc :+
        ora #$FF00
:       rts
.endproc

; OAM entry ANIM_OAM + fa_i hidden (small size, below the picture).
.proc HideEntry
        .a16
        .i16
        lda f:fa_i
        clc
        adc #ANIM_OAM
        asl a
        asl a
        tay
        lda #$F000                      ; x = 0, y = 240, tile 0
        sta oam_buffer, y
        lda #0
        sta oam_buffer + 2, y
        rts
.endproc

; The high table's 2 bits A for OAM entry ANIM_OAM + fa_i.
.proc HighBits
        .a16
        .i16
        sta f:fm_b
        lda f:fa_i
        clc
        adc #ANIM_OAM
        pha
        and #3
        asl a
        tax
        lda f:fm_b
:       cpx #0
        beq :+
        asl a
        dex
        bra :-
:       sta f:fm_b
        pla
        lsr a
        lsr a
        tax
        A8
        lda f:fm_b
        ora oam_buffer + OAM_HIGH, x
        sta oam_buffer + OAM_HIGH, x
        A16
        rts
.endproc

; Every animation entry hidden.
.proc HideCells
        .a16
        .i16
        lda #0
        sta f:fa_i
:       jsr HideEntry
        INCL fa_i
        lda f:fa_i
        cmp #ANIM_CELLS
        bne :-
        lda #0
        sta oam_buffer + OAM_HIGH + 16
        sta oam_buffer + OAM_HIGH + 18
        A8
        sta oam_buffer + OAM_HIGH + 20
        A16
        rts
.endproc

; --- the party's choices ----------------------------------------------------------

; Every member that can act chooses its command; or the party tries to escape.
.proc Commands
        .a16
        .i16
@party:
        jsr SyncStatus
        jsr Battle_Status
        lda #NONE
        jsr Battle_Cursor
        lda #KIND_PARTY
        jsr CommandList
        php
        pha
        lda #PARTY_Y
        ldx #PARTY_H
        jsr EraseCommands
        pla
        plp
        bcs @party                      ; B: stay
        cmp #1
        bne @confirm
        lda f:fb_noescape
        beq :+
        CALL80 Buzzer                   ; this battle allows no escape
        bra @party
:       lda #1
@confirm:
        pha
        CALL80 Confirm
        pla
        cmp #1
        bne @fight
        lda #1
        sta f:fb_escape
        rts
@fight:
        lda #0
        sta f:fb_escape
        sta f:fb_slot
@actor:
        lda f:fb_slot
        cmp f:fb_party
        bcs @done
        jsr CanAct
        bcc @next
        jsr ActorCommand
        bcc @next
@back:  lda f:fb_slot                   ; B: the member before, or the party command
        beq @party
        dec a
        sta f:fb_slot
        jsr CanAct
        bcc @back
        bra @actor
@next:  INCL fb_slot
        bra @actor
@done:  lda #NONE
        jmp Battle_Cursor
.endproc

; The battle's HP and MP of the members into game_actors (for the status window).
.proc SyncStatus
        .a16
        .i16
        lda #0
        sta f:fb_i
@member:
        lda f:fb_i
        cmp f:fb_party
        bcs @done
        asl a
        tax
        lda f:fb_id, x
        CALL80 Party_ActorOffset
        pha
        lda f:fb_i
        asl a
        tax
        lda f:fb_mp, x
        pha
        lda f:fb_hp, x
        plx                             ; MP
        ply                             ; offset
        phx
        tyx
        sta f:game_actors + ACT_HP, x
        pla
        sta f:game_actors + ACT_MP, x
        INCL fb_i
        bra @member
@done:  rts
.endproc

; The command of member fb_slot. Out: carry set if B was pressed.
.proc ActorCommand
        .a16
        .i16
@menu:
        lda f:fb_slot
        jsr Battle_Cursor               ; its status line highlighted
        lda #KIND_ACTOR
        jsr CommandList
        php
        pha
        lda #ACTOR_Y
        ldx #ACTOR_H
        jsr EraseCommands
        pla
        plp
        bcs @cancel
        asl a
        tax
        jsr (Commands, x)               ; carry set: back to this menu
        bcs @menu
        rts
@cancel:
        sec
        rts
Commands:
        .addr CmdAttack, CmdSkill, CmdDefend, CmdItem
.endproc

.proc CmdAttack
        .a16
        .i16
        CALL80 Confirm
        jsr ChooseEnemy
        bcs @back
        tax
        lda #PLAN_ATTACK
        jmp SetPlan
@back:  rts
.endproc

.proc CmdDefend
        .a16
        .i16
        CALL80 Confirm
        ldx #NONE
        lda #PLAN_DEFEND
        jmp SetPlan
.endproc

.proc CmdSkill
        .a16
        .i16
        jsr SkillEntries
        bne :+
        CALL80 Buzzer
        sec
        rts
:       CALL80 Confirm
        lda #KIND_SKILLS
        sta f:fb_list
        lda #0                          ; a new list starts at the top
        sta f:fb_lcur
        sta f:fb_ltop
@list:
        jsr PickEntry
        bcs @back
        sta f:fb_skill
        jsr SkillRecord
        lda f:AssetBattleData + SK_TARGET, x
        and #$00FF
        cmp #TARGET_ENEMY
        beq @enemy
        cmp #TARGET_ALLY
        beq @ally
        lda #NONE
        bra @set
@enemy: jsr ChooseEnemy
        bcs @list
        bra @set
@ally:  jsr ChooseAlly
        bcs @list
@set:   tax
        lda f:fb_skill
        sta f:fb_t
        lda #PLAN_SKILL
        jmp SetPlan
@back:  rts
.endproc

.proc CmdItem
        .a16
        .i16
        jsr ItemEntries
        bne :+
        CALL80 Buzzer
        sec
        rts
:       CALL80 Confirm
        lda #KIND_ITEMS
        sta f:fb_list
        lda #0                          ; a new list starts at the top
        sta f:fb_lcur
        sta f:fb_ltop
@list:
        jsr PickEntry
        bcs @back
        sta f:fb_item
        CALL80 Party_ItemRecord
        ldy #ITEM_FLAGS
        lda [pt_rec], y
        and #ITEMFLAG_ALL
        beq @ally
        lda #NONE
        bra @set
@ally:  jsr ChooseAlly
        bcs @list
@set:   tax
        lda f:fb_item
        sta f:fb_t
        lda #PLAN_ITEM
        jmp SetPlan
@back:  rts
.endproc

; Member fb_slot plans A with target X and the skill or item fb_t. Out: carry clear.
.proc SetPlan
        .a16
        .i16
        pha
        phx
        lda f:fb_slot
        asl a
        tax
        pla
        sta f:fb_target, x
        pla
        sta f:fb_plan, x
        lda f:fb_t
        sta f:fb_arg, x
        clc
        rts
.endproc

; A command window (KIND_PARTY or KIND_ACTOR) and its list until A or B. Out:
; carry clear and A = the row, or carry set.
.proc CommandList
        .a16
        .i16
        sta f:fb_list
        lda #CMD_X
        sta mn_x
        lda #CMD_W
        sta mn_w
        ldx #2
        lda #PARTY_Y
        ldy #PARTY_H
        lda f:fb_list
        beq :+
        ldx #4
:       stx ls_count
        stx ls_rows
        beq :+
        lda #ACTOR_Y
        ldy #ACTOR_H
        bra :++
:       lda #PARTY_Y
:       sta mn_y
        inc a
        sta ls_y
        sty mn_h
        CALL80 Menu_Window
        lda #CMD_X + 2
        sta ls_x
        lda #CMD_W - 2
        sta ls_w
        stz ls_top
        stz ls_cursor
        lda #2
        sta ls_step
        lda #.loword(FightRowStub)
        sta ls_draw
        lda f:fb_list                   ; the party command: Escape dimmed if not allowed
        bne :+
        lda #.loword(FightPalStub)
        bra :++
:       lda #0
:       sta ls_pal
        CALL80 Menu_ListDraw
        jmp ListLoop
.endproc

; Make the command window at row A, X rows high, transparent.
.proc EraseCommands
        .a16
        .i16
        sta mn_y
        stx mn_h
        lda #CMD_X
        sta mn_x
        lda #CMD_W
        sta mn_w
        jmp Erase
.endproc

; The list until A or B (fb_input set meanwhile). Out: carry clear and A = the
; cursor row, or carry set.
.proc ListLoop
        .a16
        .i16
@frame:
        lda #1
        sta f:fb_input
        jsr Battle_Frame
        CALL80 Menu_ListInput
        cmp #LIST_CONFIRM
        beq @ok
        cmp #LIST_CANCEL
        beq @cancel
        cmp #LIST_MOVED
        bne @frame
        jsr Help
        bra @frame
@ok:    lda #0
        sta f:fb_input
        lda ls_cursor
        clc
        rts
@cancel:
        lda #0
        sta f:fb_input
        sec
        rts
.endproc

; mn_w × mn_h cells at (mn_x, mn_y) transparent (the canvas in unpack_buf).
.proc Erase
        .a16
        .i16
@row:
        A8
        lda #^Zero
        sta core_arg_bank
        lda #^unpack_buf
        sta core_arg_mode
        A16
        lda mn_y                        ; (y × 32 + x) × 16
        asl a
        asl a
        asl a
        asl a
        asl a
        clc
        adc mn_x
        asl a
        asl a
        asl a
        asl a
        clc
        adc #.loword(unpack_buf)
        tay
        lda mn_w
        asl a
        asl a
        asl a
        asl a
        ldx #.loword(Zero)
        jsl Core_FillWram
        lda mn_y
        CALL80 Menu_MarkRow
        inc mn_y
        dec mn_h
        bne @row
        rts
.endproc

; fb_entries = the skills member fb_slot knows. Out: A = their count (Z set if none).
.proc SkillEntries
        .a16
        .i16
        lda f:fb_slot
        asl a
        tax
        lda f:fb_id, x
        CALL80 Party_ActorOffset
        tax
        ldy #0
@skill:
        cpy #MAX_SKILLS
        bcs @done
        lda f:game_actors + ACT_SKILLS, x
        and #$00FF
        beq @done
        phx
        tyx
        A8
        sta f:fb_entries, x
        A16
        plx
        inx
        iny
        bra @skill
@done:  tya
        sta f:fb_nentries
        rts
.endproc

; fb_entries = the items carried (id order). Out: A = their count (Z set if none).
.proc ItemEntries
        .a16
        .i16
        ldx #1
        ldy #0
@item:
        txa
        cmp AssetDatabase + DB_ITEM_COUNT
        beq :+
        bcs @done
:       lda f:game_items, x
        and #$00FF
        beq @next
        txa
        phx
        tyx
        A8
        sta f:fb_entries, x
        A16
        plx
        iny
        cpy #255
        bcs @done
@next:  inx
        bra @item
@done:  tya
        sta f:fb_nentries
        rts
.endproc

; A = list row -> A = the id of the entry.
.proc EntryId
        .a16
        .i16
        tax
        lda f:fb_entries, x
        and #$00FF
        rts
.endproc

; The skill or item list (fb_list) with the help window until an entry that can
; be used is chosen (A) or B. Out: carry clear and A = its id, or carry set. The
; status window is back either way.
.proc PickEntry
        .a16
        .i16
        stz mn_x
        lda #HELP_Y
        sta mn_y
        lda #32
        sta mn_w
        lda #HELP_H
        sta mn_h
        CALL80 Menu_Window
        stz mn_x
        lda #LIST_Y
        sta mn_y
        lda #32
        sta mn_w
        lda #LIST_H
        sta mn_h
        CALL80 Menu_Window
        lda #2
        sta ls_x
        lda #LIST_Y + 1
        sta ls_y
        lda #LIST_RIGHT
        sta ls_w
        lda #LIST_ROWS
        sta ls_rows
        lda f:fb_nentries
        sta ls_count
        lda f:fb_ltop
        sta ls_top
        lda f:fb_lcur
        cmp ls_count
        bcc :+
        lda #0
        stz ls_top
:       sta ls_cursor
        lda #2
        sta ls_step
        lda #.loword(FightRowStub)
        sta ls_draw
        lda #.loword(FightPalStub)
        sta ls_pal
        CALL80 Menu_ListDraw
        jsr Help
@loop:
        jsr ListLoop
        bcs @cancel
        lda ls_cursor
        sta f:fb_lcur
        lda ls_top
        sta f:fb_ltop
        lda ls_cursor
        jsr Usable
        bcs @ok
        CALL80 Buzzer
        bra @loop
@ok:    CALL80 Confirm
        lda ls_cursor
        jsr EntryId
        pha
        jsr CloseList
        pla
        clc
        rts
@cancel:
        jsr CloseList
        sec
        rts
.endproc

; The help window transparent again, the status window back.
.proc CloseList
        .a16
        .i16
        stz mn_x
        lda #HELP_Y
        sta mn_y
        lda #32
        sta mn_w
        lda #HELP_H
        sta mn_h
        jsr Erase
        jmp Battle_Status
.endproc

; The description of the list's cursor entry in the help window.
.proc Help
        .a16
        .i16
        lda f:fb_list
        cmp #KIND_SKILLS
        bcs :+
        rts
:       lda #1
        sta mn_x
        lda #HELP_Y + 1
        sta mn_y
        lda #30
        sta mn_w
        lda #2
        sta mn_h
        CALL80 Menu_Clear
        lda ls_cursor
        jsr EntryId
        tay
        lda f:fb_list
        cmp #KIND_ITEMS
        beq @item
        tya
        jsr SkillRecord
        lda f:AssetBattleData + SK_DESC, x
        bra @strip
@item:  tya
        dec a
        asl a
        clc
        adc AssetMenu + MENU_ITEM_DESCS
        tax
        lda a:0, x
@strip: cmp #NO_STRIP
        beq @done
        pha
        lda #1
        sta mn_x
        lda #HELP_Y + 1
        sta mn_y
        pla
        CALL80 Menu_Strip
@done:  rts
.endproc

; Carry set if list row A can be chosen: a skill usable in battle with enough
; MP, or medicine.
.proc Usable
        .a16
        .i16
        jsr EntryId
        tay
        lda f:fb_list
        cmp #KIND_ITEMS
        beq @item
        tya
        jsr SkillRecord
        lda f:AssetBattleData + SK_USE, x
        and #$00FF
        cmp #USE_MENU
        beq @no
        lda f:AssetBattleData + SK_MP, x
        pha
        lda f:fb_slot
        asl a
        tax
        pla
        cmp f:fb_mp, x
        beq @yes
        bcs @no
@yes:   sec
        rts
@item:  tya
        CALL80 Party_ItemRecord
        ldy #ITEM_KIND
        lda [pt_rec], y
        and #$00FF
        cmp #ITEMKIND_MEDICINE
        beq @yes
@no:    clc
        rts
.endproc

; A = skill id -> X = offset of its record in AssetBattleData.
.proc SkillRecord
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

; List row A at (mn_x, mn_y) (JSL from FightRowStub).
.proc FightRow
        .a16
        .i16
        pha
        lda f:fb_list
        asl a
        tax
        pla
        jsr (Rows, x)
        rtl
Rows:   .addr PartyRow, ActorRow, SkillRow, ItemRow
.endproc

; Palette of list row A (JSL from FightPalStub).
.proc FightPal
        .a16
        .i16
        pha
        lda f:fb_list
        bne @list
        pla                             ; the party command: Escape
        cmp #1
        bne @window
        lda f:fb_noescape
        beq @window
        lda #PAL_DIMMED
        rtl
@window:
        lda #PAL_WINDOW
        rtl
@list:  pla
        jsr Usable
        lda #PAL_WINDOW
        bcs :+
        lda #PAL_DIMMED
:       rtl
.endproc

.proc PartyRow
        .a16
        .i16
        asl a
        tax
        lda f:PartyTerms, x
        jmp TermStrip
PartyTerms:     .word TERM_FIGHT, TERM_ESCAPE
.endproc

.proc ActorRow
        .a16
        .i16
        asl a
        tax
        lda f:ActorTerms, x
        jmp TermStrip
ActorTerms:     .word TERM_ATTACK, TERM_SKILL, TERM_DEFEND, TERM_ITEMS
.endproc

; The strip of term A at (mn_x, mn_y).
.proc TermStrip
        .a16
        .i16
        asl a
        clc
        adc AssetMenu + MENU_TERMS
        tax
        lda a:0, x
        cmp #NO_STRIP
        beq :+
        CALL80 Menu_Strip
:       rts
.endproc

; A skill's name and MP cost.
.proc SkillRow
        .a16
        .i16
        jsr EntryId
        sta f:fb_j
        lda mn_y
        sta f:fb_i
        lda f:fb_j
        jsr SkillRecord
        lda f:AssetBattleData + SK_STRIP, x
        cmp #NO_STRIP
        beq :+
        CALL80 Menu_Strip
:       lda f:fb_j
        jsr SkillRecord
        lda f:AssetBattleData + SK_MP, x
        sta mn_value
        stz mn_value + 2
        lda #3
        bra Count
.endproc

; An item's name and how many the party carries.
.proc ItemRow
        .a16
        .i16
        jsr EntryId
        sta f:fb_j
        lda mn_y
        sta f:fb_i
        lda f:fb_j
        dec a
        asl a
        clc
        adc AssetMenu + MENU_ITEM_NAMES
        tax
        lda a:0, x
        CALL80 Menu_Strip
        lda #COLON_X
        sta mn_x
        lda f:fb_i
        sta mn_y
        lda #DIGIT_COLON
        CALL80 Menu_Char
        lda f:fb_j
        tax
        lda f:game_items, x
        and #$00FF
        sta mn_value
        stz mn_value + 2
        lda #2
        ; fall through
.endproc

; mn_value in A digit cells ending at LIST_RIGHT of row fb_i.
.proc Count
        .a16
        .i16
        sta mn_w
        lda #LIST_RIGHT
        sta mn_x
        lda f:fb_i
        sta mn_y
        CALL80 Menu_Number
        rts
.endproc

; A target among the present enemies (cursor sprite) or allies (status line).
; Out: carry clear and A = the battler, or carry set (B).
.proc ChooseEnemy
        .a16
        .i16
        jsr Enemies
        bra Choose
.endproc

.proc ChooseAlly
        .a16
        .i16
        jsr Actors
        ; fall through
.endproc

.proc Choose
        .a16
        .i16
        lda f:fb_base
        dec a
        sta f:fb_sel
        jsr NextSel
@show:
        lda f:fb_sel
        jsr Battle_Cursor
@frame:
        lda #1
        sta f:fb_input
        jsr Battle_Frame
        lda joy1_pressed
        bit #PAD_A
        bne @ok
        bit #PAD_B
        bne @cancel
        bit #PAD_RIGHT | PAD_DOWN
        beq :+
        jsr NextSel
        bra @moved
:       bit #PAD_LEFT | PAD_UP
        beq @frame
        jsr PrevSel
@moved: lda AssetSystemSounds + SYSSND_CURSOR
        CALL80 Menu_PlaySound
        bra @show
@ok:    CALL80 Confirm
        jsr @off
        lda f:fb_sel
        clc
        rts
@cancel:
        lda AssetSystemSounds + SYSSND_CANCEL
        CALL80 Menu_PlaySound
        jsr @off
        sec
        rts
@off:   lda #0
        sta f:fb_input
        lda #NONE
        jmp Battle_Cursor
.endproc

; fb_sel = the next present battler of the side after it (wrapping).
.proc NextSel
        .a16
        .i16
@try:
        lda f:fb_sel
        inc a
        sec
        sbc f:fb_base
        cmp f:fb_span
        bcc :+
        lda #0
:       clc
        adc f:fb_base
        sta f:fb_sel
        jsr Present
        bcc @try
        rts
.endproc

; fb_sel = the present battler of the side before it (wrapping).
.proc PrevSel
        .a16
        .i16
@try:
        lda f:fb_sel
        sec
        sbc f:fb_base
        bne :+
        lda f:fb_span
:       dec a
        clc
        adc f:fb_base
        sta f:fb_sel
        jsr Present
        bcc @try
        rts
.endproc

; --- a turn ------------------------------------------------------------------------

; The escape attempt or the plans, the enemies' choices, the speeds, the actions
; in order, the end of the turn.
.proc PlayTurn
        .a16
        .i16
        jsr NewPage
        lda #0
        sta f:fb_norder
        lda f:fb_escape
        beq @actors
        jsr TryEscape
        lda f:fb_outcome
        beq @enemies
        rts
@actors:
        lda #0
        sta f:fb_cur
@actor:
        lda f:fb_cur
        cmp f:fb_party
        bcs @enemies
        jsr CanAct
        bcc :+
        jsr AddOrder
        lda f:fb_cur
        asl a
        tax
        lda f:fb_plan, x
        cmp #PLAN_DEFEND
        bne :+
        lda f:fb_flags, x
        ora #F_DEFEND
        sta f:fb_flags, x
:       INCL fb_cur
        bra @actor
@enemies:
        lda #FIRST_ENEMY
        sta f:fb_cur
@enemy:
        lda f:fb_cur
        sec
        sbc #FIRST_ENEMY
        cmp f:fb_enemies
        bcs @speeds
        lda f:fb_cur
        jsr CanAct
        bcc :+
        jsr AddOrder
        jsr ChooseAction
:       INCL fb_cur
        bra @enemy
@speeds:
        jsr Speeds
        lda #0
        sta f:fb_i
@act:
        lda f:fb_i
        cmp f:fb_norder
        bcs @end
        lda f:fb_outcome
        bne @over
        lda f:fb_i
        asl a
        tax
        lda f:fb_order, x
        sta f:fb_cur
        jsr CanAct
        bcc :+
        jsr Act
        jsr CheckEnd
        jsr Battle_Snapshot
:       INCL fb_i
        bra @act
@end:   lda f:fb_outcome
        bne @over
        jsr EndOfTurn
        jsr CheckEnd
        jsr Battle_Snapshot
@over:  ldx #NB * 2 - 2                 ; nobody defends any more
:       lda f:fb_flags, x
        and #$FFFF ^ F_DEFEND
        sta f:fb_flags, x
        dex
        dex
        bpl :-
        INCL fb_turn
        rts
.endproc

; fb_cur to the end of fb_order.
.proc AddOrder
        .a16
        .i16
        lda f:fb_norder
        asl a
        tax
        lda f:fb_cur
        sta f:fb_order, x
        INCL fb_norder
        rts
.endproc

; Every battler in fb_order draws its speed (in that order: actors first), then
; the order is sorted by speed, the lower index first on ties.
.proc Speeds
        .a16
        .i16
        lda #0
        sta f:fb_i
@draw:
        lda f:fb_i
        cmp f:fb_norder
        bcs @sort
        asl a
        tax
        lda f:fb_order, x
        sta f:fb_j
        ldx #PARAM_AGILITY
        jsr Value                       ; Agility + a number below Agility / 4 + 1
        sta f:fb_t
        lsr a
        lsr a
        inc a
        jsr Below
        clc
        adc f:fb_t
        pha
        lda f:fb_j
        asl a
        tax
        pla
        sta f:fb_speed, x
        INCL fb_i
        bra @draw
@sort:                                  ; insertion sort, stable (the list is in index order)
        lda #1
        sta f:fb_i
@next:
        lda f:fb_i
        cmp f:fb_norder
        bcs @done
        asl a
        tax
        lda f:fb_order, x
        sta f:fb_j                      ; the battler to place
        asl a
        tax
        lda f:fb_speed, x
        sta f:fb_t                      ; its speed
        lda f:fb_i
        sta f:fb_t + 2                  ; position
@shift:
        lda f:fb_t + 2
        beq @place
        dec a
        asl a
        tax
        lda f:fb_order, x               ; the one before
        asl a
        tay
        phx
        tyx
        lda f:fb_speed, x
        plx
        cmp f:fb_t
        bcs @place                      ; not slower: stays in front
        lda f:fb_order, x
        sta f:fb_order + 2, x
        lda f:fb_t + 2
        dec a
        sta f:fb_t + 2
        bra @shift
@place:
        lda f:fb_t + 2
        asl a
        tax
        lda f:fb_j
        sta f:fb_order, x
        INCL fb_i
        bra @next
@done:  rts
.endproc

; Defeat if every member is down, victory if no enemy is present.
.proc CheckEnd
        .a16
        .i16
        lda #0
        sta f:fc_k
@actor:
        lda f:fc_k
        cmp f:fb_party
        bcs @defeat
        asl a
        tax
        lda f:fb_hp, x
        bne @enemies
        INCL fc_k
        bra @actor
@defeat:
        lda #FIGHT_DEFEAT
        sta f:fb_outcome
        rts
@enemies:
        jsr Enemies
        jsr CountPresent
        bne @done
        lda #FIGHT_VICTORY
        sta f:fb_outcome
@done:  rts
.endproc

; The party tries to escape: averages of the present battlers' Agility, party
; × 100 / (party + enemies) (50 if both are 0), + 15 per failed attempt.
.proc TryEscape
        .a16
        .i16
        jsr Actors
        jsr AverageAgility
        sta f:fb_t
        jsr Enemies
        jsr AverageAgility
        clc
        adc f:fb_t
        bne :+
        lda #50
        bra @steps
:       tay
        lda f:fb_t
        ldx #100
        jsr MulDiv
@steps: sta f:fb_t
        lda f:fb_failed
        ldx #ESCAPE_STEP
        jsr Multiply
        clc
        adc f:fb_t
        cmp #101
        bcc :+
        lda #100
:       jsr Chance
        bcc @failed
        lda #FIGHT_ESCAPED
        sta f:fb_outcome
        lda #MSG_ESCAPED
        jmp Say
@failed:
        INCL fb_failed
        lda #MSG_ESCAPE_FAILED
        jmp Say
.endproc

; A = the average Agility of the side's present battlers (0 if none).
.proc AverageAgility
        .a16
        .i16
        lda #0
        sta f:fb_j
        sta f:fc_n
        lda f:fb_base
        sta f:fb_i
@try:
        lda f:fb_i
        sec
        sbc f:fb_base
        cmp f:fb_span
        bcs @done
        lda f:fb_i
        jsr Present
        bcc :+
        ldx #PARAM_AGILITY
        jsr Value
        clc
        adc f:fb_j
        sta f:fb_j
        INCL fc_n
:       INCL fb_i
        bra @try
@done:  lda f:fc_n
        bne :+
        rts
:       tax
        lda f:fb_j
        jmp Divide
.endproc

; --- enemy decisions ----------------------------------------------------------------

; Enemy fb_cur picks its action: among those whose condition holds (skills only
; with enough MP) a number below the sum of their ratings; none: it waits.
.proc ChooseAction
        .a16
        .i16
        lda #0
        sta f:fs_n                      ; possible ones (indexes in fs_list)
        sta f:fs_amount                 ; sum of their ratings
        sta f:fs_k
@action:
        CALL80 Menu_Yield
        jsr ActionRecord
        lda f:fs_k
        cmp f:fs_turns                  ; (ActionRecord: the count)
        bcs @pick
        jsr Possible
        bcc @next
        lda f:fs_n
        tax
        lda f:fs_k
        A8
        sta f:fs_list, x
        A16
        INCL fs_n
        lda f:fs_rec
        tax
        lda f:AssetBattleData + EA_RATING, x
        and #$00FF
        clc
        adc f:fs_amount
        sta f:fs_amount
@next:  INCL fs_k
        bra @action
@pick:
        lda f:fs_n
        bne :+
        lda #PLAN_WAIT
        jmp @plan
:       cmp #1
        beq @first
        lda f:fs_amount
        jsr Below
        sta f:fs_amount                 ; the pick
        lda #0
        sta f:fs_k
@rating:
        lda f:fs_k
        tax
        lda f:fs_list, x
        and #$00FF
        sta f:fb_j
        lda f:fs_k
        inc a
        cmp f:fs_n
        beq @found                      ; the last one
        lda f:fb_j
        jsr ActionAt
        lda f:AssetBattleData + EA_RATING, x
        and #$00FF
        sta f:fb_t
        lda f:fs_amount
        cmp f:fb_t
        bcc @found
        sec
        sbc f:fb_t
        sta f:fs_amount
        INCL fs_k
        bra @rating
@first: lda f:fs_list
        and #$00FF
        sta f:fb_j
@found: lda f:fb_j
        jsr ActionAt
        lda f:AssetBattleData + EA_SKILL, x
        and #$00FF
        sta f:fb_t
        lda f:AssetBattleData + EA_KIND, x
        and #$00FF
        tax
        lda f:ActionPlans, x
        and #$00FF
@plan:  pha
        lda f:fb_cur
        asl a
        tax
        pla
        sta f:fb_plan, x
        lda f:fb_t
        sta f:fb_arg, x
        lda f:fb_plan, x
        cmp #PLAN_DEFEND
        bne :+
        lda f:fb_flags, x
        ora #F_DEFEND
        sta f:fb_flags, x
:       rts
ActionPlans:    .byte PLAN_ATTACK, PLAN_DEFEND, PLAN_SKILL, PLAN_RUN, PLAN_WAIT
.endproc

; fs_rec = offset of action fs_k of enemy fb_cur, fs_turns = its action count.
.proc ActionRecord
        .a16
        .i16
        lda f:fb_cur
        asl a
        tax
        lda f:fb_rec, x
        tax
        lda f:AssetBattleData + EN_ACTION_COUNT, x
        and #$00FF
        sta f:fs_turns
        lda f:fs_k
        ; fall through
.endproc

; A = action index of enemy fb_cur -> X = fs_rec = offset of the action.
.proc ActionAt
        .a16
        .i16
        asl a
        asl a
        asl a
        pha
        lda f:fb_cur
        asl a
        tax
        pla
        clc
        adc f:fb_rec, x
        clc
        adc #EN_ACTIONS
        sta f:fs_rec
        tax
        rts
.endproc

; Carry set if action fs_rec of enemy fb_cur is possible now.
.proc Possible
        .a16
        .i16
        lda f:fs_rec
        tax
        lda f:AssetBattleData + EA_KIND, x
        and #$00FF
        cmp #EA_SKILL_KIND
        bne @condition
        lda f:AssetBattleData + EA_SKILL, x
        and #$00FF
        beq @no
        jsr SkillRecord                 ; enough MP?
        lda f:AssetBattleData + SK_MP, x
        pha
        lda f:fb_cur
        asl a
        tax
        pla
        cmp f:fb_mp, x
        beq @condition
        bcs @no
@condition:
        lda f:fs_rec
        tax
        lda f:AssetBattleData + EA_CONDITION, x
        and #$00FF
        cmp #COND_TURNS
        beq @turns
        cmp #COND_HP
        beq @hp
        cmp #COND_SWITCH
        bne @far11
        jmp @switch
@far11:
@yes:   sec
        rts
@no:    clc
        rts
@turns:                                 ; turn = A, or B > 0, turn > A and (turn - A) mod B = 0
        lda f:fb_turn
        cmp f:AssetBattleData + EA_A, x
        beq @yes
        bcc @no
        lda f:AssetBattleData + EA_B, x
        beq @no
        pha
        lda f:fb_turn
        sec
        sbc f:AssetBattleData + EA_A, x
        plx
        jsr Divide
        txa
        beq @yes
        bra @no
@hp:                                    ; HP × 100 <= Max HP × A
        lda f:AssetBattleData + EA_A, x
        pha
        lda f:fb_cur
        asl a
        tax
        lda f:fb_maxhp, x
        sta f:fm_a
        lda #0
        sta f:fm_a + 2
        pla
        jsr MulWord
        lda f:fm_a
        sta f:fb_t
        lda f:fm_a + 2
        sta f:fb_t + 2
        lda f:fb_cur
        asl a
        tax
        lda f:fb_hp, x
        sta f:fm_a
        lda #0
        sta f:fm_a + 2
        lda #100
        jsr MulWord
        lda f:fm_a + 2                  ; HP × 100 <= fb_t?
        cmp f:fb_t + 2
        bcc @yes
        bne @no
        lda f:fm_a
        cmp f:fb_t
        bcs @far10
        jmp @yes
@far10:
        bne @far9
        jmp @yes
@far9:
        jmp @no
@switch:
        lda f:AssetBattleData + EA_A, x
        pha
        and #7
        asl a
        tay
        pla
        lsr a
        lsr a
        lsr a
        tax
        lda f:game_switches, x
        phx
        tyx
        and f:Bits, x
        plx
        and #$00FF
        bne @far8
        jmp @no
@far8:
        jmp @yes
.endproc

; --- actions --------------------------------------------------------------------------

; Battler fb_cur carries out its plan.
.proc Act
        .a16
        .i16
        lda f:fb_cur
        asl a
        tax
        lda f:fb_plan, x
        cmp #PLAN_WAIT
        bne :+
        rts
:       lda f:fb_cur
        sta f:fb_user
        jsr NewPage
        lda f:fb_cur
        cmp #FIRST_ENEMY
        bcc :+
        sec
        sbc #FIRST_ENEMY
        jsr Battle_Flash
:       lda f:fb_cur
        asl a
        tax
        lda f:fb_plan, x
        asl a
        tax
        jmp (Plans, x)
Plans:  .addr DoAttack, DoSkill, DoDefend, DoItem, DoRun
.endproc

.proc DoDefend
        .a16
        .i16
        lda #MSG_DEFEND
        jmp Say
.endproc

; An enemy runs away: gone, without its states.
.proc DoRun
        .a16
        .i16
        lda f:fb_cur
        asl a
        tax
        lda f:fb_flags, x
        ora #F_ESCAPED
        sta f:fb_flags, x
        lda f:fb_cur
        jsr ClearStates
        lda f:fb_cur
        sec
        sbc #FIRST_ENEMY
        jsr Battle_Erase
        lda #MSG_ENEMY_ESCAPE
        jmp Say
.endproc

.proc DoAttack
        .a16
        .i16
        lda #MSG_ATTACK
        jsr Say
        lda f:fb_cur
        jsr Opponents
        jsr Target
        cmp #NONE
        beq @done
        sta f:fb_tgt
        lda #0                          ; a member's weapon may have an animation
        sta f:fs_n
        lda f:fb_tgt
        jsr AddTarget
        lda f:fb_cur
        cmp #FIRST_ENEMY
        bcs :+
        jsr WeaponAnimation
        jsr PlayOn
:       jmp Attack
@done:  rts
.endproc

; A = the animation of the weapon member fb_cur holds (0 = none).
.proc WeaponAnimation
        .a16
        .i16
        lda f:fb_cur
        asl a
        tax
        lda f:fb_id, x
        CALL80 Party_ActorOffset
        tax
        lda f:game_actors + ACT_EQUIP, x
        and #$00FF
        beq :+
        CALL80 Party_ItemRecord
        ldy #ITEM_ANIM
        lda [pt_rec], y
        and #$00FF
:       rts
.endproc

; The target of a single-target action of fb_cur on the side fb_base / fb_span:
; an actor's choice (or the first present one), an enemy's draw. Out: A.
.proc Target
        .a16
        .i16
        lda f:fb_cur
        cmp #FIRST_ENEMY
        bcs @drawn
        asl a
        tax
        lda f:fb_target, x
        jmp Chosen
@drawn: jmp Drawn
.endproc

; fb_cur attacks fb_tgt: hit chance 90 + (Agility difference) / 4 within
; 50-100 %, the critical chance, damage Attack / 2 - Defense / 4 (at least 0)
; varied by 20 %, doubled if critical, halved for a defender, within 1-9999.
.proc Attack
        .a16
        .i16
        lda f:fb_cur
        ldx #PARAM_AGILITY
        jsr Value
        sta f:fa_t
        lda f:fb_tgt
        ldx #PARAM_AGILITY
        jsr Value
        eor #$FFFF
        sec
        adc f:fa_t
        jsr Quarter
        clc
        adc #90
        bmi @fifty
        cmp #50
        bcc @fifty
        cmp #101
        bcc @chance
        lda #100
        bra @chance
@fifty: lda #50
@chance:
        jsr Chance
        bcs @hit
        lda f:fb_tgt
        sta f:fb_who
        lda #MSG_MISS
        jmp Say
@hit:
        lda f:fb_cur
        asl a
        tax
        lda f:fb_crit, x
        jsr Chance
        lda #0
        rol a
        sta f:fa_crit
        lda f:fb_cur
        ldx #PARAM_ATTACK
        jsr Value
        lsr a
        sta f:fa_t
        lda f:fb_tgt
        ldx #PARAM_DEFENSE
        jsr Value
        lsr a
        lsr a
        eor #$FFFF
        sec
        adc f:fa_t
        bpl :+
        lda #0
:       ldx #20
        jsr Vary
        sta f:fa_dmg
        lda f:fa_crit
        beq :+
        lda f:fa_dmg
        asl a
        sta f:fa_dmg
        lda f:fb_tgt
        sta f:fb_who
        lda #MSG_CRITICAL
        jsr Say
:       jsr Defended
        lda f:fa_dmg
        bne :+
        lda #1
:       cmp #MAX_DAMAGE + 1
        bcc :+
        lda #MAX_DAMAGE
:       jmp Damage
.endproc

; fa_dmg halved if fb_tgt defends.
.proc Defended
        .a16
        .i16
        lda f:fb_tgt
        asl a
        tax
        lda f:fb_flags, x
        and #F_DEFEND
        beq :+
        lda f:fa_dmg
        lsr a
        sta f:fa_dmg
:       rts
.endproc

; fb_tgt loses A HP (at least 0): the number, the message; at 0 it falls and
; loses its states, else each state that ends on a hit may end (id order).
.proc Damage
        .a16
        .i16
        sta f:fb_value
        lda #0
        sta f:fb_value + 2
        lda f:fb_tgt
        asl a
        tax
        lda f:fb_hp, x
        sec
        sbc f:fb_value
        bcs :+
        lda #0
:       sta f:fb_hp, x
        lda f:fb_value
        tax
        lda f:fb_tgt
        jsr Battle_Number
        lda f:fb_tgt
        sta f:fb_who
        lda #MSG_DAMAGE
        jsr Say
        lda f:fb_tgt
        asl a
        tax
        lda f:fb_hp, x
        bne @hit
        lda f:fb_tgt                    ; falls
        jsr ClearStates
        lda f:fb_tgt
        sta f:fb_who
        cmp #FIRST_ENEMY
        bcs @enemy
        lda #MSG_ACTOR_DOWN
        jmp Say
@enemy: sec
        sbc #FIRST_ENEMY
        jsr Battle_Erase
        lda #MSG_ENEMY_DOWN
        jmp Say
@hit:
        lda f:fb_tgt
        jsr FirstState
@state:
        jsr NextState
        bcc @done
        lda f:AssetBattleData + STS_HIT, x
        and #$00FF
        beq @state
        jsr Chance
        bcc @state
        jsr LoseState
        bra @state
@done:  rts
.endproc

; fb_tgt loses state fs_id (the walk's state): its recovery message.
.proc LoseState
        .a16
        .i16
        lda f:fb_tgt
        jsr RemoveState
        lda f:fb_tgt
        sta f:fb_who
        lda f:fs_id
        jsr StateRecord
        lda f:AssetBattleData + STS_RECOVER_MSG, x
        jmp SayText
.endproc

; fb_tgt gets up to A HP (fr_stat = 0) or MP (1) back, at most its maximum: the
; number and the message. Carry set if it gained any.
.proc Restore
        .a16
        .i16
        sta f:fr_gain
        lda f:fb_tgt
        asl a
        tax
        lda f:fr_stat
        bne @mp
        lda f:fb_maxhp, x
        sec
        sbc f:fb_hp, x
        bra @limit
@mp:    lda f:fb_maxmp, x
        sec
        sbc f:fb_mp, x
@limit: cmp f:fr_gain
        bcs :+
        sta f:fr_gain
:       lda f:fr_gain
        bne :+
        clc
        rts
:       lda f:fr_stat
        bne @addmp
        lda f:fb_hp, x
        clc
        adc f:fr_gain
        sta f:fb_hp, x
        bra @show
@addmp: lda f:fb_mp, x
        clc
        adc f:fr_gain
        sta f:fb_mp, x
@show:  lda f:fr_gain
        sta f:fb_value
        lda #0
        sta f:fb_value + 2
        lda f:fr_gain
        tax
        lda f:fb_tgt
        jsr Battle_Number
        lda f:fb_tgt
        sta f:fb_who
        lda f:fr_stat
        clc
        adc #MSG_RECOVER_HP
        jsr Say
        sec
        rts
.endproc

; fb_cur uses skill fb_arg: it pays the MP (not enough: no effect), then the skill
; works on each target that is still present.
.proc DoSkill
        .a16
        .i16
        lda f:fb_cur
        asl a
        tax
        lda f:fb_arg, x
        sta f:fb_skill
        lda #MSG_SKILL
        jsr Say
        lda f:fb_skill
        jsr SkillRecord
        txa
        sta f:fs_rec
        lda f:AssetBattleData + SK_MP, x
        sta f:fb_t
        lda f:fb_cur
        asl a
        tax
        lda f:fb_mp, x
        cmp f:fb_t
        bcs :+
        lda f:fb_cur
        sta f:fb_who
        lda #MSG_NO_EFFECT
        jmp Say
:       sec
        sbc f:fb_t
        sta f:fb_mp, x
        lda #0                          ; the targets
        sta f:fs_n
        lda f:fs_rec
        tax
        lda f:AssetBattleData + SK_TARGET, x
        and #$00FF
        asl a
        tax
        jsr (Targets, x)
        lda f:fs_rec                    ; its animation on the targets
        tax
        lda f:AssetBattleData + SK_ANIM, x
        and #$00FF
        jsr PlayOn
        lda #0
        sta f:fs_k
@target:
        lda f:fs_k
        cmp f:fs_n
        bcs @done
        tax
        lda f:fs_list, x
        and #$00FF
        sta f:fb_tgt
        jsr Present
        bcc :+
        jsr ApplySkill
:       INCL fs_k
        bra @target
@done:  rts
Targets:
        .addr OneOpponent, AllOpponents, OneAlly, AllAllies, TheUser
.endproc

.proc OneOpponent
        .a16
        .i16
        lda f:fb_cur
        jsr Opponents
        bra One
.endproc

.proc OneAlly
        .a16
        .i16
        lda f:fb_cur
        jsr Allies
        ; fall through
.endproc

.proc One
        .a16
        .i16
        jsr Target
        cmp #NONE
        bne AddTarget
        rts
.endproc

.proc TheUser
        .a16
        .i16
        lda f:fb_cur
        ; fall through
.endproc

; Battler A to the targets fs_list.
.proc AddTarget
        .a16
        .i16
        pha
        lda f:fs_n
        tax
        pla
        A8
        sta f:fs_list, x
        A16
        INCL fs_n
        rts
.endproc

.proc AllOpponents
        .a16
        .i16
        lda f:fb_cur
        jsr Opponents
        bra AllPresent
.endproc

.proc AllAllies
        .a16
        .i16
        lda f:fb_cur
        jsr Allies
        ; fall through
.endproc

; Every present battler of the side to the targets (index order).
.proc AllPresent
        .a16
        .i16
        lda f:fb_base
        sta f:fc_k
        clc
        adc f:fb_span
        sta f:fc_end
@try:
        lda f:fc_k
        cmp f:fc_end
        bcs @done
        jsr Present
        bcc :+
        jsr AddTarget
:       INCL fc_k
        bra @try
@done:  rts
.endproc

; Skill fs_rec of fb_cur on fb_tgt: a switch is turned on; else the hit rate,
; then damage or recovery, then the states; nothing changed: no effect.
.proc ApplySkill
        .a16
        .i16
        lda f:fs_rec
        tax
        lda f:AssetBattleData + SK_KIND, x
        and #$00FF
        sta f:fs_kind
        cmp #SKILL_SWITCH
        bne :+
        lda f:AssetBattleData + SK_SWITCH, x
        CALL80 Events_SwitchOn
        rts
:       lda f:AssetBattleData + SK_HIT, x
        and #$00FF
        jsr Chance
        bcs :+
        lda f:fb_tgt
        sta f:fb_who
        lda #MSG_MISS
        jmp Say
:       lda #0
        sta f:fs_effect
        lda f:fs_kind
        cmp #SKILL_STATES
        bcc @far7
        jmp @states
@far7:
        jsr SkillAmount
        pha
        lda f:fs_rec
        tax
        lda f:AssetBattleData + SK_VARIANCE, x
        and #$00FF
        tax
        pla
        jsr Vary
        sta f:fa_dmg
        lda f:fs_rec
        tax
        lda f:AssetBattleData + SK_STAT, x
        and #$00FF
        sta f:fr_stat
        lda f:fs_kind
        cmp #SKILL_RECOVERY
        beq @recover
        jsr Defended
        lda f:fa_dmg
        cmp #MAX_DAMAGE + 1
        bcc :+
        lda #MAX_DAMAGE
:       sta f:fa_dmg
        lda f:fr_stat
        bne @mp
        lda f:fa_dmg
        beq @states
        jsr Damage
        bra @effect
@mp:    lda f:fb_tgt                    ; MP damage: at most the MP it has
        asl a
        tax
        lda f:fb_mp, x
        cmp f:fa_dmg
        bcs :+
        sta f:fa_dmg
:       lda f:fa_dmg
        beq @states
        lda f:fb_mp, x
        sec
        sbc f:fa_dmg
        sta f:fb_mp, x
        lda f:fa_dmg
        sta f:fb_value
        lda #0
        sta f:fb_value + 2
        lda f:fa_dmg
        tax
        lda f:fb_tgt
        jsr Battle_Number
        lda f:fb_tgt
        sta f:fb_who
        lda #MSG_MP_DAMAGE
        jsr Say
        bra @effect
@recover:
        lda f:fa_dmg
        jsr Restore
        bcc @states
@effect:
        lda #1
        sta f:fs_effect
@states:
        lda f:fb_tgt
        jsr Present
        bcc @done
        jsr ChangeStates
        bcc @done
        lda #1
        sta f:fs_effect
@done:  lda f:fs_effect
        bne :+
        lda f:fb_tgt
        sta f:fb_who
        lda #MSG_NO_EFFECT
        jmp Say
:       rts
.endproc

; The amount of damage or recovery skill fs_rec (fs_kind) of fb_cur on fb_tgt:
; power + Attack × AI / 20 + Mind × MI / 40, for damage less the target's
; Defense × AI / 40 + Mind × MI / 80; within 0-9999.
.proc SkillAmount
        .a16
        .i16
        lda f:fs_rec
        tax
        lda f:AssetBattleData + SK_POWER, x
        sta f:fs_amount
        lda f:fb_cur
        sta f:fa_t
        ldx #PARAM_ATTACK
        ldy #SK_ATTACK
        lda #20
        jsr Term
        clc
        adc f:fs_amount
        sta f:fs_amount
        ldx #PARAM_MIND
        ldy #SK_MIND
        lda #40
        jsr Term
        clc
        adc f:fs_amount
        sta f:fs_amount
        lda f:fs_kind
        bne @clamp                      ; recovery
        lda f:fb_tgt
        sta f:fa_t
        ldx #PARAM_DEFENSE
        ldy #SK_ATTACK
        lda #40
        jsr Term
        eor #$FFFF
        sec
        adc f:fs_amount
        sta f:fs_amount
        ldx #PARAM_MIND
        ldy #SK_MIND
        lda #80
        jsr Term
        eor #$FFFF
        sec
        adc f:fs_amount
        sta f:fs_amount
@clamp: lda f:fs_amount
        bpl :+
        lda #0
:       cmp #MAX_DAMAGE + 1
        bcc :+
        lda #MAX_DAMAGE
:       rts
.endproc

; Value X of battler fa_t × the influence at field Y of skill fs_rec / A.
.proc Term
        .a16
        .i16
        pha
        phy
        lda f:fa_t
        jsr Value
        sta f:fb_t
        pla
        clc
        adc f:fs_rec
        tax
        lda f:AssetBattleData, x
        and #$00FF
        tax
        lda f:fb_t
        ply
        jmp MulDiv
.endproc

; Skill fs_rec adds its states to fb_tgt (those it does not have, id order) and
; removes its states (those it has): the states' messages. Carry set if any
; changed.
.proc ChangeStates
        .a16
        .i16
        lda f:fs_rec
        tax
        lda f:AssetBattleData + SK_ADD, x
        sta f:fs_add
        lda f:AssetBattleData + SK_ADD + 2, x
        sta f:fs_add + 2
        lda f:AssetBattleData + SK_REMOVE, x
        sta f:fs_remove
        lda f:AssetBattleData + SK_REMOVE + 2, x
        sta f:fs_remove + 2
        ; fall through
.endproc

; fb_tgt gets the states of fs_add and loses those of fs_remove (id order), with
; their messages. Z clear if a state changed.
.proc ApplyStates
        .a16
        .i16
        lda #0                          ; on the stack: non-zero once a state changed
        pha
        lda #0
        sta f:fs_id
@add:
        lda f:fs_add
        ora f:fs_add + 2
        beq @remove
        INCL fs_id
        lda f:fs_add + 2
        lsr a
        sta f:fs_add + 2
        lda f:fs_add
        ror a
        sta f:fs_add
        bcc @add
        lda f:fb_tgt
        jsr AddState
        bcc @add
        pla
        lda #1
        pha
        lda f:fb_tgt
        sta f:fb_who
        lda f:fs_id
        jsr StateRecord
        lda f:fb_tgt
        cmp #FIRST_ENEMY
        bcs :+
        lda f:AssetBattleData + STS_ACTOR_MSG, x
        bra :++
:       lda f:AssetBattleData + STS_ENEMY_MSG, x
:       jsr SayText
        bra @add
@remove:
        lda #0
        sta f:fs_id
@next:
        lda f:fs_remove
        ora f:fs_remove + 2
        beq @done
        INCL fs_id
        lda f:fs_remove + 2
        lsr a
        sta f:fs_remove + 2
        lda f:fs_remove
        ror a
        sta f:fs_remove
        bcc @next
        lda f:fb_tgt
        jsr HasState
        bcc @next
        pla
        lda #1
        pha
        jsr LoseState
        bra @next
@done:  pla
        cmp #1
        rts
.endproc

; fb_cur uses item fb_arg: medicine restores HP and MP (amount + percent of the
; maximum) on the chosen ally or on all; it is used up. Not medicine or none
; left: no effect.
.proc DoItem
        .a16
        .i16
        lda f:fb_cur
        asl a
        tax
        lda f:fb_arg, x
        sta f:fb_item
        lda #MSG_ITEM
        jsr Say
        lda f:fb_item
        tax
        lda f:game_items, x
        and #$00FF
        beq @none
        lda f:fb_item
        CALL80 Party_ItemRecord
        ldy #ITEM_KIND
        lda [pt_rec], y
        and #$00FF
        cmp #ITEMKIND_MEDICINE
        beq :+
@none:  lda f:fb_cur
        sta f:fb_who
        lda #MSG_NO_EFFECT
        jmp Say
:       ldy #ITEM_HP
        lda [pt_rec], y
        sta f:fi_hp
        ldy #ITEM_MP
        lda [pt_rec], y
        sta f:fi_mp
        ldy #ITEM_HP_PERCENT
        lda [pt_rec], y
        and #$00FF
        sta f:fi_hpp
        ldy #ITEM_MP_PERCENT
        lda [pt_rec], y
        and #$00FF
        sta f:fi_mpp
        ldy #ITEM_ANIM
        lda [pt_rec], y
        and #$00FF
        sta f:fi_anim
        ldy #ITEM_FLAGS
        lda [pt_rec], y
        and #ITEMFLAG_ALL
        pha
        lda f:fb_item                   ; used up
        tax
        A8
        lda f:game_items, x
        dec a
        sta f:game_items, x
        A16
        lda #0
        sta f:fs_n
        lda f:fb_cur
        jsr Allies
        pla
        beq @one
        jsr AllPresent
        bra @use
@one:   jsr Target
        cmp #NONE
        beq @use
        jsr AddTarget
@use:
        lda f:fi_anim                   ; its animation on the targets
        jsr PlayOn
        lda #0
        sta f:fs_k
@target:
        lda f:fs_k
        cmp f:fs_n
        bcc @far6
        jmp @done
@far6:
        tax
        lda f:fs_list, x
        and #$00FF
        sta f:fb_tgt
        lda #0                          ; HP: amount + Max HP × percent / 100
        sta f:fr_stat
        lda f:fb_tgt
        asl a
        tax
        lda f:fb_maxhp, x
        pha
        lda f:fi_hpp
        tax
        pla
        ldy #100
        jsr MulDiv
        clc
        adc f:fi_hp
        jsr Restore
        lda #0
        rol a
        sta f:fs_effect
        lda #1                          ; MP likewise
        sta f:fr_stat
        lda f:fb_tgt
        asl a
        tax
        lda f:fb_maxmp, x
        pha
        lda f:fi_mpp
        tax
        pla
        ldy #100
        jsr MulDiv
        clc
        adc f:fi_mp
        jsr Restore
        bcs @next
        lda f:fs_effect
        bne @next
        lda f:fb_tgt
        sta f:fb_who
        lda #MSG_NO_EFFECT
        jsr Say
@next:  INCL fs_k
        jmp @target
@done:  rts
.endproc

; --- battle events -------------------------------------------------------------------

; At the start of a turn: every page of the troop's battle events whose conditions
; hold runs its commands, in page order; after each the end of the battle is
; checked (Battle_Snapshot follows).
.proc Pages
        .a16
        .i16
        lda f:fp_base
        bne :+
        rts
:       tax
        lda f:AssetBattleData + TP_COUNT, x
        sta f:fp_count
        lda #0
        sta f:fp_page
@page:
        lda f:fp_page
        cmp f:fp_count
        bcc :+
        rts
:       asl a                           ; record: base + TP_PAGES + page × 12
        asl a
        sta f:fp_t
        asl a
        clc
        adc f:fp_t
        adc f:fp_base
        adc #TP_PAGES
        sta f:fp_rec
        jsr PageHolds
        bcc @next
        jsr RunPage
        lda f:fb_outcome
        bne :+
        jsr CheckEnd
:       jsr Battle_Snapshot
        lda f:fb_outcome
        beq @next
        rts
@next:  INCL fp_page
        bra @page
.endproc

; Carry set if the conditions of page fp_rec hold: turn A (or every B turns
; after it), the enemy present with at most the HP percent, the switch on.
.proc PageHolds
        .a16
        .i16
        lda f:fp_rec
        tax
        lda f:AssetBattleData + TP_FLAGS, x
        and #$00FF
        sta f:fp_flags
        and #TPF_TURN
        beq @hp
        lda f:fb_turn                   ; turn = A, or B > 0, turn > A and (turn - A) mod B = 0
        cmp f:AssetBattleData + TP_TURN_A, x
        beq @hp
        bcc @no
        lda f:AssetBattleData + TP_TURN_B, x
        beq @no
        pha
        lda f:fb_turn
        sec
        sbc f:AssetBattleData + TP_TURN_A, x
        plx
        jsr Divide
        txa
        bne @no
@hp:
        lda f:fp_flags
        and #TPF_HP
        beq @switch
        lda f:fp_rec
        tax
        lda f:AssetBattleData + TP_ENEMY, x
        and #$00FF
        jsr Present
        bcc @no
        pha
        lda f:fp_rec
        tax
        lda f:AssetBattleData + TP_HP, x
        tax
        pla
        jsr HpAtMost
        bcc @no
@switch:
        lda f:fp_flags
        and #TPF_SWITCH
        beq @yes
        lda f:fp_rec
        tax
        lda f:AssetBattleData + TP_SWITCH, x
        pha
        and #7
        asl a
        tay
        pla
        lsr a
        lsr a
        lsr a
        tax
        lda f:game_switches, x
        tyx
        and f:Bits, x
        and #$00FF
        beq @no
@yes:   sec
        rts
@no:    clc
        rts
.endproc

; Carry set if battler A has at most X percent of its Max HP (HP × 100 <= Max HP × X).
.proc HpAtMost
        .a16
        .i16
        asl a
        sta f:fh_b
        phx
        tax
        lda f:fb_maxhp, x
        sta f:fm_a
        lda #0
        sta f:fm_a + 2
        pla
        jsr MulWord
        lda f:fm_a
        sta f:fh_t
        lda f:fm_a + 2
        sta f:fh_t + 2
        lda f:fh_b
        tax
        lda f:fb_hp, x
        sta f:fm_a
        lda #0
        sta f:fm_a + 2
        lda #100
        jsr MulWord
        lda f:fm_a + 2
        cmp f:fh_t + 2
        bcc @yes
        bne @no
        lda f:fm_a
        cmp f:fh_t
        beq @yes
        bcc @yes
@no:    clc
        rts
@yes:   sec
        rts
.endproc

; The commands of page fp_rec on a new message page, until their end or the end
; of the battle.
.proc RunPage
        .a16
        .i16
        jsr NewPage
        lda f:fp_rec
        tax
        lda f:AssetBattleData + TP_SCRIPT, x
        clc
        adc f:fp_base
        sta f:fp_pc
@next:
        lda f:fb_outcome
        bne @done
        CALL80 Menu_Yield
        jsr PageByte
        beq @done
        asl a
        tax
        jsr (Ops - 2, x)
        bra @next
@done:  rts
Ops:    .addr PageText, PageSwitch, PageVariable, PageHp, PageState, PageEnd
.endproc

; A = the next command byte (Z set for 0).
.proc PageByte
        .a16
        .i16
        lda f:fp_pc
        tax
        inc a
        sta f:fp_pc
        lda f:AssetBattleData, x
        and #$00FF
        rts
.endproc

; A = the next command word.
.proc PageWord
        .a16
        .i16
        lda f:fp_pc
        tax
        inc a
        inc a
        sta f:fp_pc
        lda f:AssetBattleData, x
        rts
.endproc

; A message: its lines on a new page, each page until A is pressed.
.proc PageText
        .a16
        .i16
        jsr NewPage
@line:
        lda #0
        sta f:fp_k
@char:
        jsr PageByte
        cmp #$0A
        beq @show
        cmp #$0C
        beq @show
        cmp #0
        beq @show
        pha
        lda f:fp_k
        tax
        pla
        cpx #TEXT_SIZE - 1
        bcs @char                       ; (longer lines are cut)
        A8
        sta f:fb_text, x
        A16
        INCL fp_k
        bra @char
@show:
        pha                             ; the code that ended the line
        lda f:fp_k
        tax
        A8
        lda #0
        sta f:fb_text, x
        A16
        jsr Battle_Said
        A8
        lda #^fb_text
        sta core_arg_bank
        A16
        ldx #.loword(fb_text)
        lda f:fb_line
        jsr Battle_Line
        INCL fb_line
        pla
        cmp #$0A
        beq @line
        pha
        jsr WaitKey
        pla
        cmp #0
        beq @done
        jsr NewPage
        bra @line
@done:  rts
.endproc

; id16, value8 (0 on, 1 off, 2 toggle).
.proc PageSwitch
        .a16
        .i16
        jsr PageWord
        sta f:fp_t
        jsr PageByte
        sta f:fp_op
        lda f:fp_t
        and #7
        asl a
        tax
        lda f:Bits, x
        sta f:fp_amount
        lda f:fp_t
        lsr a
        lsr a
        lsr a
        tax
        lda f:fp_op
        beq @on
        cmp #1
        beq @off
        A8                              ; toggle
        lda f:game_switches, x
        eor f:fp_amount
        bra @store
@on:    A8
        lda f:game_switches, x
        ora f:fp_amount
        bra @store
@off:   A8
        lda f:fp_amount
        eor #$FF
        and f:game_switches, x
@store: sta f:game_switches, x
        A16
        lda #1
        sta a:ev_refresh
        rts
.endproc

; id16, operation8 (set, add, subtract), kind8 (number, variable, random),
; value16, max16. Random: value + a number below max - value + 1.
.proc PageVariable
        .a16
        .i16
        jsr PageWord
        asl a
        sta f:fp_t
        jsr PageByte
        sta f:fp_op
        jsr PageByte
        sta f:fp_kind
        jsr PageWord
        sta f:fp_amount
        jsr PageWord
        sta f:fp_t + 2
        lda f:fp_kind
        beq @have
        cmp #1
        bne @random
        lda f:fp_amount
        asl a
        tax
        lda f:game_vars, x
        sta f:fp_amount
        bra @have
@random:
        lda f:fp_t + 2
        sec
        sbc f:fp_amount
        inc a
        jsr Below
        clc
        adc f:fp_amount
        sta f:fp_amount
@have:
        lda f:fp_t
        tax
        lda f:fp_op
        beq @set
        cmp #1
        beq @add
        lda f:game_vars, x
        sec
        sbc f:fp_amount
        bra @store
@add:   lda f:game_vars, x
        clc
        adc f:fp_amount
        bra @store
@set:   lda f:fp_amount
@store: sta f:game_vars, x
        lda #1
        sta a:ev_refresh
        rts
.endproc

; battler8, operation8 (add, remove), amount16: each present target recovers
; (Restore) or takes damage (Damage), with the number and the message.
.proc PageHp
        .a16
        .i16
        jsr PageByte
        sta f:fp_b
        jsr PageByte
        sta f:fp_op
        jsr PageWord
        sta f:fp_amount
        jsr Targets
@target:
        jsr NextTarget
        bcc @done
        sta f:fb_tgt
        sta f:fb_user
        lda f:fp_op
        bne @remove
        lda #0
        sta f:fr_stat
        lda f:fp_amount
        jsr Restore
        bra @target
@remove:
        lda f:fp_amount
        jsr Damage
        bra @target
@done:  rts
.endproc

; battler8, operation8 (add, remove), state8: on each present target, with the
; state's message.
.proc PageState
        .a16
        .i16
        jsr PageByte
        sta f:fp_b
        jsr PageByte
        sta f:fp_op
        jsr PageByte
        sta f:fp_amount
        jsr Targets
@target:
        jsr NextTarget
        bcc @done
        sta f:fb_tgt
        sta f:fb_user
        lda #0
        sta f:fs_add
        sta f:fs_add + 2
        sta f:fs_remove
        sta f:fs_remove + 2
        ldx #.loword(fs_add)
        lda f:fp_op
        beq :+
        ldx #.loword(fs_remove)
:       lda f:fp_amount
        jsr SetBit
        jsr ApplyStates
        bra @target
@done:  rts
.endproc

; The battle ends at once (like an escape: no rewards).
.proc PageEnd
        .a16
        .i16
        lda #FIGHT_ESCAPED
        sta f:fb_outcome
        rts
.endproc

; The battlers of the command's battler byte fp_b: fp_k .. fp_end - 1.
.proc Targets
        .a16
        .i16
        lda f:fp_b
        cmp #TE_PARTY
        bne :+
        lda #0
        sta f:fp_k
        lda f:fb_party
        bra @end
:       cmp #TE_ENEMIES
        bne :+
        lda #FIRST_ENEMY
        sta f:fp_k
        clc
        adc f:fb_enemies
        bra @end
:       sta f:fp_k
        inc a
@end:   sta f:fp_end
        rts
.endproc

; The next present target: carry set and A = it; carry clear at the end. (A
; member beyond the party is not there: Present.)
.proc NextTarget
        .a16
        .i16
@try:
        lda f:fp_k
        cmp f:fp_end
        bcc :+
        clc                             ; (the end)
        rts
:       inc a
        sta f:fp_k
        dec a
        jsr Present
        bcc @try
        rts
.endproc

; --- the end of a turn and of the battle ------------------------------------------------

; Every present battler (members, then enemies), each of its states in id order:
; the HP change (damage leaves at least 1 HP), the turn count + 1 and, after the
; state's recovery turns, its chance to wear off.
.proc EndOfTurn
        .a16
        .i16
        jsr NewPage
        lda #0
        sta f:fb_i
@battler:
        lda f:fb_i
        cmp #NB
        bcc :+
        rts
:       jsr Present
        bcs :+
        jmp @next
:       sta f:fb_tgt
        sta f:fb_user
        jsr FirstState
@state:
        CALL80 Menu_Yield
        jsr NextState
        bcs :+
        jmp @next
:       lda f:AssetBattleData + STS_HP_TURN, x
        and #$00FF
        beq @turns
        cmp #$80
        bcs @loss
        jsr PerTurn                     ; recovery
        pha
        lda #0
        sta f:fr_stat
        pla
        jsr Restore
        bra @turns
@loss:  eor #$00FF
        inc a
        jsr PerTurn
        sta f:fa_dmg
        lda f:fb_tgt                    ; at most HP - 1
        asl a
        tax
        lda f:fb_hp, x
        dec a
        cmp f:fa_dmg
        bcs :+
        sta f:fa_dmg
:       lda f:fa_dmg
        beq @turns
        lda f:fb_hp, x
        sec
        sbc f:fa_dmg
        sta f:fb_hp, x
        lda f:fa_dmg
        sta f:fb_value
        lda #0
        sta f:fb_value + 2
        lda f:fa_dmg
        tax
        lda f:fb_tgt
        jsr Battle_Number
        lda f:fb_tgt
        sta f:fb_who
        lda #MSG_DAMAGE
        jsr Say
@turns:
        lda f:fb_tgt
        jsr TurnSlot
        A8
        lda f:fb_turns, x
        inc a
        bne :+
        dec a                           ; (at most 255)
:       sta f:fb_turns, x
        A16
        and #$00FF
        sta f:fa_t
        lda f:fs_id
        jsr StateRecord
        lda f:AssetBattleData + STS_TURNS, x
        and #$00FF
        bne @far5
        jmp @state
@far5:
        cmp f:fa_t
        beq :+
        bcc @far4
        jmp @state
@far4:
:       lda f:AssetBattleData + STS_CHANCE, x
        and #$00FF
        jsr Chance
        bcs @far3
        jmp @state
@far3:
        jsr LoseState
        jmp @state
@next:  INCL fb_i
        jmp @battler
.endproc

; A = percent -> A = Max HP of fb_tgt × A / 100, at least 1.
.proc PerTurn
        .a16
        .i16
        pha
        lda f:fb_tgt
        asl a
        tax
        lda f:fb_maxhp, x
        plx
        ldy #100
        jsr MulDiv
        bne :+
        lda #1
:       rts
.endproc

; Victory: the EXP and gold of the defeated enemies (not those that ran away),
; their drops by chance (troop order), the members' state back, then EXP for
; every member still standing with its level-ups and new skills. Defeat: its
; message. Every outcome: the members' state back.
.proc Finish
        .a16
        .i16
        jsr NewPage
        lda f:fb_outcome
        cmp #FIGHT_VICTORY
        beq @victory
        cmp #FIGHT_DEFEAT
        bne :+
        lda #MSG_DEFEAT
        jsr Say
:       jmp CopyBack
@victory:
        lda AssetBattle + BATTLE_VICTORY
        cmp #SOUND_NONE
        beq :+
        CALL80 Sound_PlaySong
:       lda #MSG_VICTORY
        jsr Say
        lda #0
        sta f:fb_exp
        sta f:fb_exp + 2
        sta f:fb_gold
        sta f:fb_gold + 2
        lda #FIRST_ENEMY
        sta f:fb_i
@sum:
        jsr Defeated
        bcs @rewards
        bvc @nextsum
        lda f:AssetBattleData + EN_EXP, x
        clc
        adc f:fb_exp
        sta f:fb_exp
        lda f:AssetBattleData + EN_EXP + 2, x
        adc f:fb_exp + 2
        sta f:fb_exp + 2
        lda f:AssetBattleData + EN_GOLD, x
        clc
        adc f:fb_gold
        sta f:fb_gold
        lda f:AssetBattleData + EN_GOLD + 2, x
        adc f:fb_gold + 2
        sta f:fb_gold + 2
@nextsum:
        INCL fb_i
        bra @sum
@rewards:
        lda f:fb_exp
        ora f:fb_exp + 2
        beq @gold
        lda f:fb_exp
        sta f:fb_value
        lda f:fb_exp + 2
        sta f:fb_value + 2
        lda #MSG_EXP
        jsr Say
@gold:  lda f:fb_gold
        ora f:fb_gold + 2
        beq @drops
        lda f:fb_gold
        sta pt_amount
        sta f:fb_value
        lda f:fb_gold + 2
        sta pt_amount + 2
        sta f:fb_value + 2
        lda #0
        CALL80 Party_Gold
        lda #MSG_GOLD
        jsr Say
@drops: lda #FIRST_ENEMY
        sta f:fb_i
@drop:
        jsr Defeated
        bcs @back
        bvc @nextdrop
        lda f:AssetBattleData + EN_DROP, x
        and #$00FF
        beq @nextdrop
        sta f:fb_item
        lda f:AssetBattleData + EN_DROP_CHANCE, x
        and #$00FF
        jsr Chance
        bcc @nextdrop
        lda #1
        sta pt_amount
        stz pt_amount + 2
        lda f:fb_item
        tax
        lda #0
        CALL80 Party_Items
        lda #MSG_DROP
        jsr Say
@nextdrop:
        INCL fb_i
        bra @drop
@back:  jsr CopyBack
        lda #0
        sta f:fb_i
@member:
        lda f:fb_i
        cmp f:fb_party
        bcc :+
        rts
:       asl a
        tax
        lda f:fb_hp, x
        bne @far2
        jmp @nextmember
@far2:
        lda f:fb_exp
        ora f:fb_exp + 2
        bne @far1
        jmp @nextmember
@far1:
        lda f:fb_id, x
        CALL80 Party_ActorOffset
        tax
        lda f:game_actors + ACT_LEVEL, x
        sta f:fb_level
        lda f:fb_exp
        sta pt_amount
        lda f:fb_exp + 2
        sta pt_amount + 2
        lda f:fb_i
        asl a
        tax
        lda f:fb_id, x
        ldx #0
        CALL80 Party_ChangeExp
        lda f:fb_i
        asl a
        tax
        lda f:fb_id, x
        CALL80 Party_ActorOffset
        tax
        lda f:game_actors + ACT_LEVEL, x
        cmp f:fb_level
        beq @nextmember
        bcc @nextmember
        sta f:fb_value                  ; level up
        tay
        lda #0
        sta f:fb_value + 2
        lda f:fb_i
        sta f:fb_user
        phy
        lda #MSG_LEVEL_UP
        jsr Say
        ply
        lda f:fb_level
        tax
        lda f:fb_i
        asl a
        phx
        tax
        lda f:fb_id, x
        plx
        CALL80 Party_Learn
        lda #0
        sta f:fb_nlearn
@learn:
        lda f:fb_nlearn
        cmp f:pt_learned_n
        bcs @nextmember
        tax
        lda f:pt_learned, x
        and #$00FF
        sta f:fb_skill
        lda #MSG_LEARN
        jsr Say
        INCL fb_nlearn
        bra @learn
@nextmember:
        INCL fb_i
        jmp @member
.endproc

; Enemy fb_i of the troop: carry set past the last one; else overflow set if it
; was defeated (down; X = its record).
.proc Defeated
        .a16
        .i16
        lda f:fb_i
        sec
        sbc #FIRST_ENEMY
        cmp f:fb_enemies
        bcc :+
        rts
:       lda f:fb_i
        asl a
        tax
        lda f:fb_hp, x
        bne @no
        lda f:fb_rec, x
        tax
        sep #$40                        ; V
        clc
        rts
@no:    clv
        clc
        rts
.endproc

; The members' HP (at least 1), MP and states (without those that end after the
; battle) back to game_actors.
.proc CopyBack
        .a16
        .i16
        lda #0
        sta f:fb_i
@member:
        lda f:fb_i
        cmp f:fb_party
        bcc :+
        rts
:       asl a
        tax
        lda f:fb_id, x
        CALL80 Party_ActorOffset
        sta f:fb_j
        lda f:fb_i
        asl a
        tax
        lda f:fb_hp, x
        bne :+
        lda #1
:       pha
        lda f:fb_mp, x
        pha
        lda f:fb_i
        asl a
        asl a
        tax
        lda f:fb_after
        eor #$FFFF
        and f:fb_states, x
        pha
        lda f:fb_after + 2
        eor #$FFFF
        and f:fb_states + 2, x
        pha
        lda f:fb_j
        tax
        pla
        sta f:game_actors + ACT_STATES + 2, x
        pla
        sta f:game_actors + ACT_STATES, x
        pla
        sta f:game_actors + ACT_MP, x
        pla
        sta f:game_actors + ACT_HP, x
        INCL fb_i
        bra @member
.endproc
