// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Threading;
using RetroForge.App.Services;
using RetroForge.Compiler.Audio;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.App.ViewModels;

public enum AudioPanel
{
    Settings,
    Instrument,
    Song,
    Effect,
}

/// <summary>One part of the ARAM bar: a region of the plan, its width in pixels and color.</summary>
public sealed record AramSegment(string Name, double Width, string Color, string Tip);

public sealed record SoundChoice(string? Key, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The "Audio" tab: instruments (WAV import, conversion, envelope, test note), songs and sound
/// effects (MML text with live errors, preview, MIDI import, WAV/SPC export), sound settings and
/// the ARAM map. Every change is one undo step (typing in a text merges into one step).
/// </summary>
public sealed class AudioViewModel : ViewModelBase, IDisposable
{
    public const double BarWidth = 640;
    public const double CurveWidth = 360;
    public const double CurveHeight = 90;

    private readonly ProjectFolder _folder;
    private readonly UndoStack _undo;
    private readonly Action<string> _log;
    private readonly Func<IEditorDialogs?> _dialogs;
    private readonly string? _driverSource;
    private readonly AudioPlayer _player = new();
    private readonly DispatcherTimer _analysis = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private AudioEdit? _lastEdit;
    private AudioPanel _panel = AudioPanel.Settings;
    private int _instrument = -1;
    private string? _song;
    private string? _effect;
    private bool _loading;
    private string _newName = string.Empty;
    private string _report = string.Empty;
    private string _aramInfo = string.Empty;
    private string _problems = string.Empty;
    private int _analysisRun;
    private int _fileRoot = Instrument.MiddleC;
    private int _fileRate = SampleConverter.MaxSampleRate;

    public AudioViewModel(ProjectFolder folder, UndoStack undo, Action<string> log, Func<IEditorDialogs?> dialogs, string? driverSource)
    {
        _folder = folder;
        _undo = undo;
        _log = log;
        _dialogs = dialogs;
        _driverSource = driverSource;
        _analysis.Tick += (_, _) =>
        {
            _analysis.Stop();
            _ = AnalyzeAsync();
        };
        AddInstrumentCommand = new RelayCommand(AddInstrumentAsync);
        RemoveInstrumentCommand = new RelayCommand(RemoveInstrument, () => Current is not null);
        ReplaceSampleCommand = new RelayCommand(ReplaceSampleAsync, () => Current is not null);
        PlayNoteCommand = new RelayCommand(PlayNoteAsync, () => Current is not null);
        AddSongCommand = new RelayCommand(AddSong);
        RemoveSongCommand = new RelayCommand(RemoveSong, () => _song is not null);
        ImportMidiCommand = new RelayCommand(ImportMidiAsync);
        AddEffectCommand = new RelayCommand(AddEffect);
        RemoveEffectCommand = new RelayCommand(RemoveEffect, () => _effect is not null);
        RenameCommand = new RelayCommand(Rename, () => _panel is AudioPanel.Song or AudioPanel.Effect);
        PlayCommand = new RelayCommand(PlayAsync, () => _panel is AudioPanel.Song or AudioPanel.Effect);
        StopCommand = new RelayCommand(() => _player.Stop());
        ExportWavCommand = new RelayCommand(ExportWavAsync, () => _panel is AudioPanel.Song or AudioPanel.Effect);
        ExportSpcCommand = new RelayCommand(ExportSpcAsync, () => _panel == AudioPanel.Song);
        SettingsCommand = new RelayCommand(() => Show(AudioPanel.Settings));
        Refresh();
    }

    // --- lists and selection ------------------------------------------------------------

    public ObservableCollection<string> Instruments { get; } = [];
    public ObservableCollection<string> Songs { get; } = [];
    public ObservableCollection<string> Effects { get; } = [];

    public int SelectedInstrument
    {
        get => _panel == AudioPanel.Instrument ? _instrument : -1;
        set
        {
            if (value >= 0 && value < _folder.Audio.Instruments.Count)
            {
                _instrument = value;
                Show(AudioPanel.Instrument);
            }
        }
    }

    public string? SelectedSong
    {
        get => _panel == AudioPanel.Song ? _song : null;
        set
        {
            if (value is not null && _folder.Songs.ContainsKey(value))
            {
                _song = value;
                Show(AudioPanel.Song);
            }
        }
    }

    public string? SelectedEffect
    {
        get => _panel == AudioPanel.Effect ? _effect : null;
        set
        {
            if (value is not null && _folder.SoundEffects.ContainsKey(value))
            {
                _effect = value;
                Show(AudioPanel.Effect);
            }
        }
    }

    public bool IsSettings => _panel == AudioPanel.Settings;
    public bool IsInstrument => _panel == AudioPanel.Instrument && Current is not null;
    public bool IsSong => _panel == AudioPanel.Song && _song is not null;
    public bool IsEffect => _panel == AudioPanel.Effect && _effect is not null;
    public bool IsText => IsSong || IsEffect;

    public RelayCommand AddInstrumentCommand { get; }
    public RelayCommand RemoveInstrumentCommand { get; }
    public RelayCommand ReplaceSampleCommand { get; }
    public RelayCommand PlayNoteCommand { get; }
    public RelayCommand AddSongCommand { get; }
    public RelayCommand RemoveSongCommand { get; }
    public RelayCommand ImportMidiCommand { get; }
    public RelayCommand AddEffectCommand { get; }
    public RelayCommand RemoveEffectCommand { get; }
    public RelayCommand RenameCommand { get; }
    public RelayCommand PlayCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand ExportWavCommand { get; }
    public RelayCommand ExportSpcCommand { get; }
    public RelayCommand SettingsCommand { get; }

    // --- settings -------------------------------------------------------------------------

    public decimal EchoDelay
    {
        get => _folder.Audio.EchoDelay;
        set => Change("echo memory", () => _folder.Audio.EchoDelay = (int)value);
    }

    public string EchoInfo => Invariant($"{_folder.Audio.EchoDelay * 16} ms, {_folder.Audio.EchoDelay * 2} KB of ARAM");

    public IReadOnlyList<SoundChoice> SoundChoices =>
        [new(null, "(none)"), .. _folder.SoundEffects.Keys.Select(k => new SoundChoice(k, k))];

    public SoundChoice? CursorSound
    {
        get => Choice(_folder.Audio.SystemSounds.Cursor);
        set => SetSound("cursor sound", value, s => s.Cursor = value!.Key);
    }

    public SoundChoice? ConfirmSound
    {
        get => Choice(_folder.Audio.SystemSounds.Confirm);
        set => SetSound("confirm sound", value, s => s.Confirm = value!.Key);
    }

    public SoundChoice? CancelSound
    {
        get => Choice(_folder.Audio.SystemSounds.Cancel);
        set => SetSound("cancel sound", value, s => s.Cancel = value!.Key);
    }

    private SoundChoice? Choice(string? key) => SoundChoices.FirstOrDefault(c => c.Key == key);

    /// <summary>A combo box clears its selection (null) while its list is replaced; "(none)" is a choice of its own.</summary>
    private void SetSound(string description, SoundChoice? value, Action<SystemSounds> set)
    {
        if (value is not null)
        {
            Change(description, () => set(_folder.Audio.SystemSounds));
        }
    }

    // --- instrument -----------------------------------------------------------------------

    private Instrument? Current => _instrument >= 0 && _instrument < _folder.Audio.Instruments.Count ? _folder.Audio.Instruments[_instrument] : null;

    private void Edit(string what, Action<Instrument> change, bool sound = true)
    {
        if (Current is { } instrument)
        {
            Change($"{what} of {instrument.Name}", () => change(instrument));
            if (sound)
            {
                UpdateInstrumentViews();
            }
        }
    }

    public string InstrumentName
    {
        get => Current?.Name ?? string.Empty;
        set => Edit("name", i => i.Name = value, sound: false);
    }

    public string SamplePath => Current?.Sample ?? string.Empty;

    public bool RootFromFile
    {
        get => Current?.RootNote is null;
        set => Edit("root note", i => i.RootNote = value ? null : _fileRoot);
    }

    /// <summary>The root note, or (from file) the note the WAV file names.</summary>
    public decimal RootNote
    {
        get => Current?.RootNote ?? _fileRoot;
        set
        {
            if (Current?.RootNote is not null)                           // the box is disabled while taken from the file
            {
                Edit("root note", i => i.RootNote = (int)value);
            }
        }
    }

    public decimal FineTune
    {
        get => Current?.FineTune ?? 0;
        set => Edit("fine tuning", i => i.FineTune = (int)value);
    }

    public decimal Volume
    {
        get => Current?.Volume ?? 127;
        set => Edit("volume", i => i.Volume = (int)value, sound: false);
    }

    public IReadOnlyList<Choice<EnvelopeMode>> EnvelopeModes { get; } = [new(EnvelopeMode.Adsr, "ADSR"), new(EnvelopeMode.Gain, "GAIN")];

    public IReadOnlyList<Choice<GainMode>> GainModes { get; } =
    [
        new(GainMode.Direct, "Direct level"), new(GainMode.LinearDecrease, "Linear decrease"),
        new(GainMode.ExponentialDecrease, "Exponential decrease"), new(GainMode.LinearIncrease, "Linear increase"),
        new(GainMode.BentIncrease, "Bent increase"),
    ];

    public IReadOnlyList<Choice<LoopMode>> LoopModes { get; } =
        [new(LoopMode.FromFile, "From the file"), new(LoopMode.None, "No loop"), new(LoopMode.Custom, "Custom")];

    private EnvelopeMode Mode => Current?.Envelope.Mode ?? EnvelopeMode.Adsr;

    public Choice<EnvelopeMode>? EnvelopeChoice
    {
        get => EnvelopeModes.FirstOrDefault(c => c.Value == Mode);
        set
        {
            if (value is not null)
            {
                Edit("envelope", i => i.Envelope.Mode = value.Value);
            }
        }
    }

    public bool IsAdsr => Mode == EnvelopeMode.Adsr;
    public bool IsGain => Mode == EnvelopeMode.Gain;

    public decimal Attack { get => Current?.Envelope.Attack ?? 15; set => Edit("attack", i => i.Envelope.Attack = (int)value); }
    public decimal Decay { get => Current?.Envelope.Decay ?? 7; set => Edit("decay", i => i.Envelope.Decay = (int)value); }
    public decimal SustainLevel { get => Current?.Envelope.SustainLevel ?? 7; set => Edit("sustain level", i => i.Envelope.SustainLevel = (int)value); }
    public decimal SustainRate { get => Current?.Envelope.SustainRate ?? 0; set => Edit("sustain rate", i => i.Envelope.SustainRate = (int)value); }

    private GainMode Gain => Current?.Envelope.GainMode ?? GainMode.Direct;

    public Choice<GainMode>? GainChoice
    {
        get => GainModes.FirstOrDefault(c => c.Value == Gain);
        set
        {
            if (value is not null)
            {
                Edit("GAIN mode", i => i.Envelope.GainMode = value.Value);
            }
        }
    }

    public decimal GainValue { get => Current?.Envelope.GainValue ?? 127; set => Edit("GAIN value", i => i.Envelope.GainValue = (int)value); }
    public decimal GainMax => Gain == GainMode.Direct ? 127 : 31;

    public bool AutoRate
    {
        get => Current?.Conversion.SampleRate is null;
        set => Edit("sample rate", i => i.Conversion.SampleRate = value ? null : _fileRate);
    }

    /// <summary>The target rate, or (automatic) the rate the file is converted at.</summary>
    public decimal SampleRate
    {
        get => Current?.Conversion.SampleRate ?? _fileRate;
        set
        {
            if (Current?.Conversion.SampleRate is not null)              // the box is disabled while automatic
            {
                Edit("sample rate", i => i.Conversion.SampleRate = (int)value);
            }
        }
    }

    private LoopMode Loop => Current?.Conversion.Loop ?? LoopMode.FromFile;

    public Choice<LoopMode>? LoopChoice
    {
        get => LoopModes.FirstOrDefault(c => c.Value == Loop);
        set
        {
            if (value is not null)
            {
                Edit("loop", i => i.Conversion.Loop = value.Value);
            }
        }
    }

    public bool IsCustomLoop => Loop == LoopMode.Custom;
    public decimal LoopStart { get => Current?.Conversion.LoopStart ?? 0; set => Edit("loop start", i => i.Conversion.LoopStart = (int)value); }
    public decimal LoopEnd { get => Current?.Conversion.LoopEnd ?? 0; set => Edit("loop end", i => i.Conversion.LoopEnd = (int)value); }
    public bool Snap { get => Current?.Conversion.SnapToZeroCrossings ?? true; set => Edit("zero crossings", i => i.Conversion.SnapToZeroCrossings = value); }
    public decimal FadeIn { get => (decimal)(Current?.Conversion.FadeInMs ?? 0); set => Edit("fade in", i => i.Conversion.FadeInMs = (double)value); }
    public decimal FadeOut { get => (decimal)(Current?.Conversion.FadeOutMs ?? 0); set => Edit("fade out", i => i.Conversion.FadeOutMs = (double)value); }
    public decimal GainDb { get => (decimal)(Current?.Conversion.GainDb ?? 0); set => Edit("gain", i => i.Conversion.GainDb = (double)value); }
    public bool Normalize { get => Current?.Conversion.Normalize ?? false; set => Edit("normalize", i => i.Conversion.Normalize = value); }

    public decimal TestNote { get; set; } = 60;

    /// <summary>The encoder report of the selected instrument (or the conversion error).</summary>
    public string EncoderReport
    {
        get => _report;
        private set => SetField(ref _report, value);
    }

    /// <summary>The envelope over 2.5 s with key-off after 1.5 s, in pixels.</summary>
    public IList<Point> EnvelopePoints { get; private set; } = [];

    // --- songs and effects ------------------------------------------------------------------

    private SortedDictionary<string, string>? Texts => _panel switch
    {
        AudioPanel.Song => _folder.Songs,
        AudioPanel.Effect => _folder.SoundEffects,
        _ => null,
    };

    private string? Key => _panel switch
    {
        AudioPanel.Song => _song,
        AudioPanel.Effect => _effect,
        _ => null,
    };

    public string Text
    {
        get => Key is { } key && Texts!.TryGetValue(key, out var text) ? text : string.Empty;
        set
        {
            if (Key is { } key && Texts is { } texts && texts.GetValueOrDefault(key) != value)
            {
                Change($"edit {(IsSong ? "song" : "sound effect")} {key}", () => texts[key] = value);
                Validate();
            }
        }
    }

    public string NewName
    {
        get => _newName;
        set => SetField(ref _newName, value);
    }

    public ObservableCollection<string> TextErrors { get; } = [];

    public string TextInfo { get; private set; } = string.Empty;

    // --- ARAM ------------------------------------------------------------------------------

    public ObservableCollection<AramSegment> AramSegments { get; } = [];

    public string AramInfo
    {
        get => _aramInfo;
        private set => SetField(ref _aramInfo, value);
    }

    /// <summary>Errors of the last background build of the sound data.</summary>
    public string Problems
    {
        get => _problems;
        private set
        {
            if (SetField(ref _problems, value))
            {
                OnPropertyChanged(nameof(HasProblems));
            }
        }
    }

    public bool HasProblems => Problems.Length > 0;

    // --- refresh ----------------------------------------------------------------------------

    /// <summary>Reloads lists and fields from the project (after undo/redo or loading).</summary>
    public void Refresh()
    {
        _loading = true;
        Replace(Instruments, _folder.Audio.Instruments.Select((i, n) => Invariant($"{n}: {i.Name}")));
        Replace(Songs, _folder.Songs.Keys);
        Replace(Effects, _folder.SoundEffects.Keys);
        if (_instrument >= _folder.Audio.Instruments.Count)
        {
            _instrument = _folder.Audio.Instruments.Count - 1;
        }
        if (_song is not null && !_folder.Songs.ContainsKey(_song))
        {
            _song = null;
        }
        if (_effect is not null && !_folder.SoundEffects.ContainsKey(_effect))
        {
            _effect = null;
        }
        RaiseAll();
        _loading = false;
        UpdateInstrumentViews();
        Validate();
        _analysis.Stop();
        _analysis.Start();
    }

    private static void Replace(ObservableCollection<string> target, IEnumerable<string> items)
    {
        var list = items.ToList();
        if (!target.SequenceEqual(list))
        {
            target.Clear();
            foreach (var item in list)
            {
                target.Add(item);
            }
        }
    }

    private void Show(AudioPanel panel)
    {
        _panel = panel;
        NewName = Key ?? string.Empty;
        _loading = true;
        RaiseAll();
        _loading = false;
        UpdateInstrumentViews();
        Validate();
    }

    private void RaiseAll()
    {
        foreach (var name in new[]
                 {
                     nameof(SelectedInstrument), nameof(SelectedSong), nameof(SelectedEffect), nameof(IsSettings), nameof(IsInstrument),
                     nameof(IsSong), nameof(IsEffect), nameof(IsText), nameof(EchoDelay), nameof(EchoInfo), nameof(SoundChoices),
                     nameof(CursorSound), nameof(ConfirmSound), nameof(CancelSound), nameof(InstrumentName), nameof(SamplePath),
                     nameof(RootFromFile), nameof(RootNote), nameof(FineTune), nameof(Volume), nameof(EnvelopeChoice), nameof(IsAdsr),
                     nameof(IsGain), nameof(Attack), nameof(Decay), nameof(SustainLevel), nameof(SustainRate), nameof(GainChoice),
                     nameof(GainValue), nameof(GainMax), nameof(AutoRate), nameof(SampleRate), nameof(LoopChoice), nameof(IsCustomLoop),
                     nameof(LoopStart), nameof(LoopEnd), nameof(Snap), nameof(FadeIn), nameof(FadeOut), nameof(GainDb), nameof(Normalize),
                     nameof(Text),
                 })
        {
            OnPropertyChanged(name);
        }
        foreach (var command in new[] { RemoveInstrumentCommand, ReplaceSampleCommand, PlayNoteCommand, RemoveSongCommand, RemoveEffectCommand, RenameCommand, PlayCommand, ExportWavCommand, ExportSpcCommand })
        {
            command.RaiseCanExecuteChanged();
        }
    }

    /// <summary>The root note the WAV file names (or middle C) and the rate an automatic conversion keeps.</summary>
    private (int Root, int Rate) FileDefaults(Instrument instrument)
    {
        try
        {
            var wav = WavFile.Read(_folder.Resolve(instrument.Sample));
            return (wav.UnityNote ?? Instrument.MiddleC, Math.Min(wav.SampleRate, SampleConverter.MaxSampleRate));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return (Instrument.MiddleC, SampleConverter.MaxSampleRate);
        }
    }

    private void UpdateInstrumentViews()
    {
        OnPropertyChanged(nameof(IsAdsr));
        OnPropertyChanged(nameof(IsGain));
        OnPropertyChanged(nameof(GainMax));
        OnPropertyChanged(nameof(IsCustomLoop));
        if (Current is not { } instrument)
        {
            EnvelopePoints = [];
            EncoderReport = string.Empty;
            OnPropertyChanged(nameof(EnvelopePoints));
            return;
        }
        EnvelopePoints = [.. AudioPreview.EnvelopeCurve(instrument.Envelope).Select(p => new Point(p.Seconds / 2.5 * CurveWidth, CurveHeight * (1 - p.Level)))];
        OnPropertyChanged(nameof(EnvelopePoints));
        var copy = ProjectJson.Clone(instrument);
        var run = ++_analysisRun;
        _ = Task.Run(() => (Converted: AudioPreview.Convert(_folder, copy), File: FileDefaults(copy))).ContinueWith(t =>
        {
            if (run == _analysisRun)
            {
                var ((sample, error), (root, rate)) = t.Result;
                EncoderReport = sample is null ? $"Cannot convert: {error}" : AudioPreview.Report(sample);
                (_fileRoot, _fileRate) = (root, rate);
                OnPropertyChanged(nameof(RootNote));
                OnPropertyChanged(nameof(SampleRate));
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Errors and length of the song or effect text (live, while typing).</summary>
    private void Validate()
    {
        TextErrors.Clear();
        TextInfo = string.Empty;
        if (Key is { } key && Texts!.TryGetValue(key, out var text))
        {
            var instruments = _folder.Audio.Instruments.Select(i => i.Name).ToList();
            var result = MmlParser.Parse(text, key, instruments, effect: _panel == AudioPanel.Effect);
            foreach (var error in result.Errors)
            {
                TextErrors.Add(Invariant($"Line {error.Line}, column {error.Column}: {error.Message}"));
            }
            if (result.Success && result.Song.Tracks.Count > 0)
            {
                var (ticks, seconds) = SongPlayer.Length(result.Song);
                var size = _panel == AudioPanel.Effect
                    ? SequenceCompiler.CompileEffect(result.Song).Size
                    : SequenceCompiler.Compile(result.Song).Size;
                TextInfo = Invariant($"{result.Song.Tracks.Count} track(s), {seconds:0.0} s ({ticks} ticks), {size} bytes");
            }
        }
        OnPropertyChanged(nameof(TextInfo));
    }

    // --- changes and undo -------------------------------------------------------------------

    private sealed record AudioState(string Audio, KeyValuePair<string, string>[] Songs, KeyValuePair<string, string>[] Effects)
    {
        public bool SameAs(AudioState other) =>
            Audio == other.Audio && Songs.SequenceEqual(other.Songs) && Effects.SequenceEqual(other.Effects);
    }

    private sealed class AudioEdit(string description, AudioState before, AudioState after, Action<AudioState> restore) : IEdit
    {
        public string Description => description;
        public AudioState After { get; set; } = after;
        public void Undo() => restore(before);
        public void Redo() => restore(After);
    }

    private AudioState Capture() => new(
        System.Text.Json.JsonSerializer.Serialize(_folder.Audio, ProjectJson.Options), [.. _folder.Songs], [.. _folder.SoundEffects]);

    private void Restore(AudioState state)
    {
        _folder.Audio = System.Text.Json.JsonSerializer.Deserialize<AudioData>(state.Audio, ProjectJson.Options) ?? new AudioData();
        _folder.Songs.Clear();
        foreach (var (key, text) in state.Songs)
        {
            _folder.Songs[key] = text;
        }
        _folder.SoundEffects.Clear();
        foreach (var (key, text) in state.Effects)
        {
            _folder.SoundEffects[key] = text;
        }
    }

    /// <summary>Applies a change as one undo step; the same change right after merges into it.</summary>
    private void Change(string description, Action change)
    {
        if (_loading)
        {
            return;
        }
        var before = Capture();
        change();
        var after = Capture();
        if (before.SameAs(after))
        {
            return;                                     // bindings that write back the same value
        }
        if (_undo.Top == _lastEdit && _lastEdit is not null && _lastEdit.Description == description && _undo.IsDirty)
        {
            _lastEdit.After = after;
        }
        else
        {
            _lastEdit = new AudioEdit(description, before, after, Restore);
            _undo.Push(_lastEdit);
        }
        OnPropertyChanged(nameof(EchoInfo));
        if (description.StartsWith("name of", StringComparison.Ordinal) && _instrument >= 0)
        {
            Instruments[_instrument] = Invariant($"{_instrument}: {_folder.Audio.Instruments[_instrument].Name}");
        }
        _analysis.Stop();
        _analysis.Start();
    }

    /// <summary>A change that adds or removes items: one undo step, then the lists are reloaded.</summary>
    private void Structural(string description, Action change)
    {
        _lastEdit = null;
        var before = Capture();
        change();
        _undo.Push(new AudioEdit(description, before, Capture(), Restore));
        Refresh();
    }

    // --- commands ---------------------------------------------------------------------------

    private async Task AddInstrumentAsync()
    {
        if (_dialogs()?.PickFileAsync("Import a sound for a new instrument", "WAV files", ["*.wav"]) is not { } pick || await pick is not { } path)
        {
            return;
        }
        try
        {
            WavFile.Read(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _log($"{Path.GetFileName(path)}: {ex.Message}");
            return;
        }
        var sample = _folder.ImportSound(path);
        Structural("add instrument", () => _folder.Audio.Instruments.Add(new Instrument { Name = Path.GetFileNameWithoutExtension(path), Sample = sample }));
        SelectedInstrument = _folder.Audio.Instruments.Count - 1;
        _log($"Instrument {_instrument}: {sample}");
    }

    private void RemoveInstrument()
    {
        if (Current is { } instrument)
        {
            Structural($"remove instrument {instrument.Name}", () => _folder.Audio.Instruments.RemoveAt(_instrument));
            _log($"Removed instrument {instrument.Name}. Songs that use instruments by number now refer to the next one; names stay valid.");
        }
    }

    private async Task ReplaceSampleAsync()
    {
        if (Current is null || _dialogs()?.PickFileAsync("Choose the instrument's sound", "WAV files", ["*.wav"]) is not { } pick || await pick is not { } path)
        {
            return;
        }
        var sample = _folder.ImportSound(path);
        Edit("sound", i => i.Sample = sample);
        OnPropertyChanged(nameof(SamplePath));
    }

    private void AddSong()
    {
        var key = AudioEditing.NewKey(_folder.Songs.Keys, "song");
        var instrument = _folder.Audio.Instruments.FirstOrDefault()?.Name;
        var start = instrument is null ? string.Empty : $"@{(instrument.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') && !char.IsAsciiDigit(instrument[0]) ? instrument : "0")} ";
        Structural($"add song {key}", () => _folder.Songs[key] = $"#title New song\n#tempo 120\n\n#1 {start}l8 o4 / c d e f g4 e4\n");
        SelectedSong = key;
    }

    private void RemoveSong()
    {
        if (_song is { } key)
        {
            var uses = AudioEditing.SongUses(_folder, key);
            Structural($"remove song {key}", () => _folder.Songs.Remove(key));
            if (uses > 0)
            {
                _log($"Song {key} is still used {uses} time(s) by maps or events; the build reports them.");
            }
        }
    }

    private void AddEffect()
    {
        var key = AudioEditing.NewKey(_folder.SoundEffects.Keys, "sound");
        Structural($"add sound effect {key}", () => _folder.SoundEffects[key] = "#priority 1\n#tempo 160\n\n#1 l16 o5 c e g\n");
        SelectedEffect = key;
    }

    private void RemoveEffect()
    {
        if (_effect is { } key)
        {
            var uses = AudioEditing.EffectUses(_folder, key);
            Structural($"remove sound effect {key}", () => _folder.SoundEffects.Remove(key));
            if (uses > 0)
            {
                _log($"Sound effect {key} is still used {uses} time(s) by events or system sounds; the build reports them.");
            }
        }
    }

    private void Rename()
    {
        if (Key is not { } key || Texts is not { } texts)
        {
            return;
        }
        var name = ProjectFolder.Slug(NewName);
        if (name == key)
        {
            return;
        }
        if (texts.ContainsKey(name))
        {
            _log($"'{name}' exists already.");
            return;
        }
        var song = _panel == AudioPanel.Song;
        var edit = new RenameEdit(_folder, key, name, song);
        _lastEdit = null;
        _undo.Do(edit);
        if (song)
        {
            _song = name;
        }
        else
        {
            _effect = name;
        }
        Refresh();
        _log($"Renamed {key} to {name} (maps, events and system sounds follow).");
    }

    private sealed class RenameEdit(ProjectFolder folder, string from, string to, bool song) : IEdit
    {
        public string Description => $"rename {from}";
        public void Redo() => Apply(from, to);
        public void Undo() => Apply(to, from);

        private void Apply(string a, string b)
        {
            if (song)
            {
                AudioEditing.RenameSong(folder, a, b);
            }
            else
            {
                AudioEditing.RenameEffect(folder, a, b);
            }
        }
    }

    private async Task ImportMidiAsync()
    {
        if (_dialogs()?.PickFileAsync("Import a MIDI file as a song", "MIDI files", ["*.mid", "*.midi"]) is not { } pick || await pick is not { } path)
        {
            return;
        }
        MidiImportResult result;
        try
        {
            result = MidiImporter.Import(await File.ReadAllBytesAsync(path),
                new MidiImportOptions { InstrumentNames = [.. _folder.Audio.Instruments.Select(i => i.Name)] });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _log($"{Path.GetFileName(path)}: {ex.Message}");
            return;
        }
        var key = ProjectFolder.Slug(Path.GetFileNameWithoutExtension(path));
        if (_folder.Songs.ContainsKey(key))
        {
            key = AudioEditing.NewKey(_folder.Songs.Keys, key + "_");
        }
        Structural($"import {Path.GetFileName(path)}", () => _folder.Songs[key] = result.Mml);
        SelectedSong = key;
        _log($"Imported {Path.GetFileName(path)} as song {key}:");
        foreach (var line in result.Report)
        {
            _log("  " + line);
        }
    }

    private async Task PlayNoteAsync()
    {
        if (await CompileAsync() is { } audio && _instrument >= 0)
        {
            var note = (int)TestNote;
            Play(await Task.Run(() => AudioPreview.RenderNote(audio, _instrument, note)), []);
        }
    }

    private async Task PlayAsync()
    {
        if (await RenderCurrentAsync() is var (rendered, errors))
        {
            Play(rendered, errors);
        }
    }

    private async Task<(RenderedAudio? Audio, List<string> Errors)?> RenderCurrentAsync()
    {
        if (await CompileAsync() is not { } audio || Key is null)
        {
            return null;
        }
        var text = Text;
        var instruments = _folder.Audio.Instruments.Select(i => i.Name).ToList();
        var effect = _panel == AudioPanel.Effect;
        var errors = new List<string>();
        var rendered = await Task.Run(() => effect
            ? AudioPreview.RenderEffect(audio, text, instruments, errors)
            : AudioPreview.RenderSong(audio, text, instruments, errors));
        return (rendered, errors);
    }

    private void Play(RenderedAudio? rendered, IReadOnlyList<string> errors)
    {
        foreach (var error in errors)
        {
            _log(error);
        }
        if (rendered is null)
        {
            return;
        }
        try
        {
            _player.Play(rendered);
            _log(Invariant($"Playing {rendered.Seconds:0.0} s (peak {rendered.PeakDb:0.0} dB{(rendered.Stats.ClippedSamples > 0 ? Invariant($", clips in {rendered.Stats.ClippedSamples} samples") : "")})."));
        }
        catch (InvalidOperationException ex)
        {
            _log(ex.Message);
        }
    }

    private async Task ExportWavAsync()
    {
        if (Key is not { } key || _dialogs()?.PickSaveFileAsync("Save as WAV", key + ".wav", "WAV files", ".wav") is not { } pick || await pick is not { } path)
        {
            return;
        }
        if (await RenderCurrentAsync() is var (rendered, errors))
        {
            errors.ForEach(_log);
            if (rendered is not null)
            {
                await File.WriteAllBytesAsync(path, rendered.ToWav());
                _log($"Wrote {path}");
            }
        }
    }

    private async Task ExportSpcAsync()
    {
        if (_song is not { } key || _dialogs()?.PickSaveFileAsync("Save as SPC", key + ".spc", "SPC files", ".spc") is not { } pick || await pick is not { } path)
        {
            return;
        }
        if (await BuildAsync() is not { Audio: { } audio } result)
        {
            return;
        }
        var number = result.Songs.ToList().FindIndex(s => s.Key == key);
        if (number < 0)
        {
            _log($"Song {key} has errors; fix them before the export.");
            return;
        }
        var song = result.Songs[number];
        await File.WriteAllBytesAsync(path, SpcFile.Write(audio, number, song.Song.Title ?? key, _folder.Project.Name, (int)Math.Ceiling(song.Seconds * 2)));
        _log($"Wrote {path}");
    }

    // --- background build: ARAM map, problems, previews --------------------------------------

    private ProjectFolder Snapshot()
    {
        var copy = new ProjectFolder(_folder.ProjectFile, _folder.Project) { Audio = ProjectJson.Clone(_folder.Audio) };
        foreach (var (key, text) in _folder.Songs)
        {
            copy.Songs[key] = text;
        }
        foreach (var (key, text) in _folder.SoundEffects)
        {
            copy.SoundEffects[key] = text;
        }
        return copy;
    }

    private async Task<AudioBuildResult?> BuildAsync()
    {
        if (_driverSource is null)
        {
            _log("The sound driver (engine/spc/driver.s) was not found.");
            return null;
        }
        var snapshot = Snapshot();
        var driver = _driverSource;
        List<string> errors = [], warnings = [];
        var result = await Task.Run(() => AudioBuild.Compile(snapshot, driver, errors, warnings));
        Problems = string.Join("\n", errors.Concat(warnings.Select(w => "warning: " + w)));
        return result;
    }

    private async Task<CompiledAudio?> CompileAsync()
    {
        var result = await BuildAsync();
        if (result?.Audio is null)
        {
            _log("The sound data has errors; see the problems in the Audio tab.");
        }
        return result?.Audio;
    }

    private async Task AnalyzeAsync()
    {
        if (await BuildAsync() is not { Audio: { } audio })
        {
            AramSegments.Clear();
            AramInfo = "No ARAM map: the sound data has errors.";
            return;
        }
        var plan = audio.Plan;
        AramSegments.Clear();
        foreach (var region in plan.Regions)
        {
            var color = region.Kind switch
            {
                AramRegionKind.System => "#5A5A66",
                AramRegionKind.Driver => "#7A5CC0",
                AramRegionKind.SampleDirectory or AramRegionKind.Instruments => "#C08A3E",
                AramRegionKind.Sample => "#3E8EC0",
                AramRegionKind.Songs => "#3EC07A",
                AramRegionKind.SoundEffects => "#C0C03E",
                AramRegionKind.Echo => "#C04E4E",
                AramRegionKind.IplRom => "#444450",
                _ => "#2A2A30",
            };
            AramSegments.Add(new AramSegment(region.Name, Math.Max(1, region.Size * BarWidth / AramPlan.Size), color,
                Invariant($"{region.Name}: ${region.Address:X4}-${region.End - 1:X4}, {region.Size} bytes")));
        }
        AramInfo = Invariant($"{plan.FreeBytes} bytes free · samples {plan.Bytes(AramRegionKind.Sample)} · largest song {plan.Bytes(AramRegionKind.Songs)} · sound effects {plan.Bytes(AramRegionKind.SoundEffects)} · echo {plan.Bytes(AramRegionKind.Echo)} bytes");
    }

    /// <summary>For the smoke test: adds a song, edits it, undoes both and checks the project is as before.</summary>
    public bool SelfTest()
    {
        var before = Capture();
        AddSong();
        var key = _song!;
        Text = Text + "c d e\n";
        Text = Text + "f g a\n";
        var merged = _undo.UndoDescription == $"edit song {key}";
        _undo.Undo();
        Refresh();
        _undo.Undo();
        Refresh();
        var after = Capture();
        return merged && before.SameAs(after) && !_folder.Songs.ContainsKey(key);
    }

    public void Dispose()
    {
        _analysis.Stop();
        _player.Dispose();
    }
}
