// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Assets;
using RetroForge.Compiler.Audio;
using RetroForge.Compiler.Events;
using RetroForge.Compiler.Rom;
using RetroForge.Core.Tools;
using RetroForge.Core.Editing;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Build;

public sealed record BuildResult(bool Success, string? RomPath, string? DebugPath, IReadOnlyList<BuildMessage> Messages)
{
    /// <summary>The sound driver, the uploads and the ARAM plan of a successful build.</summary>
    public CompiledAudio? Audio { get; init; }
}

/// <summary>
/// Project → ROM:
/// validate → compile assets → place them in banks → generate assets.s and the
/// linker config → assemble engine + assets (ca65) → link (ld65) → pad → header
/// → checksum → verify.
/// </summary>
public sealed class BuildPipeline
{
    private readonly Toolchain _toolchain;

    public BuildPipeline(Toolchain toolchain) => _toolchain = toolchain;

    /// <summary>SPC700 program instead of engine/spc/driver.s (tests).</summary>
    public string? SpcDriverSource { get; init; }

    /// <summary>BRR samples instead of those of the project's instruments (tests).</summary>
    public IReadOnlyList<BrrSample>? Samples { get; init; }

    /// <summary>Key of a song the build uploads to ARAM at boot (tests; songs per map follow later).</summary>
    public string? BootSong { get; init; }

