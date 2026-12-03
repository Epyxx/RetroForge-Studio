-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- BRR decoding: plays sample 0 on voice 0 at a low pitch and prints the
-- S-DSP's ring buffer of decoded samples (12 values, oldest first) once per frame. The test
-- (EngineBuildTests.Brr_decoding_matches_mesen) compares the windows with BrrDecoder.
-- EXPECTED (prepended by the test): pitch and number of frames to record.

local SYM = { ok = {{core_apu_ok}}, errors = {{snd_errors}}, request = {{snd_request}} }
local APU_TONE = 2

local wram = emu.memType.snesWorkRam
local function rd(addr) return emu.read(addr & 0x1FFF, wram) end
local function rw(addr) return emu.readWord(addr & 0x1FFF, wram) end

local function request(cmd, p1, p2, p3)
  emu.write((SYM.request + 1) & 0x1FFF, p1, wram)
  emu.write((SYM.request + 2) & 0x1FFF, p2, wram)
  emu.write((SYM.request + 3) & 0x1FFF, p3, wram)
  emu.write(SYM.request & 0x1FFF, cmd, wram)
end

local START = 40
local frames = 0
local finished = false          -- emu.stop can let one more frame end: report only once
emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  if frames == START then
    if rd(SYM.ok) ~= 1 then
      print("FAIL the driver did not start")
      emu.stop(1)
    end
    request(APU_TONE, EXPECTED.pitch & 0xFF, EXPECTED.pitch >> 8, 0)
  elseif frames > START and frames <= START + EXPECTED.frames then
    local s = emu.getState()
    local pos = s["spc.dsp.voices[0].bufferPos"]
    local line = {}
    for i = 0, 11 do
      line[#line + 1] = tostring(s["spc.dsp.voices[0].sampleBuffer" .. ((pos + i) % 12)])
    end
    print("BUF " .. table.concat(line, " "))
  elseif frames > START + EXPECTED.frames then
    finished = true
    local errors = rw(SYM.errors)
    print(string.format("RESULT %s (%d command errors)", errors == 0 and "OK" or "FAILED", errors))
    emu.stop(errors == 0 and 0 or 1)
  end
end, emu.eventType.endFrame)
