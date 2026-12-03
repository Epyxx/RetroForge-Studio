-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Compares ARAM bytes with EXPECTED.values (prepended by the test) after EXPECTED.frames
-- frames: one "PASS/FAIL result n" line per value. Used to run SPC700 test programs.

local frames = 0
emu.addEventCallback(function()
  frames = frames + 1
  if frames < EXPECTED.frames then return end
  local failures = 0
  for i, v in ipairs(EXPECTED.values) do
    local address = EXPECTED.address + i - 1
    local got = emu.read(address, emu.memType.spcRam)
    if v >= 0 then
      if got == v then
        print(string.format("PASS result %d ($%04X) = $%02X", i - 1, address, got))
      else
        print(string.format("FAIL result %d ($%04X) = $%02X, expected $%02X", i - 1, address, got, v))
        failures = failures + 1
      end
    end
  end
  print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
  emu.stop(failures == 0 and 0 or 1)
end, emu.eventType.endFrame)
