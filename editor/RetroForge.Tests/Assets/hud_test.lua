-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test of the HUD (logic/hud.s). An autorun event sets variable 2 to 1, 2, ...
-- at the moments to look at; 8 frames later the script prints "SCREENSHOT<n> <png hex>" and
-- "HUD <n> <hud_shown> <gold> <leader HP> <map>". A message is answered with A after its
-- screenshot ("SCREENSHOT" + "HUD 0 ..."). Variable 1 = 1 starts the teleport to another map:
-- 30 frames after it arrived one more shot shows its name, 200 frames later the HUD.
-- Every frame: while a message is open the HUD's rows must be empty and hud_shown 0 ("SHOWN").
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  state = {{text_state}}, shown = {{hud_shown}}, vars = {{game_vars}}, lag = {{core_lag_frames}},
  gold = {{game_gold}}, actors = {{game_actors}}, map = {{map_index}},
}
local wram, vram = emu.memType.snesWorkRam, emu.memType.snesVideoRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rw(addr) return emu.readWord(w(addr), wram) end

local frames, finished, buttons, lastLag, lagFrames, problems = 0, false, {}, 0, 0, 0
local mark, markAt, waited, arrived, shot, open = 0, nil, 0, nil, 0, 0
emu.addEventCallback(function() emu.setInput(buttons, 0) end, emu.eventType.inputPolled)

local function finish(ok, why)
  if why then print(why) end
  print(string.format("LAGFRAMES %d", lagFrames))
  print("RESULT " .. (ok and "OK" or "FAILED"))
  finished = true
  emu.stop(ok and 0 or 1)
end

local function screenshot(n)
  print("SCREENSHOT" .. (shot + 1) .. " " .. (emu.takeScreenshot():gsub(".", function(c) return string.format("%02X", c:byte()) end)))
  shot = shot + 1
  local gold = rw(SYM.gold) + (emu.read(w(SYM.gold) + 2, wram) << 16)
  print(string.format("HUD %d %d %d %d %d", n, rw(SYM.shown), gold, rw(SYM.actors + 6), rw(SYM.map)))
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

  local state = rw(SYM.state)
  if state ~= 0 then open = open + 1 else open = 0 end
  if open >= 2 and problems < 5 then                    -- (cleared rows arrive in the next V-blank)
    if rw(SYM.shown) ~= 0 then print(string.format("SHOWN at frame %d", frames)); problems = problems + 1 end
    for cell = 2 * 32, 8 * 32 - 1 do                 -- the HUD's rows (top) stay empty under a bottom window
      if emu.readWord((0x4800 + cell) * 2, vram) ~= 0 then
        print(string.format("CELL %d at frame %d", cell, frames)); problems = problems + 1; break
      end
    end
  end

  if state == 4 or state == 6 then
    waited = waited + 1
    if waited == 12 then screenshot(0) end
    if waited == 14 or waited == 15 then buttons = { a = true } end
  else
    waited = 0
  end

  local m = rw(SYM.vars + 4)
  if m ~= mark then mark = m; markAt = frames end
  if markAt and frames == markAt + 8 then screenshot(mark) end

  if rw(SYM.vars + 2) == 1 and rw(SYM.map) == 1 and not emu.getState()["ppu.forcedBlank"] and not arrived then arrived = frames end
  if arrived and frames == arrived + 30 then screenshot(100) end
  if arrived and frames == arrived + 200 then
    screenshot(101)
    finish(problems == 0)
  end
  if frames > EXPECTED.frames then finish(false, "FAIL timeout") end
end, emu.eventType.endFrame)
