-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test for the Phase 1 milestone:
-- walk across the starter map in all directions and check
--   * no lag frames (60 fps),
--   * every visible BG1/BG2 tilemap entry matches the map data in WRAM, on
--     every displayed frame (scroll values captured when the NMI starts),
--   * the player never stands in a full wall and is stopped by walls.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  lag = {{core_lag_frames}}, nmi_ready = {{core_nmi_ready}}, scroll = {{shadow_bg_scroll}},
  pl_x = {{pl_x}}, pl_y = {{pl_y}}, map_w = {{map_w}}, map_h = {{map_h}},
  lower = {{map_lower}}, upper = {{map_upper}}, collision = {{map_collision}}, meta = {{meta_table}},
}
local BG_MAP = { 0x5000, 0x5800 }

local wram, vram = emu.memType.snesWorkRam, emu.memType.snesVideoRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rd(addr) return emu.read(w(addr), wram) end
local function rw(addr) return emu.readWord(w(addr), wram) end

local failures = 0
local function check(cond, msg)
  if cond then print("PASS " .. msg) else print("FAIL " .. msg); failures = failures + 1 end
end

-- input script: { frames, buttons }
local plan = {
  { 30, {} },
  { 200, { up = true } },         -- from (24,21) up the path until the tree trunk at (24,2)
  { 10, {} },
  { 250, { left = true } },       -- along row 3 until the border trees at x = 1
  { 10, {} },
  { 400, { down = true } },
  { 600, { right = true } },
  { 300, { down = true } },
  { 500, { left = true } },
  { 300, { up = true } },
  { 20, {} },
}
local step, stepFrames = 1, 0
local frames, checkedFrames, tileErrors, firstError = 0, 0, 0, nil
local firstShown = nil         -- first frame with a committed picture (after the start map is unpacked)
local pending = nil            -- scroll committed by the current NMI
local maxLag, wallHits = 0, 0
local afterUp, afterLeft = nil, nil

local function current() return plan[step] and plan[step][2] or {} end

emu.addEventCallback(function()
  emu.setInput(current(), 0)
end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  if rd(SYM.nmi_ready) ~= 0 then
    pending = { h = rw(SYM.scroll), v = rw(SYM.scroll + 2) }   -- BG1 H/V; BG2 uses the same values
  else
    pending = nil                                              -- lag frame: nothing committed
  end
end, emu.eventType.nmi)

local function verifyScreen(h, v)
  local mapW, mapH = rw(SYM.map_w), rw(SYM.map_h)
  -- First visible world row. The engine writes cam_y - 1 as a 16-bit value; the
  -- PPU only uses 10 bits, which is fine because the 256-pixel tilemap repeats
  -- every 1024 pixels, but the world position needs all 16 bits.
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
            firstError = string.format("frame %d layer %d tile (%d,%d): VRAM %04X expected %04X",
              frames, layer, tx, ty, actual, expected)
          end
        end
      end
    end
  end
end

emu.addEventCallback(function()
  if pending then
    firstShown = firstShown or frames
    verifyScreen(pending.h, pending.v)
    checkedFrames = checkedFrames + 1
    pending = nil
  end
end, emu.eventType.startFrame)

emu.addEventCallback(function()
  frames = frames + 1
  if frames == 1 or frames % 300 == 0 then print(string.format("frame %d", frames)) end
  local lag = rw(SYM.lag)
  if lag > maxLag then maxLag = lag end
  local x, y = rw(SYM.pl_x), rw(SYM.pl_y)
  if rd(SYM.collision + y * rw(SYM.map_w) + x) == 15 then wallHits = wallHits + 1 end

  stepFrames = stepFrames + 1
  if plan[step] and stepFrames >= plan[step][1] then
    if step == 2 then afterUp = { x, y } end
    if step == 4 then afterLeft = { x, y } end
    step = step + 1
    stepFrames = 0
  end

  if not plan[step] then
    check(maxLag == 0, string.format("no lag frames during %d frames (max lag counter %d)", frames, maxLag))
    check(firstShown and checkedFrames >= frames - firstShown - 1,
      string.format("tilemap checked on %d displayed frames (first at frame %s)", checkedFrames, tostring(firstShown)))
    check(tileErrors == 0, string.format("visible tilemap matches map data (%d mismatches)%s", tileErrors,
      firstError and (": " .. firstError) or ""))
    check(wallHits == 0, "player never inside a full wall")
    check(afterUp and afterUp[1] == 24 and afterUp[2] == 3,
      string.format("walking up stops below the tree at (24,2): at (%d,%d)", afterUp and afterUp[1] or -1, afterUp and afterUp[2] or -1))
    check(afterLeft and afterLeft[1] == 2 and afterLeft[2] == 3,
      string.format("walking left stops at the border trees: at (%d,%d)", afterLeft and afterLeft[1] or -1, afterLeft and afterLeft[2] or -1))
    print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
    emu.stop(failures == 0 and 0 or 1)
  end
end, emu.eventType.endFrame)
