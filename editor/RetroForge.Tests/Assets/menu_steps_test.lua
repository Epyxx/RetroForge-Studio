-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test for menu screens (main menu, shop). The C# test puts EXPECTED in
-- front of this script: steps of button presses (x, a, b, u = up, d = down, l = left,
-- r = right; none for a screen that opens by itself) and per step the FNV-1a hashes of the
-- menu canvas (tiles and tilemap in VRAM) that the C# reference gives after them. After the
-- last step B closes the menu and the game state is printed for the C# test.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = { lag = {{core_lag_frames}}, items = {{game_items}}, actors = {{game_actors}}, inidisp = {{shadow_inidisp}},
              canvas = {{unpack_buf}}, gold = {{game_gold}} }
local TILES, TILES_SIZE = 0x2000 * 2, 32 * 28 * 16
local MAP, MAP_SIZE = 0x3C00 * 2, 2048
local PRESS_GAP = 12                    -- frames from one press to the next
local SETTLE = 24                       -- frames before a check (uploads)

local wram, vram = emu.memType.snesWorkRam, emu.memType.snesVideoRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rd(addr) return emu.read(w(addr), wram) end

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

local function hex(addr, count)
  local parts = {}
  for i = 0, count - 1 do parts[#parts + 1] = string.format("%02X", rd(addr + i)) end
  return table.concat(parts)
end

local KEYS = { x = "x", a = "a", b = "b", u = "up", d = "down", l = "left", r = "right" }
local frames, wait, buttons, finished = 0, 0, {}, false
local step, press = 0, 0
local maxLag = 0

emu.addEventCallback(function()
  emu.setInput(buttons, 0)
end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  buttons = {}
  if step > 0 then
    local lag = emu.readWord(w(SYM.lag), wram)
    if lag > maxLag then maxLag = lag end
  end
  if step == 0 then
    if frames == 150 then step, press, wait = 1, 0, 0 end      -- the scenario event has run
  elseif step <= #EXPECTED.steps then
    local s = EXPECTED.steps[step]
    wait = wait + 1
    if press < #s.keys then
      if wait == PRESS_GAP then
        press = press + 1
        buttons = { [KEYS[s.keys:sub(press, press)]] = true }
        wait = 0
      end
    elseif wait == SETTLE then
      local tiles, map = hash(TILES, TILES_SIZE), hash(MAP, MAP_SIZE)
      check(tiles == s.tiles, string.format("step %d (%s): canvas tiles match the reference (%08X)", step, s.keys, tiles))
      check(map == s.map, string.format("step %d (%s): tilemap matches the reference (%08X)", step, s.keys, map))
      if tiles ~= s.tiles or map ~= s.map then   -- for the C# test's report of the differing cells
        local parts = {}
        for i = 0, TILES_SIZE - 1 do parts[#parts + 1] = string.format("%02X", emu.read(TILES + i, vram)) end
        print("DUMPTILES" .. step .. " " .. table.concat(parts))
        parts = {}
        for i = 0, MAP_SIZE - 1 do parts[#parts + 1] = string.format("%02X", emu.read(MAP + i, vram)) end
        print("DUMPMAP" .. step .. " " .. table.concat(parts))
        parts = {}
        for i = 0, TILES_SIZE - 1 do parts[#parts + 1] = string.format("%02X", rd(SYM.canvas + i)) end
        print("DUMPWRAM" .. step .. " " .. table.concat(parts))
      end
      print("SCREENSHOT" .. step .. " " .. (emu.takeScreenshot():gsub(".", function(c) return string.format("%02X", c:byte()) end)))
      step, press, wait = step + 1, 0, 0
    end
  else
    wait = wait + 1
    if wait == 1 then buttons = { b = true } end                -- close the menu
    if wait == 40 then
      check(maxLag == 0, string.format("no lag frames in the menu (%d)", maxLag))
      check(rd(SYM.inidisp) == 0x0F, "the map is shown again")
      print("GOLD " .. hex(SYM.gold, 4))
      print("ITEMS " .. hex(SYM.items, 16))
      for a = 0, 3 do print("ACTOR " .. (a + 1) .. " " .. hex(SYM.actors + a * 64, 16)) end
      print("SCREENSHOTmap " .. (emu.takeScreenshot():gsub(".", function(c) return string.format("%02X", c:byte()) end)))
      finished = true
      print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
      emu.stop(failures == 0 and 0 or 1)
    end
  end
  if frames > 6000 then
    finished = true
    print("FAIL timeout at step " .. step)
    print("RESULT FAILED")
    emu.stop(1)
  end
end, emu.eventType.endFrame)
