-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Measures the cost of every executed event VM instruction in master clocks:
-- from one dispatch (Execute) to the next one, or to the return from Run for an instruction
-- that ends the context's turn. Prints "COST <blob offset> <min> <max> <count> <run|yield>"
-- for the test to compare with VmCosts.cs, and the frame time "PERF <units>" of the
-- logic (engine H/V-counter measurement).
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = { execute = {{Execute}}, done = {{vm_run_done}}, blob = {{ev_blob}},
              perf_max = {{core_perf_max}}, lag = {{core_lag_frames}} }
local FRAMES = 400

local wram = emu.memType.snesWorkRam
local function w(addr) return addr & 0x1FFF end
local function rd(addr) return emu.read(w(addr), wram) end
local function rw(addr) return emu.readWord(w(addr), wram) end

local pending = nil
local stats = {}

local function record(offset, clocks, kind)
  local key = offset .. " " .. kind
  local s = stats[key]
  if s == nil then
    s = { offset = offset, kind = kind, min = clocks, max = clocks, count = 0 }
    stats[key] = s
  end
  if clocks < s.min then s.min = clocks end
  if clocks > s.max then s.max = clocks end
  s.count = s.count + 1
end

emu.addMemoryCallback(function()
  local state = emu.getState()
  local clock = state.masterClock
  local d = state["cpu.d"]
  local pc = rd(d) + rd(d + 1) * 256 + rd(d + 2) * 65536
  local blob = rd(SYM.blob) + rd(SYM.blob + 1) * 256 + rd(SYM.blob + 2) * 65536
  if pending then record(pending.offset, clock - pending.clock, "run") end
  pending = { offset = pc - blob, clock = clock }
end, emu.callbackType.exec, SYM.execute)

emu.addMemoryCallback(function()
  if pending then record(pending.offset, emu.getState().masterClock - pending.clock, "yield") end
  pending = nil
end, emu.callbackType.exec, SYM.done)

local frames = 0
-- A closes messages and picks the first choice (the autorun event loops over them)
emu.addEventCallback(function()
  emu.setInput(frames % 16 == 0 and { a = true } or {}, 0)
end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  frames = frames + 1
  if frames == 60 then emu.writeWord(w(SYM.perf_max), 0, wram) end
  if frames < FRAMES then return end
  local keys = {}
  for k in pairs(stats) do table.insert(keys, k) end
  table.sort(keys, function(a, b) return stats[a].offset < stats[b].offset end)
  for _, k in ipairs(keys) do
    local s = stats[k]
    print(string.format("COST %d %d %d %d %s", s.offset, s.min, s.max, s.count, s.kind))
  end
  print(string.format("PERF %d", rw(SYM.perf_max)))
  print(string.format("LAG %d", rw(SYM.lag)))
  print("RESULT OK")
  emu.stop(0)
end, emu.eventType.endFrame)
