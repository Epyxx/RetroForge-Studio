-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test of faces in messages (logic/face.s, text.s). An autorun event shows
-- messages with and without faces, then sets variable 1 to 1. Each time a window waits for A
-- the script prints "SCREENSHOT<n> <png hex>" and "FACE <n> <face_state> <OAM 0: x y tile attr>
-- <pen start>", then presses A. Every frame it checks that the window cells under a face lose
-- their priority only while the face's OBJs are up ("HOLE") and that the face's OBJs show only
-- over the window ("BARE"). Double-brace symbol placeholders are replaced with addresses from the
-- ld65 debug file.

local SYM = {
  state = {{text_state}}, face = {{face_state}}, fvram = {{face_vram}}, penstart = {{text_penstart}},
  vars = {{game_vars}}, lag = {{core_lag_frames}},
}
local wram, vram, oam = emu.memType.snesWorkRam, emu.memType.snesVideoRam, emu.memType.snesSpriteRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rw(addr) return emu.readWord(w(addr), wram) end

local frames, finished, buttons, lastLag, lagFrames, waited, shots, doneAt, problems = 0, false, {}, 0, 0, 0, 0, nil, 0
emu.addEventCallback(function() emu.setInput(buttons, 0) end, emu.eventType.inputPolled)

local function finish(ok, why)
  if why then print(why) end
  print(string.format("LAGFRAMES %d", lagFrames))
  print("RESULT " .. (ok and "OK" or "FAILED"))
  finished = true
  emu.stop(ok and 0 or 1)
end

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  buttons = {}
  local lag = rw(SYM.lag)
  if frames > 60 and lag > lastLag and not emu.getState()["ppu.forcedBlank"] then
    lagFrames = lagFrames + (lag - lastLag)
    print(string.format("LAG %d at frame %d", lag - lastLag, frames))
  end
  lastLag = lag

  local fvram = rw(SYM.fvram)
  if fvram ~= 0 and problems < 5 then
    local up = emu.read(2, oam) == 160 and (emu.read(3, oam) & 1) == 1
    for row = 0, 5 do
      for col = 0, 5 do
        local cell = emu.readWord((fvram + row * 32 + col) * 2, vram)
        if cell ~= 0 and (cell & 0x2000) == 0 and not up then
          print(string.format("HOLE at frame %d (cell %d,%d)", frames, col, row)); problems = problems + 1
        end
        if up and cell == 0 then
          print(string.format("BARE at frame %d (cell %d,%d)", frames, col, row)); problems = problems + 1
        end
      end
    end
  end

  local state = rw(SYM.state)
  if state == 4 or state == 6 then
    waited = waited + 1
    if waited == 12 then
      shots = shots + 1
      print("SCREENSHOT" .. shots .. " " .. (emu.takeScreenshot():gsub(".", function(c) return string.format("%02X", c:byte()) end)))
      print(string.format("FACE %d %d %d %d %d %d %d", shots, rw(SYM.face), emu.read(0, oam), emu.read(1, oam),
        emu.read(2, oam), emu.read(3, oam), rw(SYM.penstart)))
    end
    if waited == 14 or waited == 15 then buttons = { a = true } end
  else
    waited = 0
  end
  if rw(SYM.vars + 2) == 1 and not doneAt then doneAt = frames end
  if doneAt and frames == doneAt + 30 then
    print(string.format("END %d", rw(SYM.face)))
    finish(problems == 0)
  end
  if frames > EXPECTED.frames then finish(false, "FAIL timeout") end
end, emu.eventType.endFrame)
