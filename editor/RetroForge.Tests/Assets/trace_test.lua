-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 trace: every frame the pixel positions of the player and of the events
-- EXPECTED.events (indexes), the row of the open message window and whether its "next" arrow
-- shows. EXPECTED (from the C# test): frames, events. Messages and choices are answered with A
-- once they wait for it. One line per frame: "F frame window arrow plx ply e1x e1y ...", where
-- window is the first tilemap row of the window (0 = none) and arrow 1 if the arrow shows.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  pl_px = {{pl_px}}, pl_py = {{pl_py}}, ch_px = {{ch_px}}, ch_py = {{ch_py}}, text = {{text_state}},
}
local BG3_MAP = 0x4800                  -- word address of the message window's tilemap
local SKIN_TL, SKIN_ARROW = 96, 99      -- tiles of the window frame's top-left corner and the arrow
local ROWS = { 2, 9, 17 }               -- first rows of the window at the top, middle and bottom
local WIN_COL, ARROW_ROW, ARROW_COL = 2, 8, 28
local PAGE, ENDED, CHOICE = 4, 6, 10

local wram, vram = emu.memType.snesWorkRam, emu.memType.snesVideoRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rw(addr) return emu.readWord(w(addr), wram) end
local function tile(row, col) return emu.readWord((BG3_MAP + row * 32 + col) * 2, vram) & 0x3FF end

local frame, buttons, waiting, finished = 0, {}, 0, false

emu.addEventCallback(function()
  emu.setInput(buttons, 0)
end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  if finished then return end
  frame = frame + 1
  buttons = {}
  -- answer messages and choices after a short look
  local state = rw(SYM.text)
  if state == PAGE or state == ENDED or state == CHOICE then
    waiting = waiting + 1
    if waiting == 20 then buttons = { a = true }; waiting = 0 end
  else
    waiting = 0
  end
  local window, arrow = 0, 0
  for _, row in ipairs(ROWS) do
    if tile(row, WIN_COL) == SKIN_TL then
      window = row
      if tile(row + ARROW_ROW, ARROW_COL) == SKIN_ARROW then arrow = 1 end
    end
  end
  local parts = { "F", frame, window, arrow, rw(SYM.pl_px), rw(SYM.pl_py) }
  for _, i in ipairs(EXPECTED.events) do
    parts[#parts + 1] = rw(SYM.ch_px + i * 2)
    parts[#parts + 1] = rw(SYM.ch_py + i * 2)
  end
  print(table.concat(parts, " "))
  if frame >= EXPECTED.frames then
    finished = true
    print("RESULT OK (0 failures)")
    emu.stop(0)
  end
end, emu.eventType.endFrame)
