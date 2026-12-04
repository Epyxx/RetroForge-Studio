; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; The shop screen of the Shop event command. The VM hands over the shop's data
; (kind, count, item ids) in req_shop / req_shop_bank and waits; the main loop
; runs Shop_Run until the player leaves.
;
; - Help window: the greeting, the description of the item under the cursor,
;   "how many?" and "thank you".
; - List: the commands buy / sell / leave, then the goods (buying) or every
;   item carried (selling) with their price; goods the party cannot afford or
;   has no room for, and items without a sell price, are shown as not available.
; - Below: the members' names (dimmed for those who cannot equip the item under
;   the cursor), the owned and equipped counts, the gold.
; - Quantity window over the list: up/down +-1, right/left +-10 (held keys
;   repeat), between 1 and as many as the gold and the room allow (buying) or
;   as many as carried (selling); the total price below.
;
; The places are the constants of editor/RetroForge.Compiler/Menus/MenuLayouts.cs,
; the C# reference is ShopScreens.cs. All routines: AXY16, D = $0000, DBR = $80.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "party.inc"

.export Shop_Run, req_shop, req_shop_bank

.import Menu_Enter, Menu_Show, Menu_Close, Menu_Frame, Menu_ClearCanvas
.import Menu_Window, Menu_Clear, Menu_Palette, Menu_Char, Menu_ListDraw, Menu_ListInput, Menu_PlaySound
.import mn_x, mn_y, mn_w, mn_h, mn_pal, mn_value
.import ls_x, ls_y, ls_w, ls_rows, ls_count, ls_top, ls_cursor, ls_draw, ls_step, ls_pal
.import DrawLayout, Number, StripAt, TermAt, ItemNameAt, Buzzer, Confirm, BuildInventory
.import mm_ids: far, mm_count
.import Party_ItemRecord, Party_Gold, Party_Items, Party_ActorOffset
.importzp pt_rec
.import Chars_Draw, Main_FadeIn

LAYOUT_SHOP     = 4

; terms (Terms.Catalog order)
TERM_CURRENCY   = 0
TERM_BUY        = 25                    ; buy, sell, leave
TERM_GREETING   = 30
TERM_HOW_MANY   = 31
TERM_THANKS     = 32

KIND_BUY_ONLY   = 1
KIND_SELL_ONLY  = 2
CMD_BUY         = 0
CMD_SELL        = 1
CMD_LEAVE       = 2
COMMANDS        = 3

HELP_X          = 1
HELP_Y          = 1
HELP_W          = 30
LIST_WIN_X      = 0
LIST_WIN_Y      = 4
LIST_WIN_W      = 32
LIST_WIN_H      = 14
ITEM_X          = 2
ITEM_Y          = 5
ROWS            = 6
HIGHLIGHT_W     = 30
PRICE_RIGHT     = 30
PRICE_DIGITS    = 5
MEMBER_X        = 1
MEMBER_Y        = 19
NAME_CELLS      = 10
INFO_RIGHT      = 21
INFO_DIGITS     = 2
OWNED_Y         = 19
EQUIPPED_Y      = 23
GOLD_RIGHT      = 30
GOLD_Y          = 21
GOLD_DIGITS     = 7
QTY_WIN_X       = 0
QTY_WIN_Y       = 11
QTY_WIN_W       = 32
QTY_WIN_H       = 7
QTY_Y           = 12
QTY_COLON_X     = 27
QTY_RIGHT       = 30
QTY_DIGITS      = 2
TOTAL_Y         = 14
TOTAL_RIGHT     = 22
TOTAL_DIGITS    = 7
TOTAL_CURRENCY_X = 24

PAL_WINDOW      = 1
PAL_DISABLED    = 3
LIST_MOVED      = 1
LIST_CONFIRM    = 2
LIST_CANCEL     = 3
MAX_COUNT       = 99
OP_ADD          = 0
OP_REMOVE       = 1
REPEAT_DELAY    = 16                    ; frames before a held direction repeats
REPEAT_RATE     = 4
MAX_GOODS       = 32

