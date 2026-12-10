; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Event VM and scheduler. Bytecode and blob layout:
; editor/RetroForge.Compiler/Events/Bytecode.cs.
;
; - 12 VM contexts of 256 bytes at $1000 (segment VMCTX). A context switch is
;   one TCD: while a script runs, D points to its context, so the program
;   counter and scratch values are direct page accesses. Engine variables on
;   the core direct page are then reached with absolute addressing (a:name),
;   and other modules are called with D = $0000 again (CALL_CORE).
; - Context 0 is the interpreter: action, touch and autorun events run there,
;   one at a time, and the player waits meanwhile. Contexts 1-11 run the
;   pages with the trigger "parallel"; they restart when their commands end.
; - Each frame: refresh the active pages if switches, variables or self
;   switches changed, start an autorun event, run the interpreter, run the
;   parallel contexts. A context runs until it waits (text, wait, fade, map
;   change) or has used up its budget of VM_BUDGET units (16 master clocks
;   each): after each instruction its cost from AssetVmCost
;   is subtracted; multiplication, division and random numbers charge extra.
; - Arithmetic is done in software, so the logic layer stays CPU-neutral.
; - Move routes are handed to chars.s; the context can wait for its route
;   ("wait" flag) or for all routes ("wait for moves").

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "party.inc"

.export Events_Init, Events_Load, Events_Update, Events_Busy
.export Events_Action, Events_Blocking, Events_Arrived, Events_SwitchOn
.export game_switches, game_vars, game_self, Random
.export ev_count, ev_x, ev_y, ev_page, ev_flags, vm_ctx, ev_refresh
.exportzp ev_blob

.importzp map_info, map_index, pl_x, pl_y, pl_facing, mt_mx, mt_my
.importzp req_map, req_x, req_y, req_facing, text_state, text_choice
.import Text_Show, Text_Choices, text_position, text_face
.import Sound_PlaySong, Sound_FadeSong, Sound_PlaySfx
.import shadow_inidisp
.import Chars_PageChanged, Chars_SetRoute, Chars_RouteActive, Chars_AnyRoute, Chars_FacePlayer
.import Chars_SpeedQuarters
.importzp pl_speed
.import Party_Gold, Party_Items, Party_Join, Party_Leave, Party_InParty
.import Party_ChangeExp, Party_ChangeLevel, Party_ChangeHp, Party_ChangeMp, Party_Recover
.import Party_Equip, Party_SetName, Party_ChangeState, Party_HasState, Party_ChangeSkill, Party_KnowsSkill
.import req_shop, req_shop_bank, req_save, req_title
.importzp ch_route_bank
.import Effects_Tint: far, Effects_Flash: far, Effects_Shake: far, Effects_Mosaic: far, fx_arg: far
.import Transition_Start: far, Weather_Set: far

MAX_EVENTS      = 64
CTX_COUNT       = 12
CTX_SIZE        = 256
VM_BUDGET       = 1024                  ; units of 16 master clocks per context and frame

; context layout (direct page offsets while the context runs)
CTX_PC          = $00                   ; 3 bytes: next instruction
CTX_BLOB        = $03                   ; 3 bytes: event blob of the map the script came from
CTX_STATE       = $06
CTX_WAIT        = $08                   ; frames left
CTX_EVENT       = $0A                   ; event index × 2, $FFFF = none
CTX_SCRIPT      = $0C                   ; blob offset of the commands (parallel restart)
CTX_BUDGET      = $0E
CTX_FADE_TOTAL  = $10
CTX_FADE_OUT    = $12
CTX_T0          = $14                   ; scratch
CTX_T1          = $16
CTX_T2          = $18
CTX_OP          = $1A                   ; opcode of the running instruction (cost table index)
CTX_M0          = $20                   ; math scratch
CTX_M1          = $22
CTX_M2          = $24
CTX_M3          = $26

ST_FREE         = 0
ST_RUN          = 2
ST_WAIT         = 4
ST_TEXT         = 6
ST_CHOICE       = 8
ST_MAP          = 10
ST_FADE         = 12
ST_MOVE         = 14                    ; wait for the route of CTX_T0
ST_MOVES        = 16                    ; wait for all routes
ST_SHOP         = 18                    ; wait until the shop is left
ST_SAVE         = 20                    ; wait until the save screen is left
ST_BATTLE       = 22                    ; wait until the battle is over
BATTLE_BRANCHES = 2                     ; OpBattle flags (FREQ_BRANCHES)
CHAR_PLAYER     = MAX_EVENTS * 2        ; the player in chars.s route arrays
MOVE_WAIT       = 4
CHOICE_TARGETS  = 4                     ; opcode, count, cancel, position

EVF_ERASED      = 1

; blob layout (EventLayout)
EV_HEADER       = 2
EV_SIZE         = 8
EV_X            = 0
EV_Y            = 1
EV_PAGES        = 2
EV_SELF         = 4
EV_FIRST_PAGE   = 6
PG_SIZE         = 20
PG_FLAGS        = 0
PG_SELF         = 1
PG_SWITCH       = 2
PG_SWITCH2      = 4
PG_VARIABLE     = 6
PG_VAR_MIN      = 8
PG_TRIGGER      = 12
PG_PRIORITY     = 13
PG_SCRIPT       = 16
FLAG_SWITCH     = 1
FLAG_SWITCH2    = 2
FLAG_VARIABLE   = 4
FLAG_SELF       = 8
TRIGGER_ACTION  = 0
TRIGGER_TOUCH   = 1
TRIGGER_AUTORUN = 2
TRIGGER_PARALLEL = 3
PRIORITY_SAME   = 1

; Call routine with D = $0000 and return to the context's D.
.macro CALL_CORE routine
        phd
        pea $0000
        pld
        jsr routine
        pld
.endmacro

; Charge the extra cost at AssetVmCost + offset (expensive variants). Clobbers A.
.macro VM_CHARGE offset
        lda CTX_BUDGET
        sec
        sbc AssetVmCost + offset
        sta CTX_BUDGET
.endmacro

; Advance the program counter by n bytes.
.macro ADVANCE n
        lda CTX_PC
        clc
        adc #n
        sta CTX_PC
.endmacro

.segment "ZEROPAGE"
ev_blob:        .res 3                  ; event blob of the loaded map
ev_tmp:         .res 2
ev_flags_tmp:   .res 2
ev_index:       .res 2
ev_tx:          .res 2                  ; cell being checked
ev_ty:          .res 2
ev_new:         .res 2                  ; page chosen by Refresh

.segment "BSS"
ev_count:       .res 2
ev_refresh:     .res 2                  ; non-zero: re-evaluate the pages
rng_state:      .res 2
ev_x:           .res MAX_EVENTS * 2
ev_y:           .res MAX_EVENTS * 2
ev_page:        .res MAX_EVENTS * 2     ; blob offset of the active page, $FFFF = none
ev_flags:       .res MAX_EVENTS * 2
ev_self:        .res MAX_EVENTS * 2     ; global self switch slot
ev_ctx:         .res MAX_EVENTS * 2     ; parallel context address, 0 = none

.segment "BSS7E" : far
game_switches:  .res 513 / 8 + 1        ; bit n = switch n (1-512)
game_vars:      .res 257 * 2            ; word n = variable n (1-256)
game_self:      .res 2048               ; bits 0-3 = self switches A-D of slot n

.segment "VMCTX"
vm_ctx:         .res CTX_COUNT * CTX_SIZE

