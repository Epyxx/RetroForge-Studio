-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Sequencer of the sound driver: starts the song the build uploaded and prints, at the end of
-- every tick that keys voices on or off or changes a pitch, the tick number, the key-on and
-- key-off masks, the SPC700 cycle count (2.048 MHz; the master clock only moves when Mesen
-- syncs the sound CPU) and the registers of voices 0-5. The C# test
-- (EngineBuildTests.Sequencer_plays_songs_like_the_song_player_in_mesen) compares the lines
-- with SongPlayer and DriverModel. At the end it prints the echo registers.
-- EXPECTED (prepended by the test): driver addresses and the number of ticks to record.

local SYM = { ok = {{core_apu_ok}}, errors = {{snd_errors}}, request = {{snd_request}} }
local APU_PLAY = 7

local wram, aram, dsp = emu.memType.snesWorkRam, emu.memType.spcRam, emu.memType.spcDspRegisters

local function request(cmd, p1, p2, p3)
  emu.write((SYM.request + 1) & 0x1FFF, p1, wram)
  emu.write((SYM.request + 2) & 0x1FFF, p2, wram)
  emu.write((SYM.request + 3) & 0x1FFF, p3, wram)
  emu.write(SYM.request & 0x1FFF, cmd, wram)
end

local function word(addr) return emu.read(addr, aram) | (emu.read(addr + 1, aram) << 8) end

local lastPitch = {}
local lines = 0
local lastTick = -1
local done = false
emu.addMemoryCallback(function()
  if done then return end
  local tick = word(EXPECTED.tick)
  local kon, kof = emu.read(EXPECTED.kon, aram), emu.read(EXPECTED.kof, aram)
  local changed = kon ~= 0 or kof ~= 0
  local regs = {}
  for v = 0, 5 do
    local base = v * 16
    local pitch = emu.read(base + 2, dsp) | (emu.read(base + 3, dsp) << 8)
    if pitch ~= lastPitch[v] then changed = true end
    lastPitch[v] = pitch
    regs[#regs + 1] = string.format("%d,%d,%d,%d,%d,%d,%d", pitch, emu.read(base + 4, dsp), emu.read(base + 0, dsp),
      emu.read(base + 1, dsp), emu.read(base + 5, dsp), emu.read(base + 6, dsp), emu.read(base + 7, dsp))
  end
  lastTick = tick
  if changed then
    lines = lines + 1
    print(string.format("TICK %d %d %d %d %d %s", tick, kon, kof, emu.getState()["spc.cycle"], emu.read(0x6C, dsp), table.concat(regs, " ")))
  end
  if tick >= EXPECTED.ticks then done = true end
end, emu.callbackType.exec, EXPECTED.tickDone, EXPECTED.tickDone, emu.cpuType.spc, emu.memType.spcMemory)

local frames = 0
local finished = false          -- emu.stop can let one more frame end: report only once
emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  if frames == 40 then
    if emu.read(SYM.ok & 0x1FFF, wram) ~= 1 then
      print("FAIL the driver did not start")
      emu.stop(1)
    end
    request(APU_PLAY, 0, 0, 0)
  elseif done or frames > 40 + EXPECTED.frames then
    finished = true
    local fir = {}
    for i = 0, 7 do fir[#fir + 1] = tostring(emu.read(i * 16 + 0x0F, dsp)) end
    print(string.format("ECHO %d %d %d %d %d %d %d %s", emu.read(0x6C, dsp), emu.read(0x7D, dsp), emu.read(0x6D, dsp),
      emu.read(0x0D, dsp), emu.read(0x2C, dsp), emu.read(0x3C, dsp), emu.read(0x4D, dsp), table.concat(fir, ",")))
    local errors = emu.readWord(SYM.errors & 0x1FFF, wram)
    print(string.format("RESULT %s (%d lines up to tick %d, %d command errors)", (done and errors == 0) and "OK" or "FAILED", lines, lastTick, errors))
    emu.stop((done and errors == 0) and 0 or 1)
  end
end, emu.eventType.endFrame)
