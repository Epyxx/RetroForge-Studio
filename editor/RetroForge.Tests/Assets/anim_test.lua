-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test of battle animations (logic/fight.s). The C# test puts EXPECTED in front of
-- this script: the test script bytes for bt_script_buf (open, animations that pause at a frame,
-- close) and the troop. At every pause the script prints the animation's OAM entries and high
-- table bytes, the OBJ tiles of its cells and OBJ palette 1 for the C# test to compare. Before
-- the battle it records the OBJ tiles and palettes; some frames after the battle every visible
-- sprite of the map must show the same tiles and palette again. Lag frames are counted while the
-- picture is on, and the writes to COLDATA (the screen flash) are counted.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = { req = {{req_battle}}, buf = {{bt_script_buf}}, paused = {{bt_paused}}, lag = {{core_lag_frames}} }
local wram, vram, cgram, oam = emu.memType.snesWorkRam, emu.memType.snesVideoRam, emu.memType.snesCgRam, emu.memType.snesSpriteRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rw(addr) return emu.readWord(w(addr), wram) end

local function dump(base, size, mem)
  local parts = {}
  for i = 0, size - 1 do parts[#parts + 1] = string.format("%02X", emu.read(base + i, mem)) end
  return table.concat(parts)
end

local function hash(base, size, mem)
  local h = 2166136261
  for i = 0, size - 1 do h = ((h ~ emu.read(base + i, mem)) * 16777619) & 0xFFFFFFFF end
  return h
end

local frames, started, finished, before = 0, false, false, nil
local pauses, waiting, after = 0, 0, 0
local lastLag, lagFrames, flashes = 0, 0, 0

emu.addMemoryCallback(function()
  flashes = flashes + 1
end, emu.callbackType.write, 0x2132, 0x2132)
emu.addMemoryCallback(function()
  flashes = flashes + 1
end, emu.callbackType.write, 0x802132, 0x802132)

local function finish(ok)
  print(string.format("LAGFRAMES %d", lagFrames))
  print(string.format("FLASHWRITES %d", flashes))
  print("RESULT " .. (ok and "OK" or "FAILED"))
  finished = true
  emu.stop(ok and 0 or 1)
end

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  local lag = rw(SYM.lag)
  if started and lag > lastLag and not emu.getState()["ppu.forcedBlank"] then
    lagFrames = lagFrames + (lag - lastLag)
    print(string.format("LAG %d at frame %d", lag - lastLag, frames))
  end
  lastLag = lag

  if not started then
    if frames == 90 then
      before = { vram = {}, cgram = {} }
      for i = 0, 512 * 32 - 1 do before.vram[i] = emu.read(0x6000 * 2 + i, vram) end
      for i = 0, 255 do before.cgram[i] = emu.read(256 + i, cgram) end
      for i, b in ipairs(EXPECTED.script) do emu.write(w(SYM.buf) + i - 1, b, wram) end
      emu.writeWord(w(SYM.req), EXPECTED.troop, wram)
      started = true
    end
    return
  end

  if rw(SYM.paused) ~= 0 then
    waiting = waiting + 1
    if waiting == 4 then
      pauses = pauses + 1
      print(string.format("PAUSE %d OAM %s HIGH %s", pauses, dump(65 * 4, 16 * 4, oam), dump(512 + 16, 5, oam)))
      print(string.format("PAUSE %d TILES %08X PALETTE %s", pauses, hash((0x6000 + 128 * 16) * 2, EXPECTED.tileBytes[pauses], vram),
        dump(288, 32, cgram)))
      emu.writeWord(w(SYM.paused), 0, wram)
      waiting = 0
    end
    return
  end

  if rw(SYM.req) == 0 then
    after = after + 1
    if after == 60 then
      -- every visible sprite of the map (16 × 16 or 8 × 8) shows the same tiles and palette as before
      local differ, shown = 0, 0
      for e = 0, 127 do
        local y = emu.read(e * 4 + 1, oam)
        local attr = emu.read(e * 4 + 3, oam)
        local tile = emu.read(e * 4 + 2, oam) | ((attr & 1) << 8)
        local large = (emu.read(512 + (e >> 2), oam) >> ((e & 3) * 2 + 1)) & 1
        if y < 0xE0 then
          shown = shown + 1
          local tiles = large == 1 and { tile, tile + 1, tile + 16, tile + 17 } or { tile }
          for _, t in ipairs(tiles) do
            for i = 0, 31 do
              if emu.read(0x6000 * 2 + (t & 511) * 32 + i, vram) ~= before.vram[(t & 511) * 32 + i] then differ = differ + 1 end
            end
          end
          local palette = (attr >> 1) & 7
          for i = 0, 31 do
            if emu.read(256 + palette * 32 + i, cgram) ~= before.cgram[palette * 32 + i] then differ = differ + 1 end
          end
        end
      end
      print(string.format("MAPOBJ %d sprites, %d bytes differ", shown, differ))
      finish(true)
    end
  end
  if frames > 3000 then
    print("FAIL timeout")
    finish(false)
  end
end, emu.eventType.endFrame)
