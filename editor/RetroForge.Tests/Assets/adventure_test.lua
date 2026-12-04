-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless play-through of the starter template's sample adventure:
-- talk to Mia, find the locked gate, visit Bram (choice: yes), open his chest, pass the gate,
-- take the crystal from the cave chest, return and talk to Mia again. Checks switches,
-- variables, teleports, NPC routes and that no frame lagged. Prints "SCREENSHOT<n> <hex>"
-- at a few points (the test saves them as PNG files), "SONG <name> <frame>" whenever the
-- song in ARAM that plays changes ("-" while none plays) and "SFX <name> <frame>" for every
-- sound effect the driver is asked to start.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file;
-- EXPECTED (prepended by the test) holds driver addresses and the songs and effects.

local SYM = {
  pl_x = {{pl_x}}, pl_y = {{pl_y}}, pl_moving = {{pl_moving}}, pl_facing = {{pl_facing}},
  map = {{map_index}}, req_map = {{req_map}}, text = {{text_state}}, ctx = {{vm_ctx}},
  switches = {{game_switches}}, vars = {{game_vars}}, lag = {{core_lag_frames}},
  ev_x = {{ev_x}}, nmi_ready = {{core_nmi_ready}}, choice = {{text_choice}},
}
local CTX_STATE = 6
local STATE_CHOICE = 10                  -- text.s: 2 typing, 4 page end, 6 message end, 8 release
local TIMEOUT = 9000

local wram = emu.memType.snesWorkRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rd(addr) return emu.read(w(addr), wram) end
local function rw(addr) return emu.readWord(w(addr), wram) end

local failures = 0
local function check(cond, msg)
  if cond then print("PASS " .. msg) else print("FAIL " .. msg); failures = failures + 1 end
end

local function switch(id) return (rd(SYM.switches + (id >> 3)) >> (id & 7)) & 1 == 1 end
local function var(id) local v = rw(SYM.vars + id * 2); if v >= 0x8000 then v = v - 0x10000 end; return v end
local function idle() return rw(SYM.text) == 0 and rw(SYM.ctx + CTX_STATE) == 0 and rw(SYM.req_map) == 0xFFFF end

-- map indices: map001 = 0, map002 = 1, map003 = 2
local plan = {
  { "wait", 30 },
  { "walk", 24, 20 }, { "walk", 27, 20 },
  { "talk", "up" }, { "read" },
  { "check", function() return switch(1) end, "Mia's talk turned switch 1 on" },
  { "walk", 30, 20 }, { "walk", 30, 14 },
  { "talk", "up" }, { "shot", 1 }, { "read" },
  { "check", function() return rw(SYM.pl_y) == 14 and not switch(2) end, "the locked gate blocks the way" },
  { "walk", 33, 14 }, { "walk", 33, 26 }, { "walk", 30, 26 }, { "walk", 30, 25 },
  { "map", 1, 7, 12 },
  { "walk", 7, 5 },
  { "talk", "up" }, { "read" }, { "shot", 2 }, { "choose", 0 }, { "read" },
  { "check", function() return switch(2) end, "Bram's choice 'yes' turned switch 2 on" },
  { "walk", 12, 5 }, { "walk", 12, 4 },
  { "talk", "up" }, { "read" },
  { "check", function() return var(1) == 10 end, "the chest gave 10 coins (variable 1)" },
  { "talk", "up" }, { "read" },
  { "check", function() return var(1) == 10 end, "the opened chest stays empty" },
  { "walk", 12, 12 }, { "walk", 7, 12 }, { "walk", 7, 13 },
  { "map", 0, 30, 26 },
  { "walk", 33, 26 }, { "walk", 33, 20 }, { "walk", 30, 20 }, { "walk", 30, 12 },
  { "map", 2, 10, 14 },
  { "wait", 20 }, { "shot", 3 },
  { "walk", 10, 4 },
  { "talk", "up" }, { "read" },
  { "check", function() return switch(3) end, "the crystal turned switch 3 on" },
  { "check", function() return var(2) > 0 end, "the parallel event counted drips (variable 2)" },
  { "walk", 10, 14 }, { "walk", 10, 15 },
  { "map", 0, 30, 14 },
  { "walk", 27, 14 }, { "walk", 27, 18 },
  { "talk", "down" }, { "shot", 4 }, { "read" },
  { "check", function() return rw(SYM.ev_x + 2) ~= 36 or tomMoved end, "Tom walks his route" },
}

local step, stepFrames, frames, buttons = 1, 0, 0, {}

