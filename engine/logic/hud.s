; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; The HUD on the map screen (C# reference: Compiler/Menus/HudLayout.cs).
;
; - A window on BG3 in a corner (AssetHud: place, size, tilemap rows built by the
;   build) with a line per value: the gold, the party leader's HP / Max HP and
;   MP / Max MP. The terms' tiles are BG3 tiles 484+, the menu digits ("0123456789
;   -/:", upper and lower tile each) tiles 228-255. A value is written as digit
;   cells into hud_buf when it changed, and the rows are queued.
; - The map's name: after entering a map with a name (and only when the map
;   changed) a window at the top shows it for NAME_FRAMES frames; its strip goes into
;   the message window's text tiles (128+ upper half, 384+ lower half), which are
;   free while no message is open. The HUD waits until the name has gone.
; - Both are hidden while a message or choice is open: Text_Show and Text_Choices
;   call Hud_Hide before they queue anything, so the cleared rows are sent first.
;   Rows are cleared from text_blank (zeros).
; - The HUD is hidden while game_flags has FLAG_NO_HUD (Show/hide HUD; saved).
;
; Code: segment CODE1 (bank $81), entries called with JSL. AXY16, D = $0000, DBR = $80.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "party.inc"

.export Hud_Load: far, Hud_EnterMap: far, Hud_Hide: far, Hud_Frame: far
.export hud_shown
.import Party_Parameter
.importzp text_state, map_index
.import text_tiles: far, text_blank: far

VRAM_BG3_CHR    = $4000
VRAM_BG3_MAP    = $4800
DIGIT_TILE      = 228
LABEL_TILE      = 484
NAME_UPPER      = 128
NAME_LOWER      = 384
SKIN_TILE       = 96
ATTR            = $2000 | (1 << 10)     ; priority, palette 1
DIGIT_BYTES     = 14 * 2 * 16
BLANK           = 10                    ; the digit table's space
SLASH           = 12
NAME_ROW        = 2
NAME_FRAMES     = 150                   ; HudSettings.NameFrames
ROW_BYTES       = 64
MAX_LINES       = 3

SHOWN_OFF       = 0
SHOWN_HUD       = 1
SHOWN_NAME      = 2

.segment "BSS7E" : far
hud_shown:      .res 2                  ; what is on screen: SHOWN_*
hud_timer:      .res 2                  ; frames the name still shows
hud_last_map:   .res 2                  ; the map the name was shown for
hud_name_h:     .res 2                  ; rows of the name window
hud_name_x:     .res 2
hud_name_w:     .res 2
hud_force:      .res 2                  ; non-zero: write every value
hud_dirty:      .res 2                  ; non-zero: queue the rows
hud_next:       .res 2                  ; building: 1 + the line to write next (0 = built)
hud_gold:       .res 4                  ; values shown
hud_leader:     .res 2
hud_level:      .res 2
hud_hp:         .res 2                  ; HP and MP shown (hud_mp = hud_hp + 2)
hud_mp:         .res 2
hud_val:        .res 4                  ; Decimal: the value
hud_tmp:        .res 2
hud_cnt:        .res 2
hud_actor:      .res 2                  ; the leader's offset in game_actors, $FFFF = none
hud_maxhp:      .res 2                  ; the leader's Max HP and Max MP (for hud_level)
hud_maxmp:      .res 2
hud_hpm:        .res 2                  ; maxima shown (after hud_hp / hud_mp)
hud_mpm:        .res 2
hud_cur:        .res 2
hud_max:        .res 2
hud_n:          .res 2
hud_i:          .res 2
hud_len:        .res 2                  ; characters in hud_text
hud_text:       .res 10 * 2             ; a line's characters (digit table indices)
hud_lead:       .res 2
hud_off:        .res 2                  ; byte offset of the next digit cell in hud_buf
hud_line:       .res 2
hud_k:          .res 2
hud_r:          .res 2
hud_ey:         .res 2
hud_cells:      .res 2
hud_src:        .res 3
hud_buf:        .res 8 * ROW_BYTES      ; the HUD's rows
hud_name:       .res 4 * ROW_BYTES      ; the name window's rows

.segment "CODE1"

