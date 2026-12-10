; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Characters: event sprites, movement, move routes and
; the Y-sorted OAM for the player and all events.
;
; - Event graphics use dynamic OBJ slots: each slot holds the current frame
;   (2 × 4 tiles). Slots 0-15 are OBJ tiles 128-255, slots 16-31 tiles 256-383
;   (second name table). When an event's frame or facing changes, its 4 tile
;   rows are queued from ROM (charset frames are stored in upload order).
; - Palettes: the player uses OBJ palette 0, the charsets of a map palettes 1-7.
; - Movement: one cell (16 px) per step like the player, at the page's speed
;   or the speed of the move route (quarter pixels per frame, see
;   Chars_SpeedQuarters); ch_moving counts the quarter pixels still to go and
;   the position is computed from the target cell. Random movement pauses
;   after each step for a time set by the page's frequency (1-8). "Same"
;   events do not walk into the player or other "same" events; all respect walls.
;   Move routes (event command) take precedence over the page's movement
;   (fixed, random, route). The player can follow a route too.
; - Drawing order (lower OAM index = in front): "above" events (OBJ priority 3),
;   then the player and "same" events sorted by Y (lower on screen in front),
;   then "below" events. Others use OBJ priority 2: in front of normal tiles,
;   behind "above" tiles.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"

.export Chars_Load, Chars_Update, Chars_Draw, Chars_PageChanged, Chars_SetRoute
.export Chars_RouteActive, Chars_AnyRoute, Chars_FacePlayer, Chars_LoadPalettes, Chars_SpeedQuarters, Chars_Invalidate
.export ch_rspeed
.exportzp ch_player_route, ch_route_bank, ch_oam, ch_obj, ch_used
.export ch_px, ch_py, ch_facing, ch_frame, ch_slot, ch_shown, ch_charset

.import Effects_Base: far, fx_shake: far, Weather_Draw: far, Face_Draw: far
.importzp map_info, cam_x, cam_y, mt_mx, mt_my, ev_blob
.importzp pl_x, pl_y, pl_px, pl_py, pl_facing, pl_frame, pl_moving
.import ev_count, ev_x, ev_y, ev_page, ev_flags, vm_ctx
.import Map_CellIndex, Player_TryStep, Random, oam_buffer
.import map_collision: far

MAX_EVENTS      = 64
PLAYER          = MAX_EVENTS * 2        ; index × 2 of the player in the route arrays
ENTRIES         = MAX_EVENTS + 1
SLOTS           = 32
STEP_QUARTERS   = 64                    ; a cell (16 px) in quarter pixels
NORMAL_SPEED    = 8                     ; 2 px per frame
DEFAULT_FREQUENCY = 3
ANIM_SHIFT      = 5                     ; a new walk frame every 8 pixels
WAIT_FRAMES     = 8                     ; route step "wait"
FACING_LEFT     = 1
FACING_RIGHT    = 2
FACING_UP       = 3
SPEED_SHIFT     = 4                     ; route flags: speed in bits 4-6
CTX_EVENT       = $0A                   ; vm_ctx field (events.s)

CLASS_ABOVE     = 0
CLASS_SAME      = 1
CLASS_BELOW     = 2
MODE_RANDOM     = 1
MODE_ROUTE      = 2
EVF_ERASED      = 1
ROUTE_REPEAT    = 1
ROUTE_SKIP      = 2
STEP_TURN       = 4
STEP_FACE       = 8
STEP_WAIT       = 9

PG_CHARSET      = 10                    ; charset (low), facing (high)
PG_PRIORITY     = 13                    ; priority (low), movement (high)
PG_SPEED        = 15                    ; speed (bits 0-3), frequency (bits 4-7)
PG_ROUTE        = 18

VRAM_OBJ        = $6000
CGRAM_OBJ       = 128
OAM_HIGH        = 512
OBJ_HIDDEN      = $F0

.segment "ZEROPAGE"
ch_player_route: .res 2                 ; non-zero: the player follows a route
ch_route_bank:  .res 2                  ; argument of Chars_SetRoute
ch_ptr:         .res 3
ch_tmp:         .res 2
ch_tmp2:        .res 2
ch_i:           .res 2
ch_n:           .res 2                  ; entries in the draw list
ch_oam:         .res 2                  ; next OAM byte
ch_obj:         .res 2                  ; next OBJ number
ch_used:        .res 2                  ; OBJs used last frame
ch_sx:          .res 2
ch_sy:          .res 2
ch_tile:        .res 2
ch_attr:        .res 2
ch_slots:       .res 4                  ; bit n: slot n in use
ch_src:         .res 2
ch_vram:        .res 2

