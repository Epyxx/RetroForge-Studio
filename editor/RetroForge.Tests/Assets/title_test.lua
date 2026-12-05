-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test of the game flow: title, new game, save, back to the title, continue,
-- game over, quit, soft reset and reset. The C# test puts EXPECTED in front of this script: the
-- size of the save area and its contents at power-on (sramData as hex, randomSram = a seed for
-- random bytes, otherwise zeros), the picture's VRAM and CGRAM hashes, and steps. A step can do
-- an action first (gameover: switch 3 on; softreset: L+R+Start+Select; reset: the console's
-- reset; gold = n: the party's gold), then press its keys (a, b, u, d, x), wait `settle` frames
-- and compare the menu canvas with the reference hashes (if given), the picture (picture = true),
-- print the game state (state = true: STATE step gold map x y, actor 1's name strip) and the SRAM
-- (sram = true: SRAM<step> hex); at the end the SRAM is printed (SRAM). noScreenshots = true
-- leaves out the screenshots.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = { gold = {{game_gold}}, map = {{map_index}}, x = {{pl_x}}, y = {{pl_y}}, switches = {{game_switches}},
              refresh = {{ev_refresh}}, actors = {{game_actors}} }
local TILES, TILES_SIZE = 0x2000 * 2, 32 * 28 * 16
local MAP, MAP_SIZE = 0x3C00 * 2, 2048
local PRESS_GAP = 12

local wram, vram, sram, cgram = emu.memType.snesWorkRam, emu.memType.snesVideoRam, emu.memType.snesSaveRam, emu.memType.snesCgRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function word(addr) return emu.readWord(w(addr), wram) end

-- no files yet, prepared files (sramData) or random contents (randomSram)
if EXPECTED.randomSram then math.randomseed(EXPECTED.randomSram) end
for i = 0, EXPECTED.sram - 1 do
  local value = 0
  if EXPECTED.sramData then value = tonumber(EXPECTED.sramData:sub(i * 2 + 1, i * 2 + 2), 16)
  elseif EXPECTED.randomSram then value = math.random(0, 255) end
  emu.write(i, value, sram)
end

local function sramHex()
  local parts = {}
  for i = 0, EXPECTED.sram - 1 do parts[#parts + 1] = string.format("%02X", emu.read(i, sram)) end
  return table.concat(parts)
end

local failures = 0
local function check(cond, msg)
  if cond then print("PASS " .. msg) else print("FAIL " .. msg); failures = failures + 1 end
end

local function hash(base, size, mem)
  local h = 2166136261
  for i = 0, size - 1 do
    h = ((h ~ emu.read(base + i, mem)) * 16777619) & 0xFFFFFFFF
  end
  return h
end

local KEYS = { a = "a", b = "b", u = "up", d = "down", x = "x" }
local frames, wait, buttons, finished = 0, 0, {}, false
local step, press, started = 1, 0, false

emu.addEventCallback(function()
  emu.setInput(buttons, 0)
end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  buttons = {}
  if frames < 120 then return end                                   -- boot and the first title fade
  local s = EXPECTED.steps[step]
  if not started then
    started = true
    if s.action == "gameover" then
      emu.write(w(SYM.switches), emu.read(w(SYM.switches), wram) | 0x08, wram)   -- switch 3
      emu.writeWord(w(SYM.refresh), 1, wram)
    elseif s.action == "softreset" then
      buttons = { l = true, r = true, start = true, select = true }
    elseif s.action == "reset" then
      emu.reset()
    end
    if s.gold then
      emu.writeWord(w(SYM.gold), s.gold & 0xFFFF, wram)
      emu.writeWord(w(SYM.gold) + 2, s.gold >> 16, wram)
    end
  end
  wait = wait + 1
  if press < #s.keys then
    if wait == PRESS_GAP then
      press = press + 1
      buttons = { [KEYS[s.keys:sub(press, press)]] = true }
      wait = 0
    end
  elseif wait == (s.settle or 24) then
    local name = string.format("step %d (%s%s)", step, s.action or "", s.keys)
    if s.tiles then
      local tiles, map = hash(TILES, TILES_SIZE, vram), hash(MAP, MAP_SIZE, vram)
      check(tiles == s.tiles, string.format("%s: canvas tiles match the reference (%08X)", name, tiles))
      check(map == s.map, string.format("%s: tilemap matches the reference (%08X)", name, map))
    end
    if s.picture then
      local p = EXPECTED.picture
      check(hash(0, p.chrSize, vram) == p.chr, name .. ": the picture's tiles are in VRAM")
      check(hash(0x5000 * 2, 2048, vram) == p.map, name .. ": the picture's tilemap is in VRAM")
      check(hash(32, 224, cgram) == p.pal, name .. ": the picture's palettes are in CGRAM")
    end
    if s.state then
      print(string.format("STATE %d %d %d %d %d %d", step, word(SYM.gold) + (word(SYM.gold + 2) << 16), word(SYM.map), word(SYM.x),
        word(SYM.y), word(SYM.actors + 34)))
    end
    if s.sram then print("SRAM" .. step .. " " .. sramHex()) end
    if not EXPECTED.noScreenshots then
      print("SCREENSHOT" .. step .. " " .. (emu.takeScreenshot():gsub(".", function(c) return string.format("%02X", c:byte()) end)))
    end
    step, press, wait, started = step + 1, 0, 0, false
    if step > #EXPECTED.steps then
      print("SRAM " .. sramHex())
      finished = true
      print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
      emu.stop(failures == 0 and 0 or 1)
    end
  end
  if frames > 20000 then
    finished = true
    print("FAIL timeout at step " .. step)
    print("RESULT FAILED")
    emu.stop(1)
  end
end, emu.eventType.endFrame)
