// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Compiler.Audio;

/// <summary>The sound part of a project after compiling.</summary>
public sealed record AudioBuildResult(
    CompiledAudio? Audio, CompiledInstruments Instruments, IReadOnlyList<BuiltSong> Songs, IReadOnlyList<BuiltEffect> Effects);

/// <summary>
/// Compiles instruments, songs, sound effects and the driver into the uploads and the ARAM plan,
/// for the ROM build and for exports without a ROM.
/// </summary>
public static class AudioBuild
{
    /// <param name="samples">Samples instead of the instruments' (tests).</param>
    /// <param name="bootSong">Key of a song uploaded at boot (tests).</param>
    public static AudioBuildResult Compile(ProjectFolder folder, string driverSource, ICollection<string> errors, ICollection<string> warnings,
        IReadOnlyList<BrrSample>? samples = null, string? bootSong = null)
    {
        var instruments = InstrumentCompiler.Compile(folder, errors, warnings);
        var songs = SongBuilder.Compile(folder, errors);
        var effects = SongBuilder.CompileEffects(folder, errors);
        var boot = bootSong is null ? null : songs.FirstOrDefault(s => s.Key == bootSong);
        if (bootSong is not null && boot is null && !folder.Songs.ContainsKey(bootSong))
        {
            errors.Add($"The song '{bootSong}' does not exist.");
        }
        var audio = AudioCompiler.Compile(driverSource, errors, new AudioInput
        {
            Samples = samples ?? (instruments.Samples.Count > 0 ? instruments.Samples : null),
            InstrumentTable = instruments.Table(),
            EchoDelay = folder.Audio.EchoDelay,
            Songs = [.. songs.Select(song => song.Compiled)],
            Effects = [.. effects.Select(effect => effect.Compiled)],
            BootSong = boot?.Compiled,
        });
        return new AudioBuildResult(audio, instruments, songs, effects);
    }

    /// <summary>Renders every song offline and returns clipping and mono warnings (in parallel).</summary>
    public static IReadOnlyList<string> Check(AudioBuildResult result)
    {
        if (result.Audio is not { } audio || result.Songs.Count != audio.SongImages.Count)
        {
            return [];
        }
        var warnings = new List<string>[result.Songs.Count];
        Parallel.For(0, result.Songs.Count, i => warnings[i] = [.. AudioRenderer.Check(audio, i, result.Songs[i])]);
        return [.. warnings.SelectMany(w => w)];
    }
}