.segment "RODATA"
BitMask:        .byte $01, $02, $04, $08, $10, $20, $40, $80
FacingDx:       .word 0, .loword(-1), 1, 0
FacingDy:       .word 1, 0, 0, .loword(-1)
OpTable:        .addr OpEnd, OpText, OpChoices, OpJump, OpJumpIfNot, OpWait, OpSwitch
                .addr OpVariable, OpSelfSwitch, OpTeleport, OpMove, OpWaitMoves, OpEventPosition
                .addr OpErase, OpFade, OpPlayMusic, OpFadeMusic, OpPlaySound
                .addr OpGold, OpItems, OpParty, OpExp, OpLevel, OpHp, OpMp, OpRecover, OpEquip, OpName
                .addr OpMenuAccess, OpShop, OpSaveMenu, OpSaveAccess, OpGameOver, OpToTitle
                .addr OpPlayerSpeed, OpState, OpSkills, OpBattle, OpTint, OpFlash, OpShake, OpMosaic
                .addr OpTransition, OpWeather, OpHud
OP_LIMIT        = * - OpTable
StateTable:     .addr FadeStep, Execute, WaitFrames, WaitText, WaitChoice, WaitMap, FadeStep
                .addr WaitRoute, WaitRoutes, WaitShop, WaitSave, WaitBattle ; (ST_FREE: FadeStep as before)

.segment "CODE"

; Reset the scheduler and seed the random numbers (once at reset). AXY16, D = 0.
.proc Events_Init
        .a16
        .i16
        stz ev_count
        stz ev_refresh
        lda #$ACE1
        sta rng_state
        ldx #0
:       stz vm_ctx + CTX_STATE, x
        txa
        clc
        adc #CTX_SIZE
        tax
        cpx #CTX_COUNT * CTX_SIZE
        bne :-
        rts
.endproc

; Set up the events of the map just loaded by Map_Load. Parallel contexts
; stop; the interpreter keeps running (a teleport may continue) but no longer
; belongs to an event. AXY16, D = 0.
.proc Events_Load
        .a16
        .i16
        ldy #MAPINFO_EVENTS
        lda (map_info), y
        sta ev_blob
        A8
        ldy #MAPINFO_EVENTS + 2
        lda (map_info), y
        sta ev_blob + 2
        A16
        lda #$FFFF
        sta vm_ctx + CTX_EVENT
        ldx #CTX_SIZE
:       stz vm_ctx + CTX_STATE, x
        txa
        clc
        adc #CTX_SIZE
        tax
        cpx #CTX_COUNT * CTX_SIZE
        bne :-

        lda [ev_blob]
        sta ev_count
        ldx #0                          ; event index × 2
@event:
        txa
        lsr a
        cmp ev_count
        bcs @done
        txa
        asl a
        asl a
        clc
        adc #EV_HEADER                  ; record = index × 8 + 2
        tay
        lda [ev_blob], y                ; x (low), y (high)
        pha
        and #$00FF
        sta ev_x, x
        pla
        xba
        and #$00FF
        sta ev_y, x
        iny
        iny
        iny
        iny
        lda [ev_blob], y                ; self slot
        sta ev_self, x
        stz ev_flags, x
        stz ev_ctx, x
        lda #$FFFF
        sta ev_page, x
        inx
        inx
        bra @event
@done:
        lda #1
        sta ev_refresh
        rts
.endproc

; One frame of the event system. AXY16, D = 0.
.proc Events_Update
        .a16
        .i16
        lda ev_refresh
        beq :+
        jsr Refresh
:       lda vm_ctx + CTX_STATE
        bne :+
        jsr StartAutorun
:       ldx #0
context:
        lda vm_ctx + CTX_STATE, x
        beq next_context
        phx
        phd
        txa
        clc
        adc #.loword(vm_ctx)
        tcd
        jsr Run
vm_run_done:                            ; (for the cost measurement in tests)
        pld
        plx
next_context:
        txa
        clc
        adc #CTX_SIZE
        tax
        cpx #CTX_COUNT * CTX_SIZE
        bne context
        lda ev_refresh                  ; let changed pages take effect this frame
        beq :+
        jsr Refresh
:       rts
.endproc

; Carry set while the interpreter runs (the player must wait). AXY16, D = 0.
.proc Events_Busy
        .a16
        .i16
        lda vm_ctx + CTX_STATE
        cmp #1
        rts
.endproc

; The player pressed A while standing still: start an action event on the
; player's cell (priority below/above) or in front of the player (priority
; same). Carry set if one started. AXY16, D = 0.
.proc Events_Action
        .a16
        .i16
        lda vm_ctx + CTX_STATE
        bne @none
        lda pl_x
        sta ev_tx
        lda pl_y
        sta ev_ty
        lda #0                          ; not "same"
        jsr FindTrigger
        bcs @start
        lda pl_facing
        asl a
        tax
        lda pl_x
        clc
        adc FacingDx, x
        sta ev_tx
        lda pl_y
        clc
        adc FacingDy, x
        sta ev_ty
        lda #1                          ; "same"
        jsr FindTrigger
        bcs @start
@none:
        clc
        rts
@start:
        phx
        jsr StartInterpreter
        plx
        jsr Chars_FacePlayer            ; the event turns to the player
        sec
        rts
.endproc

; Before the player steps onto (mt_mx, mt_my): carry set if an active event
; with priority "same" is there. If it has the trigger "touch" it starts.
; AXY16, D = 0.
.proc Events_Blocking
        .a16
        .i16
        lda mt_mx
        sta ev_tx
        lda mt_my
        sta ev_ty
        ldx #0
@event:
        txa
        lsr a
        cmp ev_count
        bcs @free
        jsr AtTarget
        bcc @next
        lda ev_page, x
        clc
        adc #PG_TRIGGER
        tay
        lda [ev_blob], y                ; trigger (low), priority (high)
        sta ev_tmp
        xba
        and #$00FF
        cmp #PRIORITY_SAME
        bne @next
        lda ev_tmp
        and #$00FF
        cmp #TRIGGER_TOUCH
        bne :+
        lda vm_ctx + CTX_STATE
        bne :+
        jsr StartInterpreter
:       sec
        rts
@next:
        inx
        inx
        bra @event
@free:
        clc
        rts
.endproc

; The player finished a step onto (pl_x, pl_y): start a touch event with
; priority below/above there. AXY16, D = 0.
.proc Events_Arrived
        .a16
        .i16
        lda vm_ctx + CTX_STATE
        bne :+
        lda pl_x
        sta ev_tx
        lda pl_y
        sta ev_ty
        lda #$0100                      ; touch, not "same"
        jsr FindTrigger
        bcc :+
        jsr StartInterpreter
:       rts
.endproc

; --- scheduler helpers (D = 0) ------------------------------------------------------

; Carry set if event X (× 2) is active, not erased and at (ev_tx, ev_ty).
.proc AtTarget
        .a16
        .i16
        lda ev_page, x
        cmp #$FFFF
        beq @no
        lda ev_flags, x
        and #EVF_ERASED
        bne @no
        lda ev_x, x
        cmp ev_tx
        bne @no
        lda ev_y, x
        cmp ev_ty
        bne @no
        sec
        rts
@no:
        clc
        rts
.endproc

; Find an event at (ev_tx, ev_ty) with the trigger in A's high byte (0 action,
; 1 touch) and, if A's low byte is 1, priority "same", else not "same".
; Out: carry set and X = event index × 2.
.proc FindTrigger
        .a16
        .i16
        sta ev_flags_tmp
        ldx #0
