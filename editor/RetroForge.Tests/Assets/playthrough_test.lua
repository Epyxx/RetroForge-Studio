-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless play-through of the starter game "The Lost Crystal": the title screen, a new game,
-- Mia's hint, the locked gate, Bram's request (choice: yes, the cave key), his chest, Mia
-- joining the party, the cave (falling rocks, the crystal, the sword chest), Bram's reward, the
-- village inn (buying in the shop, the main menu: a potion and new equipment, a night at the
-- inn), saving at the inn's crystal, a console reset and continuing from the title screen.
-- In the cave the party meets random encounters and the stone golem: while a battle runs the
-- script presses A whenever it waits for the pad (fight, attack, the first enemy) and prints
-- "BATTLE <troop> <random state>" when it starts and "BATTLED <random state> <outcome>" when it ends.
-- Checks switches, variables, teleports, the game state at every stage and that no frame
-- lagged. Prints "STATE <name> ..." (map x y gold party items actors, see State below) for the
-- C# test, "SCREENSHOT<n> <hex>" at a few points, "SONG <name> <frame>" whenever the song in
-- ARAM that plays changes ("-" while none plays) and "SFX <name> <frame>" for every sound
-- effect the driver is asked to start.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file;
-- EXPECTED (prepended by the test) holds driver addresses, the songs and effects and item ids.

local SYM = {
  pl_x = {{pl_x}}, pl_y = {{pl_y}}, pl_moving = {{pl_moving}},
  map = {{map_index}}, req_map = {{req_map}}, text = {{text_state}}, ctx = {{vm_ctx}},
  switches = {{game_switches}}, vars = {{game_vars}}, lag = {{core_lag_frames}},
  ev_x = {{ev_x}}, nmi_ready = {{core_nmi_ready}}, choice = {{text_choice}},
  gold = {{game_gold}}, party = {{game_party}}, party_size = {{game_party_size}}, items = {{game_items}},
  actors = {{game_actors}}, battle = {{req_flags}}, fight = {{Battle_Fight}}, finished = {{Battle_Finished}},
  input = {{fb_input}}, rng = {{rng_state}}, troop = {{fb_troop}}, outcome = {{fb_outcome}},
}
local CTX_STATE = 6
local STATE_CHOICE = 10                  -- text.s: 2 typing, 4 page end, 6 message end, 8 release
local ACTOR_SIZE, ACT_HP = 64, 6
local TIMEOUT = 20000
local PRESS_GAP = 12
local KEYS = { a = "a", b = "b", x = "x", u = "up", d = "down", l = "left", r = "right" }

local wram = emu.memType.snesWorkRam
-- no save files (Mesen keeps the SRAM of an earlier run of the same ROM)
for i = 0, EXPECTED.sram - 1 do emu.write(i, 0, emu.memType.snesSaveRam) end
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rd(addr) return emu.read(w(addr), wram) end
local function rw(addr) return emu.readWord(w(addr), wram) end

local failures = 0
local function check(cond, msg)
  if cond then print("PASS " .. msg) else print("FAIL " .. msg); failures = failures + 1 end
end

local function switch(id) return (rd(SYM.switches + (id >> 3)) >> (id & 7)) & 1 == 1 end
local function var(id) local v = rw(SYM.vars + id * 2); if v >= 0x8000 then v = v - 0x10000 end; return v end
local function gold() return rw(SYM.gold) + (rw(SYM.gold + 2) << 16) end
local function items(id) return rd(SYM.items + id) end
local function partySize() return rw(SYM.party_size) end
local function hp(actor) return rw(SYM.actors + (actor - 1) * ACTOR_SIZE + ACT_HP) end
local function idle() return rw(SYM.text) == 0 and rw(SYM.ctx + CTX_STATE) == 0 and rw(SYM.req_map) == 0xFFFF end
local I = EXPECTED.items

