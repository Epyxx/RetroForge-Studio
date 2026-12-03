-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Logic time per frame as the engine measures it with the H/V counters.
-- After 60 frames of warm-up, samples core_perf_last once per frame for EXPECTED.frames
-- frames (holding right if EXPECTED.walk, pressing A every other frame if EXPECTED.mash) and prints "PERF <max> <average> <lag frames>"
-- in units of 16 master clocks. EXPECTED is prepended by the test.

local SYM = { last = {{core_perf_last}}, lag = {{core_lag_frames}} }
local WARMUP = 60

local wram = emu.memType.snesWorkRam
local function rw(addr) return emu.readWord(addr & 0x1FFF, wram) end

local frames, sum, count, max = 0, 0, 0, 0

emu.addEventCallback(function()
  local input = {}
  if EXPECTED.walk and frames > 30 then input.right = true end
  if EXPECTED.mash and frames % 2 == 0 then input.a = true end
  emu.setInput(input, 0)
end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  frames = frames + 1
  if frames == WARMUP then emu.writeWord(SYM.lag & 0x1FFF, 0, wram) end
  if frames > WARMUP then
    local last = rw(SYM.last)
    sum = sum + last
    count = count + 1
    if last > max then max = last end
  end
  if frames == WARMUP + EXPECTED.frames then
    print(string.format("PERF %d %d %d", max, sum // count, rw(SYM.lag)))
    emu.stop(0)
  end
end, emu.eventType.endFrame)