@event:
        txa
        lsr a
        cmp ev_count
        bcs @none
        jsr AtTarget
        bcc @next
        lda ev_page, x
        clc
        adc #PG_TRIGGER
        tay
        lda [ev_blob], y                ; trigger (low), priority (high)
        sta ev_tmp
        and #$00FF
        sta ev_index
        lda ev_flags_tmp
        xba
        and #$00FF
        cmp ev_index                    ; trigger
        bne @next
        lda ev_tmp
        xba
        and #$00FF
        cmp #PRIORITY_SAME
        beq @same
        lda ev_flags_tmp                ; event is not "same"
        and #$00FF
        bne @next
        bra @found
@same:
        lda ev_flags_tmp
        and #$00FF
        beq @next
@found:
        sec
        rts
@next:
        inx
        inx
        bra @event
@none:
        clc
        rts
.endproc

; Start the interpreter (context 0) on the active page of event X (× 2).
.proc StartInterpreter
        .a16
        .i16
        stx vm_ctx + CTX_EVENT
        lda ev_page, x
        clc
        adc #PG_SCRIPT
        tay
        lda [ev_blob], y
        ldx #0
        ; fall through
.endproc

; Start context X (offset from vm_ctx) at blob offset A of the current map.
.proc StartContext
        .a16
        .i16
        sta vm_ctx + CTX_SCRIPT, x
        clc
        adc ev_blob
        sta vm_ctx + CTX_PC, x
        lda ev_blob
        sta vm_ctx + CTX_BLOB, x
        A8
        lda ev_blob + 2
        sta vm_ctx + CTX_PC + 2, x
        sta vm_ctx + CTX_BLOB + 2, x
        A16
        lda #ST_RUN
        sta vm_ctx + CTX_STATE, x
        rts
.endproc

; Start the first active autorun event in the interpreter.
.proc StartAutorun
        .a16
        .i16
        ldx #0
@event:
        txa
        lsr a
        cmp ev_count
        bcs @done
        lda ev_page, x
        cmp #$FFFF
        beq @next
        lda ev_flags, x
        and #EVF_ERASED
        bne @next
        lda ev_page, x
        clc
        adc #PG_TRIGGER
        tay
        lda [ev_blob], y
        and #$00FF
        cmp #TRIGGER_AUTORUN
        bne @next
        jmp StartInterpreter
@next:
        inx
        inx
        bra @event
@done:
        rts
.endproc

; Re-evaluate the active page of every event; start and stop parallel contexts.
.proc Refresh
        .a16
        .i16
        stz ev_refresh
        ldx #0
@event:
        txa
        lsr a
        cmp ev_count
        bcc :+
        rts
:       stx ev_index
        lda #$FFFF
        sta ev_new
        lda ev_flags, x
        and #EVF_ERASED
        bne @chosen
        txa                             ; record = index × 8 + 2
        asl a
        asl a
        clc
        adc #EV_HEADER + EV_PAGES
        tay
        lda [ev_blob], y
        and #$00FF
        sta ev_flags_tmp                ; pages left to check
        iny
        iny
        iny
        iny                             ; + EV_FIRST_PAGE
        lda [ev_blob], y
        sta ev_tx                       ; first page
@page:                                  ; last page first
        lda ev_flags_tmp
        beq @chosen
        dec ev_flags_tmp
        lda ev_flags_tmp
        asl a
        asl a                           ; × 4
        sta ev_ty
        asl a
        asl a                           ; × 16
        clc
        adc ev_ty                       ; × 20
        clc
        adc ev_tx
        sta ev_ty                       ; page record
        jsr PageActive
        bcc @page
        lda ev_ty
        sta ev_new
@chosen:
        ldx ev_index
        lda ev_new
        cmp ev_page, x
        beq @next
        jsr ChangePage
@next:
        ldx ev_index
        inx
        inx
        bra @event
.endproc

; Event ev_index gets page ev_new (blob offset or $FFFF).
.proc ChangePage
        .a16
        .i16
        ldx ev_index
        lda ev_ctx, x                   ; stop the old parallel context
        beq :+
        tay
        lda #ST_FREE
        sta a:0 + CTX_STATE, y
        stz ev_ctx, x
:       lda ev_new
        sta ev_page, x
        jsr Chars_PageChanged
        lda ev_page, x
        cmp #$FFFF
        beq @done
        clc
        adc #PG_TRIGGER
        tay
        lda [ev_blob], y
        and #$00FF
        cmp #TRIGGER_PARALLEL
        bne @done
        ldy #CTX_SIZE                   ; free parallel context?
@find:
        lda vm_ctx + CTX_STATE, y
        beq @found
        tya
        clc
        adc #CTX_SIZE
        tay
        cpy #CTX_COUNT * CTX_SIZE
        bne @find
@done:
        rts                             ; none free: the page does not run
@found:
        tya
        clc
        adc #.loword(vm_ctx)
        sta ev_ctx, x
        txa
        sta vm_ctx + CTX_EVENT, y
        lda ev_new
        clc
        adc #PG_SCRIPT
        phy
        tay
        lda [ev_blob], y
        plx
        jmp StartContext
.endproc

; Carry set if the page at blob offset ev_ty (event ev_index) meets its conditions.
.proc PageActive
        .a16
        .i16
        ldy ev_ty
        lda [ev_blob], y                ; flags (low), self switch index (high)
        sta ev_tmp
        bit #FLAG_SWITCH
        beq @switch2
        iny
        iny
        lda [ev_blob], y
        jsr SwitchOn
        beq @no
@switch2:
        lda ev_tmp
        bit #FLAG_SWITCH2
        beq @variable
        lda ev_ty
        clc
        adc #PG_SWITCH2
        tay
        lda [ev_blob], y
        jsr SwitchOn
        beq @no
@variable:
        lda ev_tmp
        bit #FLAG_VARIABLE
        beq @self
        lda ev_ty
        clc
        adc #PG_VARIABLE
        tay
        lda [ev_blob], y
        asl a
        tax
        lda f:game_vars, x
        iny
        iny
        sec
        sbc [ev_blob], y                ; variable - minimum (signed)
        bvc :+
        eor #$8000                      ; overflow: the sign bit is inverted
:       bmi @no
@self:
        lda ev_tmp
        bit #FLAG_SELF
        beq @yes
        ldx ev_index
        lda ev_self, x
        tax
        lda ev_tmp
        xba
        and #$0007
        tay
        A8
        lda f:game_self, x
        and BitMask, y
        A16
        php
        ldx ev_index
        plp
        beq @no
@yes:
        ldx ev_index
        sec
        rts
@no:
        ldx ev_index
        clc
        rts
.endproc

; Z clear if switch A is on. Clobbers X, Y. Works with any D.
.proc SwitchOn
        .a16
        .i16
        pha
        and #$0007
        tay
        pla
        lsr a
        lsr a
        lsr a
        tax
        A8
        lda f:game_switches, x
        and BitMask, y
        A16
        rts
.endproc

; --- VM (D = context) ------------------------------------------------------------------

; Run the context until it waits or uses up its budget. AXY16.
.proc Run
        .a16
        .i16
        lda #VM_BUDGET
        sta CTX_BUDGET
        ldx CTX_STATE
        jmp (StateTable, x)
.endproc

; What a waiting context waits for (StateTable): yield while it lasts, then resume.
.proc WaitFrames
        .a16
        .i16
        dec CTX_WAIT
        beq :+
        rts
:       jmp Resume
.endproc

