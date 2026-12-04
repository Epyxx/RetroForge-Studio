// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Audio;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

/// <summary>The audio editor's logic: names and uses of songs and sound effects, curves, reports and previews.</summary>
public sealed class AudioEditorTests
{
    private static ProjectFolder ProjectWithUses()
    {
        var folder = new ProjectFolder(Path.Combine(TestPaths.NewWorkDirectory("audio-uses"), "P.rfproj"), new RfProject());
        folder.Songs["meadow"] = "#1 c";
        folder.Songs["cave"] = "#1 d";
        folder.SoundEffects["blip"] = "#1 c16";
        folder.SoundEffects["door"] = "#1 c8";
        var field = new GameMap("Field", "t", 16, 16) { Music = new MapMusic { Mode = MapMusicMode.Play, Song = "meadow" } };
        var house = new GameMap("House", "t", 16, 16) { Music = new MapMusic { Mode = MapMusicMode.Keep, Song = "meadow" } };
        field.Events.Add(new MapEvent
        {
            Pages =
            [
                new EventPage
                {
                    Commands =
                    [
                        new PlayMusic { Song = "meadow" },
                        new IfCommand
                        {
                            Condition = new SwitchCondition { Id = 1 },
                            Then = [new PlaySound { Sound = "blip" }],
                            Else = [new LoopCommand { Body = [new PlayMusic { Song = "cave" }, new PlaySound { Sound = "door" }] }],
                        },
                        new ShowChoices
                        {
                            Options = [new ChoiceOption { Text = "Yes", Commands = [new PlaySound { Sound = "blip" }, new PlayMusic { Song = "meadow" }] }],
                        },
                    ],
                },
            ],
        });
        folder.Maps["map001"] = field;
        folder.Maps["map002"] = house;
        folder.Audio.SystemSounds = new SystemSounds { Cursor = "blip", Confirm = "door", Cancel = "blip" };
        return folder;
    }

    [Fact]
    public void New_keys_take_the_first_free_number()
    {
        Assert.Equal("song001", AudioEditing.NewKey([], "song"));
        Assert.Equal("song002", AudioEditing.NewKey(["song001", "song003"], "song"));
        Assert.Equal("sound001", AudioEditing.NewKey(["song001"], "sound"));
    }

    [Fact]
    public void Uses_count_playing_maps_nested_commands_and_system_sounds()
    {
        var folder = ProjectWithUses();

        Assert.Equal(9, AudioEditing.Commands(folder).Count());           // including the nested ones
        Assert.Equal(3, AudioEditing.SongUses(folder, "meadow"));      // the map that keeps its music does not count
        Assert.Equal(1, AudioEditing.SongUses(folder, "cave"));
        Assert.Equal(4, AudioEditing.EffectUses(folder, "blip"));      // two commands, cursor and cancel
        Assert.Equal(2, AudioEditing.EffectUses(folder, "door"));
        Assert.Equal(0, AudioEditing.EffectUses(folder, "none"));
    }

    [Fact]
    public void Renaming_a_song_follows_every_use()
    {
        var folder = ProjectWithUses();

        AudioEditing.RenameSong(folder, "meadow", "field");

        Assert.Equal(["cave", "field"], folder.Songs.Keys);
        Assert.Equal("#1 c", folder.Songs["field"]);
        Assert.Equal("field", folder.Maps["map001"].Music.Song);
        Assert.Equal("field", folder.Maps["map002"].Music.Song);
        Assert.Equal(["field", "cave", "field"], AudioEditing.Commands(folder).OfType<PlayMusic>().Select(c => c.Song));
        Assert.Equal(3, AudioEditing.SongUses(folder, "field"));
        Assert.Equal(0, AudioEditing.SongUses(folder, "meadow"));
    }

    [Fact]
    public void Renaming_an_effect_follows_commands_and_system_sounds()
    {
        var folder = ProjectWithUses();

        AudioEditing.RenameEffect(folder, "blip", "click");

        Assert.Equal(["click", "door"], folder.SoundEffects.Keys);
        Assert.Equal(["click", "door", "click"], AudioEditing.Commands(folder).OfType<PlaySound>().Select(c => c.Sound));
        Assert.Equal(("click", "door", "click"), (folder.Audio.SystemSounds.Cursor, folder.Audio.SystemSounds.Confirm, folder.Audio.SystemSounds.Cancel));
    }