.segment "BSS"
ch_csinfo:      .res 7 * 2              ; CharsetInfo address per map-local charset
ch_keys:        .res ENTRIES * 2        ; draw list: sort key
ch_ids:         .res ENTRIES * 2        ; draw list: index × 2 (PLAYER = player)

.segment "BSS7E" : far
ch_px:          .res ENTRIES * 2
ch_py:          .res ENTRIES * 2
ch_facing:      .res ENTRIES * 2
ch_frame:       .res ENTRIES * 2
ch_moving:      .res ENTRIES * 2        ; quarter pixels left in the step
ch_dir:         .res ENTRIES * 2        ; facing of the step (the event may turn meanwhile)
ch_step:        .res ENTRIES * 2        ; speed of the step (quarter pixels per frame)
ch_speed:       .res ENTRIES * 2        ; speed of the page's own movement
ch_freq:        .res ENTRIES * 2        ; frequency of random movement (1-8)
ch_rspeed:      .res ENTRIES * 2        ; speed of the command route, 0 = own speed
ch_anim:        .res ENTRIES * 2        ; quarter pixels walked (walk cycle)
ch_charset:     .res ENTRIES * 2        ; map-local charset, $FFFF = invisible
ch_slot:        .res ENTRIES * 2        ; OBJ slot, $FFFF = none
ch_shown:       .res ENTRIES * 2        ; frame in the slot, $FFFF = none
ch_class:       .res ENTRIES * 2
ch_mode:        .res ENTRIES * 2
ch_timer:       .res ENTRIES * 2
ch_rlo:         .res ENTRIES * 2        ; command route: next step (0 = none)
ch_rbank:       .res ENTRIES * 2
ch_rleft:       .res ENTRIES * 2
ch_rstart:      .res ENTRIES * 2
ch_rcount:      .res ENTRIES * 2
ch_rflags:      .res ENTRIES * 2
ch_plo:         .res ENTRIES * 2        ; page route: next step (0 = none)
ch_pleft:       .res ENTRIES * 2
ch_pstart:      .res ENTRIES * 2
ch_pcount:      .res ENTRIES * 2

.segment "RODATA"
; speed 1-6 (MoveSpeed) -> quarter pixels per frame (0 and others: normal)
SpeedQuarters:  .word NORMAL_SPEED, 1, 2, 4, 8, 16, 32
; frequency 1-8 -> pause after a random step: base + (Random & mask), about
; 2^(9 - frequency) frames on average; 8 moves without a pause (0: the default 3)
PauseBase:      .word 32, 128, 64, 32, 16, 8, 4, 2, 0
PauseMask:      .word 63, 255, 127, 63, 31, 15, 7, 3, 0
CellDx:         .word 0, .loword(-1), 1, 0
CellDy:         .word 1, 0, 0, .loword(-1)
WallOut:        .word WALL_DOWN, WALL_LEFT, WALL_RIGHT, WALL_UP
WallIn:         .word WALL_UP, WALL_RIGHT, WALL_LEFT, WALL_DOWN
WalkCycle:      .word 0, 1, 2, 1
StepFacing:     .word 3, 0, 1, 2        ; MoveStep up, down, left, right -> facing
TopTile:        .word 0, 2, 4, 6, 8, 10, 12, 14, 64, 66, 68, 70   ; player sheet
SlotTile:       .repeat SLOTS, slot_n
                .if slot_n < 16
                .word 128 + slot_n / 8 * 64 + slot_n .mod 8 * 2
                .else
                .word 256 + (slot_n - 16) / 8 * 64 + slot_n .mod 8 * 2
                .endif
                .endrepeat
RowVram:        .word 0, 16 * 16, 32 * 16, 48 * 16                 ; tile rows of a slot (words)
RowSource:      .word 0, 64, 128, 192
Bit32:          .word 1, 2, 4, 8, $10, $20, $40, $80, $100, $200, $400, $800, $1000, $2000, $4000, $8000

.segment "CODE"

; --- setup --------------------------------------------------------------------------