.proc WaitText
        .a16
        .i16
        lda a:text_state
        beq :+
        rts
:       jmp Resume
.endproc

.proc WaitChoice
        .a16
        .i16
        lda a:text_state
        beq :+
        rts
:       jmp ChoiceMade
.endproc

.proc WaitMap
        .a16
        .i16
        lda a:req_map
        cmp #$FFFF
        beq :+
        rts
:       jmp Resume
.endproc

.proc WaitRoute
        .a16
        .i16
        ldx CTX_T0
        jsr Chars_RouteActive
        bcc :+
        rts
:       jmp Resume
.endproc

.proc WaitRoutes
        .a16
        .i16
        jsr Chars_AnyRoute
        bcc :+
        rts
:       jmp Resume
.endproc

.proc WaitShop
        .a16
        .i16
        lda a:req_shop_bank
        beq :+
        rts
:       jmp Resume
.endproc

; After the battle: on after the instruction, or with branches at the target of
; the outcome (victory, defeat, escape).
.proc WaitBattle
        .a16
        .i16
        lda f:req_flags
        beq :+
        rts
:       lda #ST_RUN
        sta CTX_STATE
        ldy #2
        lda [CTX_PC], y
        and #BATTLE_BRANCHES
        bne @branch
        ADVANCE 3
        jmp Execute
@branch:
        lda f:fight_result
        dec a
        asl a
        clc
        adc #3
        tay
        lda [CTX_PC], y
        clc
        adc CTX_BLOB
        sta CTX_PC
        jmp Execute
.endproc

.proc WaitSave
        .a16
        .i16
        lda a:req_save
        beq :+
        rts
:       ; fall through
.endproc

.proc Resume
        .a16
        .i16
        lda #ST_RUN
        sta CTX_STATE
        ; fall through
.endproc

.proc Execute
        .a16
        .i16
        A8
        lda [CTX_PC]
        A16
        and #$00FF
        cmp #OP_LIMIT
        bcs BadOpcode
        tax
        stx CTX_OP
        jmp (OpTable, x)
.endproc

; Charge the instruction's cost; continue while the budget lasts.
.proc Next
        .a16
        .i16
        ldx CTX_OP
        lda CTX_BUDGET
        sec
        sbc AssetVmCost, x
        sta CTX_BUDGET
        bpl Execute
        ; fall through
.endproc

.proc Yield
        rts
.endproc

; An unknown opcode stops the context (corrupt data).
.proc BadOpcode
        .a16
        .i16
        stz CTX_STATE
        rts
.endproc

; --- opcodes: entered with D = context, CTX_PC at the opcode -------------------------

.proc OpEnd
        .a16
        .i16
        tdc
        cmp #.loword(vm_ctx)
        bne @parallel
        stz CTX_STATE                   ; interpreter: done
        lda #$FFFF
        sta CTX_EVENT
        rts
@parallel:                              ; parallel: restart next frame
        lda CTX_SCRIPT
        clc
        adc CTX_BLOB
        sta CTX_PC
        rts
.endproc

; position8, then the message ($00-terminated).
.proc OpText
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        and #$003F
        sta a:text_position
        lda [CTX_PC], y                 ; a face: its number follows
        bit #$0080
        beq @text
        and #$0040
        beq :+
        lda #$8000
:       pha
        iny
        lda [CTX_PC], y
        and #$00FF
        inc a
        ora 1, s
        sta a:text_face
        pla
        inc CTX_PC                      ; (the face)
@text:  A8
        lda CTX_PC + 2
        sta a:core_arg_bank
        A16
        ldx CTX_PC
        inx
        inx
        CALL_CORE Text_Show
        inc CTX_PC                      ; (the position)
        jsr SkipString
        lda #ST_TEXT
        sta CTX_STATE
        rts
.endproc

; CTX_PC += 1 + length of the $00-terminated string after the opcode.
.proc SkipString
        .a16
        .i16
        ldy #1
        A8
:       lda [CTX_PC], y
        iny
        cmp #0
        bne :-
        A16
        tya
        clc
        adc CTX_PC
        sta CTX_PC
        rts
.endproc

; count8, cancel8, position8, count × target16, the options' texts.
.proc OpChoices
        .a16
        .i16
        ldy #3
        lda [CTX_PC], y
        and #$00FF
        sta a:text_position
        ldy #1
        lda [CTX_PC], y                 ; count (low), cancel (high)
        sta CTX_T0
        and #$00FF
        asl a
        clc
        adc #CHOICE_TARGETS
        adc CTX_PC
        tax                             ; first option text
        A8
        lda CTX_PC + 2
        sta a:core_arg_bank
        A16
        lda CTX_T0
        xba
        and #$00FF
        tay                             ; cancel
        lda CTX_T0
        and #$00FF
        CALL_CORE Text_Choices
        lda #ST_CHOICE
        sta CTX_STATE
        rts
.endproc

; The window closed: jump to the target of the chosen option.
.proc ChoiceMade
        .a16
        .i16
        lda #ST_RUN
        sta CTX_STATE
        lda a:text_choice
        asl a
        clc
        adc #CHOICE_TARGETS
        tay
        lda [CTX_PC], y
        clc
        adc CTX_BLOB
        sta CTX_PC
        jmp Execute
.endproc

.proc OpJump
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        clc
        adc CTX_BLOB
        sta CTX_PC
        jmp Next
.endproc

.proc OpJumpIfNot
        .a16
        .i16
        ldy #1
        jsr Condition
        bcs @true
        lda [CTX_PC], y
        clc
        adc CTX_BLOB
        sta CTX_PC
        jmp Next
@true:
        iny
        iny
        tya
        clc
        adc CTX_PC
        sta CTX_PC
        jmp Next
.endproc

.proc OpWait
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        sta CTX_WAIT
        ADVANCE 3
        lda #ST_WAIT
        sta CTX_STATE
        rts
.endproc

.proc OpSwitch
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        pha
        and #$0007
        tay
        pla
        lsr a
        lsr a
        lsr a
        tax
        phy
        ldy #3
        lda [CTX_PC], y
        ply
        and #$00FF
        A8
        cmp #1
        beq @on
        bcs @toggle
        lda BitMask, y                  ; off
        eor #$FF
        and f:game_switches, x
        bra @store
@on:
        lda BitMask, y
        ora f:game_switches, x
        bra @store
@toggle:
        lda BitMask, y
        eor f:game_switches, x
@store:
        sta f:game_switches, x
        A16
        lda #1
        sta a:ev_refresh
        ADVANCE 4
        jmp Next
.endproc

.proc OpVariable
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        asl a
        sta CTX_T1                      ; variable × 2
        ldy #3
        lda [CTX_PC], y
        and #$00FF
        sta CTX_T2                      ; operation
        ldy #4
        jsr Operand                     ; A = operand, Y = next
        sta CTX_M1
        tya
        clc
        adc CTX_PC
        sta CTX_PC
        ldx CTX_T1
        lda f:game_vars, x
        sta CTX_M0
        lda CTX_T2
        asl a
        tax
        jmp (VarOps, x)
.endproc

.segment "RODATA"
VarOps:         .addr VarSet, VarAdd, VarSub, VarMul, VarDiv, VarMod
.segment "CODE"

.proc VarSet
        .a16
        .i16
        lda CTX_M1
        bra VarStore
.endproc

.proc VarAdd
        .a16
        .i16
        lda CTX_M0
        clc
        adc CTX_M1
        bra VarStore
.endproc

