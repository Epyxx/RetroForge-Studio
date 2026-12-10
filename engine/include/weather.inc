; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Weather particles (logic/weather.s, C# reference Compiler/Effects/Weather.cs): four 8 x 8
; OBJ tiles (4bpp: rain, snow, two leaf frames), OBJ palette 7 and the leaves' sway.

WeatherTiles:
        .byte $02, $00, $02, $00, $04, $00, $00, $04, $08, $00, $08, $00, $00, $10, $00, $00
        .byte $00, $00, $00, $00, $00, $00, $00, $00, $00, $00, $00, $00, $00, $00, $00, $00
        .byte $00, $00, $00, $00, $10, $10, $28, $38, $10, $10, $00, $00, $00, $00, $00, $00
        .byte $00, $00, $00, $00, $00, $00, $00, $00, $00, $00, $00, $00, $00, $00, $00, $00
        .byte $00, $00, $00, $00, $04, $00, $0C, $00, $10, $08, $00, $08, $00, $00, $00, $00
        .byte $00, $00, $18, $00, $3C, $00, $3C, $00, $18, $00, $08, $00, $00, $00, $00, $00
        .byte $00, $00, $00, $00, $20, $00, $30, $00, $08, $10, $00, $10, $00, $00, $00, $00
        .byte $00, $00, $18, $00, $3C, $00, $3C, $00, $18, $00, $10, $00, $00, $00, $00, $00
WeatherPalette:                         ; transparent, rain, snow white, snow blue, leaf orange, leaf red, stem
        .word $0000, $7F14, $7FFF, $7F98, $125E, $0D58, $0D0E, $0000, $0000, $0000, $0000, $0000, $0000, $0000, $0000, $0000
WeatherSway:                            ; round(6 sin(2 pi i / 32)), signed
        .byte 0, 1, 2, 3, 4, 5, 6, 6, 6, 6, 6, 5, 4, 3, 2, 1, 0, 255, 254, 253, 252, 251, 250, 250, 250, 250, 250, 251, 252, 253, 254, 255
