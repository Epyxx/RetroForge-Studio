-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test for the event VM. The project is built by
-- EngineBuildTests.EventProject: an autorun event doing arithmetic, loops and branches,
-- a parallel page counting frames, a touch trap that erases itself, an NPC with text,
-- choices and a teleport that continues on the next map, and an autorun event there with
-- fades and an event position change. The script plays like a player and checks WRAM.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  lag = {{core_lag_frames}}, nmi_ready = {{core_nmi_ready}}, inidisp = {{shadow_inidisp}},
  vars = {{game_vars}}, switches = {{game_switches}}, self = {{game_self}},
  ev_flags = {{ev_flags}}, ev_x = {{ev_x}}, ev_y = {{ev_y}}, ctx = {{vm_ctx}},
  map = {{map_index}}, pl_x = {{pl_x}}, pl_y = {{pl_y}}, facing = {{pl_facing}},
  text = {{text_state}}, choice = {{text_choice}}, req_map = {{req_map}},
}
local PAGE, ENDED, CHOICE = 4, 6, 10

local wram = emu.memType.snesWorkRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rd(addr) return emu.read(w(addr), wram) end
local function rw(addr) return emu.readWord(w(addr), wram) end
local function var(id) local v = rw(SYM.vars + id * 2); if v >= 0x8000 then v = v - 0x10000 end; return v end
local function switch(id) return (rd(SYM.switches + (id >> 3)) >> (id & 7)) & 1 == 1 end

local failures = 0
local function check(cond, msg)
  if cond then print("PASS " .. msg) else print("FAIL " .. msg); failures = failures + 1 end
end

-- each step: { buttons, frames } or a function (check) or "dialog" (answer until the map changes)
local var8Before = nil
local plan = {
  { {}, 40 },
  function()
    check(var(1) == -5, string.format("arithmetic: 10 + 5, * 3, - 50 = %d", var(1)))
    check(var(2) == -2, string.format("signed division -5 / 2 = %d", var(2)))
    check(var(3) == 2, string.format("17 mod 5 = %d", var(3)))
    check(var(4) == 3, string.format("random 3..3 = %d", var(4)))
    check(var(5) == 24, string.format("operand player x = %d", var(5)))
    check(var(6) == 4, string.format("loop with break ran %d times", var(6)))
    check(var(7) == 1, string.format("if switch 1 is off: the then branch ran (%d)", var(7)))
    check(rd(SYM.self) & 1 == 1, "self switch A of the autorun event is on")
    check(var(8) > 10, string.format("parallel page counts frames: %d", var(8)))
  end,
  { { left = true }, 1 }, { {}, 14 }, { { left = true }, 1 }, { {}, 20 },
  function()
    check(var(10) == 1, string.format("touch trap triggered once: %d", var(10)))
    check(rw(SYM.ev_flags + 4) & 1 == 1, "trap erased itself")
    check(rw(SYM.pl_x) == 22, string.format("player walked onto the trap at x %d", rw(SYM.pl_x)))
  end,
  { { right = true }, 1 }, { {}, 14 }, { { left = true }, 1 }, { {}, 20 },
  function() check(var(10) == 1, string.format("erased trap does not trigger again: %d", var(10))) end,
  { { right = true }, 1 }, { {}, 14 }, { { right = true }, 1 }, { {}, 14 },
  { { down = true }, 1 }, { {}, 14 },
  { { down = true }, 1 }, { {}, 14 },
  function()
    check(rw(SYM.pl_y) == 22 and rw(SYM.facing) == 0,
      string.format("the old man blocks the way: player at (%d,%d)", rw(SYM.pl_x), rw(SYM.pl_y)))
  end,
  { { a = true }, 1 },
  "dialog",
  { {}, 90 },
  function()
    check(rw(SYM.map) == 1 and rw(SYM.pl_x) == 5 and rw(SYM.pl_y) == 5 and rw(SYM.facing) == 3,
      string.format("teleported to map %d (%d,%d) facing %d", rw(SYM.map), rw(SYM.pl_x), rw(SYM.pl_y), rw(SYM.facing)))
    check(switch(1) and not switch(2), "choice 'Yes' set switch 1, not switch 2")
    check(var(9) == 1, string.format("the event continued after the teleport: map index %d", var(9)))
    check(var(11) == 1, "autorun event on the new map ran")
    check(rw(SYM.ev_x + 2) == 7 and rw(SYM.ev_y + 2) == 7, "event position command moved the sign to (7,7)")
    check(rd(SYM.inidisp) == 0x0F, string.format("faded back in (INIDISP %02X)", rd(SYM.inidisp)))
    check(rw(SYM.ctx + 6) == 0, "interpreter is idle")
    var8Before = var(8)
  end,
  { {}, 30 },
  function() check(var(8) == var8Before, "the parallel event of the first map stopped with the map change") end,
}

local step, stepFrames, frames, firstShown = 1, 0, 0, nil
local buttons, maxLag, cooldown, choicePlan = {}, 0, 0, nil

emu.addEventCallback(function() emu.setInput(buttons, 0) end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  frames = frames + 1
  buttons = {}
  if not firstShown then
    if rd(SYM.nmi_ready) ~= 0 then firstShown = frames end
    return
  end
  if rw(SYM.req_map) == 0xFFFF then
    local lag = rw(SYM.lag)
    if lag > maxLag then
      print(string.format("lag frame at frame %d, step %d, text state %d", frames, step, rw(SYM.text)))
      maxLag = lag
    end
  end

  local s = plan[step]
  if s == nil then
    check(maxLag == 0, string.format("no lag frames outside map loads (max %d)", maxLag))
    print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
    emu.stop(failures == 0 and 0 or 1)
    return
  end

  if type(s) == "function" then
    s()
    step = step + 1
  elseif s == "dialog" then
    local state = rw(SYM.text)
    if cooldown > 0 then
      cooldown = cooldown - 1
    elseif state == PAGE or state == ENDED then
      buttons = { a = true }; cooldown = 3
    elseif state == CHOICE then
      -- move the cursor down and up again, then take option 0 ("Yes")
      choicePlan = choicePlan or { "down", "up", "check", "a" }
      local action = table.remove(choicePlan, 1)
      if action == "check" then
        check(rw(SYM.choice) == 0, "cursor moved down and back up")
      elseif action then
        buttons = { [action] = true }
      end
      cooldown = 3
    end
    if rw(SYM.map) == 1 then step = step + 1 end
  else
    buttons = s[1]
    stepFrames = stepFrames + 1
    if stepFrames >= s[2] then step, stepFrames = step + 1, 0 end
  end

  if frames > 4000 then
    print(string.format("FAIL timeout at step %d (text state %d, map %d)", step, rw(SYM.text), rw(SYM.map)))
    print("RESULT FAILED")
    emu.stop(1)
  end
end, emu.eventType.endFrame)