; BG3 got its characters again (forced blank): the digits and the terms' tiles; nothing
; of the HUD is on screen.
.proc Hud_Load
        .a16
        .i16
        lda #SHOWN_OFF
        sta f:hud_shown
        lda #0
        sta f:hud_timer
        dec a
        sta f:hud_last_map              ; the next map shows its name
        A8
        lda f:AssetHud + HUD_FLAGS
        A16
        and #HUDF_LINES
        beq @done
        A8
        lda f:AssetMenu + MENU_DIGITS + 2
        sta core_arg_bank
        stz core_arg_mode
        A16
        lda f:AssetMenu + MENU_DIGITS
        tax
        lda #DIGIT_BYTES
        ldy #VRAM_BG3_CHR + DIGIT_TILE * 8
        jsl Core_VramNow
        lda f:AssetHud + HUD_LABELS_SIZE
        beq @done
        A8
        lda f:AssetHud + HUD_LABELS + 2
        sta core_arg_bank
        A16
        lda f:AssetHud + HUD_LABELS
        tax
        lda f:AssetHud + HUD_LABELS_SIZE
        ldy #VRAM_BG3_CHR + LABEL_TILE * 8
        jsl Core_VramNow
@done:
        rtl
.endproc

; A map was loaded (forced blank; A = 1) or the map screen came back after a battle
; (A = 0): clears what was shown and shows the map's name (A = 1, a new map with a
; name) or the HUD at once.
.proc Hud_EnterMap
        .a16
        .i16
        pha
        jsr Clear                       ; (VRAM now)
        pla
        beq @hud
        lda map_index
        cmp f:hud_last_map
        beq @hud
        sta f:hud_last_map
        A8
        lda f:AssetHud + HUD_FLAGS
        A16
        and #HUDF_NAME
        beq @hud
        lda map_index                   ; the map's name strip
        asl a
        clc
        adc f:AssetMenu + MENU_MAP_NAMES
        tax
        lda f:$800000, x
        cmp #NO_STRIP
        beq @hud
        jsr LoadName
        lda #NAME_FRAMES
        sta f:hud_timer
        lda #SHOWN_NAME
        sta f:hud_shown
        jsr NameArea
        jmp Now
@hud:
        lda #0
        sta f:hud_timer
        jsr Wanted
        bcc @done
        lda #SHOWN_HUD
        sta f:hud_shown
        jsr Build
        jsr HudArea
        jmp Now
@done:
        rtl
Now:                                    ; A = bytes, X = source, Y = VRAM
        pha
        A8
        lda #$7E
        sta core_arg_bank
        stz core_arg_mode
        A16
        pla
        jsl Core_VramNow
        rtl
.endproc

; A message or choice opens: the HUD and the name go (queued before the window).
.proc Hud_Hide
        .a16
        .i16
        lda #0
        sta f:hud_timer
        lda f:hud_shown
        beq @done
        jsr Erase
@done:
        rtl
.endproc

; Once per frame on the map: the name's time, the HUD's values, showing and hiding.
.proc Hud_Frame
        .a16
        .i16
        lda text_state
        bne @exit                       ; (Hud_Hide cleared everything)
        lda f:hud_shown
        cmp #SHOWN_NAME
        bne @hud
        lda f:hud_timer
        dec a
        sta f:hud_timer
        beq @name                       ; the name stays until then
@exit:  rtl
@name:  jsr Erase
@hud:
        jsr Wanted
        bcs @want
        lda f:hud_shown
        beq @done
        jsr Erase                       ; (hidden by Show/hide HUD)
        rtl
@want:
        lda f:hud_shown
        bne @update
        lda #SHOWN_HUD                  ; one step per frame: the rows, then each line
        sta f:hud_shown
        jsr Rows
        lda #1
        sta f:hud_next
        rtl
@update:
        lda f:hud_next
        beq @values
        dec a
        sta f:hud_line
        lda #1
        sta f:hud_force
        jsr LeaderCheck
        jsr Line
        lda f:hud_next
        inc a
        sta f:hud_next
        dec a
        A8
        cmp f:AssetHud + HUD_LINES
        A16
        bne @done
        lda #0
        sta f:hud_next
        bra @queue
