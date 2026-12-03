// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Audio;

/// <summary>What the mixer had to clip while rendering.</summary>
public sealed class MixStats
{
    /// <summary>Output samples (stereo pairs) in which any stage was clamped to 16 bits.</summary>
    public long ClippedSamples { get; internal set; }

    /// <summary>The first such sample, or -1.</summary>
    public long FirstClip { get; internal set; } = -1;

    /// <summary>Largest value before clamping, relative to full scale (1.0 = 32768).</summary>
    public double Peak { get; internal set; }
}

/// <summary>
/// The S-DSP as a sample-by-sample model (Book I, DSP section): eight voices with BRR decoding,
/// 4-point Gaussian interpolation, pitch modulation, noise, ADSR/GAIN envelopes, key on/off,
/// main and echo mixing with the 8-tap FIR filter, feedback and the echo buffer in ARAM. The
/// arithmetic (clamping, wrapping, rate counters, the Gaussian table) follows the hardware as
/// accurate emulators do; the internal 32-step pipeline is not modelled, so events may be a
/// sample earlier or later than on hardware.
/// </summary>
public sealed class SDsp
{
    public const int SampleRate = 32000;

    // global registers
    private const int MvolL = 0x0C, MvolR = 0x1C, EvolL = 0x2C, EvolR = 0x3C, Kon = 0x4C, Kof = 0x5C,
        Flg = 0x6C, Endx = 0x7C, Efb = 0x0D, Pmon = 0x2D, Non = 0x3D, Eon = 0x4D, Dir = 0x5D, Esa = 0x6D, Edl = 0x7D, Fir = 0x0F;

    private const int CounterRange = 2048 * 5 * 3;

    /// <summary>Samples between envelope / noise steps per rate (rate 0: never).</summary>
    private static readonly int[] RatePeriods =
    [
        0, 2048, 1536, 1280, 1024, 768, 640, 512, 384, 320, 256, 192, 160, 128, 96, 80,
        64, 48, 40, 32, 24, 20, 16, 12, 10, 8, 6, 5, 4, 3, 2, 1,
    ];

    private static readonly int[] RateOffsets =
    [
        1, 0, 1040, 536, 0, 1040, 536, 0, 1040, 536, 0, 1040, 536, 0, 1040, 536,
        0, 1040, 536, 0, 1040, 536, 0, 1040, 536, 0, 1040, 536, 0, 1040, 0, 0,
    ];

