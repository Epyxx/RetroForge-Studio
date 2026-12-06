; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; The main menu, opened with X on the map: commands (items, skills, equipment,
; status, save, quit), gold and the party (charset, name, level or the state
; with the highest priority, HP, MP); the skills screen (description, the
; member's MP, its skills; used on itself, a member or the party); the items
; screen (description, list, use on one member or the whole party), the
; equipment screen (parameters with a preview, slots, fitting items) and the
; status screen; the save screen (save.s); quit to the title (title.s).
;
; The fixed parts of every screen are layout scripts from the build (AssetMenu
; MENU_LAYOUTS); the places below are the same constants as in
; editor/RetroForge.Compiler/Menus/MenuLayouts.cs, the C# reference is
; MenuScreens.cs.
;
; All routines: AXY16, D = $0000, DBR = $80.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "party.inc"

.export MainMenu_Run
.export DrawLayout, Number, StripAt, TermAt, ItemNameAt, Buzzer, Confirm, BuildInventory   ; for shop.s
.export mm_ids, mm_count

.import Menu_Enter, Menu_Show, Menu_Close, Menu_Update, Menu_Draw, Menu_ClearCanvas, Menu_Swap, Menu_Frame
.import Menu_Window, Menu_Clear, Menu_Strip, Menu_Number, Menu_Palette, Menu_Char
.import Menu_ListDraw, Menu_ListInput, Menu_ListCursor, Menu_ListUncursor, Menu_ListPush, Menu_ListPop
.import Menu_PlaySound
.import mn_x, mn_y, mn_w, mn_h, mn_pal, mn_value
.import ls_x, ls_y, ls_w, ls_rows, ls_count, ls_top, ls_cursor, ls_draw, ls_step, ls_pal
.import Main_FadeIn, Chars_LoadPalettes, Chars_Draw, Events_SwitchOn
.import Party_Parameter, Party_UseItem, Party_ItemRecord, Party_Equip, Party_ActorOffset, Party_ExpToNext
.import Party_TopState, Party_HasState, Party_UseSkill, Party_SkillRecord
.import Save_Available, SaveScreen_Draw, SaveScreen_Loop, Title_Restart
.importzp pt_rec
.import oam_buffer

; layout scripts
LAYOUT_MAIN     = 0
LAYOUT_ITEMS    = 1
LAYOUT_EQUIP    = 2
LAYOUT_STATUS   = 3
LAYOUT_QUIT     = 7
LAYOUT_SKILLS   = 9

; terms (Terms.Catalog order)
TERM_LEVEL      = 1
TERM_HP         = 2
TERM_MP         = 3
TERM_REMOVE     = 17

; main screen
COMMAND_X       = 2
COMMAND_Y       = 1
COMMAND_W       = 7                     ; highlight from COMMAND_X - 1
; command ids (the order of the rows comes from the game settings: MENU_COMMANDS)
CMD_ITEMS       = 0
CMD_EQUIP       = 1
CMD_STATUS      = 2
CMD_SAVE        = 3
CMD_QUIT        = 4
CMD_SKILLS      = 5
GOLD_RIGHT      = 7
GOLD_Y          = 25
GOLD_DIGITS     = 7
PARTY_X         = 9                     ; the party window (for the item targets)
PARTY_Y         = 0
PARTY_W         = 23
PARTY_H         = 28
MEMBER_Y        = 2
MEMBER_ROWS     = 6
MEMBER_LIST_X   = 11                    ; highlight from 10
MEMBER_LIST_W   = 21
NAME_X          = 13
LEVEL_TERM_X    = 24
LEVEL_RIGHT     = 29
LEVEL_DIGITS    = 2
GAUGE_TERM_X    = 13
GAUGE_RIGHT     = 22
GAUGE_DIGITS    = 4
SLASH_X         = 23
GAUGE_MAX_RIGHT = 27
SPRITE_X        = 80                    ; pixels (cell 10)
STATE_X         = 24                    ; the state with the highest priority, in place of the level

; skills
SKILL_NAME_X    = 1
SKILL_NAME_Y    = 5
SKILL_MP_RIGHT  = 25
SKILL_SLASH_X   = 26
SKILL_MP_MAX_RIGHT = 30
SKILL_X         = 2
SKILL_Y         = 9
SKILL_ROWS      = 9
SKILL_W         = 29
SKILL_COST_RIGHT = 28
SKILL_COST_DIGITS = 3

; items
DESC_X          = 1
DESC_Y          = 1
DESC_W          = 30
ITEM_X          = 2
ITEM_Y          = 5
ITEM_ROWS       = 11
ITEM_W          = 29
COLON_X         = 26
COUNT_RIGHT     = 28
COUNT_DIGITS    = 2

; equipment
EQUIP_NAME_X    = 1
EQUIP_NAME_Y    = 1
PARAM_Y         = 5
PARAM_RIGHT     = 9
PREVIEW_RIGHT   = 13
PARAM_DIGITS    = 3
SLOT_LIST_X     = 16                    ; highlight from 15
SLOT_Y          = 5
SLOT_W          = 16
SLOT_ITEM_X     = 22
SLOT_ITEM_W     = 8
EQUIP_ITEM_X    = 2
EQUIP_ITEM_Y    = 17
EQUIP_ITEM_ROWS = 5
EQUIP_ITEM_W    = 29

; quit
QUIT_X          = 11                    ; highlight from 10
QUIT_Y          = 12
QUIT_W          = 12

; status
STATUS_NAME_X   = 2
STATUS_NAME_Y   = 1
STATUS_LEVEL_RIGHT = 21
STATUS_HP_Y     = 4
STATUS_MP_Y     = 6
STATUS_GAUGE_RIGHT = 11
STATUS_SLASH_X  = 12
STATUS_GAUGE_MAX_RIGHT = 16
STATUS_EXP_Y    = 9
STATUS_NEXT_Y   = 11
STATUS_EXP_RIGHT = 16
STATUS_EXP_DIGITS = 7
STATUS_PARAM_Y  = 14
STATUS_PARAM_RIGHT = 13
STATUS_SLOT_Y   = 14
STATUS_SLOT_ITEM_X = 22
STATUS_STATE_X  = 19
STATUS_STATE_Y  = 4
STATUS_STATE_ROWS = 4

PAL_WINDOW      = 1
PAL_DISABLED    = 3
OBJ_TILE        = 384                   ; the charsets' frames: tile 384 + 2 × member
OBJ_PALETTE     = 4                     ; OBJ palettes 4-7
CGRAM_OBJ       = 128
VRAM_OBJ        = $6000
OBJ_HIDDEN      = 240
TM_MENU         = $04
TM_SPRITES      = $10
LIST_MOVED      = 1
LIST_CONFIRM    = 2
LIST_CANCEL     = 3

.segment "BSS"
mm_actor:       .res 2                  ; actor of the equipment or status screen
mm_item:        .res 2
mm_slot:        .res 2
mm_close:       .res 2                  ; non-zero: leave the menu (a switch item was used)
mm_count:       .res 2
mm_i:           .res 2
mm_y:           .res 2
mm_tmp:         .res 4
mm_saved:       .res 2                  ; equipment while a preview is computed
mm_field:       .res 2                  ; state offset of a gauge's value
mm_all:         .res 2                  ; non-zero: the medicine is for the whole party

.segment "BSS7E" : far
mm_ids:         .res 256                ; item list of the screen
mm_user:        .res 2                  ; who uses a skill (drawing the party changes mm_actor)

.segment "RODATA"
Actions:        .addr ItemsCommand, EquipCommand, StatusCommand, SaveCommand, QuitCommand, SkillsCommand
.segment "CODE"

; Run the main menu until it is closed. Called from the map loop.
.proc MainMenu_Run
        .a16
        .i16
        jsr Menu_Enter
        stz mm_close
        jsr UploadCharsets              ; forced blank: frames and palettes once
        jsr DrawMain
        jsr CommandList
        jsr Menu_ListCursor
        jsr Menu_Show
@frame:
        jsr Menu_ListInput
        cmp #LIST_CONFIRM
        beq @confirm
        cmp #LIST_CANCEL
        beq @leave
        jsr Menu_Frame
        bra @frame
@confirm:
        lda ls_cursor
        jsr CommandId
        asl a
        tax
        jsr (Actions, x)
        lda mm_close
        bne @leave
        jsr Menu_Frame
        bra @frame
@leave:
        jsr Menu_Close
        jsr Chars_LoadPalettes
        jsr Chars_Draw
        jmp Main_FadeIn
.endproc

; The command list (cursor kept in ls_cursor by the caller's state).
.proc CommandList
        .a16
        .i16
        lda #COMMAND_X
        sta ls_x
        lda #COMMAND_Y
        sta ls_y
        lda #COMMAND_W
        sta ls_w
        ldx AssetMenu + MENU_COMMANDS   ; count
        lda a:0, x
        sta ls_rows
        sta ls_count
        lda #2
        sta ls_step
        stz ls_top
        stz ls_cursor
        stz ls_draw
        lda #.loword(CommandPalette)
        sta ls_pal
        rts
.endproc

; Command id of row A (MENU_COMMANDS). Clobbers X. AXY16.
.proc CommandId
        .a16
        .i16
        asl a
        clc
        adc AssetMenu + MENU_COMMANDS
        tax
        lda a:2, x
        rts
.endproc

; Palette of the command in row A.
.proc CommandPalette
        .a16
        .i16
        jsr CommandId
        ; fall through
.endproc

; Palette of command id A: saving needs SRAM and may be forbidden.
.proc IdPalette
        .a16
        .i16
        cmp #CMD_SAVE
        bne @yes
        jsr Save_Available
        beq @no
        lda f:game_flags
        and #FLAG_NO_SAVE
        bne @no
@yes:
        lda #PAL_WINDOW
        rts
@no:
        lda #PAL_DISABLED
        rts
.endproc

; Quit: to the title or back (the cursor starts on "back").
.proc QuitCommand
        .a16
        .i16
        jsr Confirm
        jsr Menu_ListPush
        jsr HideSprites
        lda #LAYOUT_QUIT
        jsr DrawLayout
        lda #QUIT_X
        sta ls_x
        lda #QUIT_Y
        sta ls_y
        lda #QUIT_W
        sta ls_w
        lda #2
        sta ls_rows
        sta ls_count
        sta ls_step
        stz ls_top
        lda #1
        sta ls_cursor
        stz ls_draw
        stz ls_pal
        jsr Menu_ListCursor
@frame:
        jsr Menu_Frame
        jsr Menu_ListInput
        cmp #LIST_CANCEL
        beq @back
        cmp #LIST_CONFIRM
        bne @frame
        lda ls_cursor
        bne @back
        jsr Confirm
        jmp Title_Restart
@back:
        jsr Menu_ListPop
        jmp ReturnMain
.endproc

; The save screen; B goes back to the main screen.
.proc SaveCommand
        .a16
        .i16
        lda #CMD_SAVE
        jsr IdPalette
        cmp #PAL_WINDOW
        beq :+
        jmp Buzzer
:       jsr Confirm
        jsr Menu_ListPush
        jsr HideSprites
        lda #0                          ; saving
        jsr SaveScreen_Draw
        jsr Menu_Swap
        jsr SaveScreen_Loop
        jsr Menu_ListPop
        jmp ReturnMain
.endproc

; The cancel sound for things that cannot be done.
.proc Buzzer
        .a16
        .i16
        lda AssetSystemSounds + SYSSND_CANCEL
        jmp Menu_PlaySound
.endproc

.proc Confirm
        .a16
        .i16
        lda AssetSystemSounds + SYSSND_CONFIRM
        jmp Menu_PlaySound
.endproc

; --- main screen --------------------------------------------------------------------------

; Layout, disabled commands, gold, party; sprites on.
.proc DrawMain
        .a16
        .i16
        jsr Menu_ClearCanvas
        lda #LAYOUT_MAIN
        jsr DrawLayout
        stz mm_i                        ; commands in their palettes
:       lda mm_i
        jsr CommandPalette
        sta mn_pal
        lda #COMMAND_X - 1
        sta mn_x
        lda mm_i
        asl a
        clc
        adc #COMMAND_Y
        sta mn_y
        lda #COMMAND_W
        sta mn_w
        lda #2
        sta mn_h
        jsr Menu_Palette
        inc mm_i
        ldx AssetMenu + MENU_COMMANDS
        lda mm_i
        cmp a:0, x
        bne :-
        lda f:game_gold
        sta mn_value
        lda f:game_gold + 2
        sta mn_value + 2
        lda #GOLD_RIGHT
        ldx #GOLD_Y
        ldy #GOLD_DIGITS
        jsr Number
        jsr DrawParty
        jmp ShowSprites
.endproc

; Back from a screen to the main one (cursor on the command that was chosen).
.proc ReturnMain
        .a16
        .i16
        lda ls_cursor
        pha
        jsr DrawMain
        jsr CommandList
        pla
        sta ls_cursor
        jsr Menu_ListCursor
        jmp Menu_Swap
.endproc

; Draw layout script A.
.proc DrawLayout
        .a16
        .i16
        asl a
        clc
        adc AssetMenu + MENU_LAYOUTS
        tax
        lda a:0, x
        tax
        A8
        lda #$80
        sta core_arg_bank
        A16
        jmp Menu_Draw
.endproc

; mn_value (set by the caller) right-aligned: A = right cell, X = row, Y = digits.
.proc Number
        .a16
        .i16
        sta mn_x
        stx mn_y
        sty mn_w
        jmp Menu_Number
.endproc

; A (16 bits) right-aligned: X = right cell, Y = row, mm_tmp = digits.
.proc Value
        .a16
        .i16
        sta mn_value
        stz mn_value + 2
        stx mn_x
        sty mn_y
        lda mm_tmp
        sta mn_w
        jmp Menu_Number
.endproc

; Strip A at (X, Y) unless it is NO_STRIP.
.proc StripAt
        .a16
        .i16
        stx mn_x
        sty mn_y
        cmp #NO_STRIP
        beq :+
        jmp Menu_Strip
:       rts
.endproc

; Strip of term A at (X, Y).
.proc TermAt
        .a16
        .i16
        asl a
        phx
        clc
        adc AssetMenu + MENU_TERMS
        tax
        lda a:0, x
        plx
        jmp StripAt
.endproc

; Strip of item A's name at (X, Y).
.proc ItemNameAt
        .a16
        .i16
        dec a
        asl a
        phx
        clc
        adc AssetMenu + MENU_ITEM_NAMES
        tax
        lda a:0, x
        plx
        jmp StripAt
.endproc

; All four member blocks.
.proc DrawParty
        .a16
        .i16
        stz mm_i
:       jsr DrawBlock
        inc mm_i
        lda mm_i
        cmp #MAX_PARTY
        bne :-
        rts
.endproc

; Member block mm_i: cleared, the member (if any) drawn.
.proc DrawBlock
        .a16
        .i16
        jsr BlockTop
        lda #MEMBER_LIST_X
        sta mn_x
        lda mm_y
        sta mn_y
        lda #MEMBER_LIST_W - 1
        sta mn_w
        lda #MEMBER_ROWS
        sta mn_h
        jsr Menu_Clear
        lda mm_i
        cmp f:game_party_size
        bcs :+
        ldx mm_i
        lda f:game_party, x
        and #$00FF
        jmp DrawMember
:       rts
.endproc

; mm_y = top row of member block mm_i: MEMBER_Y + 6 × mm_i.
.proc BlockTop
        .a16
        .i16
        lda mm_i
        asl a
        clc
        adc mm_i
        asl a
        clc
        adc #MEMBER_Y
        sta mm_y
        rts
.endproc

; The HP and MP of every member again (after a recovery).
.proc DrawGauges
        .a16
        .i16
        stz mm_i
@member:
        lda mm_i
        cmp f:game_party_size
        bcs @done
        jsr BlockTop
        ldx mm_i
        lda f:game_party, x
        and #$00FF
        sta mm_actor
        lda mm_y
        inc a
        inc a
        ldx #ACT_HP
        jsr GaugeValue
        lda mm_y
        clc
        adc #4
        ldx #ACT_MP
        jsr GaugeValue
        inc mm_i
        bra @member
@done:
        rts
.endproc

; Name, level, HP and MP of actor A in the block at row mm_y.
.proc DrawMember
        .a16
        .i16
        sta mm_actor
        jsr Party_ActorOffset
        tax
        lda f:game_actors + ACT_NAME_STRIP, x
        ldx #NAME_X
        ldy mm_y
        jsr StripAt
        lda mm_actor                    ; a state stands in place of the level
        jsr Party_TopState
        beq @level
        dec a
        asl a
        clc
        adc AssetMenu + MENU_STATE_NAMES
        tax
        lda a:0, x
        ldx #STATE_X
        ldy mm_y
        jsr StripAt
        bra @gauges
@level:
        lda #TERM_LEVEL
        ldx #LEVEL_TERM_X
        ldy mm_y
        jsr TermAt
        jsr ActorX
        lda f:game_actors + ACT_LEVEL, x
        ldx #LEVEL_DIGITS
        stx mm_tmp
        ldx #LEVEL_RIGHT
        ldy mm_y
        jsr Value
@gauges:
        lda mm_y
        inc a
        inc a
        sta mm_tmp + 2
        lda #TERM_HP
        ldx #ACT_HP
        ldy #0
        jsr Gauge
        lda mm_tmp + 2
        inc a
        inc a
        sta mm_tmp + 2
        lda #TERM_MP
        ldx #ACT_MP
        ldy #1
        jmp Gauge
.endproc

; X = state offset of mm_actor.
.proc ActorX
        .a16
        .i16
        lda mm_actor
        jsr Party_ActorOffset
        tax
        rts
.endproc

; Row mm_tmp + 2 of a member block: term A, value at state offset X "/" maximum
; (parameter Y).
.proc Gauge
        .a16
        .i16
        phy
        phx
        ldx #GAUGE_TERM_X
        ldy mm_tmp + 2
        jsr TermAt
        plx
        lda mm_tmp + 2
        jsr GaugeValue
        lda #SLASH_X
        sta mn_x
        lda mm_tmp + 2
        sta mn_y
        lda #DIGIT_SLASH
        jsr Menu_Char
        lda mm_actor
        plx
        jsr Party_Parameter
        ldx #GAUGE_DIGITS
        stx mm_tmp
        ldx #GAUGE_MAX_RIGHT
        ldy mm_tmp + 2
        jmp Value
.endproc

; Gauge row A of mm_actor's block: the value at state offset X (mm_tmp + 2 = A).
.proc GaugeValue
        .a16
        .i16
        sta mm_tmp + 2
        stx mm_field
        jsr ActorX
        txa
        clc
        adc mm_field
        tax
        lda f:game_actors, x
        ldx #GAUGE_DIGITS
        stx mm_tmp
        ldx #GAUGE_RIGHT
        ldy mm_tmp + 2
        jmp Value
.endproc

; --- sprites ------------------------------------------------------------------------------

; Upload the standing frame and palette of each member's charset (forced blank).
.proc UploadCharsets
        .a16
        .i16
        stz mm_i
@member:
        lda mm_i
        cmp f:game_party_size
        bcc :+
        rts
:       ldx mm_i
        lda f:game_party, x
        and #$00FF
        dec a                           ; actor record: charset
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
        ldy #ACTR_CHARSET
        lda [pt_rec], y
        cmp #$FFFF
        beq @next
        asl a
        tax
        lda AssetCharsetTable, x
        sta mm_tmp                      ; CharsetInfo (bank $80)
        stz mm_tmp + 2                  ; tile row
@row:
        ldx mm_tmp
        A8
        lda a:CSINFO_FRAMES + 2, x
        sta core_arg_bank
        stz core_arg_mode
        A16
        lda mm_tmp + 2                  ; frame 1 (down, standing): 256 + row × 64
        asl a
        asl a
        asl a
        asl a
        asl a
        asl a
        clc
        adc a:CSINFO_FRAMES, x
        clc
        adc #256
        tax
        lda mm_tmp + 2                  ; VRAM: (384 + 2 × member + 16 × row) × 16 words
        asl a
        asl a
        asl a
        asl a
        clc
        adc mm_i
        adc mm_i
        clc
        adc #OBJ_TILE
        asl a
        asl a
        asl a
        asl a
        clc
        adc #VRAM_OBJ
        tay
        lda #64
        jsl Core_VramNow
        inc mm_tmp + 2
        lda mm_tmp + 2
        cmp #4
        bne @row
        ldx mm_tmp
        A8
        lda a:CSINFO_PALETTE + 2, x
        sta core_arg_bank
        A16
        lda a:CSINFO_PALETTE, x
        tax
        lda mm_i                        ; CGRAM 128 + (4 + member) × 16
        clc
        adc #OBJ_PALETTE
        asl a
        asl a
        asl a
        asl a
        clc
        adc #CGRAM_OBJ
        tay
        lda #32
        jsl Core_CgramNow
@next:
        inc mm_i
        jmp @member
.endproc

; OAM: the members' charsets left of their blocks; sprites on.
.proc ShowSprites
        .a16
        .i16
        jsr ClearOam
        stz mm_i
@member:
        lda mm_i
        cmp f:game_party_size
        bcs @done
        lda mm_i                        ; OAM entries 2 × member (4 bytes each)
        asl a
        asl a
        asl a
        tay
        lda mm_i                        ; y = 23 + 48 × member
        asl a
        clc
        adc mm_i
        asl a
        asl a
        asl a
        asl a
        clc
        adc #23
        sta mm_tmp
        A8
        lda #SPRITE_X
        sta oam_buffer + 0, y
        sta oam_buffer + 4, y
        lda mm_tmp
        sta oam_buffer + 1, y
        clc
        adc #16
        sta oam_buffer + 5, y
        lda mm_i                        ; tile low bytes: 384 + 2m and 416 + 2m
        asl a
        clc
        adc #<OBJ_TILE
        sta oam_buffer + 2, y
        clc
        adc #32
        sta oam_buffer + 6, y
        lda mm_i                        ; priority 3, palette 4 + m, name table 1
        clc
        adc #OBJ_PALETTE
        asl a
        ora #$31
        sta oam_buffer + 3, y
        sta oam_buffer + 7, y
        A16
        inc mm_i
        bra @member
@done:
        lda #$AAAA                      ; sprites 0-7: 16 x 16
        sta oam_buffer + 512
        A8
        lda #TM_MENU | TM_SPRITES
        sta shadow_tm
        A16
        rts
.endproc

; No sprites.
.proc HideSprites
        .a16
        .i16
        jsr ClearOam
        A8
        lda #TM_MENU
        sta shadow_tm
        A16
        rts
.endproc

.proc ClearOam
        .a16
        .i16
        ldx #0
:       lda #OBJ_HIDDEN << 8
        sta oam_buffer, x
        stz oam_buffer + 2, x
        inx
        inx
        inx
        inx
        cpx #512
        bne :-
        ldx #30
:       stz oam_buffer + 512, x
        dex
        dex
        bpl :-
        rts
.endproc

; --- choosing a member --------------------------------------------------------------------

; Let the player pick a member. Out: A = actor id, 0 if cancelled (or no party).
.proc SelectMember
        .a16
        .i16
        lda f:game_party_size
        bne :+
        jsr Buzzer
        lda #0
        rts
:       jsr Confirm
        jsr Menu_ListPush
        jsr MemberList
        jsr Menu_ListCursor
@frame:
        jsr Menu_Frame
        jsr Menu_ListInput
        cmp #LIST_CONFIRM
        beq @chosen
        cmp #LIST_CANCEL
        bne @frame
        jsr Menu_ListUncursor
        jsr Menu_ListPop
        lda #0
        rts
@chosen:
        jsr Confirm
        jsr Menu_ListUncursor
        ldx ls_cursor
        lda f:game_party, x
        and #$00FF
        pha
        jsr Menu_ListPop
        pla
        rts
.endproc

; The members as a list (rows of 6 cells, nothing drawn by it).
.proc MemberList
        .a16
        .i16
        lda #MEMBER_LIST_X
        sta ls_x
        lda #MEMBER_Y
        sta ls_y
        lda #MEMBER_LIST_W
        sta ls_w
        lda #MAX_PARTY
        sta ls_rows
        lda f:game_party_size
        sta ls_count
        lda #MEMBER_ROWS
        sta ls_step
        stz ls_top
        stz ls_cursor
        stz ls_draw
        stz ls_pal
        rts
.endproc

; --- items --------------------------------------------------------------------------------

.proc ItemsCommand
        .a16
        .i16
        jsr Confirm
        jsr Menu_ListPush
        stz ls_cursor                   ; (the item list starts at the top)
        jsr ItemsScreen
        lda #0
        jsr DrawItems
        jsr Menu_Swap
@frame:
        jsr Menu_Frame
        jsr Menu_ListInput
        cmp #LIST_MOVED
        bne :+
        jsr DrawDescription
        bra @frame
:       cmp #LIST_CANCEL
        beq @back
        cmp #LIST_CONFIRM
        bne @frame
        jsr UseSelected
        lda mm_close
        bne @close
        bra @frame
@back:
        jsr Menu_ListPop
        jmp ReturnMain
@close:
        jmp Menu_ListPop
.endproc

; The inventory: mm_ids = ids of the items carried, mm_count = their number.
.proc BuildInventory
        .a16
        .i16
        stz mm_count
        lda #1
        sta mm_i
@item:
        lda mm_i
        cmp AssetDatabase + DB_ITEM_COUNT
        beq :+
        bcs @done
:       tax
        lda f:game_items, x
        and #$00FF
        beq @next
        ldx mm_count
        A8
        lda mm_i
        sta f:mm_ids, x
        A16
        inc mm_count
@next:
        inc mm_i
        bra @item
@done:
        rts
.endproc

; The item list (state only; DrawItems draws it).
.proc ItemsScreen
        .a16
        .i16
        jsr BuildInventory
        lda #ITEM_X
        sta ls_x
        lda #ITEM_Y
        sta ls_y
        lda #ITEM_W
        sta ls_w
        lda #ITEM_ROWS
        sta ls_rows
        lda mm_count
        sta ls_count
        lda #2
        sta ls_step
        stz ls_top
        lda #.loword(ItemRow)
        sta ls_draw
        lda #.loword(ItemPalette)
        sta ls_pal
        rts
.endproc

; The whole items screen (cursor kept, at most the last item).
.proc DrawItems
        .a16
        .i16
        jsr HideSprites
        jsr Menu_ClearCanvas
        lda #LAYOUT_ITEMS
        jsr DrawLayout
        lda ls_count                    ; keep the cursor within the list
        beq :+
        lda ls_cursor
        cmp ls_count
        bcc :++
        lda ls_count
        dec a
        sta ls_cursor
        bra :++
:       stz ls_cursor
:       lda ls_top                      ; and the top so the cursor is visible
        cmp ls_cursor
        bcc :+
        lda ls_cursor
        sta ls_top
:       jsr Menu_ListDraw
        jmp DrawDescription
.endproc

; Name, ":" and count of list item A at (mn_x, mn_y).
.proc ItemRow
        .a16
        .i16
        tax
        lda f:mm_ids, x
        and #$00FF
        sta mm_item
        lda mn_y
        sta mm_y
        lda mm_item
        ldx mn_x
        ldy mm_y
        jsr ItemNameAt
        lda #COLON_X
        sta mn_x
        lda mm_y
        sta mn_y
        lda #DIGIT_COLON
        jsr Menu_Char
        ldx mm_item
        lda f:game_items, x
        and #$00FF
        ldx #COUNT_DIGITS
        stx mm_tmp
        ldx #COUNT_RIGHT
        ldy mm_y
        jmp Value
.endproc

; Palette of list item A: medicine and switch items can be used.
.proc ItemPalette
        .a16
        .i16
        tax
        lda f:mm_ids, x
        and #$00FF
        jsr Party_ItemRecord
        lda [pt_rec]
        and #$00FF
        cmp #ITEMKIND_MEDICINE
        beq :+
        cmp #ITEMKIND_SWITCH
        beq :+
        lda #PAL_DISABLED
        rts
:       lda #PAL_WINDOW
        rts
.endproc

; The description of the item under the cursor.
.proc DrawDescription
        .a16
        .i16
        lda #DESC_X
        sta mn_x
        lda #DESC_Y
        sta mn_y
        lda #DESC_W
        sta mn_w
        lda #2
        sta mn_h
        jsr Menu_Clear
        lda ls_count
        beq @done
        ldx ls_cursor
        lda f:mm_ids, x
        and #$00FF
        dec a
        asl a
        clc
        adc AssetMenu + MENU_ITEM_DESCS
        tax
        lda a:0, x
        ldx #DESC_X
        ldy #DESC_Y
        jmp StripAt
@done:
        rts
.endproc

; Use the item under the cursor: medicine on a member or the party, a switch
; item turns its switch on and closes the menu; others cannot be used.
.proc UseSelected
        .a16
        .i16
        lda ls_count
        beq @no
        ldx ls_cursor
        lda f:mm_ids, x
        and #$00FF
        sta mm_item
        jsr Party_ItemRecord
        lda [pt_rec]
        and #$00FF
        cmp #ITEMKIND_MEDICINE
        beq @medicine
        cmp #ITEMKIND_SWITCH
        beq @switch
@no:
        jmp Buzzer
@switch:
        jsr Confirm
        ldy #ITEM_SWITCH
        lda [pt_rec], y
        jsr Events_SwitchOn
        lda mm_item
        jsr Party_ItemRecord
        ldy #ITEM_FLAGS
        lda [pt_rec], y
        and #ITEMFLAG_REUSABLE
        bne :+
        lda #1                          ; used up
        sta pt_amount
        stz pt_amount + 2
        ldx mm_item
        jsr RemoveOne
:       lda #1
        sta mm_close
        rts
@medicine:
        jmp Target
.endproc

; One of item X less.
.proc RemoveOne
        .a16
        .i16
        lda f:game_items, x
        and #$00FF
        beq :+
        dec a
        A8
        sta f:game_items, x
        A16
:       rts
.endproc

; Choose who gets medicine mm_item (everybody at once for whole-party items).
.proc Target
        .a16
        .i16
        lda f:game_party_size
        bne :+
        jmp Buzzer
:       jsr Confirm
        jsr Menu_ListPush
        lda #PARTY_X
        sta mn_x
        lda #PARTY_Y
        sta mn_y
        lda #PARTY_W
        sta mn_w
        lda #PARTY_H
        sta mn_h
        jsr Menu_Window                 ; the window, then one member block per frame
        stz mm_i
:       jsr Menu_Frame
        jsr DrawBlock
        inc mm_i
        lda mm_i
        cmp #MAX_PARTY
        bne :-
        jsr ShowSprites
        jsr MemberList
        lda mm_item
        jsr Party_ItemRecord
        ldy #ITEM_FLAGS
        lda [pt_rec], y
        and #ITEMFLAG_ALL
        sta mm_all
        beq :+
        lda #1                          ; the whole party: one row over all members
        sta ls_count
        sta ls_rows
        lda f:game_party_size
        asl a
        clc
        adc f:game_party_size
        asl a
        sta ls_step
:       jsr Menu_ListCursor
@frame:
        jsr Menu_Frame
        jsr Menu_ListInput
        cmp #LIST_CANCEL
        beq @back
        cmp #LIST_CONFIRM
        bne @frame
        ldx #0                          ; whole party: target 0
        lda mm_all
        bne @use
        ldx ls_cursor
        lda f:game_party, x
        and #$00FF
        tax
@use:
        lda mm_item
        jsr Party_UseItem
        bcs :+
        jsr Buzzer
        bra @frame
:       jsr Confirm
        jsr DrawGauges
        jsr Menu_ListCursor
        ldx mm_item
        lda f:game_items, x
        and #$00FF
        bne @frame                      ; more left: keep choosing
@back:
        jsr Menu_ListPop
        jsr BuildInventory
        lda mm_count
        sta ls_count
        jsr DrawItems
        jmp Menu_Swap
.endproc

; --- skills -------------------------------------------------------------------------------

; A member's skills: the description, its MP, the list (name and MP cost); skills
; that can be used here (recovery and state skills for members, switch skills,
; with the MP) in the window palette.
.proc SkillsCommand
        .a16
        .i16
        jsr SelectMember
        bne :+
        rts
:       sta mm_actor
        sta f:mm_user
        jsr Menu_ListPush
        stz ls_cursor
        jsr SkillsScreen
        jsr DrawSkills
        jsr Menu_Swap
@frame:
        jsr Menu_Frame
        jsr Menu_ListInput
        cmp #LIST_MOVED
        bne :+
        jsr SkillDescription
        bra @frame
:       cmp #LIST_CANCEL
        beq @back
        cmp #LIST_CONFIRM
        bne @frame
        jsr UseSkill
        lda mm_close
        bne @close
        bra @frame
@back:
        jsr Menu_ListPop
        jmp ReturnMain
@close:
        jmp Menu_ListPop
.endproc

; The skill list of mm_actor (state only; DrawSkills draws it).
.proc SkillsScreen
        .a16
        .i16
        stz mm_count                    ; mm_ids = the skills it knows
        jsr ActorX
@skill:
        lda mm_count
        cmp #MAX_SKILLS
        bcs @list
        lda f:game_actors + ACT_SKILLS, x
        and #$00FF
        beq @list
        phx
        ldx mm_count
        A8
        sta f:mm_ids, x
        A16
        plx
        inc mm_count
        inx
        bra @skill
@list:
        lda #SKILL_X
        sta ls_x
        lda #SKILL_Y
        sta ls_y
        lda #SKILL_W
        sta ls_w
        lda #SKILL_ROWS
        sta ls_rows
        lda mm_count
        sta ls_count
        lda #2
        sta ls_step
        stz ls_top
        lda #.loword(SkillRow)
        sta ls_draw
        lda #.loword(SkillPalette)
        sta ls_pal
        rts
.endproc

; The whole skills screen (cursor and top kept).
.proc DrawSkills
        .a16
        .i16
        jsr HideSprites
        jsr Menu_ClearCanvas
        lda #LAYOUT_SKILLS
        jsr DrawLayout
        jsr ActorX                      ; the member and its MP
        lda f:game_actors + ACT_NAME_STRIP, x
        ldx #SKILL_NAME_X
        ldy #SKILL_NAME_Y
        jsr StripAt
        jsr ActorX
        lda f:game_actors + ACT_MP, x
        ldx #GAUGE_DIGITS
        stx mm_tmp
        ldx #SKILL_MP_RIGHT
        ldy #SKILL_NAME_Y
        jsr Value
        lda #SKILL_SLASH_X
        sta mn_x
        lda #SKILL_NAME_Y
        sta mn_y
        lda #DIGIT_SLASH
        jsr Menu_Char
        lda mm_actor
        ldx #1                          ; Max MP
        jsr Party_Parameter
        ldx #GAUGE_DIGITS
        stx mm_tmp
        ldx #SKILL_MP_MAX_RIGHT
        ldy #SKILL_NAME_Y
        jsr Value
        lda ls_count
        bne :+
        stz ls_cursor
:       jsr Menu_ListDraw
        ; fall through
.endproc

; The description of the skill under the cursor.
.proc SkillDescription
        .a16
        .i16
        lda #DESC_X
        sta mn_x
        lda #DESC_Y
        sta mn_y
        lda #DESC_W
        sta mn_w
        lda #2
        sta mn_h
        jsr Menu_Clear
        lda ls_count
        beq @done
        ldx ls_cursor
        lda f:mm_ids, x
        and #$00FF
        dec a
        asl a
        clc
        adc AssetMenu + MENU_SKILL_DESCS
        tax
        lda a:0, x
        ldx #DESC_X
        ldy #DESC_Y
        jmp StripAt
@done:
        rts
.endproc

; Name and MP cost of list skill A at (mn_x, mn_y).
.proc SkillRow
        .a16
        .i16
        tax
        lda f:mm_ids, x
        and #$00FF
        sta mm_item
        lda mn_y
        sta mm_y
        lda mm_item
        dec a
        asl a
        clc
        adc AssetMenu + MENU_SKILL_NAMES
        tax
        lda a:0, x
        ldx mn_x
        ldy mm_y
        jsr StripAt
        lda mm_item
        jsr Party_SkillRecord
        lda f:AssetBattleData + SK_MP, x
        ldx #SKILL_COST_DIGITS
        stx mm_tmp
        ldx #SKILL_COST_RIGHT
        ldy mm_y
        jmp Value
.endproc

; Palette of list skill A.
.proc SkillPalette
        .a16
        .i16
        tax
        lda f:mm_ids, x
        and #$00FF
        jsr SkillUsable
        lda #PAL_WINDOW
        bcs :+
        lda #PAL_DISABLED
:       rts
.endproc

; Carry set if mm_actor can use skill A here: not a battle skill, enough MP, and a
; switch skill or a recovery or state skill for a member, the party or itself.
.proc SkillUsable
        .a16
        .i16
        jsr Party_SkillRecord
        lda f:AssetBattleData + SK_USE, x
        and #$00FF
        beq @no                         ; battle only
        lda f:AssetBattleData + SK_MP, x
        sta mm_tmp + 2
        phx
        jsr ActorX
        lda f:game_actors + ACT_MP, x
        plx
        cmp mm_tmp + 2
        bcc @no
        lda f:AssetBattleData + SK_KIND, x
        and #$00FF
        cmp #SKILL_SWITCH
        beq @yes
        cmp #SKILL_DAMAGE
        beq @no
        lda f:AssetBattleData + SK_TARGET, x
        and #$00FF
        cmp #TARGET_ALLY
        bcc @no
@yes:   sec
        rts
@no:    clc
        rts
.endproc

; Use the skill under the cursor: a switch skill turns its switch on and closes
; the menu; a skill on the user works at once; others need a member (or the party).
.proc UseSkill
        .a16
        .i16
        lda ls_count
        beq @no
        ldx ls_cursor
        lda f:mm_ids, x
        and #$00FF
        sta mm_item
        jsr SkillUsable
        bcs :+
@no:    jmp Buzzer
:       lda mm_item
        jsr Party_SkillRecord
        lda f:AssetBattleData + SK_KIND, x
        and #$00FF
        cmp #SKILL_SWITCH
        bne @target
        jsr Confirm
        jsr PayMp
        lda mm_item
        jsr Party_SkillRecord
        lda f:AssetBattleData + SK_SWITCH, x
        jsr Events_SwitchOn
        lda #1
        sta mm_close
        rts
@target:
        lda f:AssetBattleData + SK_TARGET, x
        and #$00FF
        cmp #TARGET_USER
        bne SkillTarget
        ldy mm_actor
        ldx mm_item
        lda mm_actor
        jsr Party_UseSkill
        bcs :+
        jmp Buzzer
:       jsr Confirm
        jsr DrawSkills
        jmp Menu_Swap
.endproc

; mm_actor pays the MP of skill mm_item.
.proc PayMp
        .a16
        .i16
        lda mm_item
        jsr Party_SkillRecord
        lda f:AssetBattleData + SK_MP, x
        sta mm_tmp + 2
        jsr ActorX
        lda f:game_actors + ACT_MP, x
        sec
        sbc mm_tmp + 2
        bcs :+
        lda #0
:       sta f:game_actors + ACT_MP, x
        rts
.endproc

; Choose who gets skill mm_item (everybody at once for skills on all members);
; back to the skills when B is pressed or the MP no longer suffice.
.proc SkillTarget
        .a16
        .i16
        jsr Confirm
        jsr Menu_ListPush
        lda #PARTY_X
        sta mn_x
        lda #PARTY_Y
        sta mn_y
        lda #PARTY_W
        sta mn_w
        lda #PARTY_H
        sta mn_h
        jsr Menu_Window                 ; the window, then one member block per frame
        stz mm_i
:       jsr Menu_Frame
        jsr DrawBlock
        inc mm_i
        lda mm_i
        cmp #MAX_PARTY
        bne :-
        lda f:mm_user                   ; (DrawBlock sets mm_actor)
        sta mm_actor
        jsr ShowSprites
        jsr MemberList
        stz mm_all
        lda mm_item
        jsr Party_SkillRecord
        lda f:AssetBattleData + SK_TARGET, x
        and #$00FF
        cmp #TARGET_ALLIES
        bne :+
        lda #1                          ; all members: one row over all of them
        sta mm_all
        sta ls_count
        sta ls_rows
        lda f:game_party_size
        asl a
        clc
        adc f:game_party_size
        asl a
        sta ls_step
:       jsr Menu_ListCursor
@frame:
        jsr Menu_Frame
        jsr Menu_ListInput
        cmp #LIST_CANCEL
        beq @back
        cmp #LIST_CONFIRM
        bne @frame
        ldy #0                          ; all members: target 0
        lda mm_all
        bne @use
        ldx ls_cursor
        lda f:game_party, x
        and #$00FF
        tay
@use:
        ldx mm_item
        lda mm_actor
        jsr Party_UseSkill
        bcs :+
        jsr Buzzer
        bra @frame
:       jsr Confirm
        jsr DrawParty                   ; values and states may have changed
        lda f:mm_user
        sta mm_actor
        jsr Menu_ListCursor
        lda mm_item
        jsr SkillUsable                 ; enough MP for another one?
        bcs @frame
@back:
        jsr Menu_ListPop
        jsr DrawSkills
        jmp Menu_Swap
.endproc

; --- equipment ----------------------------------------------------------------------------

.proc EquipCommand
        .a16
        .i16
        jsr SelectMember
        bne :+
        rts
:       sta mm_actor
        jsr Menu_ListPush
        jsr DrawEquip
        jsr SlotList
        jsr Menu_ListCursor
        jsr Menu_Swap
@frame:
        jsr Menu_Frame
        jsr Menu_ListInput
        cmp #LIST_CANCEL
        beq @back
        cmp #LIST_CONFIRM
        bne @frame
        lda ls_cursor
        sta mm_slot
        jsr PickItem
        bra @frame
@back:
        jsr Menu_ListPop
        jmp ReturnMain
.endproc

.proc SlotList
        .a16
        .i16
        lda #SLOT_LIST_X
        sta ls_x
        lda #SLOT_Y
        sta ls_y
        lda #SLOT_W
        sta ls_w
        lda #5
        sta ls_rows
        sta ls_count
        lda #2
        sta ls_step
        stz ls_top
        stz ls_cursor
        stz ls_draw
        stz ls_pal
        rts
.endproc

; The equipment screen of mm_actor.
.proc DrawEquip
        .a16
        .i16
        jsr HideSprites
        jsr Menu_ClearCanvas
        lda #LAYOUT_EQUIP
        jsr DrawLayout
        jsr ActorX
        lda f:game_actors + ACT_NAME_STRIP, x
        ldx #EQUIP_NAME_X
        ldy #EQUIP_NAME_Y
        jsr StripAt
        jsr DrawParameters
        jmp DrawSlots
.endproc

; Attack to Agility of mm_actor at the parameter column.
.proc DrawParameters
        .a16
        .i16
        lda #PARAM_RIGHT
        jmp ParameterColumn
.endproc

; Attack to Agility of mm_actor right-aligned at column A.
.proc ParameterColumn
        .a16
        .i16
        sta mm_tmp + 2
        stz mm_i
@param:
        lda mm_i
        clc
        adc #2
        tax
        lda mm_actor
        jsr Party_Parameter
        pha
        ldx #PARAM_DIGITS
        stx mm_tmp
        lda mm_i
        asl a
        clc
        adc #PARAM_Y
        tay
        ldx mm_tmp + 2
        pla
        jsr Value
        inc mm_i
        lda mm_i
        cmp #4
        bne @param
        rts
.endproc

; The item in each slot of mm_actor.
.proc DrawSlots
        .a16
        .i16
        stz mm_i
@slot:
        lda #SLOT_ITEM_X
        sta mn_x
        lda mm_i
        asl a
        clc
        adc #SLOT_Y
        sta mn_y
        sta mm_y
        lda #SLOT_ITEM_W
        sta mn_w
        lda #2
        sta mn_h
        jsr Menu_Clear
        jsr ActorX
        txa
        clc
        adc mm_i
        tax
        lda f:game_actors + ACT_EQUIP, x
        and #$00FF
        beq :+
        ldx #SLOT_ITEM_X
        ldy mm_y
        jsr ItemNameAt
:       inc mm_i
        lda mm_i
        cmp #5
        bne @slot
        rts
.endproc

; Items for slot mm_slot: "(remove)" and the fitting items mm_actor can equip.
.proc PickItem
        .a16
        .i16
        jsr Confirm
        jsr Candidates
        jsr Menu_ListPush
        lda #EQUIP_ITEM_X
        sta ls_x
        lda #EQUIP_ITEM_Y
        sta ls_y
        lda #EQUIP_ITEM_W
        sta ls_w
        lda #EQUIP_ITEM_ROWS
        sta ls_rows
        lda mm_count
        sta ls_count
        lda #2
        sta ls_step
        stz ls_top
        stz ls_cursor
        lda #.loword(CandidateRow)
        sta ls_draw
        stz ls_pal
        jsr Menu_ListDraw
        jsr Preview
@frame:
        jsr Menu_Frame
        jsr Menu_ListInput
        cmp #LIST_MOVED
        bne :+
        jsr Preview
        bra @frame
:       cmp #LIST_CANCEL
        beq @done
        cmp #LIST_CONFIRM
        bne @frame
        jsr Confirm
        ldx ls_cursor
        lda f:mm_ids, x
        and #$00FF
        tay
        ldx mm_slot
        lda mm_actor
        jsr Party_Equip
        jsr DrawSlots
@done:
        jsr Menu_ListPop
        lda #EQUIP_ITEM_X - 1           ; empty list, no preview
        sta mn_x
        lda #EQUIP_ITEM_Y
        sta mn_y
        lda #EQUIP_ITEM_W
        sta mn_w
        lda #EQUIP_ITEM_ROWS * 2
        sta mn_h
        jsr Menu_Clear
        lda #PAL_WINDOW
        sta mn_pal
        jsr Menu_Palette
        jsr ClearPreview
        jmp DrawParameters
.endproc

; mm_ids = 0 (remove) and the carried items of slot mm_slot that mm_actor may equip.
.proc Candidates
        .a16
        .i16
        A8
        lda #0
        sta f:mm_ids
        A16
        lda #1
        sta mm_count
        sta mm_i
@item:
        lda mm_i
        cmp AssetDatabase + DB_ITEM_COUNT
        beq :+
        bcs @done
:       tax
        lda f:game_items, x
        and #$00FF
        beq @next
        lda mm_i
        jsr Party_ItemRecord
        lda [pt_rec]                    ; kind = ITEMKIND_WEAPON + slot
        and #$00FF
        sec
        sbc #ITEMKIND_WEAPON
        cmp mm_slot
        bne @next
        lda mm_actor                    ; equippable: bit actor - 1 of the mask
        dec a
        cmp #16
        bcc :+
        sbc #16
        ldy #ITEM_EQUIPPABLE + 2
        bra :++
:       ldy #ITEM_EQUIPPABLE
:       tax
        lda [pt_rec], y
:       dex
        bmi :+
        lsr a
        bra :-
:       lsr a
        bcc @next
        ldx mm_count
        A8
        lda mm_i
        sta f:mm_ids, x
        A16
        inc mm_count
@next:
        inc mm_i
        bra @item
@done:
        rts
.endproc

; Candidate A: "(remove)" or the item's name, ":" and count.
.proc CandidateRow
        .a16
        .i16
        tax
        lda f:mm_ids, x
        and #$00FF
        bne :+
        lda #TERM_REMOVE
        ldx mn_x
        ldy mn_y
        jmp TermAt
:       txa
        jmp ItemRow
.endproc

; The parameters if the candidate under the cursor were equipped.
.proc Preview
        .a16
        .i16
        jsr ActorX                      ; put the candidate in, compute, take it out
        txa
        clc
        adc mm_slot
        tax
        lda f:game_actors + ACT_EQUIP, x
        sta mm_saved
        phx
        ldx ls_cursor
        lda f:mm_ids, x
        plx
        phx
        A8
        sta f:game_actors + ACT_EQUIP, x
        A16
        lda #PREVIEW_RIGHT
        jsr ParameterColumn
        plx
        A8
        lda mm_saved
        sta f:game_actors + ACT_EQUIP, x
        A16
        rts
.endproc

.proc ClearPreview
        .a16
        .i16
        lda #PREVIEW_RIGHT - PARAM_DIGITS + 1
        sta mn_x
        lda #PARAM_Y
        sta mn_y
        lda #PARAM_DIGITS
        sta mn_w
        lda #8
        sta mn_h
        jmp Menu_Clear
.endproc

; --- status -------------------------------------------------------------------------------

.proc StatusCommand
        .a16
        .i16
        jsr SelectMember
        bne :+
        rts
:       sta mm_actor
        jsr DrawStatus
        jsr Menu_Swap
@frame:
        jsr Menu_Frame
        lda joy1_pressed
        and #PAD_A | PAD_B
        beq @frame
        lda AssetSystemSounds + SYSSND_CANCEL
        jsr Menu_PlaySound
        jmp ReturnMain
.endproc

.proc DrawStatus
        .a16
        .i16
        jsr HideSprites
        jsr Menu_ClearCanvas
        lda #LAYOUT_STATUS
        jsr DrawLayout
        jsr ActorX
        lda f:game_actors + ACT_NAME_STRIP, x
        ldx #STATUS_NAME_X
        ldy #STATUS_NAME_Y
        jsr StripAt
        jsr ActorX
        lda f:game_actors + ACT_LEVEL, x
        ldx #LEVEL_DIGITS
        stx mm_tmp
        ldx #STATUS_LEVEL_RIGHT
        ldy #STATUS_NAME_Y
        jsr Value
        lda #STATUS_HP_Y
        ldx #ACT_HP
        ldy #0
        jsr StatusGauge
        lda #STATUS_MP_Y
        ldx #ACT_MP
        ldy #1
        jsr StatusGauge
        jsr ActorX                      ; EXP (24 bits)
        lda f:game_actors + ACT_EXP, x
        sta mn_value
        lda f:game_actors + ACT_EXP + 2, x
        and #$00FF
        sta mn_value + 2
        lda #STATUS_EXP_RIGHT
        ldx #STATUS_EXP_Y
        ldy #STATUS_EXP_DIGITS
        jsr Number
        lda mm_actor
        jsr Party_ExpToNext
        lda pt_amount
        sta mn_value
        lda pt_amount + 2
        sta mn_value + 2
        lda #STATUS_EXP_RIGHT
        ldx #STATUS_NEXT_Y
        ldy #STATUS_EXP_DIGITS
        jsr Number
        stz mm_i                        ; parameters
@param:
        lda mm_i
        clc
        adc #2
        tax
        lda mm_actor
        jsr Party_Parameter
        pha
        ldx #PARAM_DIGITS
        stx mm_tmp
        lda mm_i
        asl a
        clc
        adc #STATUS_PARAM_Y
        tay
        ldx #STATUS_PARAM_RIGHT
        pla
        jsr Value
        inc mm_i
        lda mm_i
        cmp #4
        bne @param
        stz mm_i                        ; equipment
@slot:
        jsr ActorX
        txa
        clc
        adc mm_i
        tax
        lda f:game_actors + ACT_EQUIP, x
        and #$00FF
        beq :+
        pha
        lda mm_i
        asl a
        clc
        adc #STATUS_SLOT_Y
        tay
        pla
        ldx #STATUS_SLOT_ITEM_X
        jsr ItemNameAt
:       inc mm_i
        lda mm_i
        cmp #5
        bne @slot
        stz mm_i                        ; states (id order), as many as fit
        lda #1
        sta mm_slot
@state:
        lda mm_slot
        cmp f:AssetBattleData + BD_STATE_COUNT
        beq :+
        bcs @done
:       lda mm_i
        cmp #STATUS_STATE_ROWS
        bcs @done
        ldx mm_slot
        lda mm_actor
        jsr Party_HasState
        bcc @next
        lda mm_slot
        dec a
        asl a
        clc
        adc AssetMenu + MENU_STATE_NAMES
        tax
        lda a:0, x
        pha
        lda mm_i
        asl a
        clc
        adc #STATUS_STATE_Y
        tay
        pla
        ldx #STATUS_STATE_X
        jsr StripAt
        inc mm_i
@next:  inc mm_slot
        bra @state
@done:  rts
.endproc

; Row A: value at state offset X "/" maximum (parameter Y) in the status columns.
.proc StatusGauge
        .a16
        .i16
        sta mm_y
        phy
        stx mm_field
        jsr ActorX
        txa
        clc
        adc mm_field
        tax
        lda f:game_actors, x
        ldx #GAUGE_DIGITS
        stx mm_tmp
        ldx #STATUS_GAUGE_RIGHT
        ldy mm_y
        jsr Value
        lda #STATUS_SLASH_X
        sta mn_x
        lda mm_y
        sta mn_y
        lda #DIGIT_SLASH
        jsr Menu_Char
        plx
        lda mm_actor
        jsr Party_Parameter
        ldx #GAUGE_DIGITS
        stx mm_tmp
        ldx #STATUS_GAUGE_MAX_RIGHT
        ldy mm_y
        jmp Value
.endproc