; Reset the characters of the map just loaded (after Events_Load, forced blank):
; positions, slots, routes, and the palettes of the map's charsets. AXY16, D = 0.
.proc Chars_Load
        .a16
        .i16
        stz ch_slots
        stz ch_slots + 2
        stz ch_player_route
        lda #0
        sta f:ch_rlo + PLAYER
        sta f:ch_timer + PLAYER
        sta f:ch_rspeed + PLAYER
        ldx #0
@event:
        txa
        lsr a
        cmp ev_count
        bcs @palettes
        lda ev_x, x
        asl a
        asl a
        asl a
        asl a
        sta f:ch_px, x
        lda ev_y, x
        asl a
        asl a
        asl a
        asl a
        sta f:ch_py, x
        lda #0
        sta f:ch_moving, x
        sta f:ch_rlo, x
        sta f:ch_plo, x
        sta f:ch_anim, x
        lda #1
        sta f:ch_frame, x
        lda #$FFFF
        sta f:ch_charset, x
        sta f:ch_slot, x
        sta f:ch_shown, x
        phx
        jsr Random
        plx
        and #63
        sta f:ch_timer, x
        inx
        inx
        bra @event

@palettes:
        ; fall through
.endproc

; Upload the palettes of the map's charsets (OBJ palettes 1-7) again, e.g. after
; a menu used them. Forced blank only. AXY16, D = 0.
.proc Chars_LoadPalettes
        .a16
        .i16
        ldy #MAPINFO_CHARSETS
        lda (map_info), y
        sta ch_tmp                      ; MapCharsets (bank $80): count, indices
        lda (ch_tmp)
        sta ch_n
        stz ch_i                        ; local charset × 2
