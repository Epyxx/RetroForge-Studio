-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test for saving and loading. The C# test puts EXPECTED in front of this
-- script: steps of button presses on the save screen with the FNV-1a hashes of the canvas
-- (like menu_steps_test.lua), the WRAM ranges a save holds ({ address, length }), the size of
-- the save area in SRAM, the SRAM offset of a byte to damage and the file to load.
--   1. SRAM is cleared, the scenario opens the save screen, the steps save a file.
--   2. B closes the screen; the SRAM and the ranges are printed (SRAM, RANGE n).
--   3. The ranges in WRAM are cleared, a byte of the file's copy A is damaged and the file is
--      loaded through req_load; the ranges, the SRAM and the position are printed again
--      (LOADED n, SRAM2, POS).
--   4. The steps of EXPECTED.menu run (the main menu's save command), then B closes the menu.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = { lag = {{core_lag_frames}}, load = {{req_load}}, map = {{map_index}}, x = {{pl_x}}, y = {{pl_y}},
              facing = {{pl_facing}} }
local TILES, TILES_SIZE = 0x2000 * 2, 32 * 28 * 16
local MAP, MAP_SIZE = 0x3C00 * 2, 2048
local PRESS_GAP = 12
local SETTLE = 24

local wram, vram, sram = emu.memType.snesWorkRam, emu.memType.snesVideoRam, emu.memType.snesSaveRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rd(addr) return emu.read(w(addr), wram) end
local function word(addr) return emu.readWord(w(addr), wram) end

-- no files before the game reads the SRAM
for i = 0, EXPECTED.sram - 1 do emu.write(i, 0, sram) end

local failures = 0
local function check(cond, msg)
  if cond then print("PASS " .. msg) else print("FAIL " .. msg); failures = failures + 1 end
end

local function hash(base, size)
  local h = 2166136261
  for i = 0, size - 1 do
    h = ((h ~ emu.read(base + i, vram)) * 16777619) & 0xFFFFFFFF
  end
  return h
end

local function wramHex(addr, count)
  local parts = {}
  for i = 0, count - 1 do parts[#parts + 1] = string.format("%02X", rd(addr + i)) end
  return table.concat(parts)
end

local function sramHex()
  local parts = {}
  for i = 0, EXPECTED.sram - 1 do parts[#parts + 1] = string.format("%02X", emu.read(i, sram)) end
  return table.concat(parts)
end

local function ranges(label)
  for i, r in ipairs(EXPECTED.ranges) do print(label .. " " .. i .. " " .. wramHex(r[1], r[2])) end
end

local KEYS = { a = "a", b = "b", u = "up", d = "down", x = "x" }
local frames, wait, buttons, finished = 0, 0, {}, false
local phase, step, press = "boot", 1, 0
local maxLag = 0

emu.addEventCallback(function()
  emu.setInput(buttons, 0)
end, emu.eventType.inputPolled)

-- the next part of a list of steps (press the keys, then compare the canvas); true when done
local function runSteps(steps, name)
  local s = steps[step]
  wait = wait + 1
  if press < #s.keys then
    if wait == PRESS_GAP then
      press = press + 1
      buttons = { [KEYS[s.keys:sub(press, press)]] = true }
      wait = 0
    end
  elseif wait == SETTLE then
    local tiles, map = hash(TILES, TILES_SIZE), hash(MAP, MAP_SIZE)
    check(tiles == s.tiles, string.format("%s step %d (%s): canvas tiles match the reference (%08X)", name, step, s.keys, tiles))
    check(map == s.map, string.format("%s step %d (%s): tilemap matches the reference (%08X)", name, step, s.keys, map))
    print("SCREENSHOT" .. name .. step .. " " .. (emu.takeScreenshot():gsub(".", function(c) return string.format("%02X", c:byte()) end)))
    step, press, wait = step + 1, 0, 0
  end
  return step > #steps
end

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  buttons = {}
  if phase == "save" or phase == "menu" then
    local lag = word(SYM.lag)
    if lag > maxLag then maxLag = lag end
  end
  if phase == "boot" then
    if frames == 150 then phase, wait = "save", 0 end           -- the scenario has opened the save screen
  elseif phase == "save" then
    if runSteps(EXPECTED.steps, "s") then phase, wait = "saved", 0 end
  elseif phase == "saved" then
    wait = wait + 1
    if wait == 1 then buttons = { b = true } end                -- close the save screen
    if wait == 40 then
      print("SRAM " .. sramHex())
      ranges("RANGE")
      for _, r in ipairs(EXPECTED.ranges) do                      -- forget the game state
        for i = 0, r[2] - 1 do emu.write(w(r[1] + i), 0, wram) end
      end
      emu.write(EXPECTED.corrupt, emu.read(EXPECTED.corrupt, sram) ~ 0xFF, sram)
      emu.writeWord(w(SYM.load), EXPECTED.file + 1, wram)
      phase, wait = "loading", 0
    end
  elseif phase == "loading" then
    wait = wait + 1
    if wait == 90 then
      ranges("LOADED")
      print("SRAM2 " .. sramHex())
      print(string.format("POS %d %d %d %d", word(SYM.map), word(SYM.x), word(SYM.y), word(SYM.facing)))
      phase, step, press, wait = "menu", 1, 0, 0
    end
  elseif phase == "menu" then
    if runSteps(EXPECTED.menu, "m") then phase, wait = "close", 0 end
  elseif phase == "close" then
    wait = wait + 1
    if wait == 1 then buttons = { b = true } end                -- close the main menu
    if wait == 40 then
      check(maxLag == 0, string.format("no lag frames on the screens (%d)", maxLag))
      finished = true
      print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
      emu.stop(failures == 0 and 0 or 1)
    end
  end
  if frames > 4000 then
    finished = true
    print("FAIL timeout in phase " .. phase .. " at step " .. step)
    print("RESULT FAILED")
    emu.stop(1)
  end
end, emu.eventType.endFrame)