.proc VarSub
        .a16
        .i16
        lda CTX_M0
        sec
        sbc CTX_M1
        bra VarStore
.endproc

.proc VarMul
        .a16
        .i16
        VM_CHARGE VMCOST_MULTIPLY
        jsr Multiply
        bra VarStore
.endproc

.proc VarDiv
        .a16
        .i16
        VM_CHARGE VMCOST_DIVIDE
        lda CTX_M1
        beq VarKeep                     ; division by zero: unchanged
        jsr Divide
        lda CTX_M0
        bra VarStore
.endproc

.proc VarMod
        .a16
        .i16
        VM_CHARGE VMCOST_DIVIDE
        lda CTX_M1
        beq VarKeep
        jsr Divide
        lda CTX_M2
        ; fall through
.endproc

.proc VarStore
        .a16
        .i16
        ldx CTX_T1
        sta f:game_vars, x
        ; fall through
.endproc

.proc VarKeep
        .a16
        .i16
        lda #1
        sta a:ev_refresh
        jmp Next
.endproc

.proc OpSelfSwitch
        .a16
        .i16
        lda CTX_EVENT
        cmp #$FFFF
        beq @skip
        tax
        lda ev_self, x
        tax
        ldy #1
        lda [CTX_PC], y                 ; index (low), value (high)
        sta CTX_T0
        and #$0007
        tay
        A8
        lda CTX_T0 + 1
        bne @on
        lda BitMask, y
        eor #$FF
        and f:game_self, x
        bra @store
@on:
        lda BitMask, y
        ora f:game_self, x
@store:
        sta f:game_self, x
        A16
        lda #1
        sta a:ev_refresh
@skip:
        ADVANCE 3
        jmp Next
.endproc

.proc OpTeleport
        .a16
        .i16
        ldy #3
        lda [CTX_PC], y
        sta a:req_x
        ldy #5
        lda [CTX_PC], y
        sta a:req_y
        ldy #7
        lda [CTX_PC], y
        and #$00FF
        cmp #$00FF
        bne :+
        lda a:pl_facing
:       sta a:req_facing
        ldy #1
        lda [CTX_PC], y
        sta a:req_map                   ; last: the main loop acts on it
        ADVANCE 8
        lda #ST_MAP
        sta CTX_STATE
        rts
.endproc

; target8, flags8, count8, steps: hand the route to chars.s.
.proc OpMove
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        and #$00FF
        cmp #$FF
        bne :+
        ldx #CHAR_PLAYER
        bra @start
:       jsr Target
        bcs @skip
@start:
        stx CTX_T0
        A8
        lda CTX_PC + 2
        sta a:ch_route_bank
        A16
        lda CTX_PC
        inc a
        inc a                           ; flags byte
        jsr Chars_SetRoute
        ldy #2
        lda [CTX_PC], y                 ; flags
        and #MOVE_WAIT
        beq @skip
        jsr @advance
        lda #ST_MOVE
        sta CTX_STATE
        rts
@skip:
        jsr @advance
        jmp Next
@advance:
        ldy #3
        lda [CTX_PC], y                 ; count
        and #$00FF
        clc
        adc #4
        adc CTX_PC
        sta CTX_PC
        rts
.endproc

.proc OpWaitMoves
        .a16
        .i16
        ADVANCE 1
        lda #ST_MOVES
        sta CTX_STATE
        rts
.endproc

.proc OpEventPosition
        .a16
        .i16
        ldy #1
        jsr Target
        bcs @skip
        ldy #2
        lda [CTX_PC], y
        sta ev_x, x
        ldy #4
        lda [CTX_PC], y
        sta ev_y, x
@skip:
        ADVANCE 6
        jmp Next
.endproc

.proc OpErase
        .a16
        .i16
        lda CTX_EVENT
        cmp #$FFFF
        beq :+
        tax
        lda ev_flags, x
        ora #EVF_ERASED
        sta ev_flags, x
        lda #1
        sta a:ev_refresh
:       ADVANCE 1
        jmp Next
.endproc

.proc OpPlayMusic
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y                 ; song ($FF = stop)
        and #$00FF
        CALL_CORE Sound_PlaySong
        ADVANCE 2
        jmp Next
.endproc

.proc OpFadeMusic
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y                 ; driver fade speed
        CALL_CORE Sound_FadeSong
        ADVANCE 3
        jmp Next
.endproc

.proc OpPlaySound
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y                 ; sound effect
        and #$00FF
        CALL_CORE Sound_PlaySfx
        ADVANCE 2
        jmp Next
.endproc

.proc OpFade
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y                 ; out (low), frames (high)
        pha
        and #$00FF
        sta CTX_FADE_OUT
        pla
        xba
        and #$00FF
        sta CTX_FADE_TOTAL
        sta CTX_WAIT
        ADVANCE 3
        lda #ST_FADE
        sta CTX_STATE
        ; fall through: first step this frame
.endproc

; Brightness = 15 × left / total (fade out) or 15 - that (fade in).
.proc FadeStep
        .a16
        .i16
        dec CTX_WAIT
        lda CTX_WAIT
        asl a
        asl a
        asl a
        asl a
        sec
        sbc CTX_WAIT                    ; × 15
        sta CTX_M0
        lda CTX_FADE_TOTAL
        sta CTX_M1
        jsr Divide
        lda CTX_M0
        ldx CTX_FADE_OUT
        bne :+
        eor #$000F                      ; fade in: 15 - level
:       A8
        sta a:shadow_inidisp
        A16
        lda CTX_WAIT
        beq :+
        rts
:       jmp Resume
.endproc

; --- operands and conditions (D = context) ----------------------------------------------

; Event index × 2 of the target byte at CTX_PC + Y in X; carry set if none.
.proc Target
        .a16
        .i16
        lda [CTX_PC], y
        and #$00FF
        cmp #$FE                        ; this
        bne :+
        lda CTX_EVENT
        cmp #$FFFF
        beq @none
        tax
        clc
        rts
:       cmp #$FE
        bcs @none                       ; player: not here
        asl a
        tax
        clc
        rts
@none:
        sec
        rts
.endproc

; --- party commands ------------------------------------------------------------------

; Read the amount at CTX_PC + Y into pt_amount (unsigned; a negative variable
; counts as 0). Out: Y = offset after it.
.proc Amount
        .a16
        .i16
        lda [CTX_PC], y
        and #$00FF
        iny
        cmp #0
        bne @variable
        lda [CTX_PC], y                 ; constant: 24 bits
        sta a:pt_amount
        iny
        iny
        lda [CTX_PC], y
        and #$00FF
        sta a:pt_amount + 2
        iny
        rts
@variable:
        lda [CTX_PC], y
        iny
        iny
        asl a
        tax
        lda f:game_vars, x
        bpl :+
        lda #0
:       sta a:pt_amount
        stz a:pt_amount + 2
        rts
.endproc

; CTX_PC += CTX_T0, then the next instruction.
.proc AdvanceT0
        .a16
        .i16
        lda CTX_T0
        clc
        adc CTX_PC
        sta CTX_PC
        jmp Next
.endproc

; Charge VMCOST_LEVEL for every level the last EXP change crossed.
.proc ChargeLevels
        .a16
        .i16
        ldx a:pt_steps
        beq @done
:       VM_CHARGE VMCOST_LEVEL
        dex
        bne :-
@done:
        rts
.endproc