-- sound: the song that plays (compared with the images the build uploads) and started effects
local aram = emu.memType.spcRam
local function songIs(bytes, count)
  for i = 1, math.min(count, #bytes) do
    if emu.read(EXPECTED.songAt + i - 1, aram) ~= bytes[i] then return false end
  end
  return true
end
local song = nil
local function watchSong()
  local now = "-"
  if emu.read(EXPECTED.playing, aram) ~= 0 then
    for name, bytes in pairs(EXPECTED.songs) do
      if songIs(bytes, 32) then now = name end
    end
  end
  if now ~= song then
    song = now
    local whole = now == "-" or songIs(EXPECTED.songs[now], #EXPECTED.songs[now])
    print(string.format("SONG %s %d%s", now, frames, whole and "" or " (differs from the build)"))
  end
end
emu.addMemoryCallback(function()
  local number = emu.read(EXPECTED.tmp, aram)
  print(string.format("SFX %s %d", EXPECTED.effects[number + 1] or tostring(number), frames))
end, emu.callbackType.exec, EXPECTED.sfxNumber, EXPECTED.sfxNumber, emu.cpuType.spc, emu.memType.spcMemory)
local ss = {}                            -- state of the current step
local lastLag, lagFrames, stuck, lastPos = 0, 0, 0, nil
local finished = false                   -- emu.stop can let one more frame end: report only once
tomMoved = false

emu.addEventCallback(function() emu.setInput(buttons, 0) end, emu.eventType.inputPolled)

local function nextStep() step, stepFrames, stuck, lastPos, ss = step + 1, 0, 0, nil, {}; buttons = {} end

local function walk(x, y)
  local px, py = rw(SYM.pl_x), rw(SYM.pl_y)
  if px == x and py == y then
    buttons = {}
    if rw(SYM.pl_moving) == 0 then nextStep() end
    return
  end
  if px ~= x then
    buttons = px < x and { right = true } or { left = true }
  else
    buttons = py < y and { down = true } or { up = true }
  end
  local pos = px * 1000 + py
  if pos == lastPos then stuck = stuck + 1 else stuck, lastPos = 0, pos end
  if stuck > 60 then
    check(false, string.format("walk to (%d,%d) is stuck at (%d,%d)", x, y, px, py))
    nextStep()
  end
end

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  if rd(SYM.nmi_ready) == 0 and frames < 10 then return end
  -- lag frames outside map changes (a map load resets the counter)
  local lag = rw(SYM.lag)
  if rw(SYM.req_map) == 0xFFFF and lag > lastLag then lagFrames = lagFrames + (lag - lastLag) end
  lastLag = lag
  if rw(SYM.map) == 0 and rw(SYM.ev_x + 2) ~= 36 then tomMoved = true end
  watchSong()

  local s = plan[step]
  if s == nil then
    check(lagFrames == 0, string.format("no lag frames (%d)", lagFrames))
    print(string.format("RESULT %s (%d failures, %d frames)", failures == 0 and "OK" or "FAILED", failures, frames))
    finished = true
    emu.stop(failures == 0 and 0 or 1)
    return
  end
  stepFrames = stepFrames + 1
  local kind = s[1]
  if kind == "wait" then
    buttons = {}
    if stepFrames >= s[2] then nextStep() end
  elseif kind == "walk" then
    walk(s[2], s[3])
  elseif kind == "talk" then
    -- turn towards the event (it blocks, so the player only turns), then press A
    if stepFrames <= 2 then buttons = { [s[2]] = true }
    elseif stepFrames <= 4 then buttons = {}
    elseif stepFrames == 5 then buttons = { a = true }
    else
      buttons = {}
      if rw(SYM.text) ~= 0 then nextStep()
      elseif stepFrames > 40 then check(false, "talking " .. s[2] .. " opened no message"); nextStep() end
    end
  elseif kind == "read" then
    -- A on every other frame until a choice appears or the event has finished
    -- (only while a message types or waits: A on a closed window would talk again)
    local state = rw(SYM.text)
    if state == STATE_CHOICE then buttons = {}; nextStep()
    elseif idle() and stepFrames > 4 then buttons = {}; nextStep()
    elseif state == 2 or state == 4 or state == 6 then buttons = (stepFrames % 2 == 0) and { a = true } or {}
    else buttons = {} end
  elseif kind == "choose" then
    -- move the cursor to option s[2] (checked through text_choice), then press A
    local state = rw(SYM.text)
    if ss.pressed then
      buttons = {}
      if state ~= STATE_CHOICE then nextStep()
      elseif stepFrames - ss.pressed > 6 then ss.pressed = nil end      -- the press was ignored: again
    elseif state ~= STATE_CHOICE or ss.release then
      buttons, ss.release = {}, false
    elseif rw(SYM.choice) < s[2] then
      buttons, ss.release = { down = true }, true
    else
      buttons, ss.pressed = { a = true }, stepFrames
    end
  elseif kind == "map" then
    buttons = {}
    if rw(SYM.req_map) == 0xFFFF and rw(SYM.map) == s[2] and rw(SYM.pl_x) == s[3] and rw(SYM.pl_y) == s[4] then
      check(true, string.format("teleported to map %d at (%d,%d)", s[2], s[3], s[4]))
      nextStep()
    elseif stepFrames > 300 then
      check(false, string.format("no teleport to map %d (%d,%d); now map %d at (%d,%d)", s[2], s[3], s[4],
        rw(SYM.map), rw(SYM.pl_x), rw(SYM.pl_y)))
      nextStep()
    end
  elseif kind == "check" then
    check(s[2](), s[3])
    nextStep()
  elseif kind == "shot" then
    if stepFrames >= 12 then
      local png = emu.takeScreenshot()
      print("SCREENSHOT" .. s[2] .. " " .. (png:gsub(".", function(c) return string.format("%02X", string.byte(c)) end)))
      nextStep()
    end
  end
  if frames > TIMEOUT then
    print(string.format("FAIL timeout at step %d (%s): text state %d, interpreter state %d, map %d at (%d,%d)",
      step, kind, rw(SYM.text), rw(SYM.ctx + CTX_STATE), rw(SYM.map), rw(SYM.pl_x), rw(SYM.pl_y)))
    print("RESULT FAILED")
    finished = true
    emu.stop(1)
  end
end, emu.eventType.endFrame)