    [Fact]
    public void Renaming_to_a_taken_or_missing_name_changes_nothing()
    {
        var folder = ProjectWithUses();

        Assert.Throws<InvalidOperationException>(() => AudioEditing.RenameSong(folder, "meadow", "cave"));
        Assert.Throws<KeyNotFoundException>(() => AudioEditing.RenameEffect(folder, "missing", "other"));

        Assert.Equal(["cave", "meadow"], folder.Songs.Keys);
        Assert.Equal(("#1 d", "#1 c"), (folder.Songs["cave"], folder.Songs["meadow"]));
        Assert.Equal(3, AudioEditing.SongUses(folder, "meadow"));
        AudioEditing.RenameSong(folder, "cave", "cave");
        Assert.Equal(["cave", "meadow"], folder.Songs.Keys);
    }

    // --- envelope curve ---

    private static double LevelAt(IReadOnlyList<(double Seconds, double Level)> curve, double seconds) =>
        curve.Last(p => p.Seconds <= seconds).Level;

    [Fact]
    public void The_envelope_curve_follows_attack_decay_sustain_and_release()
    {
        var full = AudioPreview.EnvelopeCurve(new Envelope { Attack = 15, Decay = 7, SustainLevel = 7, SustainRate = 0 });

        Assert.Equal(251, full.Count);
        Assert.Equal(0, full[0].Level);
        Assert.Equal(2.5, full[^1].Seconds, 2);
        Assert.True(LevelAt(full, 0.011) > 0.95, "attack 15 is immediate");
        Assert.True(LevelAt(full, 1.49) > 0.95, "sustain level 7 and rate 0 hold the top");
        Assert.Equal(0, LevelAt(full, 1.52));                            // release: 8 ms to silence

        var decayed = AudioPreview.EnvelopeCurve(new Envelope { Attack = 15, Decay = 7, SustainLevel = 3, SustainRate = 0 });
        Assert.InRange(LevelAt(decayed, 0.5), 0.48, 0.52);               // sustain level 3: 4/8
        Assert.InRange(LevelAt(decayed, 1.49), 0.48, 0.52);
    }

    [Fact]
    public void The_envelope_curve_shows_slow_attacks_and_direct_gain()
    {
        var slow = AudioPreview.EnvelopeCurve(new Envelope { Attack = 2, Decay = 7, SustainLevel = 7 });
        Assert.InRange(LevelAt(slow, 0.5), 0.3, 0.8);                    // attack 2: about 1.5 s to the top
        Assert.True(LevelAt(slow, 0.5) < LevelAt(slow, 1.2));

        var gain = AudioPreview.EnvelopeCurve(new Envelope { Mode = EnvelopeMode.Gain, GainMode = GainMode.Direct, GainValue = 64 });
        Assert.InRange(LevelAt(gain, 0.2), 0.49, 0.51);                  // 64 × 16 of 2047
        Assert.InRange(LevelAt(gain, 1.4), 0.49, 0.51);
        Assert.Equal(0, LevelAt(gain, 1.6));
    }

    // --- conversion and report ---

    [Fact]
    public void Instruments_convert_with_a_report_or_explain_why_not()
    {
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory("audio-preview-convert"));

        var (tone, error) = AudioPreview.Convert(folder, folder.Audio.Instruments[0]);
        Assert.Null(error);
        Assert.NotNull(tone);
        var report = AudioPreview.Report(tone);
        Assert.Contains("BRR blocks) at 32000 Hz", report, StringComparison.Ordinal);
        Assert.Contains("Signal-to-noise", report, StringComparison.Ordinal);
        Assert.Contains("Loop 800..1280 (480 samples)", report, StringComparison.Ordinal);
        Assert.Contains("Filters 0/1/2/3: ", report, StringComparison.Ordinal);

        var bell = AudioPreview.Report(AudioPreview.Convert(folder, folder.Audio.Instruments[2]).Sample!);
        Assert.Contains("No loop (plays once)", bell, StringComparison.Ordinal);

        var missing = AudioPreview.Convert(folder, new Instrument { Name = "Gone", Sample = "assets/audio/gone.wav" });
        Assert.Null(missing.Sample);
        Assert.False(string.IsNullOrEmpty(missing.Error));

