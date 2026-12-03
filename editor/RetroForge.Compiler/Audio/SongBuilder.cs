// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;
using static System.FormattableString;

namespace RetroForge.Compiler.Audio;

/// <summary>A song of the project after the build.</summary>
public sealed record BuiltSong(string Key, Song Song, CompiledSong Compiled, long Ticks, double Seconds)
{
    public string File => $"{ProjectFolder.SongFolder}/{Key}{ProjectFolder.SongExtension}";

    /// <summary>"m:ss" of one pass (intro and one round of the loop).</summary>
    public string Duration => Invariant($"{(int)Seconds / 60}:{(int)Seconds % 60:D2}");
}

/// <summary>A sound effect of the project after the build; its number is its position (key order).</summary>
public sealed record BuiltEffect(string Key, Song Song, CompiledSong Compiled)
{
    public string File => $"{ProjectFolder.SoundEffectFolder}/{Key}{ProjectFolder.SongExtension}";
}

/// <summary>Reads and compiles every song and sound effect of a project.</summary>
public static class SongBuilder
{
    /// <summary>The driver finds an effect through a byte offset of 1 + 2 · number.</summary>
    public const int MaxEffects = 127;

    public static IReadOnlyList<BuiltEffect> CompileEffects(ProjectFolder folder, ICollection<string> errors)
    {
        var instruments = folder.Audio.Instruments.Select(i => i.Name).ToList();
        if (folder.SoundEffects.Count > MaxEffects)
        {
            errors.Add(Invariant($"{folder.SoundEffects.Count} sound effects: at most {MaxEffects} are possible."));
            return [];
        }
        var effects = new List<BuiltEffect>();
        foreach (var (key, text) in folder.SoundEffects)
        {
            var file = $"{ProjectFolder.SoundEffectFolder}/{key}{ProjectFolder.SongExtension}";
            var result = MmlParser.Parse(text, file, instruments, effect: true);
            foreach (var error in result.Errors)
            {
                errors.Add(error.ToString());
            }
            if (!result.Success || !Check(result.Song, file, instruments.Count, "sound effect", errors))
            {
                continue;
            }
            effects.Add(new BuiltEffect(key, result.Song, SequenceCompiler.CompileEffect(result.Song)));
        }
        return effects;
    }

    /// <summary>Problems the parser cannot see: no tracks, notes without instruments.</summary>
    private static bool Check(Song song, string file, int instrumentCount, string what, ICollection<string> errors)
    {
        var ok = true;
        if (instrumentCount == 0 && song.Tracks.SelectMany(t => t.Commands).OfType<NoteCommand>().FirstOrDefault() is { } note)
        {
            ok = false;
            errors.Add(new MmlError(file, note.Line, note.Column, $"the {what} plays notes, but the project has no instruments yet.").ToString());
        }
        if (song.Tracks.Count == 0)
        {
            ok = false;
            errors.Add(new MmlError(file, 1, 1, $"the {what} has no tracks ({(what == "song" ? "#1 to #6" : "#1 or #2")}).").ToString());
        }
        return ok;
    }

    public static IReadOnlyList<BuiltSong> Compile(ProjectFolder folder, ICollection<string> errors)
    {
        var instruments = folder.Audio.Instruments.Select(i => i.Name).ToList();
        var songs = new List<BuiltSong>();
        foreach (var (key, text) in folder.Songs)
        {
            var file = $"{ProjectFolder.SongFolder}/{key}{ProjectFolder.SongExtension}";
            var result = MmlParser.Parse(text, file, instruments);
            foreach (var error in result.Errors)
            {
                errors.Add(error.ToString());
            }
            var song = result.Song;
            var ok = result.Success;
            if (song.Echo.Delay > folder.Audio.EchoDelay)
            {
                ok = false;
                errors.Add(new MmlError(file, song.Echo.Line, 1,
                    Invariant($"#echo delay={song.Echo.Delay} needs more echo memory than the project reserves (echo delay {folder.Audio.EchoDelay} in the audio settings).")).ToString());
            }
            ok &= Check(song, file, instruments.Count, "song", errors);
            if (!ok)
            {
                continue;
            }
            var (ticks, seconds) = SongPlayer.Length(song);
            songs.Add(new BuiltSong(key, song, SequenceCompiler.Compile(song), ticks, seconds));
        }
        return songs;
    }
}
