-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test of the screen transitions (logic/transition.s). An autorun event hides
-- and shows the screen with several shapes and teleports with a transition. Every frame the
-- script prints "TR <frame> <HDMAEN> <CGWSEL> <WOBJSEL> <hash of the shown table> <cx> <cy>
-- <player x - camera x> <player y - camera y>" (shadow registers; FNV-1a over the 450 bytes of
-- lines the indirect table at shadow_hdma points to), and "PIXELS <frame> <corner> <center>"
-- from the screen buffer EXPECTED.pixelFrame frames after the first transition began. When variable 1 is 1 the event
-- has ended with a hidden screen: the script opens the main menu (X) and closes it (B) and
-- prints "MENU <CGWSEL in the menu> <CGWSEL after>".
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  hdmaen = {{shadow_hdmaen}}, cgwsel = {{shadow_cgwsel}}, wobjsel = {{shadow_wobjsel}}, hdma = {{shadow_hdma}},
  cx = {{tr_cx}}, cy = {{tr_cy}}, px = {{pl_px}}, py = {{pl_py}}, camx = {{cam_x}}, camy = {{cam_y}},
  vars = {{game_vars}}, lag = {{core_lag_frames}},
}
local wram = emu.memType.snesWorkRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rw(addr) return emu.readWord(w(addr), wram) end
local function rb(addr) return emu.read(w(addr), wram) end
local function sw(v) if v >= 0x8000 then return v - 0x10000 end return v end

local function hash(addr, size)
  local h = 2166136261
  for i = 0, size - 1 do h = ((h ~ emu.read(addr + i, wram)) * 16777619) & 0xFFFFFFFF end
  return h
end

local frames, finished, buttons, lastLag, lagFrames, phase, phaseFrames, began = 0, false, {}, 0, 0, "run", 0, nil
local menuCgwsel = -1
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
  local hdmaen = rb(SYM.hdmaen)
  if began == nil and hdmaen ~= 0 then began = frames end
  if phase == "run" then
    print(string.format("TR %d %d %d %d %d %d %d %d %d", frames, hdmaen, rb(SYM.cgwsel), rb(SYM.wobjsel), hash(emu.readWord(rw(SYM.hdma) + 1, wram), 450),
      rw(SYM.cx), rw(SYM.cy), sw(rw(SYM.px) - rw(SYM.camx)), sw(rw(SYM.py) - rw(SYM.camy))))
    if began ~= nil and frames == began + EXPECTED.pixelFrame then
      local screen = emu.getScreenBuffer()
      local width = 256
      local cx, cy = rw(SYM.cx), rw(SYM.cy)
      print(string.format("PIXELS %d %d %d", frames, screen[1] & 0xFFFFFF, screen[cy * width + cx + 1] & 0xFFFFFF))
    end
    if rw(SYM.vars + 2) == 1 then phase, phaseFrames = "menu", 0 end
  else
    phaseFrames = phaseFrames + 1
    if phaseFrames == 20 or phaseFrames == 21 then buttons = { x = true } end
    if phaseFrames == 70 then menuCgwsel = rb(SYM.cgwsel) end
    if phaseFrames == 90 or phaseFrames == 91 then buttons = { b = true } end
    if phaseFrames == 160 then
      print(string.format("MENU %d %d", menuCgwsel, rb(SYM.cgwsel)))
      finish(true)
    end
  end
  if frames > EXPECTED.frames then finish(false, "FAIL timeout") end
end, emu.eventType.endFrame)
