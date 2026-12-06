-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test of random encounters and "Start battle" (logic/encounter.s, fight.s
-- Battle_Run, events.s OpBattle). The C# test puts EXPECTED in front of this script: the
-- encounters to wait for, the bytes of the map's battle background tiles and the frame limit.
-- An autorun event starts a battle with branches at once; once its event is done (variable 2 =
-- 9) the script holds right and the player walks into random encounters. Every battle ends on
-- its first turn (a battle event); the script presses A while a battle waits for the pad.
-- It prints "RESET <rng> <steps>" when a wait is drawn, "RUN <steps> <rng> <flags> <troop>"
-- when a battle starts, "OPEN <troop> <hash>" with the FNV-1a hash of the background tiles in
-- VRAM, "NOESCAPE <n>" when a battle is over, and the first variables and switches at the end.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  reset = {{Encounter_Reset}}, run = {{Battle_Run}}, fight = {{Battle_Fight}}, finished = {{Battle_Finished}},
  rng = {{rng_state}}, steps = {{game_steps}}, flags = {{req_flags}}, troop = {{req_fight}}, chosen = {{fb_troop}},
  noescape = {{fb_noescape}}, input = {{fb_input}}, vars = {{game_vars}}, switches = {{game_switches}},
  gameover = {{GameOver_Run}}, lag = {{core_lag_frames}},
}
local PRESS_AFTER = 4
local wram, vram = emu.memType.snesWorkRam, emu.memType.snesVideoRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rw(addr) return emu.readWord(w(addr), wram) end
local function rb(addr) return emu.read(w(addr), wram) end

local function hash(base, size, mem)
  local h = 2166136261
  for i = 0, size - 1 do
    h = ((h ~ emu.read(base + i, mem)) * 16777619) & 0xFFFFFFFF
  end
  return h
end

local function hex(addr, count)
  local parts = {}
  for i = 0, count - 1 do parts[#parts + 1] = string.format("%02X", rb(addr + i)) end
  return table.concat(parts)
end

local runs, gameover = 0, false
emu.addMemoryCallback(function()
  print(string.format("RESET %04X %d", rw(SYM.rng), rw(SYM.steps)))
end, emu.callbackType.exec, SYM.reset, SYM.reset)

emu.addMemoryCallback(function()
  runs = runs + 1
  print(string.format("RUN %d %04X %d %d", rw(SYM.steps), rw(SYM.rng), rw(SYM.flags), rw(SYM.troop)))
end, emu.callbackType.exec, SYM.run, SYM.run)

emu.addMemoryCallback(function()
  print(string.format("OPEN %d %u", rw(SYM.chosen), hash(0, EXPECTED.bgSize, vram)))
end, emu.callbackType.exec, SYM.fight, SYM.fight)

emu.addMemoryCallback(function()
  print(string.format("NOESCAPE %d", rw(SYM.noescape)))
end, emu.callbackType.exec, SYM.finished, SYM.finished)

emu.addMemoryCallback(function()
  gameover = true
end, emu.callbackType.exec, SYM.gameover, SYM.gameover)

local frames, finished, buttons, waited = 0, false, {}, 0
local lastLag, lagFrames, walking, after = 0, 0, false, 0

emu.addEventCallback(function()
  emu.setInput(buttons, 0)
end, emu.eventType.inputPolled)

local function finish(ok, why)
  if why then print(why) end
  print("VARS " .. hex(SYM.vars, 8))
  print("SWITCHES " .. hex(SYM.switches, 2))
  print(string.format("LAGFRAMES %d", lagFrames))
  print("RESULT " .. (ok and "OK" or "FAILED"))
  finished = true
  emu.stop(ok and 0 or 1)
end

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  buttons = {}
  local lag = rw(SYM.lag)
  if frames > 60 and lag > lastLag and not emu.getState()["ppu.forcedBlank"] then
    lagFrames = lagFrames + (lag - lastLag)
    print(string.format("LAG %d at frame %d", lag - lastLag, frames))
  end
  lastLag = lag

  if rw(SYM.input) ~= 0 then
    waited = waited + 1
    if waited >= PRESS_AFTER then
      buttons = { a = true }
      waited = 0
    end
  else
    waited = 0
    if not walking and rw(SYM.vars + 4) == 9 then walking = true end
    if walking then buttons = { right = true } end
  end

  if gameover then finish(false, "FAIL game over") end
  if runs > EXPECTED.encounters and rw(SYM.flags) == 0 then
    after = after + 1
    if after == 30 then finish(true) end
  end
  if frames > EXPECTED.frames then finish(false, "FAIL timeout") end
end, emu.eventType.endFrame)