        var loud = AudioPreview.Convert(folder, new Instrument { Name = "Loud", Sample = "assets/audio/tone.wav", Volume = 200 });
        Assert.Null(loud.Sample);
        Assert.Contains("volume 200", loud.Error, StringComparison.Ordinal);
    }

    // --- previews ---

    private const string Song = """
        #tempo 140
        #1 @Tone v100 o4 l8 c e g > c < g e c4
        #2 @Bell p100 o5 l4 c g c2
        """;

    private static AudioBuildResult Build(ProjectFolder folder)
    {
        List<string> errors = [], warnings = [];
        var result = AudioBuild.Compile(folder, Path.Combine(TestPaths.Root, "engine", "spc", "driver.s"), errors, warnings);
        Assert.True(result.Audio is not null && errors.Count == 0, string.Join("\n", errors));
        return result;
    }

    private static List<string> Names(ProjectFolder folder) => [.. folder.Audio.Instruments.Select(i => i.Name)];

    [Fact]
    public void A_song_preview_sounds_exactly_like_the_built_song()
    {
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory("audio-preview-song"));
        folder.Songs["tune"] = Song;
        var audio = Build(folder).Audio!;

        List<string> errors = [];
        var preview = AudioPreview.RenderSong(audio, Song, Names(folder), errors, seconds: 2);
        var built = AudioRenderer.RenderSong(audio, 0, 2);

        Assert.Empty(errors);
        Assert.NotNull(preview);
        Assert.Equal(built.Left, preview.Left);
        Assert.Equal(built.Right, preview.Right);
        Assert.True(preview.PeakDb > -30, $"peak {preview.PeakDb:0.0} dB");
    }

    [Fact]
    public void A_preview_plays_text_that_is_not_built_yet()
    {
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory("audio-preview-unsaved"));
        var audio = Build(folder).Audio!;                                    // no songs: the song area is empty

        List<string> errors = [];
        var preview = AudioPreview.RenderSong(audio, Song, Names(folder), errors);

        Assert.Empty(errors);
        Assert.NotNull(preview);
        Assert.InRange(preview.Seconds, 2.5, 4);                             // the length plus a second for the release
        Assert.True(preview.PeakDb > -30);
    }

    [Fact]
    public void Previews_report_errors_instead_of_playing()
    {
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory("audio-preview-errors"));
        var audio = Build(folder).Audio!;

        List<string> errors = [];
        Assert.Null(AudioPreview.RenderSong(audio, "#1 @Flute c", Names(folder), errors));
        Assert.Contains(errors, e => e.Contains("Flute", StringComparison.Ordinal));

        errors.Clear();
        Assert.Null(AudioPreview.RenderSong(audio, "#tempo 120", Names(folder), errors));
        Assert.Equal(["Nothing to play: no tracks."], errors);

        errors.Clear();
        Assert.Null(AudioPreview.RenderEffect(audio, "#1 c5", Names(folder), errors));
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void Effect_and_note_previews_sound_and_end()
    {
        var folder = InstrumentTests.ProjectWithInstruments(TestPaths.NewWorkDirectory("audio-preview-effect"));
        folder.SoundEffects["blip"] = "#1 @Bell o5 l16 c g";
        var audio = Build(folder).Audio!;

        List<string> errors = [];
        var effect = AudioPreview.RenderEffect(audio, folder.SoundEffects["blip"], Names(folder), errors);
        Assert.Empty(errors);
        Assert.NotNull(effect);
        var built = AudioRenderer.RenderEffect(audio, 0, effect.Seconds);
        Assert.Equal(built.Left, effect.Left);
        Assert.True(effect.PeakDb > -40, $"peak {effect.PeakDb:0.0} dB");

        var note = AudioPreview.RenderNote(audio, instrument: 0, note: 69, seconds: 1)!;
        Assert.Equal(SDsp.SampleRate, note.Left.Length);
        Assert.True(note.PeakDb > -30, $"peak {note.PeakDb:0.0} dB");
        var tail = note.Left.AsSpan(note.Left.Length - 3200);                 // the note ends after 0.5 s
        Assert.True(Math.Abs(tail.ToArray().Select(s => (int)s).DefaultIfEmpty().Max()) < 64, "released at the end");
    }
}
