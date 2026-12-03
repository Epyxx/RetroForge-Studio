-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Development aid: time between the entries of the main loop's routines,
-- averaged over 120 frames, in master clocks. Not used by the tests.
local NAMES = { "Events_Update", "Chars_Update", "Player_Update", "Camera_Update", "Chars_Draw", "Text_Update", "UpdateHud", "Core_WaitFrame" }
local ADDR = { {{Events_Update}}, {{Chars_Update}}, {{Player_Update}}, {{Camera_Update}}, {{Chars_Draw}}, {{Text_Update}}, {{UpdateHud}}, {{Core_WaitFrame}} }
local last, lastName, sums, frames = nil, nil, {}, 0
for i, a in ipairs(ADDR) do
  emu.addMemoryCallback(function()
    local c = emu.getState().masterClock
    if last and frames > 60 then sums[lastName] = (sums[lastName] or 0) + (c - last) end
    last, lastName = c, NAMES[i]
    if NAMES[i] == "Core_WaitFrame" then last = nil end
  end, emu.callbackType.exec, a)
end
emu.addEventCallback(function()
  frames = frames + 1
  if frames == 180 then
    for _, n in ipairs(NAMES) do if sums[n] then print(string.format("%-15s %8d", n, sums[n] // 120)) end end
    emu.stop(0)
  end
end, emu.eventType.endFrame)
