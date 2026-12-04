-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test for the menu screen layer. The C# test puts EXPECTED in front of
-- this script: a layout script (bytes) ending with a list, and checks: per check the presses
-- of down and up and the FNV-1a hashes of the canvas tiles and tilemap in VRAM that
-- MenuCanvas/MenuList give for that state. The script records the map screen's VRAM, opens
-- the menu test screen, presses, compares, closes it with B and checks that the map's
-- graphics and tilemaps are as before and that no frame lagged while the menu was open.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = { lag = {{core_lag_frames}}, req = {{req_menu}}, bank = {{req_menu_bank}} }
local SCRIPT_ADDR = 0x7FC000             -- after the three map layers in bank $7F
local TILES, TILES_SIZE = 0x2000 * 2, 32 * 28 * 16
local MAP, MAP_SIZE = 0x3C00 * 2, 2048

local wram, vram = emu.memType.snesWorkRam, emu.memType.snesVideoRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end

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

local function screenshot(name)
  print("SCREENSHOT" .. name .. " " .. (emu.takeScreenshot():gsub(".", function(c) return string.format("%02X", c:byte()) end)))
end

local frames, phase, wait, buttons, finished = 0, "map", 0, {}, false
local mapChr, mapBg = nil, nil
local checkIndex, presses, pressFrame = 1, {}, 0

emu.addEventCallback(function()
  emu.setInput(buttons, 0)
end, emu.eventType.inputPolled)

local function nextCheck()
  local c = EXPECTED.checks[checkIndex]
  presses = {}
  for _ = 1, c.downs do presses[#presses + 1] = "down" end
  for _ = 1, c.ups do presses[#presses + 1] = "up" end
  pressFrame = 0
  phase = "press"
end

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  buttons = {}
  if phase == "map" then
    if frames == 60 then
      mapChr = hash(0, 0x4000)           -- the tileset (VRAM words $0000-$1FFF)
      mapBg = hash(0x5000 * 2, 0x2000)   -- BG1 and BG2 tilemaps
      for i, b in ipairs(EXPECTED.script) do emu.write(w(SCRIPT_ADDR) + i - 1, b, wram) end
      emu.writeWord(w(SYM.req), SCRIPT_ADDR & 0xFFFF, wram)
      emu.writeWord(w(SYM.bank), SCRIPT_ADDR >> 16, wram)
      phase, wait = "open", 0
    end
  elseif phase == "open" then
    wait = wait + 1
    if wait == 40 then nextCheck() end
  elseif phase == "press" then
    pressFrame = pressFrame + 1
    local i = (pressFrame + 3) // 4      -- a press every 4 frames, held for one
    if i <= #presses then
      if pressFrame % 4 == 1 then buttons = { [presses[i]] = true } end
    elseif pressFrame > 4 * #presses + 8 then   -- uploads done
      local c = EXPECTED.checks[checkIndex]
      local tiles, map = hash(TILES, TILES_SIZE), hash(MAP, MAP_SIZE)
      check(tiles == c.tiles, string.format("check %d: canvas tiles match the reference (%08X)", checkIndex, tiles))
      check(map == c.map, string.format("check %d: tilemap matches the reference (%08X)", checkIndex, map))
      screenshot("menu" .. checkIndex)
      checkIndex = checkIndex + 1
      if checkIndex > #EXPECTED.checks then
        local lag = emu.readWord(w(SYM.lag), wram)
        check(lag == 0, string.format("no lag frames while the menu was open (%d)", lag))
        phase, wait = "close", 0
      else
        nextCheck()
      end
    end
  elseif phase == "close" then
    wait = wait + 1
    if wait == 1 then buttons = { b = true } end
    if wait == 50 then
      check(hash(0, 0x4000) == mapChr, "the map's tiles are as before")
      check(hash(0x5000 * 2, 0x2000) == mapBg, "the map's tilemaps are as before")
      screenshot("map")
      finished = true
      print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
      emu.stop(failures == 0 and 0 or 1)
    end
  end
  if frames > 3000 then
    finished = true
    print("FAIL timeout in phase " .. phase)
    print("RESULT FAILED")
    emu.stop(1)
  end
end, emu.eventType.endFrame)