@charset:
        lda ch_i
        lsr a
        cmp ch_n
        bcs @done
        lda ch_i
        inc a
        inc a
        tay
        lda (ch_tmp), y                 ; global index
        asl a
        tax
        lda AssetCharsetTable, x
        ldx ch_i
        sta ch_csinfo, x
        sta ch_tmp2                     ; CharsetInfo
        A8
        ldy #CSINFO_PALETTE + 2
        lda (ch_tmp2), y
        sta core_arg_bank
        A16
        ldy #CSINFO_PALETTE
        lda (ch_tmp2), y
        tax
        lda ch_i                        ; CGRAM = 128 + 16 × (local + 1)
        asl a
        asl a
        asl a
        clc
        adc #CGRAM_OBJ + 16
        tay
        lda #32
        jsl Effects_Base                ; (the palettes' own colors for the effects)
        jsl Core_CgramNow
        inc ch_i
        inc ch_i
        bra @charset
@done:
        rts
.endproc

; Event X (× 2) changed its page: graphics, priority and movement from the
; new page (ev_page), a slot if it now has graphics. AXY16, D = 0.
.proc Chars_PageChanged
        .a16
        .i16
        stx ch_i
        lda #0
        sta f:ch_plo, x
        lda ev_page, x
        cmp #$FFFF
        bne :+
        lda #$FFFF
        sta f:ch_charset, x
        rts
:       clc
        adc #PG_CHARSET
        tay
        lda [ev_blob], y                ; charset (low), facing (high)
        sta ch_tmp
        and #$00FF
        dec a                           ; 0 (none) -> $FFFF
        sta f:ch_charset, x
        lda ch_tmp
        xba
        and #$00FF
        sta f:ch_facing, x
        lda #1
        sta f:ch_frame, x
        lda #$FFFF
        sta f:ch_shown, x
        iny
        iny
        iny                             ; PG_PRIORITY
        lda [ev_blob], y                ; priority (low), movement (high)
        sta ch_tmp
        and #$00FF
        eor #$FFFF
        clc
        adc #CLASS_BELOW + 1            ; class = 2 - priority
        sta f:ch_class, x
        lda ch_tmp
        xba
        and #$00FF
        sta f:ch_mode, x
        iny
        iny                             ; PG_SPEED
        lda [ev_blob], y
        sta ch_tmp
        and #$000F
        jsr Chars_SpeedQuarters
        sta f:ch_speed, x
        lda ch_tmp
        lsr a
        lsr a
        lsr a
        lsr a
        and #$000F
        cmp #9
        bcc :+
        lda #0
:       sta f:ch_freq, x

        lda ev_page, x                  ; page route
        clc
        adc #PG_ROUTE
        tay
        lda [ev_blob], y
        cmp #$FFFF
        beq @slot
        clc
        adc ev_blob
        sta ch_ptr                      ; flags, count, steps
        A8
        lda ev_blob + 2
        sta ch_ptr + 2
        A16
        ldy #1
        lda [ch_ptr], y
        and #$00FF
        beq @slot
        sta f:ch_pcount, x
        sta f:ch_pleft, x
        lda ch_ptr
        inc a
        inc a
        sta f:ch_pstart, x
        sta f:ch_plo, x

@slot:
        lda f:ch_charset, x
        cmp #$FFFF
        beq @done
        lda f:ch_slot, x
        cmp #$FFFF
        bne @done
        ldy #0                          ; find a free slot
@find:
        tya
        and #15
        asl a
        tax
        lda Bit32, x
        sta ch_tmp
        cpy #16
        bcs :+
        bit ch_slots
        beq @take
        bra @next
:       bit ch_slots + 2
        beq @take
@next:
        iny
        cpy #SLOTS
        bne @find
        bra @done                       ; no slot: the event stays invisible
@take:
        lda ch_tmp
        cpy #16
        bcs :+
        tsb ch_slots
        bra :++
:       tsb ch_slots + 2
:       ldx ch_i
        tya
        sta f:ch_slot, x
@done:
        ldx ch_i
        rts
.endproc

; Start a move route for X (event × 2, or PLAYER): A = address of the flags
; byte (flags, count, steps follow) in bank ch_route_bank. Works with any D.
.proc Chars_SetRoute
        .a16
        .i16
        sta a:ch_ptr
        A8
        lda a:ch_route_bank
        sta a:ch_ptr + 2
        A16
        lda a:ch_ptr
        inc a
        inc a
        sta f:ch_rstart, x
        sta f:ch_rlo, x
        lda a:ch_route_bank
        sta f:ch_rbank, x
        phd
        pea $0000
        pld
        lda [ch_ptr]                    ; flags (low), count (high)
        pld
        pha
        and #$00FF
        sta f:ch_rflags, x
        lsr a
        lsr a
        lsr a
        lsr a
        and #$0007                      ; the route's speed, 0 = the target's own
        beq :+
        jsr Chars_SpeedQuarters
:       sta f:ch_rspeed, x
        pla
        xba
        and #$00FF
        sta f:ch_rcount, x
        sta f:ch_rleft, x
        bne :+
        sta f:ch_rlo, x                 ; no steps: nothing to do
        rts
:       cpx #PLAYER
        bne :+
        lda #1
        sta a:ch_player_route
:       rts
.endproc

; Carry set while X (event × 2 or PLAYER) follows a command route. Any D.
.proc Chars_RouteActive
        .a16
        .i16
        lda f:ch_rlo, x
        cmp #1
        rts
.endproc

; Carry set while any non-repeating command route runs. Any D.
.proc Chars_AnyRoute
        .a16
        .i16
        ldx #0
@next:
        lda f:ch_rlo, x
        beq :+
        lda f:ch_rflags, x
        and #ROUTE_REPEAT
        bne :+
        sec
        rts
:       inx
        inx
        cpx #PLAYER + 2
        bne @next
        clc
        rts
.endproc

; Event X (× 2) turns toward the player. AXY16, D = 0.
.proc Chars_FacePlayer
        .a16
        .i16
        jsr TowardPlayer
        sta f:ch_facing, x
        rts
.endproc

; Facing from event X toward the player in A. AXY16, D = 0.
.proc TowardPlayer
        .a16
        .i16
        lda pl_x
        sec
        sbc ev_x, x
        sta ch_tmp                      ; dx
        bpl :+
        eor #$FFFF
        inc a
:       sta ch_tmp2                     ; |dx|
        lda pl_y
        sec
        sbc ev_y, x
        sta ch_sy                       ; dy
        bpl :+
        eor #$FFFF
        inc a
:       cmp ch_tmp2
        bcc @horizontal
        lda ch_sy                       ; |dy| >= |dx|
        bmi :+
        lda #0                          ; down
        rts
:       lda #3                          ; up
        rts
@horizontal:
        lda ch_tmp
        bmi :+
        lda #2                          ; right
        rts
:       lda #1                          ; left
        rts
.endproc

; --- movement ----------------------------------------------------------------------

; Move all characters one frame. AXY16, D = 0.
.proc Chars_Update
        .a16
        .i16
        ldx #PLAYER                     ; the player's route
        lda f:ch_rlo, x
        beq @events
        lda pl_moving
        bne @events
        lda f:ch_timer, x
        beq :+
        dec a
        sta f:ch_timer, x
        bra @events
:       jsr CommandStep

@events:
        ldx #0
@event:
        txa
        lsr a
        cmp ev_count
        bcc :+
        rts
:       stx ch_i
        lda ev_page, x
        cmp #$FFFF
        beq @next
        lda ev_flags, x
        and #EVF_ERASED
        bne @next
        lda f:ch_moving, x
        beq :+
        jsr Walk
        bra @next
:       lda f:ch_timer, x
        beq :+
        dec a
        sta f:ch_timer, x
        bra @next
:       lda f:ch_rlo, x
        beq :+
        jsr CommandStep
        bra @next
:       cpx vm_ctx + CTX_EVENT          ; the event that runs stands still
        beq @next
        lda f:ch_mode, x
        cmp #MODE_ROUTE
        bne :+
        lda f:ch_plo, x
        beq @next
        jsr PageStep
        bra @next
:       cmp #MODE_RANDOM
        bne @next
        jsr Random
        and #3
        ldx ch_i
        jsr TryMove
        ldx ch_i                        ; pause by the page's frequency
        lda f:ch_freq, x
        asl a
        tay
        jsr Random
        and PauseMask, y
        clc
        adc PauseBase, y
        ldx ch_i
        sta f:ch_timer, x
@next:
        ldx ch_i
        inx
        inx
        jmp @event
.endproc

; One frame of a step in progress (event X). AXY16.
.proc Walk
        .a16
        .i16
        lda f:ch_moving, x
        sec
        sbc f:ch_step, x
        sta f:ch_moving, x
        beq @stop
        lda f:ch_anim, x
        clc
        adc f:ch_step, x
        sta f:ch_anim, x
        .repeat ::ANIM_SHIFT
        lsr a
        .endrepeat
        and #3
        asl a
        tay
        lda WalkCycle, y
        sta f:ch_frame, x
        bra Position
@stop:
        lda #0
        sta f:ch_anim, x
        lda #1
        sta f:ch_frame, x
        ; fall through
.endproc

; Pixel position of event X from its target cell and the quarter pixels still
; to go (it comes from the cell behind it, against the step's facing). AXY16.
.proc Position
        .a16
        .i16
        lda ev_x, x
        asl a
        asl a
        asl a
        asl a
        sta f:ch_px, x
        lda ev_y, x
        asl a
        asl a
        asl a
        asl a
        sta f:ch_py, x
        lda f:ch_moving, x
        clc
        adc #3
        lsr a
        lsr a                           ; pixels still to go (rounded up)
        sta ch_tmp
        lda f:ch_dir, x
        cmp #FACING_LEFT
        beq @add_x
        cmp #FACING_UP
        beq @add_y
        pha
        lda ch_tmp                      ; down and right: the cell behind is smaller
        eor #$FFFF
        inc a
        sta ch_tmp
        pla
        cmp #FACING_RIGHT
        beq @add_x
@add_y: lda ch_tmp
        clc
        adc f:ch_py, x
        sta f:ch_py, x
        rts
@add_x: lda ch_tmp
        clc
        adc f:ch_px, x
        sta f:ch_px, x
        rts
.endproc

; Quarter pixels per frame of speed A (1-6; others: normal). Keeps X. Any D.
.proc Chars_SpeedQuarters
        .a16
        .i16
        cmp #7
        bcc :+
        lda #0
:       phx
        asl a
        tax
        lda f:SpeedQuarters, x
        plx
        rts
.endproc

; Try to step event X (× 2) toward facing A. Carry set if blocked (it only turns).
; AXY16, D = 0.
.proc TryMove
        .a16
        .i16
        stx ch_i
        sta f:ch_facing, x
        asl a
        sta ch_tmp2                     ; facing × 2
        lda ev_x, x
        sta mt_mx
        lda ev_y, x
        sta mt_my
        jsr Map_CellIndex
        bcc :+
        jmp @blocked
:       lda f:map_collision, x
        ldy ch_tmp2
        and WallOut, y
        beq :+
        jmp @blocked
:       ldx ch_i
        lda ev_x, x
        clc
        adc CellDx, y
        sta mt_mx
        lda ev_y, x
        clc
        adc CellDy, y
        sta mt_my
        jsr Map_CellIndex
        bcc :+
        jmp @blocked
:       lda f:map_collision, x
        ldy ch_tmp2
        and WallIn, y
        beq :+
        jmp @blocked
:       ldx ch_i
        lda f:ch_class, x
        cmp #CLASS_SAME
        bne @free
        lda mt_mx                       ; the player's cell
        cmp pl_x
        bne :+
        lda mt_my
        cmp pl_y
        beq @blocked
:       ldx #0                          ; other "same" events
@other:
        txa
        lsr a
        cmp ev_count
        bcs @free_x
        cpx ch_i
        beq @next
        lda ev_page, x
        cmp #$FFFF
        beq @next
        lda ev_flags, x
        and #EVF_ERASED
        bne @next
        lda f:ch_class, x
        cmp #CLASS_SAME
        bne @next
        lda ev_x, x
        cmp mt_mx
        bne @next
        lda ev_y, x
        cmp mt_my
        beq @blocked
@next:
        inx
        inx
        bra @other
@free_x:
        ldx ch_i
@free:
        lda mt_mx
        sta ev_x, x
        lda mt_my
        sta ev_y, x
        lda ch_tmp2
        lsr a
        sta f:ch_dir, x
        lda #STEP_QUARTERS
        sta f:ch_moving, x
        lda f:ch_rlo, x                 ; a command route's speed, else the page's
        beq @own
        lda f:ch_rspeed, x
        bne @speed
@own:   lda f:ch_speed, x
@speed: sta f:ch_step, x
        clc
        rts
@blocked:
        ldx ch_i
        sec
        rts
.endproc

; Execute the next step of the command route of X (event × 2 or PLAYER). AXY16, D = 0.
.proc CommandStep
        .a16
        .i16
        stx ch_i
        lda f:ch_rlo, x
        sta ch_ptr
        lda f:ch_rbank, x
        sta ch_ptr + 2
        lda [ch_ptr]
        and #$00FF
        jsr DoStep                      ; carry set: blocked, try again
        bcc @advance
        ldx ch_i
        lda f:ch_rflags, x
        and #ROUTE_SKIP
        bne @advance
        rts
@advance:
        ldx ch_i
        lda f:ch_rlo, x
        inc a
        sta f:ch_rlo, x
        lda f:ch_rleft, x
        dec a
        sta f:ch_rleft, x
        bne @done
        lda f:ch_rflags, x
        and #ROUTE_REPEAT
        beq @finished
        lda f:ch_rstart, x
        sta f:ch_rlo, x
        lda f:ch_rcount, x
        sta f:ch_rleft, x
        rts
@finished:
        lda #0
        sta f:ch_rlo, x
        cpx #PLAYER
        bne @done
        stz ch_player_route
@done:
        rts
.endproc

; Execute the next step of event X's page route (repeating, blocked steps skipped).
.proc PageStep
        .a16
        .i16
        stx ch_i
        lda f:ch_plo, x
        sta ch_ptr
        A8
        lda ev_blob + 2
        sta ch_ptr + 2
        A16
        lda [ch_ptr]
        and #$00FF
        jsr DoStep
        ldx ch_i
        lda f:ch_plo, x
        inc a
        sta f:ch_plo, x
        lda f:ch_pleft, x
        dec a
        sta f:ch_pleft, x
        bne :+
        lda f:ch_pstart, x
        sta f:ch_plo, x
        lda f:ch_pcount, x
        sta f:ch_pleft, x
:       rts
.endproc

; Step A (MoveStep) for ch_i. Carry set if a move was blocked.
.proc DoStep
        .a16
        .i16
        ldx ch_i
        cmp #STEP_TURN
        bcs @not_move
        asl a
        tay
        lda StepFacing, y
        cpx #PLAYER
        bne :+
        jmp Player_TryStep              ; carry: blocked
:       jmp TryMove
@not_move:
        cmp #STEP_FACE
        bcs @not_turn
        sec
        sbc #STEP_TURN
        asl a
        tay
        lda StepFacing, y
        bra @face
@not_turn:
        bne @wait
        cpx #PLAYER                     ; face the player
        beq @ok
        jsr TowardPlayer
@face:
        cpx #PLAYER
        bne :+
        sta pl_facing
        clc
        rts
:       sta f:ch_facing, x
@ok:
        clc
        rts
@wait:
        lda #WAIT_FRAMES
        sta f:ch_timer, x
        clc
        rts
.endproc

; --- drawing ---------------------------------------------------------------------

; Upload changed frames, then build the OAM: sorted characters, the rest
; hidden. AXY16, D = 0.
.proc Chars_Draw
        .a16
        .i16
        jsr UploadFrames
        stz ch_n
        lda pl_py                       ; the player
        ldy #CLASS_SAME
        ldx #PLAYER
        jsr AddEntry
        ldx #0
@event:
        txa
        lsr a
        cmp ev_count
        bcs @sort
        lda ev_page, x
        cmp #$FFFF
        beq @next
        lda ev_flags, x
        and #EVF_ERASED
        bne @next
        lda f:ch_slot, x
        cmp #$FFFF
        beq @next
        lda f:ch_charset, x
        cmp #$FFFF
        beq @next
        lda f:ch_px, x                  ; on screen?
        clc
        adc #16
        sec
        sbc cam_x
        bmi @next
        cmp #256 + 16
        bcs @next
        lda f:ch_class, x
        tay
        lda f:ch_py, x
        jsr AddEntry
@next:
        inx
        inx
        bra @event

@sort:                                  ; insertion sort by key (ascending)
        ldx #2
@outer:
        cpx ch_n
        bcs @write
        lda ch_keys, x
        sta ch_tmp
        lda ch_ids, x
        sta ch_tmp2
        txy
@inner:
        cpy #0
        beq @place
        lda ch_keys - 2, y
        cmp ch_tmp
        bcc @place
        beq @place
        sta ch_keys, y
        lda ch_ids - 2, y
        sta ch_ids, y
        dey
        dey
        bra @inner
@place:
        lda ch_tmp
        sta ch_keys, y
        lda ch_tmp2
        sta ch_ids, y
        inx
        inx
        bra @outer

@write:
        ldx #0                          ; high table: clear
        lda #0
:       sta oam_buffer + OAM_HIGH, x
        inx
        inx
        cpx #32
        bne :-
        stz ch_oam
        stz ch_obj
        jsl Face_Draw                   ; a message's face: OAM entries 0-8, in front
        ldx #0
@entry:
        cpx ch_n
        bcs @hide
        phx
        lda ch_ids, x
        tax
        jsr WriteCharacter
        plx
        inx
        inx
        bra @entry

@hide:                                  ; the weather, then OBJs used last frame but not now
        jsl Weather_Draw
        lda ch_obj
        pha
        ldx ch_oam
@hide_next:
        lda ch_obj
        cmp ch_used
        bcs @hidden
        A8
        lda #OBJ_HIDDEN
        sta oam_buffer + 1, x
        A16
        inx
        inx
        inx
        inx
        inc ch_obj
        bra @hide_next
@hidden:
        pla
        sta ch_used
        rts
.endproc

; Add a draw list entry: X = index × 2, Y = class, A = pixel y. Visible only
; if the sprite (32 px tall, drawn from y - 16) overlaps the screen.
.proc AddEntry
        .a16
        .i16
        sec
        sbc cam_y
        clc
        adc #16                         ; bottom of the sprite relative to the screen top
        bmi @skip
        cmp #224 + 32
        bcs @skip
        eor #$01FF                      ; lower on screen = smaller key (in front)
        and #$01FF
        sta ch_tmp
        tya
        xba
        asl a                           ; class × 512
        ora ch_tmp
        phx
        ldx ch_n
        sta ch_keys, x
        pla
        sta ch_ids, x
        tax
        inc ch_n
        inc ch_n
@skip:
        rts
.endproc

; Write the two OBJs of character X (index × 2 or PLAYER). AXY16, D = 0.
.proc WriteCharacter
        .a16
        .i16
        cpx #PLAYER
        bne @event
        lda pl_px
        sec
        sbc cam_x
        clc
        adc f:fx_shake                  ; (the screen shake)
        sta ch_sx
        lda pl_py
        sec
        sbc cam_y
        sta ch_sy
        lda pl_facing                   ; tile = TopTile[facing × 3 + frame]
        asl a
        clc
        adc pl_facing
        clc
        adc pl_frame
        asl a
        tay
        lda TopTile, y
        sta ch_tile
        lda #$20                        ; priority 2, palette 0
        sta ch_attr
        bra @write
@event:
        lda f:ch_px, x
        sec
        sbc cam_x
        clc
        adc f:fx_shake
        sta ch_sx
        lda f:ch_py, x
        sec
        sbc cam_y
        sta ch_sy
        lda f:ch_slot, x
        asl a
        tay
        lda SlotTile, y
        sta ch_tile
        lda f:ch_charset, x             ; palette 1 + charset
        inc a
        asl a
        sta ch_attr
        lda f:ch_class, x
        bne :+
        lda #$30                        ; above: priority 3
        bra :++
:       lda #$20
:       ora ch_attr
        sta ch_attr
        lda ch_tile                     ; tile bit 8 = name table bit
        xba
        and #$0001
        ora ch_attr
        sta ch_attr
@write:
        ldx ch_oam
        A8
        lda ch_sx
        sta oam_buffer + 0, x
        sta oam_buffer + 4, x
        lda ch_sy
        sec
        sbc #16
        sta oam_buffer + 1, x
        clc
        adc #16
        sta oam_buffer + 5, x
        lda ch_tile
        sta oam_buffer + 2, x
        clc
        adc #32
        sta oam_buffer + 6, x
        lda ch_attr
        sta oam_buffer + 3, x
        sta oam_buffer + 7, x
        A16
        txa
        clc
        adc #8
        sta ch_oam

        ; high table: size large, X bit 8, for OBJs ch_obj and ch_obj + 1
        lda ch_sx
        xba
        and #$0001                      ; X bit 8
        ora #$0002                      ; large
        sta ch_tmp
        jsr HighBits
        jsr HighBits
        rts
.endproc

; Set the two high-table bits of OBJ ch_obj to ch_tmp and advance ch_obj.
.proc HighBits
        .a16
        .i16
        lda ch_obj
        lsr a
        lsr a
        tax                             ; byte
        lda ch_obj
        and #3
        tay
        lda ch_tmp
:       dey
        bmi :+
        asl a
        asl a
        bra :-
:       A8
        ora oam_buffer + OAM_HIGH, x
        sta oam_buffer + OAM_HIGH, x
        A16
        inc ch_obj
        rts
.endproc

; Forget the frames the slots hold (a battle used OBJ tiles 128-383): the next
; Chars_Draw uploads every event's frame again. AXY16.
.proc Chars_Invalidate
        .a16
        .i16
        lda #$FFFF
        ldx #ENTRIES * 2 - 2
:       sta f:ch_shown, x
        dex
        dex
        bpl :-
        rts
.endproc

; Queue the frames of events whose displayed frame changed. AXY16, D = 0.
.proc UploadFrames
        .a16
        .i16
        ldx #0
@event:
        txa
        lsr a
        cmp ev_count
        bcc :+
        rts
:       stx ch_i
        lda f:ch_slot, x
        cmp #$FFFF
        beq @next
        lda f:ch_charset, x
        cmp #$FFFF
        beq @next
        lda f:ch_facing, x              ; frame k = facing × 3 + frame
        asl a
        clc
        adc f:ch_facing, x
        clc
        adc f:ch_frame, x
        cmp f:ch_shown, x
        beq @next
        sta ch_tmp
        jsr UploadFrame
        bcs @next
        ldx ch_i
        lda ch_tmp
        sta f:ch_shown, x
@next:
        ldx ch_i
        inx
        inx
        bra @event
.endproc

; Queue frame ch_tmp of event ch_i into its slot (4 rows). Carry set if the
; queue was full (the frame is sent again next time).
.proc UploadFrame
        .a16
        .i16
        lda f:ch_charset, x
        asl a
        tay
        lda ch_csinfo, y
        sta ch_tmp2                     ; CharsetInfo
        A8
        ldy #CSINFO_FRAMES + 2
        lda (ch_tmp2), y
        sta core_arg_bank
        A16
        lda ch_tmp                      ; source = frames + k × 256
        xba
        and #$FF00
        ldy #CSINFO_FRAMES
        clc
        adc (ch_tmp2), y
        sta ch_src
        lda f:ch_slot, x                ; destination = VRAM_OBJ + tile × 16
        asl a
        tay
        lda SlotTile, y
        asl a
        asl a
        asl a
        asl a
        clc
        adc #VRAM_OBJ
        sta ch_vram
        ldx #0
@row:
        phx
        lda ch_src
        clc
        adc RowSource, x
        pha
        lda ch_vram
        clc
        adc RowVram, x
        tay
        plx
        lda #64
        jsl Core_QueueVram
        plx
        bcs @full
        inx
        inx
        cpx #8
        bne @row
        clc
        rts
@full:
        sec
        rts
.endproc