.segment "BSS"
req_shop:       .res 2                  ; the shop's data: kind, count, item ids
req_shop_bank:  .res 2                  ; its bank, 0 = no shop
sh_kind:        .res 2
sh_goods_count: .res 2
sh_selling:     .res 2                  ; non-zero: the list is the inventory
sh_item:        .res 2                  ; item under the cursor, 0 = none
sh_id:          .res 2                  ; item of ItemRow / ItemPalette / MaxBuy
sh_price:       .res 4
sh_total:       .res 4
sh_qty:         .res 2
sh_max:         .res 2
sh_held:        .res 2                  ; frames a direction is held
sh_i:           .res 2
sh_n:           .res 2

.segment "BSS7E" : far
sh_goods:       .res MAX_GOODS

.segment "RODATA"
Bits:           .word $0001, $0002, $0004, $0008, $0010, $0020, $0040, $0080
                .word $0100, $0200, $0400, $0800, $1000, $2000, $4000, $8000

.segment "CODE"

; Run the shop of req_shop until the player leaves; back on the map with the
; display on. Called from the map loop.
.proc Shop_Run
        .a16
        .i16
        lda req_shop                    ; kind, count, goods
        sta pt_rec
        A8
        lda req_shop_bank
        sta pt_rec + 2
        A16
        lda [pt_rec]
        and #$00FF
        sta sh_kind
        ldy #1
        lda [pt_rec], y
        and #$00FF
        sta sh_goods_count
        ldx #0
        iny
@copy:
        cpx sh_goods_count
        beq @copied
        A8
        lda [pt_rec], y
        sta f:sh_goods, x
        A16
        inx
        iny
        bra @copy
@copied:
        jsr Menu_Enter
        jsr DrawShop
        lda #CMD_BUY
        jsr ShowCommands
        jsr Menu_Show
@frame:
        jsr Menu_Frame
        jsr Menu_ListInput
        cmp #LIST_CANCEL
        beq @leave
        cmp #LIST_CONFIRM
        bne @frame
        lda ls_cursor
        cmp #CMD_LEAVE
        beq @chosen_leave
        jsr CommandPalette
        cmp #PAL_WINDOW
        beq :+
        jsr Buzzer
        bra @frame
:       jsr Confirm
        jsr Items
        bra @frame
@chosen_leave:
        jsr Confirm
@leave:
        stz req_shop_bank
        jsr Menu_Close
        jsr Chars_Draw
        jmp Main_FadeIn
.endproc

; --- screen -------------------------------------------------------------------------------

; Layout, gold and the members' names.
.proc DrawShop
        .a16
        .i16
        jsr Menu_ClearCanvas
        lda #LAYOUT_SHOP
        jsr DrawLayout
        jsr DrawGold
        stz sh_i
@member:
        lda sh_i
        cmp f:game_party_size
        bcs @done
        tax
        lda f:game_party, x
        and #$00FF
        jsr Party_ActorOffset
        tax
        lda f:game_actors + ACT_NAME_STRIP, x
        pha
        lda sh_i
        asl a
        clc
        adc #MEMBER_Y
        tay
        pla
        ldx #MEMBER_X
        jsr StripAt
        inc sh_i
        bra @member
@done:
        rts
.endproc

.proc DrawGold
        .a16
        .i16
        lda f:game_gold
        sta mn_value
        lda f:game_gold + 2
        sta mn_value + 2
        lda #GOLD_RIGHT
        ldx #GOLD_Y
        ldy #GOLD_DIGITS
        jmp Number
.endproc

; The help window with term A.
.proc HelpTerm
        .a16
        .i16
        pha
        jsr HelpClear
        pla
        ldx #HELP_X
        ldy #HELP_Y
        jmp TermAt
.endproc