local function hex(addr, count)
  local parts = {}
  for i = 0, count - 1 do parts[#parts + 1] = string.format("%02X", rd(addr + i)) end
  return table.concat(parts)
end

-- the game state as one line: map x y gold party (4 bytes) items (ids 0-31) actors (16 bytes of each)
local function state(name)
  local actors = {}
  for a = 1, EXPECTED.actors do actors[#actors + 1] = hex(SYM.actors + (a - 1) * ACTOR_SIZE, 16) end
  print(string.format("STATE %s %d %d %d %d %s %s %s %s", name, rw(SYM.map), rw(SYM.pl_x), rw(SYM.pl_y), gold(),
    hex(SYM.party, 4), hex(SYM.items, 32), table.concat(actors, ","), hex(SYM.switches, 2)))
end

local marked = {}                        -- gold and Hi-Potions at the last "mark" step

-- map indices: map001 = 0 (meadow), map002 = 1 (Bram's house), map003 = 2 (cave), map004 = 3 (inn)
local plan = {
  -- the title screen: New game
  { "wait", 150 }, { "shot", 1 },
  { "keys", "a", 30 },
  { "map", 0, 24, 21 },
  { "check", function() return partySize() == 1 and gold() == EXPECTED.startGold end, "a new game: Aren alone, the start gold" },
  { "state", "new" },
  -- Mia, the gate, Bram and his chest
  { "walk", 24, 20 }, { "walk", 27, 20 },
  { "talk", "up" }, { "read" },
  { "check", function() return switch(1) end, "Mia's talk turned switch 1 on" },
  { "walk", 30, 20 }, { "walk", 30, 14 },
  { "talk", "up" }, { "shot", 2 }, { "read" },
  { "check", function() return rw(SYM.pl_y) == 14 and not switch(2) end, "the locked gate blocks the way" },
  { "walk", 33, 14 }, { "walk", 33, 26 }, { "walk", 30, 26 }, { "walk", 30, 25 },
  { "map", 1, 7, 12 },
  { "walk", 7, 5 },
  { "talk", "up" }, { "read" }, { "choose", 0 }, { "read" },
  { "check", function() return switch(2) and items(I.caveKey) == 1 end, "Bram's choice 'yes': switch 2 and the cave key" },
  { "walk", 12, 5 }, { "walk", 12, 4 },
  { "talk", "up" }, { "read" },
  { "check", function() return gold() == EXPECTED.startGold + 50 and items(I.potion) == 1 end, "the chest gave 50 G and a potion" },
  { "talk", "up" }, { "read" },
  { "check", function() return gold() == EXPECTED.startGold + 50 and items(I.potion) == 1 end, "the opened chest stays empty" },
  { "walk", 12, 12 }, { "walk", 7, 12 }, { "walk", 7, 13 },
  { "map", 0, 30, 26 },
  -- Mia joins
  { "walk", 33, 26 }, { "walk", 33, 20 }, { "walk", 27, 20 },
  { "talk", "up" }, { "read" },
  { "check", function() return partySize() == 2 and rd(SYM.party + 1) == 2 and switch(4) end, "Mia joined the party" },
  { "walk", 27, 19 },
  { "check", function() return rw(SYM.pl_y) == 19 end, "Mia's place is free now" },
  -- the cave: falling rocks, the crystal, the sword
  { "walk", 30, 19 }, { "walk", 30, 12 },
  { "map", 2, 10, 14 },
  { "wait", 20 }, { "shot", 3 },
  { "walk", 10, 10 }, { "read" },
  { "check", function() return hp(1) == EXPECTED.maxHp[1] - 20 and hp(2) == EXPECTED.maxHp[2] - 20 end, "the rocks hurt both" },
  { "walk", 10, 6 }, { "read" },                            -- the stone golem
  { "check", function() return idle() and rw(SYM.pl_y) == 6 end, "the golem is beaten" },
  { "walk", 10, 4 },
  { "talk", "up" }, { "read" },
  { "check", function() return switch(3) and items(I.crystal) == 1 end, "the crystal turned switch 3 on" },
  { "check", function() return var(1) > 0 end, "the parallel event counted drips (variable 1)" },
  { "walk", 11, 4 }, { "walk", 11, 2 }, { "walk", 18, 2 },
  { "talk", "up" }, { "read" },
  { "check", function() return items(I.broadsword) == 1 end, "the sword chest gave a broadsword" },
  { "walk", 11, 14 }, { "walk", 10, 14 }, { "walk", 10, 15 },
  { "map", 0, 30, 14 },
  -- Bram's reward (the battles brought gold and a Hi-Potion)
  { "walk", 33, 14 }, { "walk", 33, 26 }, { "walk", 30, 26 }, { "walk", 30, 25 },
  { "map", 1, 7, 12 },
  { "walk", 7, 5 }, { "mark" },
  { "talk", "up" }, { "read" },
  { "check", function() return gold() == marked.gold + 200 and items(I.crystal) == 0 and items(I.caveKey) == 0
      and items(I.hiPotion) == marked.hiPotion + 1 end, "Bram took the crystal and the key and gave 200 G and a Hi-Potion" },
  { "mark" },
  { "talk", "up" }, { "read" },
  { "check", function() return gold() == marked.gold end, "the reward is given once" },
  { "state", "rewarded" },
  { "walk", 7, 12 }, { "walk", 7, 13 },
  { "map", 0, 30, 26 },
  -- the inn: shop, main menu, a night's rest
  { "walk", 39, 26 }, { "walk", 39, 25 },
  { "map", 3, 7, 12 },
  { "wait", 20 }, { "shot", 4 },
  { "walk", 3, 5 },
  { "keys", "ua", 60 },                                     -- the merchant: the shop opens
  { "shot", 5 },
  { "keys", "aaua", 30 },                                   -- buy: 2 potions
  { "keys", "dddaa", 30 },                                  -- the oak staff
  { "keys", "ddaa", 30 },                                   -- the leather cap
  { "shot", 6 },
  { "keys", "bb", 60 },
  { "check", idle, "the shop is closed" },
  { "state", "shopped" },
  { "keys", "x", 40 },                                      -- the main menu
  { "shot", 7 },
  { "keys", "aaabb", 30 },                                  -- a potion for Aren
  { "keys", "ddaaada", 30 },                                -- Aren: the broadsword (below Skills)
  { "shot", 8 },
  { "keys", "b", 30 },
  { "keys", "adaadaddada", 30 },                            -- Mia: the oak staff and the leather cap
  { "shot", 9 },
  { "keys", "bb", 60 },
  { "check", idle, "the main menu is closed" },
  { "state", "equipped" },
  { "walk", 12, 5 },
  { "talk", "up" }, { "read" }, { "choose", 0 }, { "read" },
  { "state", "rested" },
  -- save at the crystal, reset, continue
  { "walk", 7, 4 },
  { "keys", "ua", 60 },                                     -- the save screen
  { "shot", 10 },
  { "keys", "a", 90 },                                      -- file 1
  { "shot", 11 },
  { "keys", "b", 60 },
  { "check", idle, "the save screen is closed" },
  { "state", "saved" },
  { "reset" },
  { "wait", 180 }, { "shot", 12 },
  { "keys", "a", 60 },                                      -- Continue (the cursor starts there)
  { "shot", 13 },
  { "keys", "a", 30 },                                      -- file 1
  { "map", 3, 7, 4 },
  { "state", "loaded" },
  { "walk", 7, 12 }, { "walk", 7, 13 },
  { "map", 0, 39, 26 },
  { "wait", 20 }, { "shot", 14 },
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

emu.addEventCallback(function() emu.setInput(buttons, 0) end, emu.eventType.inputPolled)

emu.addMemoryCallback(function()
  print(string.format("BATTLE %d %04X", rw(SYM.troop), rw(SYM.rng)))
end, emu.callbackType.exec, SYM.fight, SYM.fight)
emu.addMemoryCallback(function()
  print(string.format("BATTLED %04X %d", rw(SYM.rng), rw(SYM.outcome)))
end, emu.callbackType.exec, SYM.finished, SYM.finished)
local battleWait = 0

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
  -- lag frames while the picture is on, outside map changes (a map load resets the counter,
  -- so does a reset; screens are built in forced blank)
  local lag = rw(SYM.lag)
  if rw(SYM.req_map) == 0xFFFF and lag > lastLag and not emu.getState()["ppu.forcedBlank"] then
    lagFrames = lagFrames + (lag - lastLag)
    print(string.format("LAG %d at frame %d, step %d (%s, frame %d of the step)", lag - lastLag, frames, step, plan[step] and plan[step][1] or "end", stepFrames))
  end
  lastLag = lag
  watchSong()

  -- a battle: A whenever it waits for the pad; the step waits meanwhile
  if rw(SYM.battle) ~= 0 then
    buttons = {}
    if rw(SYM.input) ~= 0 then
      battleWait = battleWait + 1
      if battleWait >= 4 then buttons, battleWait = { a = true }, 0 end
    else
      battleWait = 0
    end
    stuck, lastPos = 0, nil
    if frames > TIMEOUT then
      print("FAIL timeout in a battle"); print("RESULT FAILED"); finished = true; emu.stop(1)
    end
    return
  end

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
    local text = rw(SYM.text)
    if text == STATE_CHOICE then buttons = {}; nextStep()
    elseif idle() and stepFrames > 4 then buttons = {}; nextStep()
    elseif text == 2 or text == 4 or text == 6 then buttons = (stepFrames % 2 == 0) and { a = true } or {}
    else buttons = {} end
  elseif kind == "choose" then
    -- move the cursor to option s[2] (checked through text_choice), then press A
    local text = rw(SYM.text)
    if ss.pressed then
      buttons = {}
      if text ~= STATE_CHOICE then nextStep()
      elseif stepFrames - ss.pressed > 6 then ss.pressed = nil end      -- the press was ignored: again
    elseif text ~= STATE_CHOICE or ss.release then
      buttons, ss.release = {}, false
    elseif rw(SYM.choice) < s[2] then
      buttons, ss.release = { down = true }, true
    else
      buttons, ss.pressed = { a = true }, stepFrames
    end
  elseif kind == "keys" then
    -- every key held for 2 frames, PRESS_GAP frames apart, then s[3] frames to settle
    local keys = s[2]
    local index = (stepFrames - 1) // PRESS_GAP + 1
    local within = (stepFrames - 1) % PRESS_GAP
    if index <= #keys then
      buttons = within < 2 and { [KEYS[keys:sub(index, index)]] = true } or {}
    else
      buttons = {}
      if stepFrames >= #keys * PRESS_GAP + s[3] then nextStep() end
    end
  elseif kind == "map" then
    buttons = {}
    if rw(SYM.req_map) == 0xFFFF and rw(SYM.map) == s[2] and rw(SYM.pl_x) == s[3] and rw(SYM.pl_y) == s[4] then
      check(true, string.format("on map %d at (%d,%d)", s[2], s[3], s[4]))
      nextStep()
    elseif stepFrames > 400 then
      check(false, string.format("not on map %d (%d,%d); now map %d at (%d,%d)", s[2], s[3], s[4],
        rw(SYM.map), rw(SYM.pl_x), rw(SYM.pl_y)))
      nextStep()
    end
  elseif kind == "check" then
    check(s[2](), s[3])
    nextStep()
  elseif kind == "mark" then
    marked = { gold = gold(), hiPotion = items(I.hiPotion) }
    nextStep()
  elseif kind == "state" then
    state(s[2])
    nextStep()
  elseif kind == "reset" then
    emu.reset()
    lastLag = 0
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