@values:
        lda #0
        sta f:hud_force
        jsr Values
        lda f:hud_dirty
        beq @done
@queue:
        jsr HudArea
        pha
        A8
        lda #$7E
        sta core_arg_bank
        A16
        pla
        jsl Core_QueueVram
@done:
        rtl
.endproc

; Carry set if the HUD should show: it has lines and is not hidden.
.proc Wanted
        .a16
        .i16
        A8
        lda f:AssetHud + HUD_FLAGS
        A16
        and #HUDF_LINES
        beq @no
        lda f:game_flags
        and #FLAG_NO_HUD
        bne @no
        sec
        rts
@no:    clc
        rts
.endproc

; A = bytes, X = hud_buf, Y = VRAM address of the HUD's rows.
.proc HudArea
        .a16
        .i16
        lda f:AssetHud + HUD_Y
        and #$00FF
        jsr RowAddress
        tay
        lda f:AssetHud + HUD_H
        and #$00FF
        jsr RowsBytes
        ldx #.loword(hud_buf)
        rts
.endproc

; A = bytes, X = hud_name, Y = VRAM address of the name's rows.
.proc NameArea
        .a16
        .i16
        lda #NAME_ROW
        jsr RowAddress
        tay
        lda f:hud_name_h
        jsr RowsBytes
        ldx #.loword(hud_name)
        rts
.endproc

.proc RowAddress
        .a16
        asl a                           ; row × 32 + map
        asl a
        asl a
        asl a
        asl a
        clc
        adc #VRAM_BG3_MAP
        rts
.endproc

.proc RowsBytes
        .a16
        asl a                           ; rows × 64
        asl a
        asl a
        asl a
        asl a
        asl a
        rts
.endproc

; Queues zeros over what is shown; nothing is shown then.
.proc Erase
        .a16
        .i16
        lda f:hud_shown
        cmp #SHOWN_NAME
        bne :+
        jsr NameArea
        bra @queue
:       jsr HudArea
@queue:
        ldx #.loword(text_blank)        ; zeros (at least 8 rows)
        pha
        A8
        lda #^text_blank
        sta core_arg_bank
        A16
        pla
        jsl Core_QueueVram
        lda #SHOWN_OFF
        sta f:hud_shown
        lda #0
        sta f:hud_next
        rts
.endproc

; Forced blank: zeros over what is shown (VRAM now).
.proc Clear
        .a16
        .i16
        lda f:hud_shown
        beq @done
        cmp #SHOWN_NAME
        bne :+
        jsr NameArea
        bra @now
:       jsr HudArea
@now:
        ldx #.loword(text_blank)
        pha
        A8
        lda #^text_blank
        sta core_arg_bank
        stz core_arg_mode
        A16
        pla
        jsl Core_VramNow
        lda #SHOWN_OFF
        sta f:hud_shown
@done:
        rts
.endproc

; hud_buf: the rows from the build and every value.
.proc Build
        .a16
        .i16
        jsr Rows
        lda #1
        sta f:hud_force
        bra Values
.endproc

; hud_buf: the rows from the build, without values.
.proc Rows
        .a16
        .i16
        lda #0
        sta f:hud_next
        A8
        lda f:AssetHud + HUD_ROWS + 2
        sta core_arg_bank
        lda #$7E
        sta core_arg_mode
        A16
        lda f:AssetHud + HUD_H
        and #$00FF
        jsr RowsBytes
        pha
        lda f:AssetHud + HUD_ROWS
        tax
        pla
        ldy #.loword(hud_buf)
        jsl Core_CopyToWram
        rts
.endproc

; Writes the values that changed (all with hud_force) into hud_buf; hud_dirty tells.
.proc Values
        .a16
        .i16
        lda #0
        sta f:hud_dirty
        jsr LeaderCheck
        lda #0
        sta f:hud_line
@line:
        lda f:AssetHud + HUD_LINES
        and #$00FF
        cmp f:hud_line
        beq @done
        jsr Line
        lda f:hud_line
        inc a
        sta f:hud_line
        bra @line
@done:
        rts
.endproc

