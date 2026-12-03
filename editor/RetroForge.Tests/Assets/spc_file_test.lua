-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- An exported SPC file in Mesen 2: the driver starts at SpcStart without the S-CPU and plays
-- the song. Prints the key-on and key-off masks of every tick that has any; the C# test
-- (EngineBuildTests.Spc_export_plays_in_mesen) compares them with the song model.
-- EXPECTED (prepended by the test): driver addresses and the number of ticks to record.

local aram = emu.memType.spcRam
local function word(addr) return emu.read(addr, aram) | (emu.read(addr + 1, aram) << 8) end

local done = false
emu.addMemoryCallback(function()
  if done then return end
  local tick = word(EXPECTED.tick)
  if tick >= EXPECTED.ticks then
    done = true
    return
  end
  local kon, kof = emu.read(EXPECTED.kon, aram), emu.read(EXPECTED.kof, aram)
  if kon ~= 0 or kof ~= 0 then
    print(string.format("TICK %d %d %d", tick, kon, kof))
  end
end, emu.callbackType.exec, EXPECTED.tickDone, EXPECTED.tickDone, emu.cpuType.spc, emu.memType.spcMemory)

local frames = 0
local finished = false
emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  if done or frames > 1200 then
    finished = true
    print(done and "RESULT OK" or "RESULT FAILED (timeout)")
    emu.stop(done and 0 or 1)
  end
end, emu.eventType.endFrame)
