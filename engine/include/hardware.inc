; SPDX-FileCopyrightText: 2026 Epyx
; SPDX-License-Identifier: Zlib
;
; Super NES hardware register names.

.ifndef RF_HARDWARE_INC
RF_HARDWARE_INC = 1

; ---------------------------------------------------------------------------
; S-PPU ($2100-$213F)
; ---------------------------------------------------------------------------
INIDISP     = $2100     ; forced blank (bit 7), brightness (bits 0-3)
OBJSEL      = $2101     ; OBJ size and name base
OAMADDL     = $2102
OAMADDH     = $2103     ; bit 7: OBJ priority rotation
OAMDATA     = $2104
BGMODE      = $2105
MOSAIC      = $2106
BG1SC       = $2107
BG2SC       = $2108
BG3SC       = $2109
BG4SC       = $210A
BG12NBA     = $210B
BG34NBA     = $210C
BG1HOFS     = $210D     ; write twice (low, high)
BG1VOFS     = $210E
BG2HOFS     = $210F
BG2VOFS     = $2110
BG3HOFS     = $2111
BG3VOFS     = $2112
BG4HOFS     = $2113
BG4VOFS     = $2114
VMAIN       = $2115
VMADDL      = $2116
VMADDH      = $2117
VMDATAL     = $2118
VMDATAH     = $2119
M7SEL       = $211A
M7A         = $211B     ; write twice; also signed multiplicand
M7B         = $211C     ; write twice; also signed multiplier
M7C         = $211D
M7D         = $211E
M7X         = $211F
M7Y         = $2120
CGADD       = $2121
CGDATA      = $2122     ; write twice (low, high)
W12SEL      = $2123
W34SEL      = $2124
WOBJSEL     = $2125
WH0         = $2126
WH1         = $2127
WH2         = $2128
WH3         = $2129
WBGLOG      = $212A
WOBJLOG     = $212B
TM          = $212C     ; main screen designation
TS          = $212D     ; sub screen designation
TMW         = $212E
TSW         = $212F
CGWSEL      = $2130
CGADSUB     = $2131
COLDATA     = $2132
SETINI      = $2133
MPYL        = $2134
MPYM        = $2135
MPYH        = $2136
SLHV        = $2137     ; read-sensitive
RDOAM       = $2138     ; read-sensitive
RDVRAML     = $2139     ; read-sensitive
RDVRAMH     = $213A     ; read-sensitive
RDCGRAM     = $213B     ; read-sensitive
OPHCT       = $213C
OPVCT       = $213D
STAT77      = $213E
STAT78      = $213F     ; read-sensitive

; ---------------------------------------------------------------------------
; APU ports and WRAM port
; ---------------------------------------------------------------------------
APUIO0      = $2140     ; always write 8-bit (sound caution #10)
APUIO1      = $2141
APUIO2      = $2142
APUIO3      = $2143
WMDATA      = $2180     ; read-sensitive
WMADDL      = $2181
WMADDM      = $2182
WMADDH      = $2183

; ---------------------------------------------------------------------------
; S-CPU ($4200-$421F)
; ---------------------------------------------------------------------------
NMITIMEN    = $4200     ; bit 7 NMI, bits 4-5 H/V IRQ, bit 0 auto-joypad
WRIO        = $4201
WRMPYA      = $4202
WRMPYB      = $4203     ; result after 8 cycles
WRDIVL      = $4204
WRDIVH      = $4205
WRDIVB      = $4206     ; result after 16 cycles
HTIMEL      = $4207
HTIMEH      = $4208
VTIMEL      = $4209
VTIMEH      = $420A
MDMAEN      = $420B
HDMAEN      = $420C
MEMSEL      = $420D     ; bit 0: FastROM (3.58 MHz in banks $80+)
RDNMI       = $4210     ; read-sensitive (acknowledges NMI)
TIMEUP      = $4211     ; read-sensitive (acknowledges IRQ)
HVBJOY      = $4212     ; bit 0: auto-joypad read in progress
RDIO        = $4213
RDDIVL      = $4214
RDDIVH      = $4215
RDMPYL      = $4216
RDMPYH      = $4217
JOY1L       = $4218
JOY1H       = $4219
JOY2L       = $421A
JOY2H       = $421B
JOY3L       = $421C
JOY3H       = $421D
JOY4L       = $421E
JOY4H       = $421F

; ---------------------------------------------------------------------------
; DMA channel registers: channel n at base + n * DMA_STRIDE
; ---------------------------------------------------------------------------
DMA_STRIDE  = $10
DMAP0       = $4300     ; transfer parameters
BBAD0       = $4301     ; B-bus address
A1T0L       = $4302     ; A-bus address low/high
A1T0H       = $4303
A1B0        = $4304     ; A-bus bank
DAS0L       = $4305     ; byte count low/high (0 = 65536)
DAS0H       = $4306
DASB0       = $4307     ; HDMA indirect bank
A2A0L       = $4308
A2A0H       = $4309
NLTR0       = $430A

; DMAP transfer patterns
DMAP_1REG       = $00   ; 1 register, write once
DMAP_2REG       = $01   ; 2 registers, write once each (VRAM words)
DMAP_1REG_2X    = $02   ; 1 register, write twice
DMAP_FIXED      = $08   ; A-bus address fixed

; ---------------------------------------------------------------------------
; Joypad bits (16-bit read of JOYnL/JOYnH)
; ---------------------------------------------------------------------------
PAD_B       = $8000
PAD_Y       = $4000
PAD_SELECT  = $2000
PAD_START   = $1000
PAD_UP      = $0800
PAD_DOWN    = $0400
PAD_LEFT    = $0200
PAD_RIGHT   = $0100
PAD_A       = $0080
PAD_X       = $0040
PAD_L       = $0020
PAD_R       = $0010
PAD_SIGNATURE_MASK = $000F      ; must be %0000 for a standard controller

.endif