.proc OpGold
        .a16
        .i16
        ldy #2
        jsr Amount
        sty CTX_T0
        ldy #1
        lda [CTX_PC], y
        and #$00FF                      ; operation
        CALL_CORE Party_Gold
        jmp AdvanceT0
.endproc

.proc OpItems
        .a16
        .i16
        ldy #3
        jsr Amount
        sty CTX_T0
        ldy #1
        lda [CTX_PC], y                 ; item (low), operation (high)
        sta CTX_T1
        and #$00FF
        tax
        lda CTX_T1
        xba
        and #$00FF
        CALL_CORE Party_Items
        jmp AdvanceT0
.endproc

.proc OpParty
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y                 ; actor (low), operation (high)
        sta CTX_T1
        and #$FF00
        bne @leave
        lda CTX_T1
        and #$00FF
        CALL_CORE Party_Join
        bra @next
@leave:
        lda CTX_T1
        and #$00FF
        CALL_CORE Party_Leave
@next:
        ADVANCE 3
        jmp Next
.endproc

; The whole party (A = 0): charge the extra cost of the other members
; (AssetVmCost + VMCOST_PARTY + opcode - OP_EXP, see VmCosts.cs). Keeps A.
.proc ChargeParty
        .a16
        .i16
        cmp #0
        bne @done
        ldx CTX_OP
        lda CTX_BUDGET
        sec
        sbc AssetVmCost + VMCOST_PARTY - OP_EXP, x
        sta CTX_BUDGET
        lda #0
@done:
        rts
.endproc

; actor8, operation8, amount: call routine with A = actor (0 = party), X = operation.
.macro ACTOR_AMOUNT routine, levels
        ldy #3
        jsr Amount
        sty CTX_T0
        ldy #1
        lda [CTX_PC], y
        sta CTX_T1
        and #$00FF
        jsr ChargeParty
        lda CTX_T1
        xba
        and #$00FF
        tax
        lda CTX_T1
        and #$00FF
        CALL_CORE routine
        .if levels
        jsr ChargeLevels
        .endif
        jmp AdvanceT0
.endmacro

.proc OpExp
        .a16
        .i16
        ACTOR_AMOUNT Party_ChangeExp, 1
.endproc

.proc OpLevel
        .a16
        .i16
        ACTOR_AMOUNT Party_ChangeLevel, 0     ; no search: its cost does not grow with the levels
.endproc

.proc OpHp
        .a16
        .i16
        ACTOR_AMOUNT Party_ChangeHp, 0
.endproc

.proc OpMp
        .a16
        .i16
        ACTOR_AMOUNT Party_ChangeMp, 0
.endproc

.proc OpRecover
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        and #$00FF
        jsr ChargeParty
        CALL_CORE Party_Recover
        ADVANCE 2
        jmp Next
.endproc

.proc OpState
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y                 ; actor (low), operation (high)
        sta CTX_T1
        and #$00FF
        bne :+
        VM_CHARGE VMCOST_STATE_PARTY    ; the whole party
:       ldy #3
        lda [CTX_PC], y
        and #$00FF
        tay                             ; state
        lda CTX_T1
        xba
        and #$00FF
        tax                             ; operation
        lda CTX_T1
        and #$00FF
        CALL_CORE Party_ChangeState
        ADVANCE 4
        jmp Next
.endproc

.proc OpSkills
        .a16
        .i16
        ldy #3
        lda [CTX_PC], y
        and #$00FF
        sta CTX_T0                      ; skill
        ldy #1
        lda [CTX_PC], y                 ; actor (low), operation (high)
        sta CTX_T1
        xba
        and #$00FF
        tax
        ldy CTX_T0
        lda CTX_T1
        and #$00FF
        CALL_CORE Party_ChangeSkill
        ADVANCE 4
        jmp Next
.endproc

.proc OpEquip
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        and #$00FF
        sta CTX_T0                      ; actor
        iny
        lda [CTX_PC], y                 ; slot (low), item (high)
        sta CTX_T1
        and #$00FF
        tax
        lda CTX_T1
        xba
        and #$00FF
        tay
        lda CTX_T0
        CALL_CORE Party_Equip
        ADVANCE 4
        jmp Next
.endproc

.proc OpName
        .a16
        .i16
        A8
        lda CTX_PC + 2
        sta a:core_arg_bank
        A16
        lda CTX_PC
        clc
        adc #2
        tax                             ; the name
        ldy #1
        lda [CTX_PC], y
        and #$00FF                      ; actor
        CALL_CORE Party_SetName         ; A = bytes of the name with its $00 and strip
        clc
        adc #2
        adc CTX_PC
        sta CTX_PC
        jmp Next
.endproc

; speed8 (1-6): the player's own speed.
.proc OpPlayerSpeed
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        and #$00FF
        jsr Chars_SpeedQuarters
        sta a:pl_speed
        ADVANCE 2
        jmp Next
.endproc

; visible8: the HUD shows (1) or not (game_flags: kept in saves).
.proc OpHud
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        and #$00FF
        beq @hide
        lda f:game_flags
        and #.loword(~FLAG_NO_HUD)
        bra @store
@hide:
        lda f:game_flags
        ora #FLAG_NO_HUD
@store:
        sta f:game_flags
        ADVANCE 2
        jmp Next
.endproc

.proc OpMenuAccess
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        and #$00FF
        bne @allow
        lda f:game_flags
        ora #FLAG_NO_MENU
        bra @store
@allow:
        lda f:game_flags
        and #.loword(~FLAG_NO_MENU)
@store:
        sta f:game_flags
        ADVANCE 2
        jmp Next
.endproc

; kind8, count8, count × item8: the main loop runs the shop (shop.s) while the
; context waits.
.proc OpShop
        .a16
        .i16
        lda CTX_PC
        inc a
        sta a:req_shop
        A8
        lda CTX_PC + 2
        sta a:req_shop_bank
        A16
        ldy #2
        lda [CTX_PC], y
        and #$00FF
        clc
        adc #3
        adc CTX_PC
        sta CTX_PC
        lda #ST_SHOP
        sta CTX_STATE
        rts
.endproc

; troop8 (0 = one of the map's encounter troops), flags8 (FREQ_ESCAPE,
; FREQ_BRANCHES), with branches the targets after a victory, a defeat and an
; escape: the main loop runs the battle (fight.s) while the context waits at the
; instruction.
.proc OpBattle
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        and #$00FF
        sta f:req_fight
        iny
        lda [CTX_PC], y
        and #$00FF
        ora #FREQ_ON
        sta f:req_flags
        lda #ST_BATTLE
        sta CTX_STATE
        rts
.endproc

; Call a far effects routine with D = $0000 and return to the context's D.
.macro CALL_EFFECT routine
        phd
        pea $0000
        pld
        jsl routine
        pld
.endmacro

; red8 green8 blue8 (signed), frames8, wait8: the tint (effects.s).
.proc OpTint
        .a16
        .i16
        ldy #1
        ldx #0
:       lda [CTX_PC], y
        and #$00FF
        cmp #$80
        bcc :+
        ora #$FF00
:       sta f:fx_arg, x
        iny
        inx
        inx
        cpx #6
        bne :--
        lda [CTX_PC], y                 ; frames (Y = 4)
        and #$00FF
        sta f:fx_arg + 6
        CALL_EFFECT Effects_Tint
        ; fall through
.endproc

; Common end of tint and flash: frames at CTX_PC + 4, wait at + 5, 6 bytes.
.proc EffectEnd
        .a16
        .i16
        ldy #4
        lda [CTX_PC], y                 ; frames (low), wait (high)
        sta CTX_T0
        ADVANCE 6
        ; fall through
