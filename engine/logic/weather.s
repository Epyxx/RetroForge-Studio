; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Weather (C# reference: Compiler/Effects/Weather.cs): rain, snow or falling leaves as 8 × 8
; OBJs after the characters, in screen coordinates. Strength s gives 2 s lanes of 7 particles;
; in a lane they are 32 lines apart and fall at the same speed, so a scanline crosses at most
; one particle per lane (2 s OBJ tiles, checked by the build against the characters). The
; map's weather starts when it is entered, *Set weather* changes it until the next map.
; Tiles: OBJ 384-387 (name table 1), colors: OBJ palette 7 (MAPF_WEATHER: the map leaves it
; free), both uploaded by Weather_Restore whenever the map screen comes back (a menu or a
; battle uses them). Weather_Restore also turns on the translucency of OBJ palettes 4-7 for
; maps with translucent pages (MAPF_TRANSLUCENT: half addition of BG1/BG2 on the sub screen).
;
; Code: segment CODE1 (bank $81), entries called with JSL. AXY16, D = $0000, DBR = $80
; (the draw loop runs with DBR = $7E: low WRAM and the particles in one bank).

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"

.export Weather_EnterMap: far, Weather_Set: far, Weather_Restore: far, Weather_Draw: far
.export wx_kind, wx_n, wx_frame, wx_x, wx_y
.import fx_arg: far, Effects_Base: far
.importzp map_info, ch_oam, ch_obj
.import oam_buffer, shadow_ts, shadow_cgadsub

KIND_NONE       = 0
KIND_RAIN       = 1
KIND_SNOW       = 2
KIND_LEAVES     = 3
PER_LANE        = 7
MAX_PARTICLES   = 6 * PER_LANE
OBJS            = 128
X_RANGE         = 256 * 4               ; quarter pixels
Y_RANGE         = 224 * 4
TILE_RAIN       = 384 & $FF             ; name table 1
TILE_SNOW       = 385 & $FF
TILE_LEAF       = 386 & $FF
ATTRIBUTE       = $30 | 7 << 1 | 1      ; priority 3, palette 7, name table 1
VRAM_TILES      = $6000 + 384 * 16
CGRAM_WEATHER   = 128 + 7 * 16
TS_BG12         = $03                   ; the sub screen for translucency: BG1, BG2
CGADSUB_HALF_OBJ = $40 | $10            ; half addition on OBJ (palettes 4-7)

.segment "BSS7E" : far
wx_kind:        .res 2
wx_n:           .res 2                  ; particles
wx_frame:       .res 2                  ; frames drawn since the weather began
wx_vx:          .res 2                  ; speed in quarter pixels
wx_vy:          .res 2
wx_x:           .res MAX_PARTICLES * 2  ; quarter pixels
wx_y:           .res MAX_PARTICLES * 2
wx_ph:          .res MAX_PARTICLES * 2  ; sway phase: 4 k + 7 l
wx_odd:         .res MAX_PARTICLES * 2  ; leaves: k & 1
wx_left:        .res 2                  ; particles still to draw
wx_tile:        .res 2
wx_sx:          .res 2
wx_l:           .res 2
wx_k:           .res 2
wx_lx:          .res 2                  ; a lane's first x and y (pixels)
wx_ly:          .res 2
wx_px:          .res 2
wx_py:          .res 2

.segment "CODE1"

.include "weather.inc"

; A map was loaded: its own weather.
.proc Weather_EnterMap
        .a16
        .i16
        ldy #MAPINFO_WEATHER
        lda (map_info), y
        and #$00FF
        sta f:fx_arg
        iny
        lda (map_info), y
        and #$00FF
        sta f:fx_arg + 2
        ; fall through
.endproc

; fx_arg: kind, strength (1-3). The particles start where they begin in every weather.
.proc Weather_Set
        .a16
        .i16
        lda f:fx_arg
        sta f:wx_kind
        asl a
        asl a
        tax
        lda f:Speeds, x
        sta f:wx_vx
        lda f:Speeds + 2, x
        sta f:wx_vy
        lda #0
        sta f:wx_frame
        sta f:wx_n
        lda f:wx_kind
        bne :+
        rtl
:       lda f:fx_arg + 2                ; 14 × strength
        asl a
        sta f:wx_l                      ; (lanes)
        asl a
        asl a
        asl a
        sec
        sbc f:wx_l
        sta f:wx_n
        ldx #0                          ; particle × 2
        lda #0
        sta f:wx_lx
        sta f:wx_ly
        sta f:wx_px                     ; 7 l
@lane:  lda f:wx_lx
        sta f:wx_sx
        lda f:wx_ly
        sta f:wx_py
        lda #0
        sta f:wx_k
@particle:
        lda f:wx_sx                     ; x = (61 l + 97 k) mod 256
        asl a
        asl a
        sta f:wx_x, x
        lda f:wx_py                     ; y = (11 l + 32 k) mod 224
        asl a
        asl a
        sta f:wx_y, x
        lda f:wx_k                      ; phase 4 k + 7 l, odd k
        asl a
        asl a
        clc
        adc f:wx_px
        sta f:wx_ph, x
        lda f:wx_k
        and #1
        sta f:wx_odd, x
        lda f:wx_sx
        clc
        adc #97
        and #$FF
        sta f:wx_sx
        lda f:wx_py
        clc
        adc #32
        cmp #224
        bcc :+
        sbc #224
:       sta f:wx_py
        inx
        inx
        lda f:wx_k
        inc a
        sta f:wx_k
        cmp #PER_LANE
        bne @particle
        txa
        lsr a
        cmp f:wx_n
        bcs @done
        lda f:wx_lx                     ; the next lane
        clc
        adc #61
        and #$FF
        sta f:wx_lx
        lda f:wx_ly
        clc
        adc #11
        sta f:wx_ly
        lda f:wx_px
        clc
        adc #7
        sta f:wx_px
        jmp @lane
@done:  rtl
Speeds: .word 0, 0, .loword(-8), 24, 0, 3, 5, 4
.endproc

; The map screen comes back (forced blank): the particles' tiles and colors, the translucency.
.proc Weather_Restore
        .a16
        .i16
        ldy #MAPINFO_WEATHER + 2
        lda (map_info), y
        and #MAPF_WEATHER
        beq @translucent
        A8
        lda #^WeatherTiles
        sta core_arg_bank
        stz core_arg_mode
        A16
        lda #4 * 32
        ldx #.loword(WeatherTiles)
        ldy #VRAM_TILES
        jsl Core_VramNow
        lda #32
        ldx #.loword(WeatherPalette)
        ldy #CGRAM_WEATHER
        jsl Effects_Base                ; (the palettes' own colors for the effects)
        jsl Core_CgramNow
@translucent:
        A8
        stz shadow_ts
        stz shadow_cgadsub
        A16
        ldy #MAPINFO_WEATHER + 2
        lda (map_info), y
        and #MAPF_TRANSLUCENT
        beq :+
        A8
        lda #TS_BG12
        sta shadow_ts
        lda #CGADSUB_HALF_OBJ
        sta shadow_cgadsub
        A16
:       rtl
.endproc

; After the characters (Chars_Draw): move the particles and write them from OAM byte ch_oam,
; as many as the OBJs left (128 - ch_obj) allow. AXY16, D = 0.
.proc Weather_Draw
        .a16
        .i16
        lda f:wx_n
        bne :+
        rtl
:       sta f:wx_left
        lda #OBJS                       ; at most the OBJs left
        sec
        sbc ch_obj
        cmp f:wx_left
        bcs :+
        sta f:wx_left
:       lda f:wx_left
        bne :+
        rtl
:       phb
        pea $7E7E
        plb
        plb
        lda .loword(wx_frame)
        inc a
        sta .loword(wx_frame)
        lda .loword(wx_kind)            ; this frame's tile: rain, snow, the leaves' flip
        cmp #KIND_RAIN
        bne :+
        lda #TILE_RAIN
        bra @tile
:       cmp #KIND_SNOW
        bne :+
        lda #TILE_SNOW
        bra @tile
:       lda .loword(wx_frame)
        lsr a
        lsr a
        lsr a
        and #1
        clc
        adc #TILE_LEAF
@tile:  sta .loword(wx_tile)
        ldy ch_oam
        ldx #0
@particle:
        lda .loword(wx_x), x            ; move
        clc
        adc .loword(wx_vx)
        and #X_RANGE - 1
        sta .loword(wx_x), x
        lda .loword(wx_y), x
        clc
        adc .loword(wx_vy)
        cmp #Y_RANGE
        bcc :+
        sbc #Y_RANGE
:       sta .loword(wx_y), x
        lsr a                           ; y / 4 - 8
        lsr a
        sec
        sbc #8
        A8
        sta .loword(oam_buffer) + 1, y
        A16
        lda .loword(wx_kind)            ; sway: leaves Sway[(frame + phase) mod 32], snow half
        cmp #KIND_SNOW
        bcs @sway
        lda #0
        bra @x
@sway:  lda .loword(wx_frame)
        clc
        adc .loword(wx_ph), x
        and #31
        phx
        tax
        lda f:WeatherSway, x
        plx
        and #$00FF
        cmp #$80
        bcc :+
        ora #$FF00
:       pha
        lda .loword(wx_kind)
        cmp #KIND_SNOW
        bne :+
        pla
        cmp #$8000                      ; halved, rounded down
        ror a
        bra @x
:       pla
@x:     sta .loword(wx_sx)
        lda .loword(wx_x), x
        lsr a
        lsr a
        clc
        adc .loword(wx_sx)
        A8
        sta .loword(oam_buffer), y
        A16
        lda .loword(wx_kind)            ; leaves: odd particles flip the other way
        cmp #KIND_LEAVES
        bne :+
        lda .loword(wx_tile)
        eor .loword(wx_odd), x
        bra :++
:       lda .loword(wx_tile)
:       A8
        sta .loword(oam_buffer) + 2, y
        lda #ATTRIBUTE
        sta .loword(oam_buffer) + 3, y
        A16
        iny
        iny
        iny
        iny
        inx
        inx
        lda .loword(wx_left)
        dec a
        sta .loword(wx_left)
        beq :+
        jmp @particle
:       sty ch_oam
        txa
        lsr a
        clc
        adc ch_obj
        sta ch_obj
        plb
        rtl
.endproc
