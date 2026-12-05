// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Audio;

/// <summary>
/// The sound driver's sequencer in C# (engine/spc/driver.s, version 5), driving an
/// <see cref="SDsp"/> with the same register writes: timer 0 every 2 ms (64 samples) with the
/// tempo counter, six music tracks and two effect tracks, key-offs before key-ons 2 Ts apart,
/// echo start after the echo wait (240 ms), music fades. It reads the song, the instrument
/// table and the effect table from the ARAM image, like the driver.
/// </summary>
public sealed class DriverSimulator
{
    private const int Tracks = 6;
    private const int SamplesPerTimerStep = SDsp.SampleRate / 500;

    private sealed class Track
    {
        public int Ptr;
        public int Wait;
        public int Off;
        public int Duration;
        public int Instrument;
        public int Volume;
        public int Pan;
        public int Gate;
        public bool Active;
        public bool Slur;
        public bool Legato;
        public int VolumeLeft;
        public int VolumeRight;
        public readonly Stack<(int Address, int Count)> Loops = new();
    }

    private readonly SDsp _dsp;
    private readonly byte[] _ram;
    private readonly AramPlan _plan;
    private readonly Track[] _tracks = [.. Enumerable.Range(0, 8).Select(_ => new Track())];
    private readonly int[] _effectPriority = new int[2];
    private readonly int[] _effectTempo = new int[2];
    private readonly int[] _effectCounter = new int[2];
    private readonly List<(long Sample, int Register, int Value)> _pending = [];
    private bool _playing;
    private int _tempo;
    private int _tempoCounter;
    private int _flg;
    private int _eon;
    private int _echoWait;
    private int _echoVolumeLeft;
    private int _echoVolumeRight;
    private bool _fading;
    private int _fade;
    private int _fadeSpeed;
    private int _kon;
    private int _kof;
    private long _sample;

    public DriverSimulator(SDsp dsp, AramPlan plan)
    {
        _dsp = dsp;
        _ram = dsp.Ram;
        _plan = plan;
        DspInit();
    }

    /// <summary>Ticks of the song played so far.</summary>
    public long Ticks { get; private set; }

    /// <summary>After every song tick: tick number, key-on and key-off masks (the driver's TickDone).</summary>
    public event Action<long, int, int>? TickDone;

    public bool Playing => _playing;

    /// <summary>Starts the song at the song address (APU_PLAY).</summary>
    public void Play() => Play(_plan.SongAddress);

    /// <summary>Starts a song placed at another address (previews of unsaved songs).</summary>
    public void Play(int song)
    {
        StopSong();
        if (_ram[song] != SequenceCompiler.FormatVersion)
        {
            return;
        }
        _tempo = Word(song + 1);
        EchoSetup(song);
        for (var t = 0; t < Tracks; t++)
        {
            var track = _tracks[t];
            track.Ptr = Word(song + 15 + t * 2);
            track.Active = track.Ptr != 0;
            track.Slur = track.Legato = false;
            Reset(track);
        }
        _tempoCounter = 0;
        Ticks = 0;
        _playing = true;
        Tick();
    }

    /// <summary>APU_STOP.</summary>
    public void Stop() => StopSong();

    /// <summary>APU_FADE with a speed from <see cref="DriverModel.FadeSpeed"/>.</summary>
    public void Fade(int speed)
    {
        if (!_playing)
        {
            return;
        }
        _fadeSpeed = speed;
        if (!_fading)
        {
            _fade = 0xFF00;
            _fading = true;
        }
    }

    /// <summary>APU_SFX: effect number in the effect table.</summary>
    public void PlayEffect(int number) => PlayEffect(number, _plan.SoundEffectAddress);

    /// <summary>An effect from an effect table at another address (previews of unsaved effects).</summary>
    public void PlayEffect(int number, int table)
    {
        if (number >= _ram[table])
        {
            return;
        }
        var effect = Word(table + 1 + number * 2);
        var priority = _ram[effect];
        bool Available(int x) => !_tracks[x].Active || priority >= _effectPriority[x - 6];
        if (Word(effect + 5) != 0)
        {
            if (Available(6) && Available(7))
            {
                StartEffect(6, effect, Word(effect + 3), priority);
                StartEffect(7, effect, Word(effect + 5), priority);
            }
            return;
        }
        int voice;
        if (!_tracks[6].Active)
        {
            voice = 6;
        }
        else if (!_tracks[7].Active)
        {
            voice = 7;
        }
        else
        {
            voice = _effectPriority[0] <= _effectPriority[1] ? 6 : 7;
            if (!Available(voice))
            {
                return;
            }
        }
        StartEffect(voice, effect, Word(effect + 3), priority);
    }

    /// <summary>One output sample: due register writes, the timer every 2 ms, then the DSP.</summary>
    public (short Left, short Right) Step()
    {
        for (var i = 0; i < _pending.Count; i++)
        {
            if (_pending[i].Sample <= _sample)
            {
                _dsp.Write(_pending[i].Register, _pending[i].Value);
                _pending.RemoveAt(i--);
            }
        }
        if (_sample % SamplesPerTimerStep == 0)
        {
            TimerStep();
        }
        _sample++;
        return _dsp.Step();
    }

