-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Envelope of one long note in Mesen 2's S-DSP: starts the song the build uploaded, prints the
-- SPC700 cycle and the DSP's rate counter at the key-on, the cycle of the key-off, and voice 0's
-- envelope once per frame. The C# test (EngineBuildTests.Dsp_model_envelopes_match_mesen) runs
-- the same note through the SDsp model and compares.
-- EXPECTED (prepended by the test): driver addresses and the number of frames to record.

local SYM = { ok = {{core_apu_ok}}, request = {{snd_request}} }
local APU_PLAY = 7

local wram, aram = emu.memType.snesWorkRam, emu.memType.spcRam

local konCycle = nil
emu.addMemoryCallback(function()
  local s = emu.getState()
  if not konCycle and emu.read(EXPECTED.kon, aram) ~= 0 then
    konCycle = s["spc.cycle"]
    print(string.format("KON %d %d", konCycle, s["spc.dsp.counter"]))
  elseif konCycle and emu.read(EXPECTED.kof, aram) ~= 0 then
    print(string.format("KOF %d", s["spc.cycle"]))
  end
end, emu.callbackType.exec, EXPECTED.tickDone, EXPECTED.tickDone, emu.cpuType.spc, emu.memType.spcMemory)

local frames, recorded = 0, 0
local finished = false
emu.addEventCallback(function()
  if finished then return end
  frames = frames + 1
  if frames == 40 then
    if emu.read(SYM.ok & 0x1FFF, wram) ~= 1 then
      print("FAIL the driver did not start")
      finished = true
      emu.stop(1)
      return
    end
    emu.write((SYM.request + 1) & 0x1FFF, 0, wram)
    emu.write(SYM.request & 0x1FFF, APU_PLAY, wram)
  elseif konCycle then
    local s = emu.getState()
    print(string.format("ENV %d %d", s["spc.cycle"], s["spc.dsp.voices[0].envVolume"]))
    recorded = recorded + 1
    if recorded >= EXPECTED.frames then
      finished = true
      print("RESULT OK")
      emu.stop(0)
    end
  elseif frames > 200 then
    finished = true
    print("RESULT FAILED (no key-on)")
    emu.stop(1)
  end
end, emu.eventType.endFrame)