; Writes value line hud_line (if it changed or with hud_force).
.proc Line
        .a16
        .i16
        lda f:hud_line                  ; × 3
        asl a
        clc
        adc f:hud_line
        tax
        lda f:AssetHud + HUD_LINE + 1, x
        sta f:hud_off
        lda f:AssetHud + HUD_LINE, x
        and #$00FF
        beq @gold
        cmp #HUDV_HP
        beq @hp
        lda #2                          ; MP
        bra @stat
@hp:    lda #0
@stat:  jmp Stat
@gold:  jmp Gold
.endproc

.proc Gold
        .a16
        .i16
        lda f:hud_force
        bne @write
        lda f:game_gold
        cmp f:hud_gold
        bne @write
        lda f:game_gold + 2
        and #$00FF
        cmp f:hud_gold + 2
        beq @done
@write:
        lda #0
        sta f:hud_len
        lda f:game_gold
        sta f:hud_gold
        sta f:hud_val
        lda f:game_gold + 2
        and #$00FF
        sta f:hud_gold + 2
        sta f:hud_val + 2
        ldy #6
        jsr Digits
        ldy #6
        jsr Emit
        lda #1
        sta f:hud_dirty
@done:
        rts
.endproc

; The leader (first party member, 0 = none): hud_actor = its offset in game_actors
; ($FFFF = none); its Max HP and Max MP again when the leader or its level changed.
.proc LeaderCheck
        .a16
        .i16
        lda f:game_party_size
        and #$00FF
        beq :+
        lda f:game_party
        and #$00FF
:       cmp f:hud_leader
        beq :+
        sta f:hud_leader
        lda #$FFFF
        sta f:hud_level
:       lda f:hud_leader
        bne :+
        lda #$FFFF
        sta f:hud_actor
        rts
:       dec a                           ; (id - 1) × ACTOR_SIZE
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        sta f:hud_actor
        tax
        lda f:game_actors + ACT_LEVEL, x
        cmp f:hud_level
        beq @done
        sta f:hud_level
        lda f:hud_leader
        ldx #0                          ; Max HP
        CALL80 Party_Parameter
        sta f:hud_maxhp
        lda f:hud_leader
        ldx #1                          ; Max MP
        CALL80 Party_Parameter
        sta f:hud_maxmp
@done:
        rts
.endproc

; A line "value/max" of the leader: A = 0 HP, 2 MP; blank without a party.
.proc Stat
        .a16
        .i16
        sta f:hud_k
        lda f:hud_actor
        cmp #$FFFF
        beq @none
        clc
        adc f:hud_k
        tax
        lda f:game_actors + ACT_HP, x   ; (ACT_MP = ACT_HP + 2)
        sta f:hud_cur
        lda f:hud_k
        tax
        lda f:hud_maxhp, x              ; (hud_maxmp = hud_maxhp + 2)
        bra @compare
@none:
        sta f:hud_cur                   ; $FFFF: blank
@compare:
        sta f:hud_max
        lda f:hud_k
        tax
        lda f:hud_force
        bne @write
        lda f:hud_cur
        cmp f:hud_hp, x                 ; (hud_mp = hud_hp + 2)
        bne @write
        lda f:hud_max
        cmp f:hud_hpm, x
        beq @done
@write:
        lda f:hud_cur
        sta f:hud_hp, x
        lda f:hud_max
        sta f:hud_hpm, x
        lda #1
        sta f:hud_dirty
        lda #0
        sta f:hud_len
        lda f:hud_k                     ; digits: 4 for HP, 3 for MP
        lsr a
        eor #1
        clc
        adc #3
        sta f:hud_n
        lda f:hud_cur
        cmp #$FFFF
        beq @emit                       ; no party: blank
        sta f:hud_val
        lda #0
        sta f:hud_val + 2
        lda f:hud_n
        tay
        jsr Digits
        lda #SLASH
        jsr Append
        lda f:hud_max
        sta f:hud_val
        lda #0
        sta f:hud_val + 2
        lda f:hud_n
        tay
        jsr Digits
@emit:
        lda f:hud_n                     ; the field: 2 × digits + 1 cells
        asl a
        inc a
        tay
        jsr Emit
@done:
        rts
.endproc