    private void DspInit()
    {
        _dsp.Write(0x6C, 0xE0);
        _dsp.Write(0x5C, 0xFF);
        for (var r = 0; r < 0x80; r++)
        {
            if ((r & 0x0F) < 8)
            {
                _dsp.Write(r, 0);
            }
        }
        foreach (var (register, value) in new[] { (0x0C, 0x60), (0x1C, 0x60), (0x2C, 0), (0x3C, 0), (0x0D, 0), (0x4D, 0), (0x2D, 0), (0x3D, 0), (0x7D, 0) })
        {
            _dsp.Write(register, value);
        }
        for (var k = 0; k < 8; k++)
        {
            _dsp.Write(0x0F + k * 0x10, k == 0 ? 0x7F : 0);
        }
        _dsp.Write(0x5D, _plan.DirectoryAddress >> 8);
        _dsp.Write(0x6D, _plan.EchoAddress >> 8);
        _dsp.Write(0x5C, 0);
        _flg = 0x20;
        _dsp.Write(0x6C, _flg);
    }

    private void StopSong()
    {
        _playing = false;
        _fading = false;
        for (var t = 0; t < Tracks; t++)
        {
            _tracks[t].Active = false;
        }
        _dsp.Write(0x5C, 0x3F);
        Later(2, 0x5C, 0);
        _echoWait = 0;
        _flg |= 0x20;
        _dsp.Write(0x6C, _flg);
        _dsp.Write(0x2C, 0);
        _dsp.Write(0x3C, 0);
        _eon = 0;
        _dsp.Write(0x4D, 0);
    }

    private void EchoSetup(int song)
    {
        var delay = _ram[song + 3];
        _dsp.Write(0x7D, delay);
        _dsp.Write(0x6D, _plan.EchoAddress >> 8);
        _dsp.Write(0x0D, _ram[song + 4]);
        _echoVolumeLeft = _ram[song + 5];
        _echoVolumeRight = _ram[song + 6];
        for (var k = 0; k < 8; k++)
        {
            _dsp.Write(0x0F + k * 0x10, _ram[song + 7 + k]);
        }
        _echoWait = DriverModel.EchoWaitSteps(delay);
    }

    private void TimerStep()
    {
        if (_echoWait > 0 && --_echoWait == 0)
        {
            _flg &= 0xDF;                                   // echo writes on, echo volume last
            _dsp.Write(0x6C, _flg);
            _dsp.Write(0x2C, _echoVolumeLeft);
            _dsp.Write(0x3C, _echoVolumeRight);
        }
        var faded = false;
        if (_fading)
        {
            _fade -= _fadeSpeed;
            if (_fade < 0 || _fade >> 8 == 0)
            {
                StopSong();
                faded = true;
            }
            else
            {
                for (var t = 0; t < Tracks; t++)
                {
                    if (_tracks[t].Active)
                    {
                        _dsp.Write(t << 4, DriverModel.Faded(_tracks[t].VolumeLeft, _fade >> 8));
                        _dsp.Write((t << 4) + 1, DriverModel.Faded(_tracks[t].VolumeRight, _fade >> 8));
                    }
                }
            }
        }
        if (!faded && _playing)
        {
            _tempoCounter += _tempo;
            if (_tempoCounter > 0xFFFF)
            {
                _tempoCounter &= 0xFFFF;
                Tick();
            }
        }
        for (var x = 6; x < 8; x++)
        {
            if (_tracks[x].Active)
            {
                _effectCounter[x - 6] += _effectTempo[x - 6];
                if (_effectCounter[x - 6] > 0xFFFF)
                {
                    _effectCounter[x - 6] &= 0xFFFF;
                    _kon = _kof = 0;
                    TrackTick(x);
                    WriteKeys();
                }
            }
        }
    }

    private void Tick()
    {
        _kon = _kof = 0;
        for (var t = 0; t < Tracks; t++)
        {
            TrackTick(t);
        }
        WriteKeys();
        TickDone?.Invoke(Ticks, _kon, _kof);
        Ticks++;
    }

    private void WriteKeys()
    {
        var delay = 0;
        if (_kof != 0)
        {
            _dsp.Write(0x5C, _kof);
            Later(2, 0x5C, 0);
            delay = 2;
        }
        if (_kon != 0)
        {
            Later(delay + 1, 0x4C, _kon);
        }
    }

    private void Later(int samples, int register, int value) => _pending.Add((_sample + samples, register, value));

    private void StartEffect(int x, int effect, int address, int priority)
    {
        var track = _tracks[x];
        track.Ptr = address;
        track.Active = true;
        track.Slur = track.Legato = false;
        Reset(track);
        _effectPriority[x - 6] = priority;
        _effectTempo[x - 6] = Word(effect + 1);
        _effectCounter[x - 6] = 0;
        _kon = _kof = 0;
        TrackTick(x);
        WriteKeys();
    }

