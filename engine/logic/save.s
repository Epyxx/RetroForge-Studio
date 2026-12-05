; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Saves in battery-backed SRAM (LoROM bank $70) and the save screen.
;
; - The build decides what a save holds: AssetSave has the layout hash, the
;   sizes and the WRAM ranges (editor/RetroForge.Compiler/Saves/SaveLayout.cs).
;   Without SRAM the copy size is 0 and nothing can be saved.
; - A copy (SaveFormat.cs): $00 "RFS1", $04 layout hash, $08 sequence number,
;   $0A data length, $0C leader's name (16 bytes), $1C leader's level, $1E map
;   index, $20 play time in frames, $24 data: map index, x, y, facing (words),
;   then the ranges; at the end a CRC-16/CCITT (init $FFFF, polynomial $1021)
;   of everything before it.
; - Names are kept as text: strip numbers change from build to build, so a
;   loaded save finds its actors' name strips in this build's name table
;   (MENU_NAMES; a name it does not know gets the database name's strip).
; - Every file has two copies, A and B, at SRAM offset (file × 2 + copy) ×
;   copy size. A save writes A completely, then B: a power loss leaves either
;   the new save in A or the old one in B. Loading takes the newest valid copy
;   (sequence numbers wrap) and writes it over the other one if that one is
;   broken or older.
; - Copies are built and checked in sv_buf (WRAM) and moved with MVN; long
;   checks wait for the next frame near the V-blank (Menu_Yield), so the
;   screens never lag.
; - Play time: game_time is brought up to date from core_time (frames since
;   power-on) when a save is written.
;
; The save screen (MenuLayouts.cs, C# reference SaveScreens.cs): a help window
; and the files with the leader's name and level, the place and the play time.
;
; All routines: AXY16, D = $0000, DBR = $80.

.p816
.smart -

.include "hardware.inc"
.include "macros.inc"
.include "core_api.inc"
.include "assets.inc"
.include "party.inc"

.export Save_Init, Save_Available, Save_Write, Save_Load, Save_Scan, Save_Any
.export SaveScreen_Run, SaveScreen_Draw, SaveScreen_Loop
.export req_save, req_load

.import Menu_Enter, Menu_Show, Menu_Close, Menu_Frame, Menu_ClearCanvas, Menu_Clear, Menu_Char, Menu_Yield
.import Menu_ListDraw, Menu_ListInput
.import mn_x, mn_y, mn_w, mn_h, mn_value
.import ls_x, ls_y, ls_w, ls_rows, ls_count, ls_top, ls_cursor, ls_draw, ls_step, ls_pal
.import DrawLayout, Number, StripAt, TermAt, Buzzer, Confirm
.import Party_ActorOffset, Chars_Draw, Main_FadeIn
.importzp map_index, pl_x, pl_y, pl_facing, pl_speed, req_map, req_x, req_y, req_facing, pt_rec

SRAM            = $700000
FILES           = 8                     ; at most (AssetSave + SAVE_FILES: the game's)
VISIBLE_FILES   = 3                     ; the save screen shows 3 files and scrolls

; copy layout (SaveFormat.cs)
SV_MAGIC        = $00
SV_HASH         = $04
SV_SEQUENCE     = $08
SV_LENGTH       = $0A
SV_NAME         = $0C                   ; 16 bytes: the text (strip numbers change between builds)
SV_LEVEL        = $1C
SV_MAP          = $1E
SV_TIME         = $20
SV_DATA         = $24
NAME_BYTES      = 16
CORE_SIZE       = 8
MAGIC_LOW       = $4652                 ; "RF"
MAGIC_HIGH      = $3253                 ; "S2"
BUF_SIZE        = 8192

LAYOUT_SAVE     = 5
TERM_LEVEL      = 1
TERM_FILE       = 37
TERM_EMPTY      = 38
TERM_SAVE_WHICH = 39
TERM_LOAD_WHICH = 40
TERM_SAVED      = 41

HELP_X          = 1
HELP_Y          = 1
HELP_W          = 30
FILE_X          = 2
FILE_Y          = 5
FILE_STEP       = 7
FILE_HIGHLIGHT_W = 30
FILE_NAME_X     = 10
FILE_LEVEL_TERM_X = 22
FILE_LEVEL_RIGHT = 28
FILE_TIME_RIGHT = 28
LIST_CONFIRM    = 2
LIST_CANCEL     = 3

.segment "BSS"
req_save:       .res 2                  ; non-zero: the event VM asks for the save screen
req_load:       .res 2                  ; file + 1 to load (test hook)
sv_time_start:  .res 4                  ; core_time when game_time was last brought up to date
sv_crc:         .res 2
sv_tmp:         .res 4
sv_len:         .res 2
sv_file:        .res 2
sv_i:           .res 2
sv_y:           .res 2
sv_copy:        .res 2
sv_num:         .res 4                  ; division
sv_rem:         .res 2
sv_div:         .res 2
sv_last:        .res 2                  ; file saved or loaded last (the cursor)
sv_mode:        .res 2                  ; save screen: 0 saving, 1 loading
; per file, after Save_Scan
sv_valid:       .res FILES * 2          ; newest valid copy + 1, 0 = none
sv_same:        .res FILES * 2          ; non-zero: both copies valid with the same sequence
sv_seq:         .res FILES * 2

.segment "BSS7E" : far
; per file, after Save_Scan: what the save screen shows
sv_name:        .res FILES * 2
sv_level:       .res FILES * 2
sv_map:         .res FILES * 2
sv_time:        .res FILES * 4

.segment "BSS7F" : far
sv_buf:         .res BUF_SIZE

.segment "RODATA"
; CRC-16/CCITT of each byte value
CrcTable:
.repeat 256, i
        crc .set i << 8
        .repeat 8
                .if crc & $8000
                        crc .set ((crc << 1) ^ $1021) & $FFFF
                .else
                        crc .set (crc << 1) & $FFFF
                .endif
        .endrepeat
        .word crc
.endrepeat

.segment "CODE"

; A new game: play time 0.
.proc Save_Init
        .a16
        .i16
        lda #0
        sta f:game_time
        sta f:game_time + 2
        jsr ReadTime
        sta sv_time_start
        stx sv_time_start + 2
        stz sv_last
        stz req_save
        stz req_load
        rts
.endproc

; A = 1 if the cartridge can save (and Z clear), 0 without SRAM.
.proc Save_Available
        .a16
        .i16
        lda AssetSave + SAVE_COPY_SIZE
        beq :+
        lda #1
:       rts
.endproc

; core_time: A = low word, X = high word (read again if the NMI changed it).
.proc ReadTime
        .a16
        .i16
:       ldx core_time + 2
        lda core_time
        cpx core_time + 2
        bne :-
        rts
.endproc

; game_time += frames since sv_time_start.
.proc SyncTime
        .a16
        .i16
        jsr ReadTime
        pha
        phx
        sec
        sbc sv_time_start
        sta sv_tmp
        txa
        sbc sv_time_start + 2
        sta sv_tmp + 2
        lda f:game_time
        clc
        adc sv_tmp
        sta f:game_time
        lda f:game_time + 2
        adc sv_tmp + 2
        sta f:game_time + 2
        pla
        sta sv_time_start + 2
        pla
        sta sv_time_start
        rts
.endproc

; --- copies -------------------------------------------------------------------------------

; A = SRAM offset of copy A (file × 2 + copy).
.proc CopyOffset
        .a16
        .i16
        tax
        lda #0
:       cpx #0
        beq :+
        clc
        adc AssetSave + SAVE_COPY_SIZE
        dex
        bra :-
:       rts
.endproc

; SRAM copy A (file × 2 + copy) to sv_buf.
.proc ReadCopy
        .a16
        .i16
        jsr CopyOffset
        tax
        ldy #.loword(sv_buf)
        lda AssetSave + SAVE_COPY_SIZE
        dec a
        phb
        mvn #^SRAM, #^sv_buf
        plb
        rts
.endproc

; sv_buf to SRAM copy A (file × 2 + copy).
.proc WriteCopy
        .a16
        .i16
        jsr CopyOffset
        tay
        ldx #.loword(sv_buf)
        lda AssetSave + SAVE_COPY_SIZE
        dec a
        phb
        mvn #^sv_buf, #^SRAM
        plb
        rts
.endproc

; A = CRC of sv_buf's header and data; sv_len = their length (the checksum's offset).
.proc Checksum
        .a16
        .i16
        lda AssetSave + SAVE_DATA_SIZE
        clc
        adc #SV_DATA
        sta sv_len
        lda #$FFFF
        sta sv_crc
        ldx #0
@byte:
        txa
        and #$007F
        bne :+
        jsr Menu_Yield                  ; every 128 bytes (about 40,000 master clocks)
:       lda sv_crc
        xba
        sta sv_tmp                      ; low byte: crc >> 8, high byte: crc << 8
        eor f:sv_buf, x
        and #$00FF
        asl a
        tay
        lda sv_tmp
        and #$FF00
        eor CrcTable, y
        sta sv_crc
        inx
        cpx sv_len
        bne @byte
        lda sv_crc
        rts
.endproc

; Carry clear if sv_buf holds a valid copy of this layout.
.proc CheckBuffer
        .a16
        .i16
        lda f:sv_buf + SV_MAGIC
        cmp #MAGIC_LOW
        bne @bad
        lda f:sv_buf + SV_MAGIC + 2
        cmp #MAGIC_HIGH
        bne @bad
        lda f:sv_buf + SV_HASH
        cmp AssetSave + SAVE_HASH
        bne @bad
        lda f:sv_buf + SV_HASH + 2
        cmp AssetSave + SAVE_HASH + 2
        bne @bad
        lda f:sv_buf + SV_LENGTH
        cmp AssetSave + SAVE_DATA_SIZE
        bne @bad
        jsr Checksum
        ldx sv_len
        cmp f:sv_buf, x
        bne @bad
        clc
        rts
@bad:
        sec
        rts
.endproc

; --- scanning -----------------------------------------------------------------------------

; The newest valid copy and its summary of every file.
.proc Save_Scan
        .a16
        .i16
        stz sv_file
:       lda sv_file
        jsr ScanFile
        inc sv_file
        lda sv_file
        cmp AssetSave + SAVE_FILES
        bcc :-
        rts
.endproc

; The newest valid copy and its summary of file A.
.proc ScanFile
        .a16
        .i16
        sta sv_file
        asl a
        tax
        stz sv_valid, x
        stz sv_same, x
        lda AssetSave + SAVE_COPY_SIZE
        bne :+
        rts
:       stz sv_copy
@copy:
        lda sv_file
        asl a
        ora sv_copy
        jsr ReadCopy
        jsr CheckBuffer
        bcs @next
        lda sv_file
        asl a
        tax
        lda sv_valid, x
        beq @take                       ; the first valid copy
        lda f:sv_buf + SV_SEQUENCE      ; B valid too: newer than A?
        cmp sv_seq, x
        bne :+
        lda #1                          ; the same save in both copies
        sta sv_same, x
        bra @next
:       sec
        sbc sv_seq, x
        bmi @next                       ; older (sequence numbers wrap)
@take:
        lda sv_copy
        inc a
        sta sv_valid, x
        lda f:sv_buf + SV_SEQUENCE
        sta sv_seq, x
        phx
        lda #.loword(sv_buf) + SV_NAME  ; the leader's name strip in this build
        sta pt_rec
        A8
        lda #^sv_buf
        sta pt_rec + 2
        A16
        jsr NameStrip
        plx
        sta f:sv_name, x
        lda f:sv_buf + SV_LEVEL
        sta f:sv_level, x
        lda f:sv_buf + SV_MAP
        sta f:sv_map, x
        txa
        asl a
        tax
        lda f:sv_buf + SV_TIME
        sta f:sv_time, x
        lda f:sv_buf + SV_TIME + 2
        sta f:sv_time + 2, x
@next:
        inc sv_copy
        lda sv_copy
        cmp #2
        beq :+
        jmp @copy
:       rts
.endproc

; A = the number of files with a valid copy (Z set if none); scans every file.
.proc Save_Any
        .a16
        .i16
        jsr Save_Scan
        stz sv_tmp
        lda AssetSave + SAVE_FILES
        dec a
        asl a
        tax
:       lda sv_valid, x
        beq :+
        inc sv_tmp
:       dex
        dex
        bpl :--
        lda sv_tmp
        rts
.endproc

; --- saving -------------------------------------------------------------------------------

; Save the game in file A (both copies, A first). Carry set if the file does
; not read back as valid (no SRAM or broken SRAM).
.proc Save_Write
        .a16
        .i16
        pha
        jsr SyncTime
        pla
        jsr ScanFile                    ; the sequence goes on from the newest copy
        lda sv_file
        asl a
        tax
        lda #1
        ldy sv_valid, x
        beq :+
        lda sv_seq, x
        inc a
:       jsr Build
        lda sv_file
        asl a
        jsr WriteCopy
        lda sv_file
        asl a
        inc a
        jsr WriteCopy
        lda sv_file
        sta sv_last
        jsr ScanFile
        lda sv_file
        asl a
        tax
        lda sv_same, x                  ; both copies hold the new save
        beq :+
        clc
        rts
:       sec
        rts
.endproc

; The game as a copy with sequence number A in sv_buf.
.proc Build
        .a16
        .i16
        sta f:sv_buf + SV_SEQUENCE
        lda #MAGIC_LOW
        sta f:sv_buf + SV_MAGIC
        lda #MAGIC_HIGH
        sta f:sv_buf + SV_MAGIC + 2
        lda AssetSave + SAVE_HASH
        sta f:sv_buf + SV_HASH
        lda AssetSave + SAVE_HASH + 2
        sta f:sv_buf + SV_HASH + 2
        lda AssetSave + SAVE_DATA_SIZE
        sta f:sv_buf + SV_LENGTH
        ; summary: the leader, the place, the play time
        lda #0
        sta f:sv_buf + SV_LEVEL
        ldx #NAME_BYTES - 2
:       sta f:sv_buf + SV_NAME, x
        dex
        dex
        bpl :-
        lda f:game_party
        and #$00FF
        beq :+
        jsr Party_ActorOffset
        tax
        lda f:game_actors + ACT_LEVEL, x
        sta f:sv_buf + SV_LEVEL
        txa                             ; the name (16 bytes)
        clc
        adc #.loword(game_actors) + ACT_NAME
        tax
        ldy #.loword(sv_buf) + SV_NAME
        lda #NAME_BYTES - 1
        phb
        mvn #^game_actors, #^sv_buf
        plb
:       lda map_index
        sta f:sv_buf + SV_MAP
        sta f:sv_buf + SV_DATA
        lda f:game_time
        sta f:sv_buf + SV_TIME
        lda f:game_time + 2
        sta f:sv_buf + SV_TIME + 2
        ; data: the core block, then the ranges
        lda pl_x
        sta f:sv_buf + SV_DATA + 2
        lda pl_y
        sta f:sv_buf + SV_DATA + 4
        lda pl_speed                    ; facing (low), the player's speed (high)
        xba
        ora pl_facing
        sta f:sv_buf + SV_DATA + 6
        ldy #.loword(sv_buf) + SV_DATA + CORE_SIZE
        stz sv_i
        stz sv_tmp                      ; range table offset
@range:
        lda sv_i
        cmp AssetSave + SAVE_RANGE_COUNT
        beq @sum
        ldx sv_tmp
        lda AssetSave + SAVE_RANGES + 3, x
        dec a
        pha
        lda AssetSave + SAVE_RANGES, x
        tax
        pla
        phb
        mvn #^game_actors, #^sv_buf     ; (every range is in bank $7E)
        plb
        jsr NextRange
        bra @range
@sum:
        jsr Checksum
        ldx sv_len
        sta f:sv_buf, x
        rts
.endproc

; sv_i + 1, sv_tmp: the next range's table offset. Keeps Y.
.proc NextRange
        .a16
        .i16
        inc sv_i
        lda sv_tmp
        clc
        adc #5
        sta sv_tmp
        rts
.endproc

; --- loading ------------------------------------------------------------------------------

; Load file A: the newest valid copy goes into the game state, the position
; into the map change request (req_map ...), and the other copy is repaired if
; it is broken or older. Carry set if the file has no valid copy.
.proc Save_Load
        .a16
        .i16
        jsr ScanFile
        lda sv_file
        asl a
        tax
        lda sv_valid, x
        bne :+
        sec
        rts
:       dec a
        sta sv_copy
        lda sv_file
        asl a
        ora sv_copy
        jsr ReadCopy
        jsr CheckBuffer
        bcc :+
        rts                             ; (changed since the scan)
:       lda sv_file                     ; repair the other copy
        asl a
        tax
        lda sv_same, x
        bne @state
        lda sv_file
        asl a
        ora sv_copy
        eor #1
        jsr WriteCopy
@state:
        ldy #.loword(sv_buf) + SV_DATA + CORE_SIZE
        stz sv_i
        stz sv_tmp
@range:
        lda sv_i
        cmp AssetSave + SAVE_RANGE_COUNT
        beq @core
        phy
        ldx sv_tmp
        lda AssetSave + SAVE_RANGES + 3, x
        sta sv_len
        lda AssetSave + SAVE_RANGES, x
        tay                             ; destination in bank $7E
        plx                             ; source in sv_buf
        lda sv_len
        dec a
        phb
        mvn #^sv_buf, #^game_actors
        plb
        phx
        ply                             ; (the next source)
        jsr NextRange
        bra @range
@core:
        jsr FixNameStrips
        lda f:sv_buf + SV_DATA + 2
        sta req_x
        lda f:sv_buf + SV_DATA + 4
        sta req_y
        lda f:sv_buf + SV_DATA + 6
        sta req_facing                  ; (Player_Place uses the low bits)
        xba
        and #$00FF                      ; the player's speed; 0 (an older save): the start speed
        beq :+
        sta pl_speed
:
        lda f:sv_buf + SV_DATA
        sta req_map                     ; last: the main loop acts on it
        jsr ReadTime
        sta sv_time_start
        stx sv_time_start + 2
        lda sv_file
        sta sv_last
        clc
        rts
.endproc

; Every actor's name strip from this build's name table (by the name's text).
.proc FixNameStrips
        .a16
        .i16
        stz sv_i
@actor:
        lda sv_i
        cmp AssetDatabase + DB_ACTOR_COUNT
        bcs @done
        inc a                           ; the name in the actor state
        jsr Party_ActorOffset
        sta sv_y
        clc
        adc #.loword(game_actors) + ACT_NAME
        sta pt_rec
        A8
        lda #^game_actors
        sta pt_rec + 2
        A16
        jsr NameStrip
        cmp #NO_STRIP
        bne @store
        lda sv_i                        ; unknown: the database name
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
        lda [pt_rec]                    ; ACTR_NAME_STRIP
@store:
        ldx sv_y
        sta f:game_actors + ACT_NAME_STRIP, x
        inc sv_i
        bra @actor
@done:
        rts
.endproc

; A = this build's strip of the name at [pt_rec] ($00-terminated or 16
; characters), NO_STRIP if the name table does not have it.
.proc NameStrip
        .a16
        .i16
        ldx AssetMenu + MENU_NAMES
        lda a:0, x
        sta sv_len                      ; names left
        inx
        inx
@entry:
        lda sv_len
        beq @none
        phx
        lda a:0, x                      ; the text
        tax
        ldy #0
        A8
@char:
        lda a:0, x
        cmp [pt_rec], y
        bne @next
        cmp #0
        beq @found
        inx
        iny
        cpy #NAME_BYTES
        bne @char
        lda a:0, x                      ; 16 equal characters: the text must end too
        beq @found
@next:
        A16
        plx
        inx
        inx
        inx
        inx
        dec sv_len
        bra @entry
@found:
        A16
        plx
        lda a:2, x
        rts
@none:
        lda #NO_STRIP
        rts
.endproc

; --- save screen --------------------------------------------------------------------------

; The save screen of a Open save menu command: from the map and back.
.proc SaveScreen_Run
        .a16
        .i16
        jsr Menu_Enter
        lda #0                          ; saving
        jsr SaveScreen_Draw
        jsr Menu_Show
        jsr SaveScreen_Loop
        stz req_save
        jsr Menu_Close
        jsr Chars_Draw
        jmp Main_FadeIn
.endproc

; The save screen on the canvas (A = 0 saving, 1 loading): the question and
; the files, the cursor on the file saved or loaded last.
.proc SaveScreen_Draw
        .a16
        .i16
        sta sv_mode
        jsr Menu_ClearCanvas
        lda #LAYOUT_SAVE
        jsr DrawLayout
        lda #TERM_SAVE_WHICH
        ldx sv_mode
        beq :+
        lda #TERM_LOAD_WHICH
:       jsr HelpTerm
        jsr Save_Scan
        lda #FILE_X
        sta ls_x
        lda #FILE_Y
        sta ls_y
        lda #FILE_HIGHLIGHT_W
        sta ls_w
        lda AssetSave + SAVE_FILES
        sta ls_count
        cmp #VISIBLE_FILES
        bcc :+
        lda #VISIBLE_FILES
:       sta ls_rows
        lda #FILE_STEP
        sta ls_step
        lda sv_last                     ; the cursor's file, scrolled as little as needed
        sta ls_cursor
        sec
        sbc ls_rows
        inc a
        bpl :+
        lda #0
:       sta ls_top
        lda #.loword(FileRow)
        sta ls_draw
        stz ls_pal
        jmp Menu_ListDraw
.endproc

; Saving: A saves in the file under the cursor, B leaves. Loading: A loads the
; file under the cursor (carry clear; the position is in req_map ...), B leaves
; (carry set).
.proc SaveScreen_Loop
        .a16
        .i16
@frame:
        jsr Menu_Frame
        jsr Menu_ListInput
        cmp #LIST_CANCEL
        beq @done
        cmp #LIST_CONFIRM
        bne @frame
        lda sv_mode
        beq @save
        lda ls_cursor                   ; loading
        jsr Save_Load
        bcs :+
        jsr Confirm
        clc
        rts
:       jsr Buzzer
        bra @frame
@save:
        lda ls_cursor
        jsr Save_Write
        php
        jsr Menu_ListDraw
        plp
        bcc :+
        jsr Buzzer
        bra @frame
:       jsr Confirm
        lda #TERM_SAVED
        jsr HelpTerm
        bra @frame
@done:
        sec
        rts
.endproc

; The help window with term A.
.proc HelpTerm
        .a16
        .i16
        pha
        lda #HELP_X
        sta mn_x
        lda #HELP_Y
        sta mn_y
        lda #HELP_W
        sta mn_w
        lda #2
        sta mn_h
        jsr Menu_Clear
        pla
        ldx #HELP_X
        ldy #HELP_Y
        jmp TermAt
.endproc

; File A at (mn_x, mn_y): "File n", the leader's name and level; the place
; and the play time below; or "(empty)".
.proc FileRow
        .a16
        .i16
        sta sv_i
        lda mn_y
        inc a
        sta sv_y
        lda #TERM_FILE
        ldx #FILE_X
        ldy sv_y
        jsr TermAt
        lda AssetMenu + MENU_TERMS      ; the number one cell after the term
        clc
        adc #TERM_FILE * 2
        tax
        lda a:0, x
        asl a
        asl a
        clc
        adc AssetMenu + MENU_STRIPS
        tax
        lda a:3, x                      ; cells of the strip
        and #$007F
        clc
        adc #FILE_X + 1
        sta mn_x
        lda sv_y
        sta mn_y
        lda sv_i
        inc a
        jsr Menu_Char
        lda sv_i
        asl a
        tax
        lda sv_valid, x
        bne @file
        lda #TERM_EMPTY
        ldx #FILE_NAME_X
        ldy sv_y
        jmp TermAt
@file:
        lda f:sv_name, x
        ldx #FILE_NAME_X
        ldy sv_y
        jsr StripAt
        lda #TERM_LEVEL
        ldx #FILE_LEVEL_TERM_X
        ldy sv_y
        jsr TermAt
        lda sv_i
        asl a
        tax
        lda f:sv_level, x
        sta mn_value
        stz mn_value + 2
        lda #FILE_LEVEL_RIGHT
        ldx sv_y
        ldy #2
        jsr Number
        inc sv_y                        ; the second line
        inc sv_y
        lda sv_i
        asl a
        tax
        lda f:sv_map, x
        asl a
        clc
        adc AssetMenu + MENU_MAP_NAMES
        tax
        lda a:0, x
        ldx #FILE_NAME_X
        ldy sv_y
        jsr StripAt
        jmp PlayTime
.endproc

; The play time of file sv_i as "hh:mm" ending at FILE_TIME_RIGHT, row sv_y.
.proc PlayTime
        .a16
        .i16
        lda sv_i
        asl a
        asl a
        tax
        lda f:sv_time, x
        sta sv_num
        lda f:sv_time + 2, x
        sta sv_num + 2
        lda #60 * 60                    ; frames per minute
        sta sv_div
        lda f:STAT78                    ; bit 4: PAL
        and #$0010
        beq :+
        lda #50 * 60
        sta sv_div
:       jsr Divide                      ; sv_num = minutes
        lda sv_num + 2
        bne @max
        lda sv_num
        cmp #100 * 60
        bcc :+
@max:
        lda #100 * 60 - 1               ; 99:59
        sta sv_num
        stz sv_num + 2
:       lda #60
        sta sv_div
        jsr Divide                      ; sv_num = hours, A = minutes
        pha
        lda sv_num
        sta mn_value
        stz mn_value + 2
        lda #FILE_TIME_RIGHT - 3
        ldx sv_y
        ldy #2
        jsr Number
        lda #FILE_TIME_RIGHT - 2
        sta mn_x
        lda sv_y
        sta mn_y
        lda #DIGIT_COLON
        jsr Menu_Char
        pla                             ; minutes: two digits
        sta sv_num
        stz sv_num + 2
        lda #10
        sta sv_div
        jsr Divide
        pha
        lda #FILE_TIME_RIGHT - 1
        sta mn_x
        lda sv_num
        jsr Menu_Char
        lda #FILE_TIME_RIGHT
        sta mn_x
        pla
        jmp Menu_Char
.endproc

; sv_num (32 bits) / sv_div (16 bits, below $8000): quotient in sv_num, A = remainder.
.proc Divide
        .a16
        .i16
        stz sv_rem
        ldx #32
@bit:
        asl sv_num
        rol sv_num + 2
        rol sv_rem
        lda sv_rem
        sec
        sbc sv_div
        bcc :+
        sta sv_rem
        inc sv_num
:       dex
        bne @bit
        lda sv_rem
        rts
.endproc