    public BuildResult Build(ProjectFolder folder, string outputDirectory, Action<BuildMessage>? listener = null)
    {
        var project = folder.Project;
        var log = new BuildLog(listener);
        outputDirectory = Path.GetFullPath(outputDirectory);   // the tools run in other working directories
        log.Info($"Building '{project.Name}' ({project.Cartridge.MapMode}, {project.Cartridge.RomSizeKb} KiB ROM)");

        Validate(project, log);
        foreach (var problem in DatabaseValidator.Validate(folder))
        {
            if (problem.IsWarning)
            {
                log.Warning(problem.Message);
            }
            else
            {
                log.Error(problem.Message);
            }
        }
        if (log.HasErrors)
        {
            return Fail(log);
        }

        var objDirectory = Path.Combine(outputDirectory, "obj");
        Directory.CreateDirectory(objDirectory);

        // --- assets ---
        var assetErrors = new List<string>();
        var assets = AssetCompiler.Compile(folder, assetErrors);
        var audioWarnings = new List<string>();
        var sound = AudioBuild.Compile(folder, SpcDriverSource ?? Path.Combine(_toolchain.EngineDirectory, "spc", "driver.s"),
            assetErrors, audioWarnings, Samples, BootSong);
        var (instruments, songs, effects) = (sound.Instruments, sound.Songs, sound.Effects);
        foreach (var warning in audioWarnings)
        {
            log.Warning(warning);
        }
        if (assets is not null)
        {
            assets.Audio = sound.Audio;
        }
        var bankCount = project.Cartridge.RomSizeKb * 1024 / BankAllocator.LoRomBankSize;
        if (bankCount <= BankAllocator.EngineCodeBank)
        {
            assetErrors.Add($"The engine needs at least {(BankAllocator.EngineCodeBank + 1) * BankAllocator.LoRomBankSize / 1024} KiB of ROM.");
        }
        var placements = assets is null
            ? []
            : BankAllocator.Place([.. assets.Blobs, .. assets.AudioBlobs()], firstBank: 1, bankCount, BankAllocator.LoRomBankSize, assetErrors,
                new Dictionary<int, int> { [BankAllocator.EngineCodeBank] = BankAllocator.EngineCodeBytes });
        foreach (var error in assetErrors)
        {
            log.Error(error);
        }
        if (log.HasErrors || assets is null)
        {
            return Fail(log);
        }
        var assetModule = AssetCompiler.WriteModule(assets, placements, objDirectory);
        var packed = placements.Sum(p => p.Blob.Data.Length);
        log.Info($"Assets: {assets.Maps.Count} map(s), {assets.Tilesets.Count} tileset(s) " +
                 $"({string.Join(", ", assets.Tilesets.Select(t => $"{t.Key}: {t.Graphics.TileCount} tiles, {t.Graphics.Palettes.Count} palette(s)"))}), " +
                 $"{placements.Count} blobs, {packed / 1024.0:0.0} KB in {placements.Select(p => p.Bank).Distinct().Count()} bank(s) " +
                 $"(maps and graphics compressed from {assets.UnpackedBytes / 1024.0:0.0} KB).");
        if (assets.Audio is { } audio)
        {
            var plan = audio.Plan;
            log.Info($"Sound: {instruments.Instruments.Count} instrument(s), {plan.SampleAddresses.Count} sample(s) " +
                     $"({plan.Bytes(AramRegionKind.Sample) / 1024.0:0.0} KB), driver {plan.Bytes(AramRegionKind.Driver)} bytes, " +
                     $"echo {plan.Bytes(AramRegionKind.Echo) / 1024} KB, {plan.FreeBytes / 1024.0:0.0} KB of ARAM free (map: obj/aram.txt).");
            if (songs.Count > 0)
            {
                log.Info($"Songs: {string.Join(", ", songs.Select(song => $"{song.Key} {song.Duration} ({song.Compiled.Size} bytes)"))}.");
            }
            if (effects.Count > 0)
            {
                log.Info($"Sound effects: {string.Join(", ", effects.Select(e => $"{e.Key} ({e.Compiled.Size} bytes)"))}.");
            }
            foreach (var warning in plan.Warnings)
            {
                log.Warning(warning);
            }
            File.WriteAllText(Path.Combine(objDirectory, "aram.txt"), plan.Text());
            foreach (var warning in AudioBuild.Check(sound))
            {
                log.Warning(warning);
            }
        }
        foreach (var map in assets.Maps)
        {
            var load = SpriteLoad.Compute(map.Map);
            var (characters, peakX, peakY) = SpriteLoad.Peak(map.Map, load);
            var weather = SpriteLoad.WeatherTiles(map.Map) + SpriteLoad.FaceTiles(map.Map);
            var limit = SpriteLoad.MaxCharacters(map.Map);
            if (characters > limit)
            {
                log.Warning($"{map.Key}: up to {characters} characters can share a scanline near ({peakX}, {peakY}); " +
                            $"the PPU shows at most {SpriteLoad.MaxTilesPerLine} sprite tiles " +
                            (weather > 0 ? $"(weather and message faces take {weather}, {limit} characters are left)" : $"({limit} characters)") +
                            " per line, so some disappear there. See the sprite heatmap in the editor.");
            }
        }
        foreach (var map in assets.Maps.Where(m => m.Events is not null))
        {
            var estimate = CpuEstimator.Estimate(map.Events!.Blob, map.Map.Weather is { IsNone: false } w ? w.Strength : 0,
                folder.Project.Hud.HasLines);
            var worst = CpuEstimate.Percent(estimate.WorstClocks);
            var line = $"{map.Key}: {estimate.Summary}";
            if (worst >= 100)
            {
                log.Warning(line + " – the game will slow down there (lag frames).");
            }
            else if (worst >= 90)
            {
                log.Warning(line + " – close to the limit.");
            }
            else
            {
                log.Info(line);
            }
        }

        var objects = Assemble(objDirectory, [assetModule], log);
        if (log.HasErrors)
        {
            return Fail(log);
        }

        var baseName = SafeFileName(project.Name);
        var linkedPath = Path.Combine(objDirectory, baseName + ".linked.bin");
        var debugPath = Path.Combine(outputDirectory, baseName + ".dbg");
        var mapPath = Path.Combine(objDirectory, baseName + ".map");
        Link(project, bankCount, objects, objDirectory, linkedPath, debugPath, mapPath, log);
        if (log.HasErrors)
        {
            return Fail(log);
        }

        byte[] rom;
        try
        {
            rom = RomFinalizer.Finalize(File.ReadAllBytes(linkedPath), project, log);
        }
        catch (InvalidOperationException ex)
        {
            log.Error(ex.Message);
            return Fail(log);
        }
        if (log.HasErrors)
        {
            return Fail(log);
        }

        var romPath = Path.Combine(outputDirectory, baseName + ".sfc");
        File.WriteAllBytes(romPath, rom);
        log.Info($"ROM written: {romPath} ({rom.Length / 1024} KiB)");
        return new BuildResult(true, romPath, debugPath, log.Messages) { Audio = assets.Audio };
    }

    private static BuildResult Fail(BuildLog log)
    {
        log.Error("Build failed.");
        return new BuildResult(false, null, null, log.Messages);
    }