.proc HelpClear
        .a16
        .i16
        lda #HELP_X
        sta mn_x
        lda #HELP_Y
        sta mn_y
        lda #HELP_W
        sta mn_w
        lda #2
        sta mn_h
        jmp Menu_Clear
.endproc

; The list's place (ls_x .. ls_step) and top A.
.proc ListPlace
        .a16
        .i16
        sta ls_top
        lda #ITEM_X
        sta ls_x
        lda #ITEM_Y
        sta ls_y
        lda #HIGHLIGHT_W
        sta ls_w
        lda #ROWS
        sta ls_rows
        lda #2
        sta ls_step
        rts
.endproc

; --- commands -----------------------------------------------------------------------------

; The commands with the cursor on A; the greeting, no item.
.proc ShowCommands
        .a16
        .i16
        sta ls_cursor
        lda #TERM_GREETING
        jsr HelpTerm
        stz sh_item
        jsr Info
        lda #0
        jsr ListPlace
        lda #COMMANDS
        sta ls_count
        lda #.loword(CommandRow)
        sta ls_draw
        lda #.loword(CommandPalette)
        sta ls_pal
        jmp Menu_ListDraw
.endproc

; Command A at (mn_x, mn_y).
.proc CommandRow
        .a16
        .i16
        clc
        adc #TERM_BUY
        ldx mn_x
        ldy mn_y
        jmp TermAt
.endproc

; Palette of command A: buying or selling may not be offered.
.proc CommandPalette
        .a16
        .i16
        cmp #CMD_BUY
        bne :+
        lda sh_kind
        cmp #KIND_SELL_ONLY
        beq @no
        bra @yes
:       cmp #CMD_SELL
        bne @yes
        lda sh_kind
        cmp #KIND_BUY_ONLY
        beq @no
@yes:
        lda #PAL_WINDOW
        rts
@no:
        lda #PAL_DISABLED
        rts
.endproc

; --- goods and inventory ------------------------------------------------------------------

; Buy (ls_cursor = 0) or sell (1) until B; then the commands again.
.proc Items
        .a16
        .i16
        lda ls_cursor
        sta sh_selling
        beq @goods
        jsr BuildInventory
        bra @show
@goods:
        ldx #0
:       cpx sh_goods_count
        beq :+
        lda f:sh_goods, x
        sta f:mm_ids, x                 ; (one byte too many: mm_ids has room)
        inx
        bra :-
:       stx mm_count
@show:
        lda #0
        ldx #0
        jsr ShowItems
@frame:
        jsr Menu_Frame
        jsr Menu_ListInput
        cmp #LIST_MOVED
        bne :+
        jsr ItemChanged
        bra @frame
:       cmp #LIST_CANCEL
        beq @back
        cmp #LIST_CONFIRM
        bne @frame
        lda ls_count
        beq @no
        lda ls_cursor
        jsr ItemPalette
        cmp #PAL_WINDOW
        bne @no
        jsr Confirm
        jsr Quantity
        bra @frame
@no:
        jsr Buzzer
        bra @frame
@back:
        lda sh_selling
        jmp ShowCommands
.endproc

; The list of mm_ids with the cursor on A and top X.
.proc ShowItems
        .a16
        .i16
        sta ls_cursor
        txa
        jsr ListPlace
        lda mm_count
        sta ls_count
        lda #.loword(ItemRow)
        sta ls_draw
        lda #.loword(ItemPalette)
        sta ls_pal
        jsr Menu_ListDraw
        ; fall through
.endproc

; Description, counts and who can equip the item under the cursor.
.proc ItemChanged
        .a16
        .i16
        stz sh_item
        lda ls_count
        beq :+
        ldx ls_cursor
        lda f:mm_ids, x
        and #$00FF
        sta sh_item
:       jsr HelpClear
        lda sh_item
        beq :+
        dec a
        asl a
        clc
        adc AssetMenu + MENU_ITEM_DESCS
        tax
        lda a:0, x
        ldx #HELP_X
        ldy #HELP_Y
        jsr StripAt
