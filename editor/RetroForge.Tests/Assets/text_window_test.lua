-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Headless Mesen 2 test for the message window. The C# test puts
-- EXPECTED in front of this script: the encoded message bytes, per page an FNV-1a hash of
-- the text tiles rendered by VwfRenderer and optional WRAM writes (address, byte) for the
-- values the message shows. The script writes the message to
-- unused WRAM, requests it, compares each finished page in VRAM, presses A to go on,
-- and checks closing, the release wait and that the player cannot move meanwhile.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = {
  lag = {{core_lag_frames}}, state = {{text_state}}, pl_x = {{pl_x}}, pl_y = {{pl_y}},
  req_text = {{req_text}}, req_bank = {{req_text_bank}},
}
local MESSAGE_ADDR = 0x7FC000           -- after the three map layers in bank $7F
local VRAM_LOW, VRAM_HIGH = 0x4400 * 2, 0x4C00 * 2   -- text tiles 128.. and 384.. (byte addresses)
local WINDOW_MAP = (0x4800 + 17 * 32) * 2
local CLOSED, TYPING, PAGE, ENDED, RELEASE = 0, 2, 4, 6, 8

local wram, vram = emu.memType.snesWorkRam, emu.memType.snesVideoRam
local function w(addr) if addr >= 0x7E0000 then return addr - 0x7E0000 else return addr & 0xFFFF end end
local function rd(addr) return emu.read(w(addr), wram) end
local function rw(addr) return emu.readWord(w(addr), wram) end

local failures = 0
local function check(cond, msg)
  if cond then print("PASS " .. msg) else print("FAIL " .. msg); failures = failures + 1 end
end

local function pageHash()
  local h = 2166136261
  for _, base in ipairs({ VRAM_LOW, VRAM_HIGH }) do
    for i = 0, 1599 do
      h = ((h ~ emu.read(base + i, vram)) * 16777619) & 0xFFFFFFFF
    end
  end
  return h
end

local function windowMapEmpty()
  for i = 0, 10 * 64 - 1 do
    if emu.read(WINDOW_MAP + i, vram) ~= 0 then return false end
  end
  return true
end

local frames, started, phase, settle = 0, nil, "start", 0
local page, buttons, maxLag, startX = 1, {}, 0, nil
local holdA = 0

emu.addEventCallback(function()
  emu.setInput(buttons, 0)
end, emu.eventType.inputPolled)

emu.addEventCallback(function()
  frames = frames + 1
  buttons = {}
  local lag = rw(SYM.lag)
  if frames > 60 and lag > maxLag then maxLag = lag end
  local state = rw(SYM.state)

  if phase == "start" then
    if frames == 60 then
      for _, wr in ipairs(EXPECTED.writes or {}) do emu.write(w(wr[1]), wr[2], wram) end   -- values the message shows
      for i, b in ipairs(EXPECTED.message) do emu.write(w(MESSAGE_ADDR) + i - 1, b, wram) end
      emu.writeWord(w(SYM.req_text), MESSAGE_ADDR & 0xFFFF, wram)
      emu.writeWord(w(SYM.req_bank), MESSAGE_ADDR >> 16, wram)
      startX = rw(SYM.pl_x)
      phase = "typing"
    end
  elseif phase == "typing" then
    buttons = { right = true }           -- must not move the player
    if state == PAGE or state == ENDED then
      settle = settle + 1
      if settle == 3 then                -- uploads are done
        local h = pageHash()
        check(h == EXPECTED.pages[page], string.format("page %d in VRAM matches the reference rendering (%08X)", page, h))
      elseif settle == 12 then
        print("SCREENSHOT" .. page .. " " .. (emu.takeScreenshot():gsub(".", function(c) return string.format("%02X", c:byte()) end)))
        settle = 0
        phase = "press"
      end
    end
  elseif phase == "press" then
    buttons = { a = true }
    holdA = holdA + 1
    if state == RELEASE or (state == TYPING and holdA > 1) then
      if state == RELEASE then
        check(page == #EXPECTED.pages, string.format("message closes after page %d of %d", page, #EXPECTED.pages))
        phase = "hold"
        holdA = 0
      else
        page = page + 1
        holdA = 0
        phase = "typing"
      end
    end
  elseif phase == "hold" then
    holdA = holdA + 1
    if holdA <= 10 then
      buttons = { a = true }
      if holdA == 10 then check(state == RELEASE, "window waits while A is still held") end
    else
      if state == CLOSED then
        check(rw(SYM.pl_x) == startX, string.format("player did not move during the message (x %d)", rw(SYM.pl_x)))
        check(windowMapEmpty(), "window tilemap is cleared after closing")
        check(maxLag == 0, string.format("no lag frames (max lag counter %d)", maxLag))
        print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
        emu.stop(failures == 0 and 0 or 1)
      end
    end
  end

  if frames > 3000 then
    print(string.format("FAIL timeout in phase %s, text state %d, page %d", phase, state, page))
    print("RESULT FAILED")
    emu.stop(1)
  end
end, emu.eventType.endFrame)
