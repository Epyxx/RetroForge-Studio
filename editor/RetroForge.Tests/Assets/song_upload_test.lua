-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Song upload at the start map: the logic time of every frame (core_perf_last, in units of
-- 16 master clocks) while the engine uploads the map's song in pieces, and of the 30 frames
-- after it. The C# test (CpuBudgetTests.Song_uploads_take_a_bounded_part_of_a_frame) checks
-- the extra time per frame.

local SYM = { last = {{core_perf_last}}, up = {{snd_up_state}}, errors = {{snd_errors}} }

local wram = emu.memType.snesWorkRam
local function rw(addr) return emu.readWord(addr & 0x1FFF, wram) end

local frames, started, finished = 0, false, false
local uploads, after = {}, {}
emu.addEventCallback(function()
  if finished then return end                  -- emu.stop can let one more frame end
  frames = frames + 1
  local up, perf = rw(SYM.up), rw(SYM.last)
  if up ~= 0 then
    started = true
    uploads[#uploads + 1] = perf
  elseif started then
    after[#after + 1] = perf
    if #after == 30 then
      finished = true
      print("UPLOAD " .. table.concat(uploads, " "))
      print("AFTER " .. table.concat(after, " "))
      print(string.format("RESULT OK (%d command errors)", rw(SYM.errors)))
      emu.stop(0)
    end
  end
  if frames > 900 then
    finished = true
    print("RESULT FAILED (timeout)")
    emu.stop(1)
  end
end, emu.eventType.endFrame)
