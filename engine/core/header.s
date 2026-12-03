; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Default ROM registration data ($FFB0-$FFDF, I 1-2-14ff.).
; The RetroForge build pipeline overwrites all fields from the project settings
; and computes complement and checksum. These defaults keep engine-only builds
; recognizable as LoROM + FastROM.

.segment "HEADER"
        .byte "00"                      ; $FFB0 maker code
        .byte "RFGE"                    ; $FFB2 game code
        .byte $00, $00, $00, $00, $00, $00, $00 ; $FFB6 fixed
        .byte $00                       ; $FFBD expansion RAM size
        .byte $00                       ; $FFBE special version
        .byte $00                       ; $FFBF cartridge sub-number
        .byte "RETROFORGE ENGINE    "   ; $FFC0 title (21 bytes)
        .byte $30                       ; $FFD5 map mode: mode 20, FastROM
        .byte $00                       ; $FFD6 cartridge type: ROM only
        .byte $08                       ; $FFD7 ROM size: 2 Mbit
        .byte $00                       ; $FFD8 RAM size
        .byte $01                       ; $FFD9 destination: North America
        .byte $33                       ; $FFDA fixed
        .byte $00                       ; $FFDB version
        .word $FFFF                     ; $FFDC complement (set by build)
        .word $0000                     ; $FFDE checksum (set by build)