    /// <summary>The hardware's Gaussian interpolation table (512 entries, rising).</summary>
    public static readonly short[] Gauss =
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2,
        2, 2, 3, 3, 3, 3, 3, 4, 4, 4, 4, 4, 5, 5, 5, 5,
        6, 6, 6, 6, 7, 7, 7, 8, 8, 8, 9, 9, 9, 10, 10, 10,
        11, 11, 11, 12, 12, 13, 13, 14, 14, 15, 15, 15, 16, 16, 17, 17,
        18, 19, 19, 20, 20, 21, 21, 22, 23, 23, 24, 24, 25, 26, 27, 27,
        28, 29, 29, 30, 31, 32, 32, 33, 34, 35, 36, 36, 37, 38, 39, 40,
        41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55, 56,
        58, 59, 60, 61, 62, 64, 65, 66, 67, 69, 70, 71, 73, 74, 76, 77,
        78, 80, 81, 83, 84, 86, 87, 89, 90, 92, 94, 95, 97, 99, 100, 102,
        104, 106, 107, 109, 111, 113, 115, 117, 118, 120, 122, 124, 126, 128, 130, 132,
        134, 137, 139, 141, 143, 145, 147, 150, 152, 154, 156, 159, 161, 163, 166, 168,
        171, 173, 175, 178, 180, 183, 186, 188, 191, 193, 196, 199, 201, 204, 207, 210,
        212, 215, 218, 221, 224, 227, 230, 233, 236, 239, 242, 245, 248, 251, 254, 257,
        260, 263, 267, 270, 273, 276, 280, 283, 286, 290, 293, 297, 300, 304, 307, 311,
        314, 318, 321, 325, 328, 332, 336, 339, 343, 347, 351, 354, 358, 362, 366, 370,
        374, 378, 381, 385, 389, 393, 397, 401, 405, 410, 414, 418, 422, 426, 430, 434,
        439, 443, 447, 451, 456, 460, 464, 469, 473, 477, 482, 486, 491, 495, 499, 504,
        508, 513, 517, 522, 527, 531, 536, 540, 545, 550, 554, 559, 563, 568, 573, 577,
        582, 587, 592, 596, 601, 606, 611, 615, 620, 625, 630, 635, 640, 644, 649, 654,
        659, 664, 669, 674, 678, 683, 688, 693, 698, 703, 708, 713, 718, 723, 728, 732,
        737, 742, 747, 752, 757, 762, 767, 772, 777, 782, 787, 792, 797, 802, 806, 811,
        816, 821, 826, 831, 836, 841, 846, 851, 855, 860, 865, 870, 875, 880, 884, 889,
        894, 899, 904, 908, 913, 918, 923, 927, 932, 937, 941, 946, 951, 955, 960, 965,
        969, 974, 978, 983, 988, 992, 997, 1001, 1005, 1010, 1014, 1019, 1023, 1027, 1032, 1036,
        1040, 1045, 1049, 1053, 1057, 1061, 1066, 1070, 1074, 1078, 1082, 1086, 1090, 1094, 1098, 1102,
        1106, 1109, 1113, 1117, 1121, 1125, 1128, 1132, 1136, 1139, 1143, 1146, 1150, 1153, 1157, 1160,
        1164, 1167, 1170, 1174, 1177, 1180, 1183, 1186, 1190, 1193, 1196, 1199, 1202, 1205, 1207, 1210,
        1213, 1216, 1219, 1221, 1224, 1227, 1229, 1232, 1234, 1237, 1239, 1241, 1244, 1246, 1248, 1251,
        1253, 1255, 1257, 1259, 1261, 1263, 1265, 1267, 1269, 1270, 1272, 1274, 1275, 1277, 1279, 1280,
        1282, 1283, 1284, 1286, 1287, 1288, 1290, 1291, 1292, 1293, 1294, 1295, 1296, 1297, 1297, 1298,
        1299, 1300, 1300, 1301, 1302, 1302, 1303, 1303, 1303, 1304, 1304, 1304, 1304, 1304, 1305, 1305,    ];

    private enum EnvMode
    {
        Release,
        Attack,
        Decay,
        Sustain,
    }

    private sealed class Voice(int number)
    {
        public readonly int Number = number;
        public readonly int Bit = 1 << number;
        public readonly int Base = number << 4;
        public readonly short[] Samples = new short[16];   // ring of decoded BRR samples
        public long Decoded;                                // samples decoded since key-on
        public int BrrAddress;
        public int BrrOffset = 1;                           // next data byte of the block (1-8)
        public int P1, P2;                                  // BRR filter history
        public long Position;                               // since key-on, 12-bit fraction
        public int Env;
        public int HiddenEnv;
        public EnvMode Mode = EnvMode.Release;
        public int KonDelay;
    }

    private readonly Voice[] _voices = [.. Enumerable.Range(0, 8).Select(i => new Voice(i))];
    private readonly short[,] _echoHistory = new short[8, 2];
    private int _historyPos;
    private int _echoOffset;
    private int _echoLength;
    private int _counter;
    private int _noise = 0x4000;
    private bool _everyOther;
    private int _newKon;
    private long _sample;

    public SDsp(byte[] ram)
    {
        if (ram.Length != 0x10000)
        {
            throw new ArgumentException("ARAM must be 64 KB.", nameof(ram));
        }
        Ram = ram;
        Registers[Flg] = 0xE0;
    }

    /// <summary>The sound CPU's RAM: samples and the directory are read from it, echo is written to it.</summary>
    public byte[] Ram { get; }

    public byte[] Registers { get; } = new byte[128];

    public MixStats Stats { get; } = new();

    public void Write(int register, int value)
    {
        register &= 0x7F;
        Registers[register] = (byte)value;
        if (register == Kon)
        {
            _newKon = (byte)value;
        }
        else if (register == Endx)
        {
            Registers[Endx] = 0;                            // any write clears ENDX
        }
    }

    public byte Read(int register) => Registers[register & 0x7F];

    /// <summary>The 11-bit envelope of a voice (ENVX shows its upper 7 bits).</summary>
    public int Envelope(int voice) => _voices[voice].Env;

    /// <summary>
    /// The global rate counter (counts down from 30719 every sample). Comparisons with an
    /// emulator set it to the emulator's value, so envelope steps fall on the same samples.
    /// </summary>
    public int Counter
    {
        get => _counter;
        set => _counter = Math.Clamp(value, 0, CounterRange - 1);
    }

    /// <summary>One output sample (32 kHz): left and right.</summary>
    public (short Left, short Right) Step()
    {
        if (--_counter < 0)
        {
            _counter = CounterRange - 1;
        }
        _everyOther = !_everyOther;
        if (_everyOther)
        {
            KeyOnOff();
        }
        if (Tick(Registers[Flg] & 0x1F))
        {
            var feedback = (_noise << 13) ^ (_noise << 14);
            _noise = (feedback & 0x4000) ^ (_noise >> 1);
        }

        int mainL = 0, mainR = 0, echoL = 0, echoR = 0, previous = 0;
        var clipped = false;
        foreach (var v in _voices)
        {
            var output = VoiceOutput(v, previous);
            previous = output;
            Registers[v.Base + 8] = (byte)(v.Env >> 4);
            Registers[v.Base + 9] = (byte)(output >> 8);
            if (output == 0)
            {
                continue;
            }
            var left = (output * (sbyte)Registers[v.Base]) >> 7;
            var right = (output * (sbyte)Registers[v.Base + 1]) >> 7;
            mainL = Clamp(mainL + left, ref clipped);
            mainR = Clamp(mainR + right, ref clipped);
            if ((Registers[Eon] & v.Bit) != 0)
            {
                echoL = Clamp(echoL + left, ref clipped);
                echoR = Clamp(echoR + right, ref clipped);
            }
        }

        // echo: read the oldest buffer entry, filter, mix, feed back
        var address = (Registers[Esa] << 8) + _echoOffset;
        _historyPos = (_historyPos + 1) & 7;
        _echoHistory[_historyPos, 0] = (short)(ReadWord(address) >> 1);
        _echoHistory[_historyPos, 1] = (short)(ReadWord(address + 2) >> 1);
        var inL = FirFilter(0, ref clipped);
        var inR = FirFilter(1, ref clipped);
        var outL = Clamp((short)((mainL * (sbyte)Registers[MvolL]) >> 7) + (short)((inL * (sbyte)Registers[EvolL]) >> 7), ref clipped);
        var outR = Clamp((short)((mainR * (sbyte)Registers[MvolR]) >> 7) + (short)((inR * (sbyte)Registers[EvolR]) >> 7), ref clipped);
        if ((Registers[Flg] & 0x20) == 0)
        {
            WriteWord(address, Clamp(echoL + (short)((inL * (sbyte)Registers[Efb]) >> 7), ref clipped) & ~1);
            WriteWord(address + 2, Clamp(echoR + (short)((inR * (sbyte)Registers[Efb]) >> 7), ref clipped) & ~1);
        }
        if (_echoOffset == 0)
        {
            _echoLength = (Registers[Edl] & 0x0F) * 0x800;
        }
        _echoOffset += 4;
        if (_echoOffset >= _echoLength)
        {
            _echoOffset = 0;
        }

        if (clipped)
        {
            Stats.ClippedSamples++;
            if (Stats.FirstClip < 0)
            {
                Stats.FirstClip = _sample;
            }
        }
        _sample++;
        if ((Registers[Flg] & 0x40) != 0)
        {
            return (0, 0);                                  // mute
        }
        return ((short)outL, (short)outR);
    }

    private void KeyOnOff()
    {
        var kon = _newKon;
        _newKon = 0;
        var kof = Registers[Kof];
        var reset = (Registers[Flg] & 0x80) != 0;
        foreach (var v in _voices)
        {
            if ((kon & v.Bit) != 0)
            {
                var entry = (Registers[Dir] << 8) + Registers[v.Base + 4] * 4;
                v.BrrAddress = ReadWord(entry) & 0xFFFF;
                v.BrrOffset = 1;
                v.Decoded = 0;
                v.Position = 0;
                v.P1 = v.P2 = 0;
                v.KonDelay = 5;
                v.Mode = EnvMode.Attack;
                v.Env = 0;
                v.HiddenEnv = 0;
                Registers[Endx] &= (byte)~v.Bit;
            }
            if ((kof & v.Bit) != 0 || reset)
            {
                v.Mode = EnvMode.Release;
                if (reset)
                {
                    v.Env = 0;
                }
            }
        }
    }

    private int VoiceOutput(Voice v, int previous)
    {
        if (v.KonDelay > 0)
        {
            v.KonDelay--;
            return 0;
        }
        if (v.Mode == EnvMode.Release && v.Env == 0)
        {
            return 0;
        }
        var pitch = (Registers[v.Base + 2] | Registers[v.Base + 3] << 8) & 0x3FFF;
        if (v.Number > 0 && (Registers[Pmon] & v.Bit) != 0)
        {
            pitch += ((previous >> 5) * pitch) >> 10;
        }
        int value;
        if ((Registers[Non] & v.Bit) != 0)
        {
            value = (short)(_noise * 2);
        }
        else
        {
            var index = v.Position >> 12;
            while (v.Decoded < index + 4)
            {
                DecodeGroup(v);
            }
            value = Interpolate(v, index, (int)(v.Position >> 4) & 0xFF);
        }
        var output = ((value * v.Env) >> 11) & ~1;
        RunEnvelope(v);
        v.Position += Math.Clamp(pitch, 0, 0x7FFF);
        return output;
    }

    /// <summary>4-point Gaussian interpolation between the samples at index+1 and index+2.</summary>
    private static int Interpolate(Voice v, long index, int offset)
    {
        var s = v.Samples;
        int s0 = s[index & 15], s1 = s[(index + 1) & 15], s2 = s[(index + 2) & 15], s3 = s[(index + 3) & 15];
        var output = (Gauss[255 - offset] * s0) >> 11;
        output += (Gauss[511 - offset] * s1) >> 11;
        output += (Gauss[256 + offset] * s2) >> 11;
        output = (short)output;
        output += (Gauss[offset] * s3) >> 11;
        return Math.Clamp(output, short.MinValue, short.MaxValue) & ~1;
    }

    private void DecodeGroup(Voice v)
    {
        var header = Ram[v.BrrAddress];
        if (v.BrrOffset == 1 && (header & 3) == BrrSample.EndFlag)
        {
            v.Mode = EnvMode.Release;                       // end block without loop: the voice falls silent
            v.Env = 0;
        }
        int range = header >> 4, filter = (header >> 2) & 3;
        for (var i = 0; i < 4; i++)
        {
            var b = Ram[(v.BrrAddress + v.BrrOffset + i / 2) & 0xFFFF];
            var nibble = (i & 1) == 0 ? (sbyte)b >> 4 : (sbyte)(b << 4) >> 4;
            var sample = BrrDecoder.Step(nibble, range, filter, v.P1, v.P2);
            v.Samples[v.Decoded++ & 15] = (short)sample;
            v.P2 = v.P1;
            v.P1 = sample;
        }
        v.BrrOffset += 2;
        if (v.BrrOffset >= BrrSample.BlockSize)
        {
            v.BrrOffset = 1;
            if ((header & BrrSample.EndFlag) != 0)
            {
                Registers[Endx] |= (byte)v.Bit;
                var entry = (Registers[Dir] << 8) + Registers[v.Base + 4] * 4;
                v.BrrAddress = ReadWord(entry + 2) & 0xFFFF;
            }
            else
            {
                v.BrrAddress = (v.BrrAddress + BrrSample.BlockSize) & 0xFFFF;
            }
        }
    }

    private void RunEnvelope(Voice v)
    {
        var env = v.Env;
        if (v.Mode == EnvMode.Release)
        {
            v.Env = Math.Max(0, env - 8);
            return;
        }
        int adsr1 = Registers[v.Base + 5], rate, data;
        if ((adsr1 & 0x80) != 0)
        {
            data = Registers[v.Base + 6];
            if (v.Mode >= EnvMode.Decay)
            {
                env--;
                env -= env >> 8;
                rate = v.Mode == EnvMode.Decay ? ((adsr1 >> 3) & 0x0E) + 0x10 : data & 0x1F;
            }
            else
            {
                rate = (adsr1 & 0x0F) * 2 + 1;
                env += rate < 31 ? 0x20 : 0x400;
            }
        }
        else
        {
            data = Registers[v.Base + 7];
            var mode = data >> 5;
            if (mode < 4)
            {
                env = data * 0x10;
                rate = 31;
            }
            else
            {
                rate = data & 0x1F;
                if (mode == 4)
                {
                    env -= 0x20;
                }
                else if (mode < 6)
                {
                    env--;
                    env -= env >> 8;
                }
                else
                {
                    env += 0x20;
                    if (mode > 6 && (uint)v.HiddenEnv >= 0x600)
                    {
                        env += 0x8 - 0x20;
                    }
                }
            }
        }
        if ((env >> 8) == (data >> 5) && v.Mode == EnvMode.Decay)
        {
            v.Mode = EnvMode.Sustain;
        }
        v.HiddenEnv = env;
        if ((uint)env > 0x7FF)
        {
            env = env < 0 ? 0 : 0x7FF;
            if (v.Mode == EnvMode.Attack)
            {
                v.Mode = EnvMode.Decay;
            }
        }
        if (Tick(rate))
        {
            v.Env = env;
        }
    }

    /// <summary>True when an event with this rate (envelope, noise) happens in this sample.</summary>
    private bool Tick(int rate) => rate != 0 && (_counter + RateOffsets[rate]) % RatePeriods[rate] == 0;

    /// <summary>The 8-tap FIR over the echo history (tap 7 = newest), with the hardware's 16-bit wrap.</summary>
    private int FirFilter(int channel, ref bool clipped)
    {
        var sum = 0;
        for (var k = 0; k < 7; k++)
        {
            sum += (_echoHistory[(_historyPos + 1 + k) & 7, channel] * (sbyte)Registers[Fir + k * 0x10]) >> 6;
        }
        sum = (short)sum;
        sum += (short)((_echoHistory[_historyPos, channel] * (sbyte)Registers[Fir + 0x70]) >> 6);
        return Clamp(sum, ref clipped) & ~1;
    }

    private int Clamp(int value, ref bool clipped)
    {
        var magnitude = Math.Abs(value) / 32768.0;
        if (magnitude > Stats.Peak)
        {
            Stats.Peak = magnitude;
        }
        if (value is > short.MaxValue or < short.MinValue)
        {
            clipped = true;
            return Math.Clamp(value, short.MinValue, short.MaxValue);
        }
        return value;
    }

    private int ReadWord(int address) => (short)(Ram[address & 0xFFFF] | Ram[(address + 1) & 0xFFFF] << 8);

    private void WriteWord(int address, int value)
    {
        Ram[address & 0xFFFF] = (byte)value;
        Ram[(address + 1) & 0xFFFF] = (byte)(value >> 8);
    }
}
