-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test of the battle flow (logic/fight.s). The C# test puts EXPECTED in front
-- of this script: the troop, the random seed, the items to carry, the test script bytes for
-- bt_script_buf and the keys to press (a, b, u = up, d = down, l = left, r = right). A key is
-- pressed once the battle has waited for the pad (fb_input) for a few frames. The script
-- prints what the C# test compares with BattleModel: "SNAP" after every action and turn end
-- (HP, MP and states of every battler, the random state), "LINE" for every message line,
-- "FINAL" for the game state after the battle (with the first switches and variables), and
-- "GAMEOVER" if the game over screen comes.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  req = {{req_battle}}, buf = {{bt_script_buf}}, rng = {{rng_state}}, items = {{game_items}},
  input = {{fb_input}}, text = {{fb_text}}, hp = {{fb_hp}}, mp = {{fb_mp}}, states = {{fb_states}},
  party = {{fb_party}}, enemies = {{fb_enemies}}, snapshot = {{Battle_Snapshot}}, said = {{Battle_Said}},
  finished = {{Battle_Finished}}, gameover = {{GameOver_Run}}, actors = {{game_actors}}, gold = {{game_gold}},
  lag = {{core_lag_frames}}, perf = {{core_perf_last}}, switches = {{game_switches}}, vars = {{game_vars}},
}
local PRESS_AFTER = 4                   -- frames of waiting before the next key
local wram = emu.memType.snesWorkRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rw(addr) return emu.readWord(w(addr), wram) end
local function rb(addr) return emu.read(w(addr), wram) end

local function hex(addr, count)
  local parts = {}
  for i = 0, count - 1 do parts[#parts + 1] = string.format("%02X", rb(addr + i)) end
  return table.concat(parts)
end

local snaps = 0
emu.addMemoryCallback(function()
  local parts = {}
  local function battler(b)
    parts[#parts + 1] = string.format("%d:%d:%d:%08X", b, rw(SYM.hp + b * 2), rw(SYM.mp + b * 2),
      rw(SYM.states + b * 4) | (rw(SYM.states + b * 4 + 2) << 16))
  end
  for b = 0, rw(SYM.party) - 1 do battler(b) end
  for b = 4, 4 + rw(SYM.enemies) - 1 do battler(b) end
  snaps = snaps + 1
  print(string.format("SNAP %04X %s", rw(SYM.rng), table.concat(parts, " ")))
end, emu.callbackType.exec, SYM.snapshot, SYM.snapshot)

emu.addMemoryCallback(function()
  local chars = {}
  for i = 0, 63 do
    local c = rb(SYM.text + i)
    if c == 0 then break end
    chars[#chars + 1] = string.format("%02X", c)
  end
  print("LINE " .. table.concat(chars))
end, emu.callbackType.exec, SYM.said, SYM.said)

emu.addMemoryCallback(function()
  print("FINAL GOLD " .. hex(SYM.gold, 4))
  print("FINAL ITEMS " .. hex(SYM.items, 32))
  for a = 0, 3 do print("FINAL ACTOR " .. (a + 1) .. " " .. hex(SYM.actors + a * 64, 64)) end
  print("FINAL SWITCHES " .. hex(SYM.switches, 8))
  print("FINAL VARS " .. hex(SYM.vars, 32))
end, emu.callbackType.exec, SYM.finished, SYM.finished)

local gameover = false
emu.addMemoryCallback(function()
  if not gameover then print("GAMEOVER") end
  gameover = true
end, emu.callbackType.exec, SYM.gameover, SYM.gameover)

local KEYS = { a = "a", b = "b", u = "up", d = "down", l = "left", r = "right" }
local frames, started, finished, buttons = 0, false, false, {}
local key, waited, after = 0, 0, 0
local lastLag, lagFrames, maxPerf = 0, 0, 0

emu.addEventCallback(function()
  emu.setInput(buttons, 0)
end, emu.eventType.inputPolled)

local function finish(ok, why)
  if why then print(why) end
  print(string.format("PERF %d", maxPerf))
  print(string.format("LAGFRAMES %d", lagFrames))
  print(string.format("KEYS %d of %d", key, #EXPECTED.keys))
  print("RESULT " .. (ok and "OK" or "FAILED"))
  finished = true
  emu.stop(ok and 0 or 1)
end

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  buttons = {}
  if not started then
    if frames == 90 then
      for i, b in ipairs(EXPECTED.script) do emu.write(w(SYM.buf) + i - 1, b, wram) end
      for id, count in pairs(EXPECTED.items) do emu.write(w(SYM.items) + id, count, wram) end
      emu.writeWord(w(SYM.rng), EXPECTED.seed, wram)
      emu.writeWord(w(SYM.req), EXPECTED.troop, wram)
      started = true
      lastLag = rw(SYM.lag)
    end
    return
  end

  local lag = rw(SYM.lag)
  if lag > lastLag and not emu.getState()["ppu.forcedBlank"] then
    lagFrames = lagFrames + (lag - lastLag)
    print(string.format("LAG %d at frame %d (key %d)", lag - lastLag, frames, key))
  end
  lastLag = lag
  local perf = rw(SYM.perf)
  if perf > maxPerf and perf < 0x8000 then maxPerf = perf end

  if rw(SYM.input) ~= 0 then
    waited = waited + 1
    if waited >= PRESS_AFTER and key < #EXPECTED.keys then
      key = key + 1
      buttons = { [KEYS[EXPECTED.keys:sub(key, key)]] = true }
      waited = 0
    end
  else
    waited = 0
  end

  if gameover then
    after = after + 1
    if after == 60 then finish(true) end
  elseif rw(SYM.req) == 0 then
    after = after + 1
    if after == 30 then finish(true) end
  end
  if frames > EXPECTED.frames then
    finish(false, "FAIL timeout")
  end
end, emu.eventType.endFrame)
