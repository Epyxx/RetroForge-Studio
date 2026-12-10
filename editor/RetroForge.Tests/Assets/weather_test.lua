-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test of the weather (logic/weather.s). A parallel event changes the weather,
-- sets variable 1 to 1 (the script then opens and closes the main menu), later to 2 and
-- teleports to a map without weather. Every frame with particles the script prints
-- "WX <wx_frame> <kind> <particles> <FNV-1a over their OAM entries>" (they follow the
-- characters: OBJ ch_used - particles on), once per kind "OBJ <kind> <the characters' OBJ
-- palettes> <TS> <CGADSUB>", in the menu "MENU <TS> <CGADSUB>", after it "VRAM <FNV-1a over
-- OBJ tiles 384-387>", on the other map "MAP2 <kind> <particles>".
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  kind = {{wx_kind}}, n = {{wx_n}}, frame = {{wx_frame}}, used = {{ch_used}}, oam = {{oam_buffer}},
  ts = {{shadow_ts}}, cgadsub = {{shadow_cgadsub}}, vars = {{game_vars}}, lag = {{core_lag_frames}},
}
local wram = emu.memType.snesWorkRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rw(addr) return emu.readWord(w(addr), wram) end
local function rb(addr) return emu.read(w(addr), wram) end

local function hash(addr, size, mem)
  local h = 2166136261
  for i = 0, size - 1 do h = ((h ~ emu.read(addr + i, mem)) * 16777619) & 0xFFFFFFFF end
  return h
end

local frames, finished, buttons, lastLag, lagFrames, phase, phaseFrames = 0, false, {}, 0, 0, "run", 0
local seenKind = {}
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
  local kind, n, used = rw(SYM.kind), rw(SYM.n), rb(SYM.used)
  local var1 = rw(SYM.vars + 2)
  if phase == "run" or phase == "back" then
    if n > 0 and used >= n then
      local start = w(SYM.oam) + 4 * (used - n)
      print(string.format("WX %d %d %d %d", rw(SYM.frame), kind, n, hash(start, 4 * n, wram)))
      if not seenKind[kind] then
        seenKind[kind] = true
        local palettes = {}
        for i = 0, used - n - 1 do palettes[#palettes + 1] = tostring((rb(SYM.oam + 4 * i + 3) >> 1) & 7) end
        print(string.format("OBJ %d %s %d %d", kind, table.concat(palettes, ","), rb(SYM.ts), rb(SYM.cgadsub)))
      end
    end
    if phase == "run" and var1 == 1 then phase, phaseFrames = "menu", 0 end
    if var1 == 2 then phase, phaseFrames = "map2", 0 end
  elseif phase == "menu" then
    phaseFrames = phaseFrames + 1
    if phaseFrames == 20 or phaseFrames == 21 then buttons = { x = true } end
    if phaseFrames == 70 then print(string.format("MENU %d %d", rb(SYM.ts), rb(SYM.cgadsub))) end
    if phaseFrames == 90 or phaseFrames == 91 then buttons = { b = true } end
    if phaseFrames == 160 then
      print(string.format("VRAM %d", hash(0x7800 * 2, 128, emu.memType.snesVideoRam)))
      phase = "back"
    end
  elseif phase == "map2" then
    phaseFrames = phaseFrames + 1
    if phaseFrames == 90 then
      print(string.format("MAP2 %d %d", kind, n))
      finish(true)
    end
  end
  if frames > EXPECTED.frames then finish(false, "FAIL timeout") end
end, emu.eventType.endFrame)
