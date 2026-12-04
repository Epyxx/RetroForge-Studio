-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test for the party commands. An autorun event changes gold,
-- items, the party, EXP, levels, HP, MP, equipment and a name, evaluates the new
-- conditions and operands into variables and finally turns switch EXPECTED.done on.
-- The script waits for that switch, then prints the game state as hex lines for the
-- C# test to compare. Double-brace symbol placeholders are replaced with addresses
-- from the ld65 debug file.

local SYM = {
  switches = {{game_switches}}, vars = {{game_vars}}, gold = {{game_gold}}, party = {{game_party}},
  size = {{game_party_size}}, items = {{game_items}}, actors = {{game_actors}}, lag = {{core_lag_frames}},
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

local frames, maxLag, finished = 0, 0, false

emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  local lag = emu.readWord(w(SYM.lag), wram)
  if frames > 60 and lag > maxLag then maxLag = lag end
  local done = EXPECTED.done
  if (rd(SYM.switches + (done >> 3)) & (1 << (done & 7))) ~= 0 then
    finished = true
    print("GOLD " .. hex(SYM.gold, 4))
    print("PARTY " .. hex(SYM.party, 4) .. " " .. hex(SYM.size, 2))
    print("ITEMS " .. hex(SYM.items, 16))
    for a = 0, EXPECTED.actors - 1 do
      print("ACTOR " .. (a + 1) .. " " .. hex(SYM.actors + a * ACTOR_SIZE, 33))
    end
    print("VARS " .. hex(SYM.vars, 2 * 32))
    print("LAG " .. maxLag .. " FRAME " .. frames)
    print("RESULT OK")
    emu.stop(0)
  elseif frames > 1200 then
    print("FAIL timeout: switch " .. done .. " stayed off")
    print("RESULT FAILED")
    emu.stop(1)
  end
end, emu.eventType.endFrame)
