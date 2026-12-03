-- SPDX-FileCopyrightText: 2026 Epyx
-- SPDX-License-Identifier: GPL-3.0-or-later
--
-- Sound driver start: IPL upload of the driver, data upload through the
-- driver, DSP start values, then the commands ping, test tone and key off, sent through
-- snd_request. EXPECTED (prepended by the test) holds the driver bytes, the uploads and the
-- planned addresses.
-- Double-brace symbol placeholders are replaced with addresses from the ld65 debug file.

local SYM = { ok = {{core_apu_ok}}, errors = {{snd_errors}}, request = {{snd_request}} }
local APU_PING, APU_TONE, APU_KEYOFF = 1, 2, 3

local wram, aram, dsp = emu.memType.snesWorkRam, emu.memType.spcRam, emu.memType.spcDspRegisters
local function rd(addr) return emu.read(addr & 0x1FFF, wram) end
local function rw(addr) return emu.readWord(addr & 0x1FFF, wram) end
local function state(key) return emu.getState()[key] end

local failures = 0
local function check(cond, msg)
  if cond then print("PASS " .. msg) else print("FAIL " .. msg); failures = failures + 1 end
end

local function request(cmd, p1, p2, p3)
  emu.write((SYM.request + 1) & 0x1FFF, p1, wram)
  emu.write((SYM.request + 2) & 0x1FFF, p2, wram)
  emu.write((SYM.request + 3) & 0x1FFF, p3, wram)
  emu.write(SYM.request & 0x1FFF, cmd, wram)
end

local function same(address, bytes)
  for i, b in ipairs(bytes) do
    if emu.read(address + i - 1, aram) ~= b then return false end
  end
  return true
end

local outMin, outMax = 0, 0
local frames = 0
emu.addEventCallback(function()
  frames = frames + 1
  if frames == 40 then
    check(rd(SYM.ok) == 1 and rw(SYM.errors) == 0, "the driver started and took the uploads")
    check(same(EXPECTED.driverAt, EXPECTED.driver), string.format("driver bytes at $%04X", EXPECTED.driverAt))
    for _, u in ipairs(EXPECTED.uploads) do
      check(same(u.address, u.bytes), string.format("upload at $%04X (%d bytes)", u.address, #u.bytes))
    end
    check(emu.read(0x6C, dsp) == 0x20, "FLG: reset and mute off, echo writes off")
    check(emu.read(0x2C, dsp) == 0 and emu.read(0x3C, dsp) == 0 and emu.read(0x4D, dsp) == 0, "echo volume and EON 0")
    check(emu.read(0x5D, dsp) == EXPECTED.dir >> 8, "DIR points at the sample directory")
    check(emu.read(0x6D, dsp) == EXPECTED.echo, "ESA points at the planned echo page")
    local pc = state("spc.pc")
    check(pc >= EXPECTED.driverAt and pc < EXPECTED.driverAt + #EXPECTED.driver, string.format("SPC waits in the driver (pc $%04X)", pc))
    request(APU_PING, 0, 0, 0)
  elseif frames == 44 then
    check(state("spc.outputReg[1]") == EXPECTED.version and rd(SYM.request) == 0, "ping answers with the driver version")
    request(APU_TONE, 0x00, 0x10, 0)              -- pitch $1000, sample 0
  elseif frames > 46 and frames <= 60 then
    local out = emu.read(0x09, dsp)
    if out >= 0x80 then out = out - 0x100 end
    if out < outMin then outMin = out end
    if out > outMax then outMax = out end
  elseif frames == 61 then
    check(emu.read(0x00, dsp) == 0x7F and emu.read(0x01, dsp) == 0x7F and emu.read(0x03, dsp) == 0x10 and emu.read(0x04, dsp) == 0,
      "tone: volume, pitch $1000 and sample 0 on voice 0")
    check(state("spc.dsp.voices[0].envVolume") > 0x400, string.format("tone: envelope up (%d)", state("spc.dsp.voices[0].envVolume")))
    local brr = state("spc.dsp.voices[0].brrAddress")
    check(brr >= EXPECTED.sample and brr < EXPECTED.sampleEnd, string.format("tone: plays sample 0 (BRR at $%04X)", brr))
    check(outMin < -40 and outMax > 40, string.format("tone: the test tone swings (OUTX %d..%d)", outMin, outMax))
    request(APU_KEYOFF, 0, 0, 0)
  elseif frames == 100 then
    check(state("spc.dsp.voices[0].envVolume") == 0, "key off: the envelope released")
    check(rw(SYM.errors) == 0, "every command was answered")
    print(string.format("RESULT %s (%d failures)", failures == 0 and "OK" or "FAILED", failures))
    emu.stop(failures == 0 and 0 or 1)
  end
end, emu.eventType.endFrame)