    private static void Validate(RfProject project, BuildLog log)
    {
        var cart = project.Cartridge;
        if (cart.MapMode != MapMode.LoRom)
        {
            log.Error($"Map mode {cart.MapMode} is not supported yet (only LoROM is implemented so far).");
        }
        if (cart.RomSizeKb < 32 || !System.Numerics.BitOperations.IsPow2((uint)cart.RomSizeKb) &&
            cart.RomSizeKb % 128 != 0)
        {
            log.Error("ROM size must be a power of two (32 KiB and up) or a multiple of 128 KiB (1 Mbit).");
        }
        if (cart.RomSizeKb > 4096 && cart.MapMode is MapMode.LoRom or MapMode.HiRom)
        {
            log.Error("LoROM/HiROM support at most 4096 KiB (32 Mbit).");
        }
        if (cart.SramSizeKb is not (0 or 2 or 8 or 32 or 64 or 128))
        {
            log.Error("SRAM size must be 0, 2, 8, 32, 64 or 128 KiB.");
        }
        if (cart.Battery && cart.SramSizeKb == 0)
        {
            log.Error("A battery requires SRAM.");
        }
        if (cart.MapMode == MapMode.Sa1 && cart.FastRom)
        {
            log.Warning("SA-1 cartridges cannot use FastROM; the S-CPU runs at 2.68 MHz.");
        }

        foreach (var problem in RomHeader.FromProject(project).Validate())
        {
            log.Error(problem);
        }

        var letter = DestinationInfo.Letter(project.Header.Destination);
        if (project.Header.GameCode.Length == 4 && project.Header.GameCode[3] != letter)
        {
            log.Warning($"Game code usually ends with the destination letter '{letter}' " +
                        $"for {project.Header.Destination}.");
        }
    }

    private List<string> Assemble(string objDirectory, IEnumerable<string> generatedSources, BuildLog log)
    {
        var engine = _toolchain.EngineDirectory;
        var include = Path.Combine(engine, "include");
        var sources = Directory.GetFiles(Path.Combine(engine, "core"), "*.s")
            .Concat(Directory.GetFiles(Path.Combine(engine, "logic"), "*.s"))
            .OrderBy(p => p, StringComparer.Ordinal)
            .Concat(generatedSources)
            .ToList();

        var objects = new List<string>();
        foreach (var source in sources)
        {
            var generated = !Path.GetFullPath(source).StartsWith(Path.GetFullPath(engine), StringComparison.OrdinalIgnoreCase);
            var relative = generated ? Path.GetFileName(source) : Path.GetRelativePath(engine, source);
            var objectName = (generated ? "gen_" : string.Empty) +
                             relative.Replace(Path.DirectorySeparatorChar, '_').Replace('/', '_');
            var objectPath = Path.Combine(objDirectory, Path.ChangeExtension(objectName, ".o"));
            var result = ProcessRunner.Run(
                _toolchain.Ca65Path,
                ["--cpu", "65816", "-g", "-I", include, "--bin-include-dir", objDirectory, "-o", objectPath, source],
                engine);
            if (result.ExitCode != 0)
            {
                log.Error($"ca65 {relative}:\n{result.Output}");
                continue;
            }
            if (result.Output.Length > 0)
            {
                log.Warning($"ca65 {relative}:\n{result.Output}");
            }
            objects.Add(objectPath);
        }
        log.Info($"Assembled {objects.Count} module(s).");
        return objects;
    }

    private void Link(RfProject project, int bankCount, List<string> objects, string objDirectory, string outputPath,
        string debugPath, string mapPath, BuildLog log)
    {
        var template = File.ReadAllText(
            Path.Combine(_toolchain.EngineDirectory, "profiles", "std", LinkerConfig.TemplateFile));
        var config = Path.Combine(objDirectory, "lorom.cfg");
        File.WriteAllText(config, LinkerConfig.Generate(template, bankCount));
        var arguments = new List<string>
        {
            "-C", config, "-o", outputPath, "--dbgfile", debugPath, "-m", mapPath,
        };
        arguments.AddRange(objects);
        var result = ProcessRunner.Run(_toolchain.Ld65Path, arguments, _toolchain.EngineDirectory);
        if (result.ExitCode != 0)
        {
            log.Error($"ld65:\n{result.Output}");
            return;
        }
        if (result.Output.Length > 0)
        {
            log.Warning($"ld65:\n{result.Output}");
        }
        log.Info($"Linked {Path.GetFileName(outputPath)} with profile {project.Cartridge.MapMode}.");
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray());
        return cleaned.Length == 0 ? "game" : cleaned;
    }
}