.endproc

; Wait CTX_T0 low byte frames if its high byte is set (else go on).
.proc EffectWait
        .a16
        .i16
        lda CTX_T0
        cmp #$0100
        bcc @go
        and #$00FF
        beq @go
        sta CTX_WAIT
        lda #ST_WAIT
        sta CTX_STATE
        rts
@go:    jmp Next
.endproc

; red8 green8 blue8, frames8, wait8: a flash.
.proc OpFlash
        .a16
        .i16
        ldy #1
        ldx #0
:       lda [CTX_PC], y
        and #$00FF
        sta f:fx_arg, x
        iny
        inx
        inx
        cpx #8
        bne :-
        CALL_EFFECT Effects_Flash
        jmp EffectEnd
.endproc

; strength8, speed8, frames16, wait8: the screen shakes.
.proc OpShake
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        and #$00FF
        sta f:fx_arg
        iny
        lda [CTX_PC], y
        and #$00FF
        sta f:fx_arg + 2
        iny
        lda [CTX_PC], y
        sta f:fx_arg + 4
        CALL_EFFECT Effects_Shake
        ldy #5
        lda [CTX_PC], y
        and #$00FF
        ADVANCE 6
        cmp #0
        beq @go
        lda f:fx_arg + 4
        sta CTX_WAIT
        lda #ST_WAIT
        sta CTX_STATE
        rts
@go:    jmp Next
.endproc

; kind8, strength8: the weather until the next map change (weather.s).
.proc OpWeather
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        and #$00FF
        sta f:fx_arg
        iny
        lda [CTX_PC], y
        and #$00FF
        sta f:fx_arg + 2
        CALL_EFFECT Weather_Set
        ADVANCE 3
        rts
.endproc

; shape8, flags8, frames8: the screen hides or shows (transition.s); the context waits.
.proc OpTransition
        .a16
        .i16
        ldx #0
        ldy #1
:       lda [CTX_PC], y
        and #$00FF
        sta f:fx_arg, x
        iny
        inx
        inx
        cpx #6
        bne :-
        CALL_EFFECT Transition_Start
        lda f:fx_arg + 4
        sta CTX_WAIT
        ADVANCE 4
        lda #ST_WAIT
        sta CTX_STATE
        rts
.endproc

; size8, frames8, wait8: the mosaic.
.proc OpMosaic
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        and #$00FF
        sta f:fx_arg
        iny
        lda [CTX_PC], y                 ; frames (low), wait (high)
        sta CTX_T0
        and #$00FF
        sta f:fx_arg + 2
        CALL_EFFECT Effects_Mosaic
        ADVANCE 4
        jmp EffectWait
.endproc

; The save screen (save.s): the main loop runs it while the context waits.
.proc OpSaveMenu
        .a16
        .i16
        lda #1
        sta a:req_save
        ADVANCE 1
        lda #ST_SAVE
        sta CTX_STATE
        rts
.endproc

; Game over and back to the title: the main loop restarts the game (title.s);
; the context waits until then.
.proc OpGameOver
        .a16
        .i16
        lda #2
        bra Restart
.endproc

.proc OpToTitle
        .a16
        .i16
        lda #1
        ; fall through
.endproc

.proc Restart
        .a16
        .i16
        sta a:req_title
        lda #$FFFF
        sta CTX_WAIT
        lda #ST_WAIT
        sta CTX_STATE
        rts
.endproc

; allowed8: the main menu's save command is available or not.
.proc OpSaveAccess
        .a16
        .i16
        ldy #1
        lda [CTX_PC], y
        and #$00FF
        bne @allow
        lda f:game_flags
        ora #FLAG_NO_SAVE
        bra @store
@allow:
        lda f:game_flags
        and #.loword(~FLAG_NO_SAVE)
@store:
        sta f:game_flags
        ADVANCE 2
        jmp Next
.endproc

; Turn switch A on and let the pages follow (e.g. a switch item used in the
; menu). AXY16, D = 0.
.proc Events_SwitchOn
        .a16
        .i16
        tay
        lsr a
        lsr a
        lsr a
        tax
        tya
        and #7
        tay
        A8
        lda f:game_switches, x
        ora BitMask, y
        sta f:game_switches, x
        A16
        lda #1
        sta ev_refresh
        rts
.endproc

; Read the operand at CTX_PC + Y. Out: A = value, Y = offset after it.
.proc Operand
        .a16
        .i16
        lda [CTX_PC], y
        and #$00FF
        iny
        asl a
        tax
        jmp (OperandKinds, x)
.endproc

.segment "RODATA"
OperandKinds:   .addr OpdConst, OpdVariable, OpdRandom, OpdPlayerX, OpdPlayerY, OpdFacing, OpdMap
                .addr OpdGold, OpdItemCount, OpdPartySize, OpdActorLevel, OpdActorHp
.segment "CODE"

.proc OpdConst
        .a16
        .i16
        lda [CTX_PC], y
        iny
        iny
        rts
.endproc

.proc OpdVariable
        .a16
        .i16
        lda [CTX_PC], y
        iny
        iny
        asl a
        tax
        lda f:game_vars, x
        rts
.endproc

.proc OpdRandom
        .a16
        .i16
        VM_CHARGE VMCOST_RANDOM
        lda [CTX_PC], y                 ; min
        sta CTX_M3
        iny
        iny
        lda [CTX_PC], y                 ; max
        iny
        iny
        phy
        sec
        sbc CTX_M3
        inc a                           ; span (0 = all 65536 values)
        sta CTX_M1
        jsr Random
        ldx CTX_M1
        beq :+
        sta CTX_M0
        jsr DivideUnsigned
        lda CTX_M2                      ; random % span
:       clc
        adc CTX_M3
        ply
        rts
.endproc

.proc OpdPlayerX
        lda a:pl_x
        rts
.endproc

.proc OpdPlayerY
        lda a:pl_y
        rts
.endproc

.proc OpdFacing
        lda a:pl_facing
        rts
.endproc

.proc OpdMap
        lda a:map_index
        rts
.endproc

; Gold, at most 32767 (variables are signed 16-bit).
.proc OpdGold
        .a16
        .i16
        lda f:game_gold + 2
        bne @max
        lda f:game_gold
        bpl :+
@max:
        lda #$7FFF
:       rts
.endproc

.proc OpdItemCount
        .a16
        .i16
        lda [CTX_PC], y
        iny
        iny
        tax
        lda f:game_items, x
        and #$00FF
        rts
.endproc

.proc OpdPartySize
        .a16
        .i16
        lda f:game_party_size
        rts
.endproc

; X = state offset of the actor whose id is at CTX_PC + Y; Y advanced.
.proc ActorState
        .a16
        .i16
        lda [CTX_PC], y
        iny
        iny
        dec a
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        tax
        rts
.endproc

.proc OpdActorLevel
        .a16
        .i16
        jsr ActorState
        lda f:game_actors + ACT_LEVEL, x
        rts
.endproc

.proc OpdActorHp
        .a16
        .i16
        jsr ActorState
        lda f:game_actors + ACT_HP, x
        rts
.endproc

; Evaluate the condition at CTX_PC + Y. Out: carry set = true, Y = offset after it.
.proc Condition
        .a16
        .i16
        lda [CTX_PC], y
        and #$00FF
        iny
        asl a
        tax
        jmp (ConditionKinds, x)
.endproc

