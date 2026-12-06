; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Player character.
;
; - Grid movement: one cell (16 px) per step, RPG Maker style, at the player's
;   own speed (pl_speed, quarter pixels per frame: 1-32, normal 8 = 2 px, so a
;   step takes 8 frames) or the speed of the move route the player follows.
;   pl_moving counts the quarter pixels still to go; the position is computed
;   from the target cell, so every speed ends exactly on the cell. Direction
;   keys are read only between steps; holding a key walks continuously.
; - Collision: a step from A to B in direction d is blocked if A has wall d or
;   B has the opposite wall (edge masks from the compiled collision layer), or
;   if B is outside the map. Facing always changes.
; - Graphics: drawn by chars.s together with the events (Y-sorted OAM).
; - Player_TryStep is shared by the pad and by move routes.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"

.export Player_Init, Player_Place, Player_Update, Player_TryStep
.exportzp pl_x, pl_y, pl_px, pl_py, pl_facing, pl_frame, pl_moving, pl_speed

.importzp mt_mx, mt_my, ch_player_route
.import Map_CellIndex
.import Events_Action, Events_Blocking, Events_Arrived
.import Party_Step, Encounter_Step
.import map_collision: far
.import ch_rspeed: far

FACING_DOWN     = 0
FACING_LEFT     = 1
FACING_RIGHT    = 2
FACING_UP       = 3
STEP_QUARTERS   = 64                    ; a cell (16 px) in quarter pixels
ANIM_SHIFT      = 5                     ; a new walk frame every 8 pixels (32 quarter pixels)
ROUTE_PLAYER    = 64 * 2                ; the player's entry in the route arrays (chars.s)

.segment "ZEROPAGE"
pl_x:           .res 2                  ; cell
pl_y:           .res 2
pl_px:          .res 2                  ; pixel position of the cell's top-left corner
pl_py:          .res 2
pl_facing:      .res 2
pl_frame:       .res 2                  ; 0..2, 1 = standing
pl_moving:      .res 2                  ; quarter pixels left in the current step
pl_speed:       .res 2                  ; own speed: quarter pixels per frame (saved with the game)
pl_step:        .res 2                  ; speed of the current step
pl_anim:        .res 2                  ; quarter pixels walked (walk cycle)

.segment "RODATA"
; per facing (down, left, right, up)
FacingCellDx:   .word 0, .loword(-1), 1, 0
FacingCellDy:   .word 1, 0, 0, .loword(-1)
WallOut:        .word WALL_DOWN, WALL_LEFT, WALL_RIGHT, WALL_UP
WallIn:         .word WALL_UP, WALL_RIGHT, WALL_LEFT, WALL_DOWN
; walk cycle: left foot, stand, right foot, stand
WalkCycle:      .word 0, 1, 2, 1

.segment "CODE"

; Place the player at the project's start position with the start speed.
; AXY16, D = $0000, DBR = $80.
.proc Player_Init
        .a16
        .i16
        lda AssetStart + START_SPEED
        sta pl_speed
        ldx AssetStart + START_X
        ldy AssetStart + START_Y
        lda AssetStart + START_FACING
        ; fall through
.endproc

; Place the player standing on cell (X, Y), facing A. AXY16.
.proc Player_Place
        .a16
        .i16
        and #3
        sta pl_facing
        stx pl_x
        sty pl_y
        txa
        asl a
        asl a
        asl a
        asl a
        sta pl_px
        tya
        asl a
        asl a
        asl a
        asl a
        sta pl_py
        lda #1
        sta pl_frame
        stz pl_moving
        stz pl_anim
        rts
.endproc

; One frame of movement. AXY16.
.proc Player_Update
        .a16
        .i16
        lda pl_moving
        beq @idle

        ; --- continue the current step ---
        sec
        sbc pl_step
        sta pl_moving
        lda pl_anim
        clc
        adc pl_step
        sta pl_anim
        .repeat ::ANIM_SHIFT
        lsr a
        .endrepeat
        and #3
        asl a
        tax
        lda WalkCycle, x
        sta pl_frame
        jsr Position
        lda pl_moving
        bne :+
        jsr Party_Step                  ; the states' effects on the map
        jsr Events_Arrived              ; touch events below/above the player
        jsr Encounter_Step              ; random encounters
:       rts

@idle:
        lda ch_player_route             ; an event moves the player (Chars_Update)
        bne @stand
        lda joy1_pressed                ; A: talk to / examine an event
        bit #PAD_A
        beq :+
        jsr Events_Action
        bcc :+
        jmp @stand
:       ; direction from the pad (one direction at a time)
        lda joy1_held
        bit #PAD_UP
        beq :+
        lda #FACING_UP
        bra @try
:       bit #PAD_DOWN
        beq :+
        lda #FACING_DOWN
        bra @try
:       bit #PAD_LEFT
        beq :+
        lda #FACING_LEFT
        bra @try
:       bit #PAD_RIGHT
        beq @stand
        lda #FACING_RIGHT

@try:
        jsr Player_TryStep
        bcs @stand
        jmp Player_Update               ; first pixel step this frame

@stand:
        lda #1
        sta pl_frame
        stz pl_anim
        rts
.endproc

; Turn to facing A and start a step if nothing blocks it. Carry set if
; blocked (the player only turns). Used by the pad and by move routes. AXY16.
.proc Player_TryStep
        .a16
        .i16
        sta pl_facing
        asl a
        tax                             ; X = facing * 2 (table index)

        ; wall on the way out of the current cell?
        lda pl_x
        sta mt_mx
        lda pl_y
        sta mt_my
        phx
        jsr Map_CellIndex
        bcs @blocked_pull
        lda f:map_collision, x
        plx
        and WallOut, x
        bne @blocked

        ; target cell inside the map and no wall on the way in?
        lda pl_x
        clc
        adc FacingCellDx, x
        sta mt_mx
        lda pl_y
        clc
        adc FacingCellDy, x
        sta mt_my
        phx
        jsr Map_CellIndex
        bcs @blocked_pull
        lda f:map_collision, x
        plx
        and WallIn, x
        bne @blocked
        phx                             ; an event with priority "same" blocks (touch events start)
        jsr Events_Blocking
        plx
        bcs @blocked

        ; start the step: at the route's speed if it has one, else the player's own
        lda mt_mx
        sta pl_x
        lda mt_my
        sta pl_y
        lda #STEP_QUARTERS
        sta pl_moving
        lda ch_player_route
        beq @own
        lda f:ch_rspeed + ROUTE_PLAYER
        bne @speed
@own:   lda pl_speed
@speed: sta pl_step
        clc
        rts

@blocked_pull:
        plx
@blocked:
        lda #1
        sta pl_frame
        stz pl_anim
        sec
        rts
.endproc

; Pixel position from the target cell and the quarter pixels still to go (the
; player comes from the cell behind it, against its facing). AXY16.
.proc Position
        .a16
        .i16
        lda pl_x
        asl a
        asl a
        asl a
        asl a
        sta pl_px
        lda pl_y
        asl a
        asl a
        asl a
        asl a
        sta pl_py
        lda pl_moving
        clc
        adc #3
        lsr a
        lsr a                           ; pixels still to go (rounded up)
        ldx pl_facing
        cpx #FACING_LEFT
        beq @add_x
        cpx #FACING_UP
        beq @add_y
        eor #$FFFF                      ; down and right: the cell behind is smaller
        inc a
        cpx #FACING_RIGHT
        beq @add_x
@add_y: clc
        adc pl_py
        sta pl_py
        rts
@add_x: clc
        adc pl_px
        sta pl_px
        rts
.endproc
