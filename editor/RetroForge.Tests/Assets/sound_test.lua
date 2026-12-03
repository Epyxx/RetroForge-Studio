-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Music and sound effects in the game: the start map's song is uploaded and plays, an
-- autorun event plays a sound effect, changes the song, fades the music out and shows a
-- choice (cursor and confirm sounds). Then the test sends sound effects directly to check
-- the priorities of the two effect voices. Prints what happened; the C# test
-- (EngineBuildTests.Music_and_sound_effects_play_in_mesen) checks the order and the values.
-- EXPECTED (prepended by the test): driver addresses, song images, effect numbers.

local SYM = { song = {{snd_song}}, request = {{snd_request}}, errors = {{snd_errors}}, text = {{text_state}} }
local APU_SFX = 9
local STATE_CHOICE = 10

local wram, aram, dsp = emu.memType.snesWorkRam, emu.memType.spcRam, emu.memType.spcDspRegisters
local function rw(addr) return emu.readWord(addr & 0x1FFF, wram) end

local function request(cmd, p1, p2, p3)
  emu.write((SYM.request + 1) & 0x1FFF, p1, wram)
  emu.write((SYM.request + 2) & 0x1FFF, p2, wram)
  emu.write((SYM.request + 3) & 0x1FFF, p3, wram)
  emu.write(SYM.request & 0x1FFF, cmd, wram)
end

local function same(address, bytes)
  for i, b in ipairs(bytes) do
    if emu.read(address + i - 1, aram) ~= b then return false end
  end
  return true
end

local frames = 0
emu.addMemoryCallback(function()
  local kon = emu.read(EXPECTED.kon, aram)
  if kon ~= 0 then
    print(string.format("SFX %d %d %d %d", frames, kon, emu.read(0x64, dsp), emu.read(0x74, dsp)))
  end
end, emu.callbackType.exec, EXPECTED.effectDone, EXPECTED.effectDone, emu.cpuType.spc, emu.memType.spcMemory)

local seen = {}
local function once(name, cond)
  if not seen[name] and cond then
    seen[name] = frames
    print(string.format("%s %d", name, frames))
  end
end

local buttons = {}
emu.addEventCallback(function() emu.setInput(buttons, 0) end, emu.eventType.inputPolled)

local choiceFrame, directFrame = nil, nil
local finished = false          -- emu.stop can let one more frame end: report only once
emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  buttons = {}
  local playing = emu.read(EXPECTED.playing, aram) ~= 0
  once("MEADOW", playing and same(EXPECTED.songAt, EXPECTED.meadow) and rw(SYM.song) == EXPECTED.meadowNumber)
  once("CAVE", seen.MEADOW and playing and same(EXPECTED.songAt, EXPECTED.cave) and rw(SYM.song) == EXPECTED.caveNumber)
  once("FADING", seen.CAVE and emu.read(EXPECTED.fading, aram) ~= 0)
  once("FADED", seen.FADING and not playing and emu.read(EXPECTED.fading, aram) == 0)

  -- the choice: one step down (cursor sound), then A (confirm sound)
  if rw(SYM.text) == STATE_CHOICE and not choiceFrame then choiceFrame = frames end
  if choiceFrame and frames == choiceFrame + 5 then buttons = { down = true } end
  if choiceFrame and frames == choiceFrame + 20 then buttons = { a = true } end

  -- afterwards: effect priorities, sent straight to the driver
  if choiceFrame and frames == choiceFrame + 80 then directFrame = frames end
  if directFrame then
    local d = frames - directFrame
    if d == 0 then request(APU_SFX, EXPECTED.blip, 0, 0)
    elseif d == 5 then request(APU_SFX, EXPECTED.low, 0, 0)
    elseif d == 10 then request(APU_SFX, EXPECTED.chord, 0, 0)
    elseif d == 15 then request(APU_SFX, EXPECTED.low, 0, 0)
    elseif d == 20 then
      finished = true
      print(string.format("PRIO %d %d", emu.read(EXPECTED.prio, aram), emu.read(EXPECTED.prio + 1, aram)))
      local s = emu.getState()
      print(string.format("ENV %d %d", s["spc.dsp.voices[6].envVolume"], s["spc.dsp.voices[7].envVolume"]))
      print(string.format("DIRECT %d", directFrame))
      print(string.format("RESULT OK (%d command errors)", rw(SYM.errors)))
      emu.stop(0)
    end
  end
  if frames > 1500 then
    finished = true
    print("RESULT FAILED (timeout)")
    emu.stop(1)
  end
end, emu.eventType.endFrame)
