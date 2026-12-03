-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test for map changes. The C# test puts a
-- table EXPECTED in front of this script: per map index the size, the tileset
-- index and FNV-1a hashes of the lower/upper/collision layers, per tileset
-- the size and hash of its 4bpp graphics. The script requests map changes like
-- a teleport would, then checks WRAM, VRAM, the visible tilemap, the player
-- position and lag frames, and walks around on every map.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  lag = {{core_lag_frames}}, nmi_ready = {{core_nmi_ready}}, scroll = {{shadow_bg_scroll}},
  inidisp = {{shadow_inidisp}},
  pl_x = {{pl_x}}, pl_y = {{pl_y}}, facing = {{pl_facing}}, map_w = {{map_w}}, map_h = {{map_h}},
  map_index = {{map_index}}, map_tileset = {{map_tileset}},
  lower = {{map_lower}}, upper = {{map_upper}}, collision = {{map_collision}}, meta = {{meta_table}},
  req_map = {{req_map}}, req_x = {{req_x}}, req_y = {{req_y}}, req_facing = {{req_facing}},
}
local BG_MAP = { 0x5000, 0x5800 }

local wram, vram = emu.memType.snesWorkRam, emu.memType.snesVideoRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rd(addr) return emu.read(w(addr), wram) end
local function rw(addr) return emu.readWord(w(addr), wram) end
local function ww(addr, value) emu.writeWord(w(addr), value, wram) end

local failures = 0
local function check(cond, msg)
  if cond then print("PASS " .. msg) else print("FAIL " .. msg); failures = failures + 1 end
end

local function fnv(read, start, length)
  local h = 2166136261
  for i = 0, length - 1 do
    h = ((h ~ read(start + i)) * 16777619) & 0xFFFFFFFF
  end
  return h
end

-- script: { action, frames, buttons or target }
local plan = {
  { "wait", 20 },
  { "go", 1, 5, 5, 1 },             -- small map with its own tileset, facing left
  { "walk", 60, { right = true } },
  { "walk", 40, { down = true } },
  { "go", 2, 250, 60, 3 },          -- wide map with the start tileset, facing up
  { "walk", 120, { left = true } },
  { "walk", 60, { up = true } },
  { "go", EXPECTED.start, 24, 21, 0 },
  { "walk", 30, { up = true } },
}
local step, stepFrames, phase = 1, 0, "idle"
local frames, firstShown, checkedFrames, tileErrors, firstError = 0, nil, 0, 0, nil
local pending, maxLag, changes = nil, 0, 0
local lagAfterChange = 0

local function current() return plan[step] end

emu.addEventCallback(function()
  local s = current()
  emu.setInput((s and s[1] == "walk" and phase == "run") and s[3] or {}, 0)
end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  -- while a map change is pending, WRAM may already hold the next map while the
  -- screen still shows the old one (the display is off during the load)
  if rd(SYM.nmi_ready) ~= 0 and rw(SYM.req_map) == 0xFFFF then
    pending = { h = rw(SYM.scroll), v = rw(SYM.scroll + 2) }
  else
    pending = nil
  end
end, emu.eventType.nmi)

local function verifyScreen(h, v)
  local mapW, mapH = rw(SYM.map_w), rw(SYM.map_h)
  local top = (v + 1) & 0xFFFF
  for layer = 1, 2 do
    local cells = layer == 1 and SYM.lower or SYM.upper
    for ty = top >> 3, (top + 223) >> 3 do
      for tx = h >> 3, (h + 255) >> 3 do
        local mx, my = tx >> 1, ty >> 1
        local value = 0
        if mx < mapW and my < mapH then value = rd(cells + my * mapW + mx) end
        local expected = emu.readWord(w(SYM.meta + value * 8 + ((ty & 1) * 2 + (tx & 1)) * 2), wram)
        local col = tx & 63
        local addr = BG_MAP[layer] + (col >= 32 and 0x400 or 0) + (ty & 31) * 32 + (col & 31)
        local actual = emu.readWord(addr * 2, vram)
        if actual ~= expected then
          tileErrors = tileErrors + 1
          if not firstError then
            firstError = string.format("frame %d map %d layer %d tile (%d,%d): VRAM %04X expected %04X",
              frames, rw(SYM.map_index), layer, tx, ty, actual, expected)
          end
        end
      end
    end
  end
end

emu.addEventCallback(function()
  if pending and rw(SYM.req_map) == 0xFFFF then
    firstShown = firstShown or frames
    verifyScreen(pending.h, pending.v)
    checkedFrames = checkedFrames + 1
    pending = nil
  end
end, emu.eventType.startFrame)

local function verifyMap(index, x, y, facing)
  local e = EXPECTED.maps[index + 1]
  local cells = e.w * e.h
  check(rw(SYM.map_index) == index and rw(SYM.map_w) == e.w and rw(SYM.map_h) == e.h,
    string.format("map %d loaded: index %d, %dx%d", index, rw(SYM.map_index), rw(SYM.map_w), rw(SYM.map_h)))
  check(fnv(rd, SYM.lower, cells) == e.lower and fnv(rd, SYM.upper, cells) == e.upper
    and fnv(rd, SYM.collision, cells) == e.collision, string.format("map %d layers in WRAM match the project data", index))
  local t = EXPECTED.tilesets[e.tileset + 1]
  check(rw(SYM.map_tileset) == e.tileset and fnv(function(a) return emu.read(a, vram) end, 0, t.size) == t.chr,
    string.format("map %d: tileset %d graphics in VRAM", index, e.tileset))
  check(rw(SYM.pl_x) == x and rw(SYM.pl_y) == y and rw(SYM.facing) == facing,
    string.format("map %d: player at (%d,%d) facing %d", index, rw(SYM.pl_x), rw(SYM.pl_y), rw(SYM.facing)))
end

emu.addEventCallback(function()
  frames = frames + 1
  local s = current()
  if not firstShown or not s then return end

  if s[1] == "go" then
    if phase == "idle" then
      ww(SYM.req_x, s[3]); ww(SYM.req_y, s[4]); ww(SYM.req_facing, s[5]); ww(SYM.req_map, s[2])
      phase = "loading"
    elseif phase == "loading" and rw(SYM.req_map) == 0xFFFF and rd(SYM.inidisp) == 0x0F then
      changes = changes + 1
      verifyMap(s[2], s[3], s[4], s[5])
      lagAfterChange = 0
      step, stepFrames, phase = step + 1, 0, "idle"
    end
    return
  end

  -- wait / walk
  phase = "run"
  local lag = rw(SYM.lag)
  if lag > maxLag then maxLag = lag end
  stepFrames = stepFrames + 1
  if stepFrames >= s[2] then
    step, stepFrames, phase = step + 1, 0, "idle"
  end

  if not current() then
    check(changes == 3, string.format("%d map changes done", changes))
    check(maxLag == 0, string.format("no lag frames while walking (max lag counter %d)", maxLag))
    check(checkedFrames > 300, string.format("screen checked on %d displayed frames", checkedFrames))
    check(tileErrors == 0, string.format("visible tilemap matches map data on %d frames (%d mismatches)%s",
      checkedFrames, tileErrors, firstError and (": " .. firstError) or ""))
    print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
    emu.stop(failures == 0 and 0 or 1)
  end
end, emu.eventType.endFrame)