:       jmp Info
.endproc

; Name and price of list item A at (mn_x, mn_y).
.proc ItemRow
        .a16
        .i16
        tax
        lda f:mm_ids, x
        and #$00FF
        sta sh_id
        lda mn_y
        pha
        lda sh_id
        ldx mn_x
        ldy mn_y
        jsr ItemNameAt
        lda sh_id
        jsr PriceOf
        lda sh_price
        sta mn_value
        lda sh_price + 2
        sta mn_value + 2
        plx
        lda #PRICE_RIGHT
        ldy #PRICE_DIGITS
        jmp Number
.endproc

; Palette of list item A: goods the party can buy, items with a sell price.
.proc ItemPalette
        .a16
        .i16
        tax
        lda f:mm_ids, x
        and #$00FF
        sta sh_id
        lda sh_selling
        beq @buy
        lda sh_id
        jsr PriceOf
        lda sh_price
        ora sh_price + 2
        bne @yes
        bra @no
@buy:
        ldx sh_id                       ; room for one more
        lda f:game_items, x
        and #$00FF
        cmp #MAX_COUNT
        bcs @no
        lda sh_id                       ; and gold for it
        jsr PriceOf
        lda f:game_gold + 2
        cmp sh_price + 2
        bcc @no
        bne @yes
        lda f:game_gold
        cmp sh_price
        bcc @no
@yes:
        lda #PAL_WINDOW
        rts
@no:
        lda #PAL_DISABLED
        rts
.endproc

; sh_price = price of item A, or its sell price (half) while selling.
.proc PriceOf
        .a16
        .i16
        jsr Party_ItemRecord
        ldy #ITEM_PRICE
        lda [pt_rec], y
        sta sh_price
        iny
        iny
        lda [pt_rec], y
        and #$00FF
        sta sh_price + 2
        lda sh_selling
        beq :+
        lsr sh_price + 2
        ror sh_price
:       rts
.endproc

; Owned and equipped counts of sh_item (empty for none), the members' names
; dimmed if they cannot equip it.
.proc Info
        .a16
        .i16
        lda sh_item
        bne @counts
        lda #OWNED_Y + 2
        jsr ClearCount
        lda #EQUIPPED_Y + 2
        jsr ClearCount
        bra @members
@counts:
        ldx sh_item
        lda f:game_items, x
        and #$00FF
        ldx #OWNED_Y + 2
        jsr Count
        jsr EquippedCount
        ldx #EQUIPPED_Y + 2
        jsr Count
@members:
        stz sh_i
@member:
        lda sh_i
        cmp f:game_party_size
        bcs @done
        jsr CanEquip
        sta mn_pal
        lda #MEMBER_X
        sta mn_x
        lda sh_i
        asl a
        clc
        adc #MEMBER_Y
        sta mn_y
        lda #NAME_CELLS
        sta mn_w
        lda #2
        sta mn_h
        jsr Menu_Palette
        inc sh_i
        bra @member
@done:
        rts
.endproc

; Count A (2 digits) at row X of the info window.
.proc Count
        .a16
        .i16
        sta mn_value
        stz mn_value + 2
        lda #INFO_RIGHT
        ldy #INFO_DIGITS
        jmp Number
.endproc

; Clear the count at row A of the info window.
.proc ClearCount
        .a16
        .i16
        sta mn_y
        lda #INFO_RIGHT - INFO_DIGITS + 1
        sta mn_x
        lda #INFO_DIGITS
        sta mn_w
        lda #2
        sta mn_h
        jmp Menu_Clear
.endproc

; A = how many members have sh_item equipped (in any slot).
.proc EquippedCount
        .a16
        .i16
        stz sh_n
        stz sh_i
@member:
        lda sh_i
        cmp f:game_party_size
        bcs @done
        tax
        lda f:game_party, x
        and #$00FF
        jsr Party_ActorOffset
        tax
        ldy #5
