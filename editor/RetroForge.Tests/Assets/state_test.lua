-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test for states and skills outside battle. An autorun event changes
-- states and skills, evaluates the conditions into variables, recovers an actor and turns
-- switch EXPECTED.done on. Then the player walks (the pad held in EXPECTED.direction for
-- EXPECTED.walk frames), so the states' map effects work. The script prints the game state
-- as hex lines and the step count for the C# test to compare.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  switches = {{game_switches}}, vars = {{game_vars}}, actors = {{game_actors}}, steps = {{game_steps}},
  lag = {{core_lag_frames}},
}
local ACTOR_SIZE = 64

local wram = emu.memType.snesWorkRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rd(addr) return emu.read(w(addr), wram) end

local function hex(addr, count)
  local parts = {}
  for i = 0, count - 1 do parts[#parts + 1] = string.format("%02X", rd(addr + i)) end
  return table.concat(parts)
end

local frames, maxLag, finished, walked, buttons = 0, 0, false, -1, {}

emu.addEventCallback(function()
  emu.setInput(buttons, 0)
end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  buttons = {}
  local lag = emu.readWord(w(SYM.lag), wram)
  if frames > 60 and lag > maxLag then maxLag = lag end
  local done = EXPECTED.done
  if walked < 0 and (rd(SYM.switches + (done >> 3)) & (1 << (done & 7))) ~= 0 then
    walked = 0
    print("STEPS0 " .. emu.readWord(w(SYM.steps), wram))
  end
  if walked >= 0 then
    walked = walked + 1
    if walked <= EXPECTED.walk then
      buttons = { [EXPECTED.direction] = true }
    elseif walked == EXPECTED.walk + 30 then
      finished = true
      for a = 0, EXPECTED.actors - 1 do
        print("ACTOR " .. (a + 1) .. " " .. hex(SYM.actors + a * ACTOR_SIZE, ACTOR_SIZE))
      end
      print("VARS " .. hex(SYM.vars, 2 * 32))
      print("STEPS " .. emu.readWord(w(SYM.steps), wram))
      print("LAG " .. maxLag .. " FRAME " .. frames)
      print("RESULT OK")
      emu.stop(0)
    end
  elseif frames > 1200 then
    print("FAIL timeout: switch " .. done .. " stayed off")
    print("RESULT FAILED")
    finished = true
    emu.stop(1)
  end
end, emu.eventType.endFrame)
