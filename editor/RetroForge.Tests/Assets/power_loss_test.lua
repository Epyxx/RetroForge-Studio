-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test: power loss during a save. The C# test puts EXPECTED in front of this
-- script: the size of the save area, its contents before the save (old, hex: an older save in
-- file 1) and the cuts: for each cut k the game saves file 1, only the first k SRAM writes of the
-- save survive (later ones are undone, as if the power went off), the console is reset, and the
-- title's Continue loads file 1. Per cut: CUT k writes, STATE k gold, SRAM<k> (after loading).
-- The first save prints the order of the SRAM writes (WRITES).
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = { gold = {{game_gold}} }
local wram, sram = emu.memType.snesWorkRam, emu.memType.snesSaveRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end

local old = {}
for i = 0, EXPECTED.sram - 1 do old[i] = tonumber(EXPECTED.old:sub(i * 2 + 1, i * 2 + 2), 16) end
local function restoreAll() for i = 0, EXPECTED.sram - 1 do emu.write(i, old[i], sram) end end
local function sramHex()
  local parts = {}
  for i = 0, EXPECTED.sram - 1 do parts[#parts + 1] = string.format("%02X", emu.read(i, sram)) end
  return table.concat(parts)
end
restoreAll()

local writes, recording = {}, false
emu.addMemoryCallback(function(address)
  if recording then writes[#writes + 1] = address & 0x7FFF end
end, emu.callbackType.write, 0x700000, 0x707FFF)

-- per cut: a script of (frame, what) entries relative to the cut's start
local SCHEDULE = {
  { 120, "up" },         -- title: the cursor starts on Continue (there is a save), up to New game
  { 140, "a" },          -- New game; the scenario opens the save screen
  { 220, "record" },
  { 221, "a" },          -- save file 1
  { 260, "cut" },        -- power loss after k writes, reset
  { 420, "a" },          -- title: Continue
  { 460, "a" },          -- load file 1
  { 540, "report" },
}

local cut, at, frame, buttons, finished = 1, 1, 0, {}, false
local failures = 0

emu.addEventCallback(function()
  emu.setInput(buttons, 0)
end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  if finished then return end
  frame = frame + 1
  buttons = {}
  local entry = SCHEDULE[at]
  if frame ~= entry[1] then return end
  local k = EXPECTED.cuts[cut]
  if entry[2] == "a" or entry[2] == "up" then
    buttons = { [entry[2]] = true }
  elseif entry[2] == "record" then
    writes, recording = {}, true
  elseif entry[2] == "cut" then
    recording = false
    if cut == 1 then print("WRITES " .. table.concat(writes, " ")) end
    print(string.format("CUT %d %d", k, #writes))
    for i = k + 1, #writes do emu.write(writes[i], old[writes[i]], sram) end
    emu.reset()
  elseif entry[2] == "report" then
    print(string.format("STATE %d %d", k, emu.readWord(w(SYM.gold), wram) + (emu.readWord(w(SYM.gold) + 2, wram) << 16)))
    print("SRAM" .. k .. " " .. sramHex())
    cut = cut + 1
    if cut > #EXPECTED.cuts then
      finished = true
      print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
      emu.stop(failures == 0 and 0 or 1)
      return
    end
    restoreAll()                                       -- the next cut starts from the old save again
    emu.reset()
    frame, at = 0, 1
    return
  end
  at = at + 1
end, emu.eventType.endFrame)