    private static void Reset(Track track)
    {
        track.Wait = 1;
        track.Duration = 48;
        track.Off = 0;
        track.Instrument = 0;
        track.Loops.Clear();
        track.Volume = DriverModel.DefaultVolume;
        track.Pan = DriverModel.DefaultPan;
        track.Gate = DriverModel.DefaultGate;
    }

    private void TrackTick(int x)
    {
        var t = _tracks[x];
        if (!t.Active)
        {
            return;
        }
        var bit = 1 << x;
        if (t.Off != 0 && --t.Off == 0)
        {
            _kof |= bit;
        }
        if (--t.Wait != 0)
        {
            return;
        }
        var rp = t.Ptr;
        while (true)
        {
            var b = _ram[rp++ & 0xFFFF];
            if (b == SequenceCompiler.End)
            {
                End(x);
                return;
            }
            if (b <= SequenceCompiler.MaxShortDuration)
            {
                t.Duration = b;
                continue;
            }
            if (b < SequenceCompiler.Rest)
            {
                Note(x, b - 0x74, ref rp);
                return;
            }
            switch (b)
            {
                case SequenceCompiler.Rest:
                    t.Slur = t.Legato = false;
                    t.Wait = t.Duration;
                    t.Ptr = rp;
                    return;
                case SequenceCompiler.LongDuration:
                    t.Duration = Word(rp);
                    rp += 2;
                    break;
                case SequenceCompiler.SetInstrument:
                    t.Instrument = _ram[rp++];
                    break;
                case SequenceCompiler.SetVolume:
                    t.Volume = _ram[rp++];
                    break;
                case SequenceCompiler.SetPan:
                    t.Pan = _ram[rp++];
                    break;
                case SequenceCompiler.SetGate:
                    t.Gate = _ram[rp++];
                    break;
                case SequenceCompiler.Slur:
                    t.Slur = true;
                    break;
                case SequenceCompiler.SetTempo:
                    if (x < Tracks)
                    {
                        _tempo = Word(rp);
                    }
                    else
                    {
                        _effectTempo[x - 6] = Word(rp);
                    }
                    rp += 2;
                    break;
                case SequenceCompiler.LoopStart:
                    var count = _ram[rp++];
                    if (t.Loops.Count >= 4)
                    {
                        End(x);
                        return;
                    }
                    t.Loops.Push((rp, count));
                    break;
                case SequenceCompiler.LoopEnd:
                {
                    var (address, left) = t.Loops.Pop();
                    if (left - 1 != 0)
                    {
                        t.Loops.Push((address, left - 1));
                        rp = address;
                    }
                    break;
                }
                case SequenceCompiler.LoopBreak:
                {
                    var target = Word(rp);
                    rp += 2;
                    if (t.Loops.Peek().Count == 1)
                    {
                        t.Loops.Pop();
                        rp = target;
                    }
                    break;
                }
                case SequenceCompiler.EchoOn:
                    _eon |= bit;
                    _dsp.Write(0x4D, _eon);
                    break;
                case SequenceCompiler.EchoOff:
                    _eon &= ~bit;
                    _dsp.Write(0x4D, _eon);
                    break;
                case SequenceCompiler.Jump:
                    rp = Word(rp);
                    break;
                default:
                    End(x);
                    return;
            }
        }
    }

    private void End(int x)
    {
        _tracks[x].Active = false;
        _kof |= 1 << x;
        if (x >= Tracks)
        {
            _effectPriority[x - 6] = 0;
        }
    }

    private void Note(int x, int key, ref int rp)
    {
        var t = _tracks[x];
        var entry = _plan.InstrumentAddress + t.Instrument * InstrumentCompiler.EntrySize;
        var voice = x << 4;
        var pitch = DriverModel.Pitch(key, (sbyte)_ram[entry + 4], _ram[entry + 5]);
        _dsp.Write(voice + 2, pitch);
        _dsp.Write(voice + 3, pitch >> 8);
        if (!t.Legato)
        {
            _dsp.Write(voice + 4, _ram[entry]);
            _dsp.Write(voice + 6, _ram[entry + 2]);              // ADSR2 and GAIN before ADSR1, like the driver
            _dsp.Write(voice + 7, _ram[entry + 3]);
            _dsp.Write(voice + 5, _ram[entry + 1]);
            var (left, right) = DriverModel.Volume(t.Volume, _ram[entry + 6], t.Pan);
            (t.VolumeLeft, t.VolumeRight) = (left, right);
            if (x < Tracks && _fading)
            {
                (left, right) = (DriverModel.Faded(left, _fade >> 8), DriverModel.Faded(right, _fade >> 8));
            }
            _dsp.Write(voice, left);
            _dsp.Write(voice + 1, right);
            _kon |= 1 << x;
        }
        if (t.Slur)
        {
            t.Legato = true;
            t.Slur = false;
            t.Off = 0;
        }
        else
        {
            t.Legato = false;
            t.Off = DriverModel.GateTicks(t.Duration, t.Gate);
        }
        t.Wait = t.Duration;
        t.Ptr = rp;
    }

    private int Word(int address) => _ram[address & 0xFFFF] | _ram[(address + 1) & 0xFFFF] << 8;
}