@slot:
        lda f:game_actors + ACT_EQUIP, x
        and #$00FF
        cmp sh_item
        bne :+
        inc sh_n
:       inx
        dey
        bne @slot
        inc sh_i
        bra @member
@done:
        lda sh_n
        rts
.endproc

; A = palette of member sh_i's name: dimmed if an item is chosen that the
; member cannot equip (every member for items that are not equipment).
.proc CanEquip
        .a16
        .i16
        lda sh_item
        beq @yes
        jsr Party_ItemRecord
        ldx sh_i
        lda f:game_party, x
        and #$00FF
        dec a                           ; bit (actor - 1) of the equippable mask
        ldy #ITEM_EQUIPPABLE
        cmp #16
        bcc :+
        sbc #16
        ldy #ITEM_EQUIPPABLE + 2
:       asl a
        tax
        lda Bits, x
        and [pt_rec], y
        beq @no
@yes:
        lda #PAL_WINDOW
        rts
@no:
        lda #PAL_DISABLED
        rts
.endproc

; --- quantity -----------------------------------------------------------------------------

; Choose how many of sh_item to buy or sell; A deals, B goes back to the list.
.proc Quantity
        .a16
        .i16
        lda sh_item
        jsr PriceOf
        lda sh_selling
        beq :+
        ldx sh_item
        lda f:game_items, x
        and #$00FF
        bra :++
:       jsr MaxBuy
:       sta sh_max
        lda #1
        sta sh_qty
        stz sh_held
        lda #QTY_WIN_X
        sta mn_x
        lda #QTY_WIN_Y
        sta mn_y
        lda #QTY_WIN_W
        sta mn_w
        lda #QTY_WIN_H
        sta mn_h
        jsr Menu_Window
        lda sh_item
        ldx #ITEM_X
        ldy #QTY_Y
        jsr ItemNameAt
        lda #QTY_COLON_X
        sta mn_x
        lda #QTY_Y
        sta mn_y
        lda #DIGIT_COLON
        jsr Menu_Char
        lda #TERM_CURRENCY
        ldx #TOTAL_CURRENCY_X
        ldy #TOTAL_Y
        jsr TermAt
        jsr DrawQuantity
        lda #TERM_HOW_MANY
        jsr HelpTerm
@frame:
        jsr Menu_Frame
        lda joy1_pressed
        bit #PAD_A
        bne @deal
        bit #PAD_B
        bne @cancel
        jsr Step
        beq @frame
        clc
        adc sh_qty
        bmi @low
        beq @low
        cmp sh_max
        bcc @set
        beq @set
        lda sh_max
        bra @set
@low:
        lda #1
@set:
        cmp sh_qty
        beq @frame
        sta sh_qty
        lda AssetSystemSounds + SYSSND_CURSOR
        jsr Menu_PlaySound
        jsr DrawQuantity
        bra @frame
@cancel:
        lda AssetSystemSounds + SYSSND_CANCEL
        jsr Menu_PlaySound
        jmp BackToList
@deal:
        jsr Confirm
        jsr Total
        lda sh_total
        sta pt_amount
        lda sh_total + 2
        sta pt_amount + 2
        lda sh_selling
        beq @buy
        lda #OP_ADD                     ; selling: gold for the items
        jsr Party_Gold
        lda #OP_REMOVE
        jsr ItemsByQuantity
        jsr BuildInventory
        bra @dealt
@buy:
        lda #OP_REMOVE
        jsr Party_Gold
        lda #OP_ADD
        jsr ItemsByQuantity
@dealt:
        jsr DrawGold
        jsr BackToList
        lda #TERM_THANKS
        jmp HelpTerm
.endproc

; The direction pressed or held (repeating): A = +1, -1, +10, -10 or 0 (Z set).
.proc Step
        .a16
        .i16
        lda joy1_held
        and #PAD_UP | PAD_DOWN | PAD_LEFT | PAD_RIGHT
        bne :+
        stz sh_held
        lda #0
        rts