; hud_val (up to 24 bits, less than 10^Y) appended to hud_text as decimal digits
; (without leading zeros, at least one).
.proc Digits
        .a16
        .i16
        lda #0
        sta f:hud_lead
        tya                             ; powers from 10^(Y-1): index (6 - Y) × 2
        eor #$FFFF
        clc
        adc #7
        asl a
        tax
@power:
        ldy #0                          ; the digit
        lda f:hud_val + 2
        ora f:PowersHigh, x
        bne @sub                        ; 24 bits
        lda f:hud_val                   ; 16 bits: the value stays in A
@sub16:
        cmp f:PowersLow, x
        bcc @end16
        sbc f:PowersLow, x              ; (carry set)
        iny
        bra @sub16
@end16:
        sta f:hud_val
        bra @digit
@sub:
        lda f:hud_val
        sec
        sbc f:PowersLow, x
        sta f:hud_tmp
        lda f:hud_val + 2
        sbc f:PowersHigh, x
        bcc @digit
        sta f:hud_val + 2
        lda f:hud_tmp
        sta f:hud_val
        iny
        bra @sub
@digit:
        tya
        sta f:hud_cnt
        bne @show
        cpx #5 * 2                      ; the ones
        beq @show
        lda f:hud_lead
        beq @skip                       ; a leading zero
@show:
        lda #1
        sta f:hud_lead
        lda f:hud_cnt
        jsr Append
@skip:
        inx
        inx
        cpx #6 * 2
        bne @power
        rts
.endproc

; Character A (digit table index) at the end of hud_text. X and Y are kept.
.proc Append
        .a16
        .i16
        phx
        pha
        lda f:hud_len
        asl a
        tax
        pla
        sta f:hud_text, x
        lda f:hud_len
        inc a
        sta f:hud_len
        plx
        rts
.endproc

; hud_text right-aligned in a field of Y cells from hud_off on (blanks in front).
.proc Emit
        .a16
        .i16
        tya
        sec
        sbc f:hud_len
        tay
        beq @text
@blank:
        lda #BLANK
        jsr Cell
        dey
        bne @blank
@text:
        lda #0
        sta f:hud_i
@next:
        lda f:hud_i
        cmp f:hud_len
        beq @done
        asl a
        tax
        lda f:hud_text, x
        jsr Cell
        lda f:hud_i
        inc a
        sta f:hud_i
        bra @next
@done:
        rts
.endproc

; Digit table character A into the cell at hud_off (upper and lower half); hud_off moves on.
.proc Cell
        .a16
        .i16
        phy
        asl a
        clc
        adc #ATTR | DIGIT_TILE
        pha
        lda f:hud_off
        tax
        pla
        sta f:hud_buf, x
        inc a
        sta f:hud_buf + ROW_BYTES, x
        inx
        inx
        txa
        sta f:hud_off
        ply
        rts
.endproc

; The current map's name strip (A) into the text tiles and its window into hud_name
; (forced blank).
.proc LoadName
        .a16
        .i16
        asl a                           ; strip record: far address, cells (+ STRIP_RFLZ)
        asl a
        clc
        adc f:AssetMenu + MENU_STRIPS
        tax
        lda f:$800000, x
        sta f:hud_src
        lda f:$800000 + 2, x
        sta f:hud_src + 2               ; (bank, cells)
        xba
        and #$00FF
        sta f:hud_cells
        bit #STRIP_RFLZ
        beq @raw
        and #.loword(~STRIP_RFLZ)
        sta f:hud_cells
        A8
        lda f:hud_src + 2
        sta core_arg_bank
        lda #^text_tiles
        sta core_arg_mode
        A16
        lda f:hud_src
        tax
        ldy #.loword(text_tiles)
        jsl Core_Decompress
        lda #.loword(text_tiles)
        sta f:hud_src
        A8
        lda #^text_tiles
        sta f:hud_src + 2
        A16