.segment "RODATA"
ConditionKinds: .addr CondSwitchOn, CondSwitchOff, CondVariable, CondSelfOn, CondSelfOff, CondFacing
                .addr CondGoldAtLeast, CondGoldAtMost, CondItemHeld, CondItemNotHeld, CondInParty, CondNotInParty
                .addr CondHasState, CondNoState, CondKnowsSkill, CondNotSkill
CompareKinds:   .addr CmpEq, CmpNe, CmpLt, CmpLe, CmpGt, CmpGe
.segment "CODE"

.proc CondSwitchOn
        .a16
        .i16
        lda [CTX_PC], y
        iny
        iny
        phy
        jsr SwitchOn
        beq @off
        ply
        sec
        rts
@off:
        ply
        clc
        rts
.endproc

.proc CondSwitchOff
        .a16
        .i16
        jsr CondSwitchOn
        jmp Invert
.endproc

.proc CondVariable
        .a16
        .i16
        lda [CTX_PC], y
        iny
        iny
        asl a
        tax
        lda f:game_vars, x
        sta CTX_M0
        lda [CTX_PC], y
        and #$00FF
        iny
        asl a
        sta CTX_T0                      ; comparison × 2
        jsr Operand
        sta CTX_M1
        ldx CTX_T0
        lda CTX_M0
        sec
        sbc CTX_M1                      ; N xor V: left < right (signed)
        jmp (CompareKinds, x)
.endproc

; Comparisons: A = left - right, flags from SBC. Out: carry = result.
.proc CmpEq
        beq True
        bra False
.endproc

.proc CmpNe
        bne True
        bra False
.endproc

.proc CmpLt
        jsr Less
        rts
.endproc

.proc CmpGe
        jsr Less
        jmp Invert
.endproc

.proc CmpLe
        beq True
        jsr Less
        rts
.endproc

.proc CmpGt
        beq False
        jsr Less
        jmp Invert
.endproc

; Carry set if the SBC result means left < right (signed).
.proc Less
        bvc :+
        eor #$8000
:       bmi True
        bra False
.endproc

.proc True
        sec
        rts
.endproc

.proc False
        clc
        rts
.endproc

.proc Invert
        bcs False
        bra True
.endproc

.proc CondSelfOn
        .a16
        .i16
        lda [CTX_PC], y
        iny
        and #$0007
        sta CTX_T0
        lda CTX_EVENT
        cmp #$FFFF
        beq False
        tax
        lda ev_self, x
        tax
        phy
        ldy CTX_T0
        A8
        lda f:game_self, x
        and BitMask, y
        A16
        beq @off
        ply
        sec
        rts
@off:
        ply
        clc
        rts
.endproc

.proc CondSelfOff
        .a16
        .i16
        jsr CondSelfOn
        jmp Invert
.endproc

.proc CondFacing
        .a16
        .i16
        lda [CTX_PC], y
        iny
        and #$00FF
        cmp a:pl_facing
        beq True
        bra False
.endproc

; Read value24 at CTX_PC + Y into CTX_M0 (low word) and CTX_M1 (high byte).
.proc Value24
        .a16
        .i16
        lda [CTX_PC], y
        sta CTX_M0
        iny
        iny
        lda [CTX_PC], y
        and #$00FF
        sta CTX_M1
        iny
        rts
.endproc

.proc CondGoldAtLeast
        .a16
        .i16
        jsr Value24
        lda f:game_gold
        cmp CTX_M0
        lda f:game_gold + 2
        sbc CTX_M1                      ; carry: gold >= value
        rts
.endproc

.proc CondGoldAtMost
        .a16
        .i16
        jsr Value24
        lda CTX_M0
        cmp f:game_gold
        lda CTX_M1
        sbc f:game_gold + 2             ; carry: value >= gold
        rts
.endproc

.proc CondItemHeld
        .a16
        .i16
        lda [CTX_PC], y
        iny
        and #$00FF
        tax
        lda f:game_items, x
        and #$00FF
        cmp #1                          ; carry: at least one
        rts
.endproc

.proc CondItemNotHeld
        .a16
        .i16
        jsr CondItemHeld
        jmp Invert
.endproc

.proc CondInParty
        .a16
        .i16
        lda [CTX_PC], y
        iny
        and #$00FF
        phy
        CALL_CORE Party_InParty
        ply
        rts
.endproc

.proc CondNotInParty
        .a16
        .i16
        jsr CondInParty
        jmp Invert
.endproc

; actor8, state8: the actor has the state.
.proc CondHasState
        .a16
        .i16
        lda [CTX_PC], y                 ; actor (low), state (high)
        iny
        iny
        phy
        pha
        xba
        and #$00FF
        tax
        pla
        and #$00FF
        CALL_CORE Party_HasState
        ply
        rts
.endproc

.proc CondNoState
        .a16
        .i16
        jsr CondHasState
        jmp Invert
.endproc

; actor8, skill8: the actor knows the skill.
.proc CondKnowsSkill
        .a16
        .i16
        lda [CTX_PC], y                 ; actor (low), skill (high)
        iny
        iny
        phy
        pha
        xba
        and #$00FF
        tax
        pla
        and #$00FF
        CALL_CORE Party_KnowsSkill
        ply
        rts
.endproc

.proc CondNotSkill
        .a16
        .i16
        jsr CondKnowsSkill
        jmp Invert
.endproc

; --- software arithmetic (D = context, CPU-neutral) --------------------------------------

; CTX_M0 × CTX_M1 → A (low 16 bits; equal for signed and unsigned).
.proc Multiply
        .a16
        .i16
        lda #0
        ldx #16
@bit:
        asl a
        asl CTX_M0
        bcc :+
        clc
        adc CTX_M1
:       dex
        bne @bit
        rts
.endproc

; Signed CTX_M0 / CTX_M1 → quotient CTX_M0, remainder CTX_M2 (sign of the
; dividend, like C). CTX_M1 must not be 0.
.proc Divide
        .a16
        .i16
        lda CTX_M0
        eor CTX_M1
        sta CTX_T2                      ; bit 15: quotient negative
        lda CTX_M0
        sta CTX_T0                      ; bit 15: remainder negative
        bpl :+
        eor #$FFFF
        inc a
        sta CTX_M0
:       lda CTX_M1
        bpl :+
        eor #$FFFF
        inc a
        sta CTX_M1
:       jsr DivideUnsigned
        lda CTX_T2
        bpl :+
        lda CTX_M0
        eor #$FFFF
        inc a
        sta CTX_M0
:       lda CTX_T0
        bpl :+
        lda CTX_M2
        eor #$FFFF
        inc a
        sta CTX_M2
:       rts
.endproc

; Unsigned CTX_M0 / CTX_M1 → quotient CTX_M0, remainder CTX_M2.
.proc DivideUnsigned
        .a16
        .i16
        stz CTX_M2
        ldx #16
@bit:
        asl CTX_M0
        rol CTX_M2
        lda CTX_M2
        sec
        sbc CTX_M1
        bcc :+
        sta CTX_M2
        inc CTX_M0
:       dex
        bne @bit
        rts
.endproc

; Next 16-bit random number (xorshift). Works with any D.
.proc Random
        .a16
        .i16
        lda a:rng_state
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        eor a:rng_state
        sta a:rng_state
        lsr a
        lsr a
        lsr a
        lsr a
        lsr a
        lsr a
        lsr a
        lsr a
        lsr a
        eor a:rng_state
        sta a:rng_state
        xba
        and #$FF00
        eor a:rng_state
        sta a:rng_state
        rts
.endproc
