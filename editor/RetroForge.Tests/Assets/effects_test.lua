-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test of the screen effects (logic/effects.s). An autorun event runs tint,
-- flash, shake and mosaic commands with waits; every frame the script prints
-- "FX <frame> <tint r g b> <shake> <mosaic shadow> <BG1 H scroll> <BG half amounts> <CGRAM color 17>"
-- for the C# test to compare with ScreenEffects. When variable 1 is 1 the event has ended: the
-- script opens the main menu (X), closes it (B) and prints "AFTER <CGRAM color 17> <fx_map>".
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  cur = {{fx_cur}}, shake = {{fx_shake}}, used = {{fx_used}}, map = {{fx_map}}, mosaic = {{shadow_mosaic}},
  scroll = {{shadow_bg_scroll}}, vars = {{game_vars}}, lag = {{core_lag_frames}},
}
local wram, cgram = emu.memType.snesWorkRam, emu.memType.snesCgRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rw(addr) return emu.readWord(w(addr), wram) end
local function rb(addr) return emu.read(w(addr), wram) end
local function sw(addr) local v = rw(addr); if v >= 0x8000 then v = v - 0x10000 end; return v end
local function color(i) return emu.read(i * 2, cgram) | (emu.read(i * 2 + 1, cgram) << 8) end

local frames, finished, buttons, lastLag, lagFrames, phase, phaseFrames = 0, false, {}, 0, 0, "effects", 0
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
  if phase == "effects" then
    print(string.format("FX %d %d %d %d %d %d %d %d %d %d %d", frames, sw(SYM.cur), sw(SYM.cur + 2), sw(SYM.cur + 4), sw(SYM.shake),
      rb(SYM.mosaic), rw(SYM.scroll), sw(SYM.used), sw(SYM.used + 2), sw(SYM.used + 4), color(17)))
    if rw(SYM.vars + 2) == 1 then phase, phaseFrames = "menu", 0 end
  else
    phaseFrames = phaseFrames + 1
    if phaseFrames == 20 or phaseFrames == 21 then buttons = { x = true } end
    if phaseFrames == 90 or phaseFrames == 91 then buttons = { b = true } end
    if phaseFrames == 160 then
      print(string.format("AFTER %d %d", color(17), rw(SYM.map)))
      finish(true)
    end
  end
  if frames > EXPECTED.frames then finish(false, "FAIL timeout") end
end, emu.eventType.endFrame)
