-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test of a battle test ROM (Compiler/Battle/BattleTest.cs): the game starts in
-- a battle against the troop; the script presses A whenever the battle waits for the pad (fight,
-- attack, the first target), so the party fights until the battle ends, and the event starts the
-- next one. It prints "RUN <troop> <flags>" when a battle starts with the levels and HP of the
-- first two actors ("PARTY <level> <hp> <level> <hp>"), and stops after EXPECTED.battles battles.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  run = {{Battle_Run}}, troop = {{req_fight}}, flags = {{req_flags}}, input = {{fb_input}},
  actors = {{game_actors}}, items = {{game_items}}, gameover = {{GameOver_Run}}, lag = {{core_lag_frames}},
}
local wram = emu.memType.snesWorkRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rw(addr) return emu.readWord(w(addr), wram) end
local function rb(addr) return emu.read(w(addr), wram) end

local runs, gameover = 0, false
emu.addMemoryCallback(function()
  runs = runs + 1
  print(string.format("RUN %d %d", rw(SYM.troop), rw(SYM.flags)))
  print(string.format("PARTY %d %d %d %d", rw(SYM.actors), rw(SYM.actors + 6), rw(SYM.actors + 64), rw(SYM.actors + 70)))
  print(string.format("ITEM1 %d", rb(SYM.items + 1)))
end, emu.callbackType.exec, SYM.run, SYM.run)

emu.addMemoryCallback(function() gameover = true end, emu.callbackType.exec, SYM.gameover, SYM.gameover)

local frames, waited, buttons, finished, lastLag, lagFrames = 0, 0, {}, false, 0, 0
emu.addEventCallback(function() emu.setInput(buttons, 0) end, emu.eventType.inputPolled)

local function finish(ok, why)
  if why then print(why) end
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
    if waited >= 4 then buttons = { a = true }; waited = 0 end
  else
    waited = 0
  end
  if gameover then finish(false, "FAIL game over") end
  if runs >= EXPECTED.battles then finish(true) end
  if frames > EXPECTED.frames then finish(false, "FAIL timeout") end
end, emu.eventType.endFrame)
