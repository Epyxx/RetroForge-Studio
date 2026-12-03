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

/// <summary>Reads and compiles every song of a project.</summary>
public static class SongBuilder
{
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
            if (instruments.Count == 0 && song.Tracks.SelectMany(t => t.Commands).OfType<NoteCommand>().FirstOrDefault() is { } note)
            {
                ok = false;
                errors.Add(new MmlError(file, note.Line, note.Column, "the song plays notes, but the project has no instruments yet.").ToString());
            }
            if (song.Tracks.Count == 0)
            {
                ok = false;
                errors.Add(new MmlError(file, 1, 1, "the song has no tracks (#1 to #6).").ToString());
            }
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
