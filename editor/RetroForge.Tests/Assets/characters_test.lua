-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test for characters. Project: EngineBuildTests.CharacterProject.
-- Events (index): 0 guard (26,21) facing down, 1 wanderer (random) in a walled 3x3 box,
-- 2 patrol (page route right, right, left, left), 3 bird (priority above), 4 rug (priority below).
-- The guard's script: wait, move itself up twice and turn down, move the player left twice,
-- wait for both routes, show "Done.". EXPECTED (prepended) holds FNV-1a hashes of the guard's
-- frames 1 (down) and 4 (left) in slot order and the wanderer's box.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  lag = {{core_lag_frames}}, nmi_ready = {{core_nmi_ready}}, oam = {{oam_buffer}},
  cam_x = {{cam_x}}, cam_y = {{cam_y}}, ch_px = {{ch_px}}, ch_py = {{ch_py}},
  ch_facing = {{ch_facing}}, ch_slot = {{ch_slot}}, ev_x = {{ev_x}}, ev_y = {{ev_y}},
  pl_x = {{pl_x}}, pl_y = {{pl_y}}, pl_px = {{pl_px}}, pl_py = {{pl_py}}, pl_facing = {{pl_facing}},
  text = {{text_state}},
}
local ENDED = 6
local SLOT0_VRAM = (0x6000 + 128 * 16) * 2       -- byte address of slot 0's first row

local wram, vram = emu.memType.snesWorkRam, emu.memType.snesVideoRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rd(addr) return emu.read(w(addr), wram) end
local function rw(addr) return emu.readWord(w(addr), wram) end
local function ev(name, i) return rw(SYM[name] + i * 2) end

local failures = 0
local function check(cond, msg)
  if cond then print("PASS " .. msg) else print("FAIL " .. msg); failures = failures + 1 end
end

local function slotHash()
  local h = 2166136261
  for row = 0, 3 do
    for i = 0, 63 do
      h = ((h ~ emu.read(SLOT0_VRAM + row * 512 + i, vram)) * 16777619) & 0xFFFFFFFF
    end
  end
  return h
end

-- OBJ index of the sprite whose top half is at the screen position of (px, py), or nil
local function objAt(px, py)
  local x = (px - rw(SYM.cam_x)) & 0xFF
  local y = (py - rw(SYM.cam_y) - 16) & 0xFF
  for i = 0, 127 do
    if rd(SYM.oam + i * 4) == x and rd(SYM.oam + i * 4 + 1) == y then return i end
  end
  return nil
end
local function attr(i) return rd(SYM.oam + i * 4 + 3) end
local function eventObj(i) return objAt(ev("ch_px", i), ev("ch_py", i)) end
local function playerObj() return objAt(rw(SYM.pl_px), rw(SYM.pl_py)) end

local patrolMin, patrolMax, wanderSeen, wanderBad, overlap = 999, -1, {}, 0, 0

local plan = {
  { {}, 30 },
  function()
    check(ev("ch_slot", 0) == 0 and slotHash() == EXPECTED.down, "guard's slot 0 holds the 'down' frame from ROM")
    local guard, bird, rug, player = eventObj(0), eventObj(3), eventObj(4), playerObj()
    check(guard and rd(SYM.oam + guard * 4 + 2) == 128 and (attr(guard) >> 1) & 7 == 1,
      "guard uses OBJ tile 128 (slot 0) and palette 1")
    check(bird == 0 and (attr(bird) >> 4) & 3 == 3, "'above' event comes first with OBJ priority 3")
    check(player and rug and rug > player and (attr(rug) >> 4) & 3 == 2, "'below' event is drawn behind the player")
  end,
  { { right = true }, 1 }, { {}, 12 },
  { { right = true }, 1 }, { {}, 4 },
  function()
    check(rw(SYM.pl_x) == 25 and rw(SYM.pl_facing) == 2, string.format("the guard blocks the player at x %d", rw(SYM.pl_x)))
  end,
  { { a = true }, 1 }, { {}, 3 },
  function()
    check(ev("ch_facing", 0) == 1 and slotHash() == EXPECTED.left, "the guard turned to the player and its slot got the 'left' frame")
  end,
  "until-text",
  function()
    check(ev("ev_x", 0) == 26 and ev("ev_y", 0) == 19 and ev("ch_facing", 0) == 0,
      string.format("guard route: (%d,%d) facing %d", ev("ev_x", 0), ev("ev_y", 0), ev("ch_facing", 0)))
    check(rw(SYM.pl_x) == 23 and rw(SYM.pl_y) == 21, string.format("player route: (%d,%d)", rw(SYM.pl_x), rw(SYM.pl_y)))
    local guard, player = eventObj(0), playerObj()
    check(guard and player and player < guard, "Y sorting: the player (lower on screen) is drawn in front of the guard")
  end,
  { { a = true }, 1 }, { {}, 240 },
  function()
    check(patrolMin == 28 and patrolMax == 30, string.format("patrol route covers x %d..%d", patrolMin, patrolMax))
    local count = 0
    for _ in pairs(wanderSeen) do count = count + 1 end
    check(count >= 2 and wanderBad == 0, string.format("wanderer visited %d cells, %d outside its box", count, wanderBad))
    check(overlap == 0, "no 'same' character ever stood on the player's cell")
  end,
}

local step, stepFrames, frames, firstShown, buttons, maxLag = 1, 0, 0, nil, {}, 0

emu.addEventCallback(function() emu.setInput(buttons, 0) end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  frames = frames + 1
  buttons = {}
  if not firstShown then
    if rd(SYM.nmi_ready) ~= 0 then firstShown = frames end
    return
  end
  local lag = rw(SYM.lag)
  if lag > maxLag then
    print(string.format("lag frame at frame %d, step %d", frames, step))
    maxLag = lag
  end
  local px = ev("ev_x", 2)
  if px < patrolMin then patrolMin = px end
  if px > patrolMax then patrolMax = px end
  local wx, wy = ev("ev_x", 1), ev("ev_y", 1)
  wanderSeen[wx * 1000 + wy] = true
  if wx < EXPECTED.box.x0 or wx > EXPECTED.box.x1 or wy < EXPECTED.box.y0 or wy > EXPECTED.box.y1 then wanderBad = wanderBad + 1 end
  for i = 0, 2 do
    if ev("ev_x", i) == rw(SYM.pl_x) and ev("ev_y", i) == rw(SYM.pl_y) then overlap = overlap + 1 end
  end

  local s = plan[step]
  if s == nil then
    check(maxLag == 0, string.format("no lag frames (max %d)", maxLag))
    print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
    emu.stop(failures == 0 and 0 or 1)
    return
  end
  if type(s) == "function" then
    s()
    step = step + 1
  elseif s == "until-text" then
    if rw(SYM.text) == ENDED then step = step + 1 end
  else
    buttons = s[1]
    stepFrames = stepFrames + 1
    if stepFrames >= s[2] then step, stepFrames = step + 1, 0 end
  end
  if frames > 3000 then
    print(string.format("FAIL timeout at step %d", step))
    print("RESULT FAILED")
    emu.stop(1)
  end
end, emu.eventType.endFrame)