:       lda sh_held                     ; 0 = just pressed
        inc sh_held
        cmp #0
        beq @step
        cmp #REPEAT_DELAY
        bcc @none
        sec
        sbc #REPEAT_DELAY
        and #REPEAT_RATE - 1
        bne @none
@step:
        lda joy1_held
        bit #PAD_UP
        beq :+
        lda #1
        rts
:       bit #PAD_DOWN
        beq :+
        lda #.loword(-1)
        rts
:       bit #PAD_RIGHT
        beq :+
        lda #10
        rts
:       lda #.loword(-10)
        rts
@none:
        lda #0
        rts
.endproc

; Items sh_item +/- sh_qty (A = OP_ADD or OP_REMOVE).
.proc ItemsByQuantity
        .a16
        .i16
        pha
        lda sh_qty
        sta pt_amount
        stz pt_amount + 2
        pla
        ldx sh_item
        jmp Party_Items
.endproc

; Quantity and total price.
.proc DrawQuantity
        .a16
        .i16
        lda sh_qty
        sta mn_value
        stz mn_value + 2
        lda #QTY_RIGHT
        ldx #QTY_Y
        ldy #QTY_DIGITS
        jsr Number
        jsr Total
        lda sh_total
        sta mn_value
        lda sh_total + 2
        sta mn_value + 2
        lda #TOTAL_RIGHT
        ldx #TOTAL_Y
        ldy #TOTAL_DIGITS
        jmp Number
.endproc

; sh_total = sh_qty × sh_price.
.proc Total
        .a16
        .i16
        stz sh_total
        stz sh_total + 2
        ldx sh_qty
        beq @done
@add:
        lda sh_total
        clc
        adc sh_price
        sta sh_total
        lda sh_total + 2
        adc sh_price + 2
        sta sh_total + 2
        dex
        bne @add
@done:
        rts
.endproc

; A = how many of sh_item (price in sh_price) can be bought: room up to 99 and
; as many as the gold pays for.
.proc MaxBuy
        .a16
        .i16
        ldx sh_item
        lda f:game_items, x
        and #$00FF
        sta sh_n
        lda #MAX_COUNT
        sec
        sbc sh_n
        bcs :+
        lda #0
:       sta sh_i                        ; room
        lda sh_price
        ora sh_price + 2
        bne :+
        lda sh_i                        ; free: as many as there is room for
        rts
:       stz sh_n
        stz sh_total
        stz sh_total + 2
@more:
        lda sh_n
        cmp sh_i
        bcs @done
        lda sh_total                    ; the price of one more
        clc
        adc sh_price
        sta sh_total
        lda sh_total + 2
        adc sh_price + 2
        sta sh_total + 2
        lda f:game_gold + 2             ; gold < total: no more
        cmp sh_total + 2
        bcc @done
        bne :+
        lda f:game_gold
        cmp sh_total
        bcc @done
:       inc sh_n
        bra @more
@done:
        lda sh_n
        rts
.endproc

; The list window again with the cursor kept (at most on the last item) and
; the top at most at the cursor.
.proc BackToList
        .a16
        .i16
        lda mm_count
        bne :+
        stz ls_cursor
        bra @top
:       lda ls_cursor
        cmp mm_count
        bcc @top
        lda mm_count
        dec a
        sta ls_cursor
@top:
        lda ls_top
        cmp ls_cursor
        bcc :+
        lda ls_cursor
        sta ls_top
:       lda #LIST_WIN_X
        sta mn_x
        lda #LIST_WIN_Y
        sta mn_y
        lda #LIST_WIN_W
        sta mn_w
        lda #LIST_WIN_H
        sta mn_h
        jsr Menu_Window
        lda ls_cursor
        ldx ls_top
        jmp ShowItems
.endproc
