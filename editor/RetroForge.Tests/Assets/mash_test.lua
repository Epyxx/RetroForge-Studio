-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test: button mashing. EXPECTED (from the C# test): a seed, the number of
-- frames and the size of the save area. Every few frames a random set of buttons is held (the
-- title, new games, the main menu and its screens, saving, quitting all happen at random).
-- Checks: the crash handler never runs, the stack stays in $1C00-$1FFF, frames keep coming
-- (core_frame advances; boot and loads may pause it briefly). At the end the SRAM is printed.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = { frame = {{core_frame}}, crash = {{CrashHandler}} }
local wram, sram = emu.memType.snesWorkRam, emu.memType.snesSaveRam

math.randomseed(EXPECTED.seed)
for i = 0, EXPECTED.sram - 1 do emu.write(i, 0, sram) end

local failures, finished = 0, false
local function fail(msg)
  if failures < 10 then print("FAIL " .. msg) end
  failures = failures + 1
end

emu.addMemoryCallback(function()
  fail(string.format("the crash handler ran (frame %d)", emu.getState()["frameCount"] or -1))
end, emu.callbackType.exec, SYM.crash, SYM.crash)

local NAMES = { "a", "b", "x", "up", "down", "left", "right", "start" }
local frames, buttons, held = 0, {}, 0
local lastCounter, stalled, minSp, maxSp = -1, 0, 0xFFFF, 0

emu.addEventCallback(function()
  emu.setInput(buttons, 0)
end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  -- buttons: a new random choice every 3-8 frames, mostly one button, sometimes none or two
  held = held - 1
  if held <= 0 then
    buttons = {}
    local n = math.random(0, 9)
    if n > 0 then buttons[NAMES[math.random(1, #NAMES)]] = true end
    if n > 7 then buttons[NAMES[math.random(1, #NAMES)]] = true end
    held = math.random(3, 8)
  end
  local sp = emu.getState()["cpu.sp"]
  if sp < minSp then minSp = sp end
  if sp > maxSp then maxSp = sp end
  if sp < 0x1C00 or sp > 0x1FFF then fail(string.format("stack pointer $%04X at frame %d", sp, frames)) end
  local counter = emu.readWord(SYM.frame & 0xFFFF, wram)
  if counter == lastCounter then
    stalled = stalled + 1
    if stalled == 120 then fail(string.format("no frame for 2 seconds at frame %d", frames)) end
  else
    stalled = 0
  end
  lastCounter = counter
  if frames >= EXPECTED.frames then
    finished = true
    print(string.format("STACK $%04X-$%04X", minSp, maxSp))
    local parts = {}
    for i = 0, EXPECTED.sram - 1 do parts[#parts + 1] = string.format("%02X", emu.read(i, sram)) end
    print("SRAM " .. table.concat(parts))
    print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
    emu.stop(failures == 0 and 0 or 1)
  end
end, emu.eventType.endFrame)