@raw:
        A8
        lda f:hud_src + 2
        sta core_arg_bank
        stz core_arg_mode
        A16
        lda f:hud_cells                 ; bytes per half: cells × 16
        asl a
        asl a
        asl a
        asl a
        sta f:hud_tmp
        lda f:hud_src
        tax
        lda f:hud_tmp
        ldy #VRAM_BG3_CHR + NAME_UPPER * 8
        jsl Core_VramNow
        lda f:hud_src
        clc
        adc f:hud_tmp
        tax
        lda f:hud_tmp
        ldy #VRAM_BG3_CHR + NAME_LOWER * 8
        jsl Core_VramNow

        ; the window: cells + 2 (+ 2 with a frame) wide, 2 (4) rows, centered
        lda #2
        sta f:hud_name_h
        lda f:hud_cells
        inc a
        inc a
        sta f:hud_name_w
        A8
        lda f:AssetHud + HUD_FLAGS
        A16
        and #HUDF_FRAME
        beq :+
        lda #4
        sta f:hud_name_h
        lda f:hud_name_w
        inc a
        inc a
        sta f:hud_name_w
:       lda #32
        sec
        sbc f:hud_name_w
        lsr a
        sta f:hud_name_x
        lda #4 * ROW_BYTES              ; empty rows
        ldx #.loword(text_blank)
        ldy #.loword(hud_name)
        jsr CopyWram
        lda #0                          ; row r
        sta f:hud_r
@row:
        lda #1                          ; edge row: 0 top, 1 middle, 2 bottom
        sta f:hud_ey
        A8
        lda f:AssetHud + HUD_FLAGS
        A16
        and #HUDF_FRAME
        beq @cells
        lda f:hud_r
        bne :+
        lda #0
        sta f:hud_ey
        bra @cells
:       inc a
        cmp f:hud_name_h
        bne @cells
        lda #2
        sta f:hud_ey
@cells:
        lda f:hud_r                     ; X = row × 64 + x × 2
        jsr RowsBytes
        sta f:hud_tmp
        lda f:hud_name_x
        asl a
        clc
        adc f:hud_tmp
        tax
        lda #0
        sta f:hud_k                     ; column
@col:
        lda #5                          ; fill
        sta f:hud_tmp
        A8
        lda f:AssetHud + HUD_FLAGS
        A16
        and #HUDF_FRAME
        beq @put
        lda f:hud_ey                    ; ey × 4 + ex
        asl a
        asl a
        sta f:hud_tmp
        lda f:hud_k
        beq @put                        ; ex 0
        inc a
        cmp f:hud_name_w
        beq @right
        lda f:hud_tmp
        inc a
        sta f:hud_tmp
        bra @put
@right: lda f:hud_tmp
        inc a
        inc a
        sta f:hud_tmp
@put:
        lda f:hud_tmp
        clc
        adc #ATTR | SKIN_TILE
        sta f:hud_name, x
        inx
        inx
        lda f:hud_k
        inc a
        sta f:hud_k
        cmp f:hud_name_w
        bne @col
        lda f:hud_r
        inc a
        sta f:hud_r
        cmp f:hud_name_h
        beq :+
        jmp @row
:
        ; the name's cells
        lda #0                          ; X = text row × 64 + (x + 1 (+ 1)) × 2
        sta f:hud_tmp
        lda f:hud_name_x
        inc a
        tay
        A8
        lda f:AssetHud + HUD_FLAGS
        A16
        and #HUDF_FRAME
        beq :+
        iny
        lda #ROW_BYTES
        sta f:hud_tmp
:       tya
        asl a
        clc
        adc f:hud_tmp
        tax
        lda #ATTR | NAME_UPPER
        sta f:hud_k
@name:
        lda f:hud_k
        sta f:hud_name, x
        clc
        adc #NAME_LOWER - NAME_UPPER
        sta f:hud_name + ROW_BYTES, x
        inx
        inx
        lda f:hud_k
        inc a
        sta f:hud_k
        sec
        sbc #ATTR | NAME_UPPER
        cmp f:hud_cells
        bne @name
        rts
.endproc

; A bytes from X (bank $7E) to Y (bank $7E) (MVN).
.proc CopyWram
        .a16
        .i16
        dec a
        phb
        mvn #$7E, #$7E
        plb
        rts
.endproc

.segment "RODATA"
PowersLow:      .word .loword(100000), .loword(10000), 1000, 100, 10, 1
PowersHigh:     .word ^100000, 0, 0, 0, 0, 0
