-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test of the battle screen (logic/battle.s). The C# test puts EXPECTED in
-- front of this script: the test script bytes for bt_script_buf, the troop, and per pause the
-- FNV-1a hashes of the canvas tiles and tilemap, the BG1 and BG2 tiles and tilemaps, the
-- sprite tiles, CGRAM 16-143 and the first OAM entries. Before the battle the script records
-- the map screen's VRAM and CGRAM; after the battle they must be the same again. Lag frames
-- are counted while the picture is on. Prints "SCREENSHOT<n> <hex>" at every pause.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  req = {{req_battle}}, buf = {{bt_script_buf}}, paused = {{bt_paused}}, lag = {{core_lag_frames}},
  chr_size = {{map_chr_size}}, req_map = {{req_map}},
}
local wram, vram, cgram, oam = emu.memType.snesWorkRam, emu.memType.snesVideoRam, emu.memType.snesCgRam, emu.memType.snesSpriteRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rw(addr) return emu.readWord(w(addr), wram) end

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

local function dump(base, size, mem)
  local parts = {}
  for i = 0, size - 1 do parts[#parts + 1] = string.format("%02X", emu.read(base + i, mem)) end
  return table.concat(parts)
end

-- the map screen's video memory that a battle uses and must give back
local function mapScreen()
  return {
    tileset = hash(0, rw(SYM.chr_size), vram),
    font = hash(0x4000 * 2, 0x360 * 2, vram),           -- debug font and window skin
    bg3map = hash(0x4800 * 2, 32 * 2, vram) ~ hash(0x4840 * 2, (1024 - 64) * 2, vram),   -- without the HUD row
    maps = hash(0x5000 * 2, 0x1000 * 2, vram),          -- BG1 and BG2 tilemaps
    charsets = hash(0x6000 * 2, 0x1800 * 2, vram),      -- OBJ tiles 0-383
    cgram = hash(0, 16, cgram) ~ hash(32, EXPECTED.mapPalettes * 32, cgram) ~ hash(256, 256, cgram),   -- text, map and OBJ palettes
  }
end

local frames, finished, started, before = 0, false, false, nil
local step, waiting, after = 0, 0, 0
local lastLag, lagFrames = 0, 0

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  local lag = rw(SYM.lag)
  if lag > lastLag and not emu.getState()["ppu.forcedBlank"] then
    lagFrames = lagFrames + (lag - lastLag)
    print(string.format("LAG %d at frame %d (step %d)", lag - lastLag, frames, step))
  end
  lastLag = lag

  if not started then
    if frames == 90 then
      before = mapScreen()
      for i, b in ipairs(EXPECTED.script) do emu.write(w(SYM.buf) + i - 1, b, wram) end
      emu.writeWord(w(SYM.req), EXPECTED.troop, wram)
      started = true
    end
    return
  end

  if rw(SYM.paused) ~= 0 then
    waiting = waiting + 1
    if waiting == 8 then                                 -- the last uploads are through
      step = step + 1
      local e = EXPECTED.steps[step]
      local name = "pause " .. step
      local tilesOk = hash(0x2000 * 2, 32 * 28 * 16, vram) == e.tiles
      check(tilesOk, name .. ": canvas tiles")
      if not tilesOk then print("CANVAS" .. step .. " " .. dump(0x2000 * 2, 32 * 28 * 16, vram)) end
      check(hash(0x3C00 * 2, 2048, vram) == e.map, name .. ": canvas tilemap")
      check(hash(0, e.bgSize, vram) == e.bgChr, name .. ": background tiles")
      check(hash(0x5000 * 2, 2048, vram) == e.bgMap, name .. ": background tilemap")
      check(hash(0x4000 * 2, e.enemySize, vram) == e.enemyChr, name .. ": enemy tiles")
      check(hash(0x5800 * 2, 2048, vram) == e.enemyMap, name .. ": enemy tilemap")
      check(hash(0x7800 * 2, e.spriteSize, vram) == e.sprites, name .. ": sprite tiles")
      check(hash(32, 256, cgram) == e.cgram, name .. ": palettes 1-7 and OBJ palette 0")
      local oamOk = hash(0, e.oamSize, oam) == e.oam
      check(oamOk, name .. ": OAM")
      if not oamOk then print("OAM" .. step .. " " .. dump(0, e.oamSize, oam)) end
      local mapOk = hash(0x5800 * 2, 2048, vram) == e.enemyMap
      if not mapOk then print("ENEMYMAP" .. step .. " " .. dump(0x5800 * 2, 2048, vram)) end
      print("SCREENSHOT" .. step .. " " .. (emu.takeScreenshot():gsub(".", function(c) return string.format("%02X", c:byte()) end)))
      emu.writeWord(w(SYM.paused), 0, wram)
      waiting = 0
    end
    return
  end

  if rw(SYM.req) == 0 then
    after = after + 1
    if after == 30 then
      local now = mapScreen()
      for _, key in ipairs({ "tileset", "font", "bg3map", "maps", "charsets", "cgram" }) do
        check(now[key] == before[key], "after the battle: the map screen's " .. key .. " is back")
      end
      check(step == #EXPECTED.steps, string.format("%d pauses", step))
      check(lagFrames == 0, string.format("no lag frames (%d)", lagFrames))
      print("SCREENSHOT99 " .. (emu.takeScreenshot():gsub(".", function(c) return string.format("%02X", c:byte()) end)))
      print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
      finished = true
      emu.stop(failures == 0 and 0 or 1)
    end
  end
  if frames > 3000 then
    print("FAIL timeout at pause " .. step)
    print("RESULT FAILED")
    finished = true
    emu.stop(1)
  end
end, emu.eventType.endFrame)
