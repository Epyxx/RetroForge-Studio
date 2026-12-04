// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using RetroForge.Asm.Opcodes;
using RetroForge.Compiler.Audio;
using RetroForge.Compiler.Build;
using RetroForge.Compiler.Emulation;
using RetroForge.Compiler.Rom;
using RetroForge.Core.Project;

namespace RetroForge.Cli;

/// <summary>
/// Command-line front end for scripts and CI:
///   retroforge new &lt;file.rfproj&gt; [--title TITLE] [--template NAME]
///   retroforge build &lt;file.rfproj&gt; [--out DIR]
///   retroforge run &lt;file.rfproj&gt; [--out DIR]
///   retroforge info &lt;rom.sfc&gt; [--map lorom|hirom|exhirom|sa1]
///   retroforge song &lt;file.rfproj&gt; &lt;song&gt; [--wav FILE] [--spc FILE] [--seconds N]
///   retroforge sound &lt;file.rfproj&gt; &lt;effect&gt; [--wav FILE] [--seconds N]
///   retroforge import-midi &lt;file.rfproj&gt; &lt;file.mid&gt; [--name SONG] [--quantize TICKS] [--no-triplets] [--programs P=I,...] [--force]
///   retroforge check-opcodes
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return args.Length == 0 ? 1 : 0;
        }

        try
        {
            return args[0] switch
            {
                "new" => New(args),
                "build" => Build(args, launch: false),
                "run" => Build(args, launch: true),
                "info" => Info(args),
                "song" => Audio(args, song: true),
                "sound" => Audio(args, song: false),
                "import-midi" => ImportMidi(args),
                "check-opcodes" => CheckOpcodes(),
                _ => Unknown(args[0]),
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException
                                       or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static int New(string[] args)
    {
        var path = RequireArgument(args, "project file");
        var templateName = Option(args, "--template") ?? "starter";
        var root = Toolchain.FindRoot(AppContext.BaseDirectory) ?? Toolchain.FindRoot(Environment.CurrentDirectory)
            ?? throw new InvalidOperationException("RetroForge folder with templates/ not found.");
        var template = Directory.GetFiles(Path.Combine(root, "templates", templateName), "*" + ProjectSerializer.FileExtension)
            .FirstOrDefault() ?? throw new IOException($"Template '{templateName}' not found.");

        var folder = ProjectTemplate.Create(template, path, Path.GetFileNameWithoutExtension(path));
        if (Option(args, "--title") is { } title)
        {
            folder.Project.Header.Title = title;
            folder.Save();
        }
        Console.WriteLine($"Created {folder.ProjectFile} from the '{templateName}' template");
        return 0;
    }

    private static int Build(string[] args, bool launch)
    {
        var path = RequireArgument(args, "project file");
        var folder = ProjectFolder.Load(path);
        var output = Option(args, "--out") ?? Path.Combine(folder.Root, "build");
        var toolchain = Toolchain.Locate();

        var result = new BuildPipeline(toolchain).Build(folder, output, Console.WriteLine);
        if (!result.Success)
        {
            return 1;
        }
        if (launch)
        {
            new MesenRunner(toolchain).Launch(result.RomPath!);
        }
        return 0;
    }

    private static int Info(string[] args)
    {
        var path = RequireArgument(args, "ROM file");
        var mapMode = (Option(args, "--map") ?? "lorom").ToLowerInvariant() switch
        {
            "lorom" => MapMode.LoRom,
            "hirom" => MapMode.HiRom,
            "exhirom" => MapMode.ExHiRom,
            "sa1" => MapMode.Sa1,
            var other => throw new ArgumentException($"Unknown map mode '{other}'."),
        };
        var rom = File.ReadAllBytes(path);
        var header = RomHeader.Read(rom, mapMode);
        Console.WriteLine($"Title          {header.Title}");
        Console.WriteLine($"Maker / game   {header.MakerCode} / {header.GameCode}");
        Console.WriteLine($"Map mode       ${header.MapModeByte:X2}");
        Console.WriteLine($"Cartridge type ${header.CartridgeType:X2}");
        Console.WriteLine($"ROM size       ${header.RomSizeCode:X2} (file {rom.Length / 1024} KiB)");
        Console.WriteLine($"RAM size       ${header.RamSizeCode:X2}");
        Console.WriteLine($"Destination    ${header.DestinationCode:X2}");
        Console.WriteLine($"Version        {header.Version}");
        Console.WriteLine($"Checksum       ${header.Checksum:X4} / complement ${header.Complement:X4} " +
                          $"({(RomChecksum.Verify(rom, mapMode) ? "valid" : "INVALID")})");
        foreach (var (name, address) in RomVectors.Read(rom, mapMode).All())
        {
            Console.WriteLine($"Vector {name,-18} ${address:X4}");
        }
        return 0;
    }

    /// <summary>Renders a song or a sound effect offline (WAV) or exports a song as an SPC file.</summary>
    private static int Audio(string[] args, bool song)
    {
        var path = RequireArgument(args, "project file");
        var key = args.Length >= 3 && !args[2].StartsWith("--", StringComparison.Ordinal)
            ? args[2]
            : throw new ArgumentException($"Missing {(song ? "song" : "sound effect")} name.");
        var folder = ProjectFolder.Load(path);
        var keys = (song ? folder.Songs.Keys : folder.SoundEffects.Keys).ToList();
        var number = keys.IndexOf(key);
        if (number < 0)
        {
            throw new ArgumentException($"{(song ? "Song" : "Sound effect")} '{key}' not found (known: {string.Join(", ", keys)}).");
        }
        var toolchain = Toolchain.Locate();
        List<string> errors = [], warnings = [];
        var result = AudioBuild.Compile(folder, Path.Combine(toolchain.EngineDirectory, "spc", "driver.s"), errors, warnings);
        foreach (var message in warnings)
        {
            Console.WriteLine($"warning: {message}");
        }
        if (result.Audio is not { } audio || errors.Count > 0)
        {
            foreach (var error in errors)
            {
                Console.Error.WriteLine($"error: {error}");
            }
            return 1;
        }
        var built = song ? result.Songs[number] : null;
        var seconds = Option(args, "--seconds") is { } text
            ? double.Parse(text, CultureInfo.InvariantCulture)
            : Math.Min(AudioRenderer.MaxCheckSeconds, (built?.Seconds ?? 2) + 1);
        if (Option(args, "--wav") is { } wav)
        {
            var rendered = song ? AudioRenderer.RenderSong(audio, number, seconds) : AudioRenderer.RenderEffect(audio, number, seconds);
            File.WriteAllBytes(wav, rendered.ToWav());
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Wrote {wav}: {rendered.Seconds:0.0} s, peak {rendered.PeakDb:0.0} dB, mono {rendered.MonoLossDb:0.0} dB, {rendered.Stats.ClippedSamples} clipped samples"));
        }
        if (Option(args, "--spc") is { } spc)
        {
            if (built is null)
            {
                throw new ArgumentException("SPC files hold songs, not sound effects.");
            }
            File.WriteAllBytes(spc, SpcFile.Write(audio, number, built.Song.Title ?? key, folder.Project.Name, (int)Math.Ceiling(built.Seconds * 2)));
            Console.WriteLine($"Wrote {spc}");
        }
        if (song)
        {
            foreach (var warning in AudioRenderer.Check(audio, number, built!))
            {
                Console.WriteLine($"warning: {warning}");
            }
        }
        return 0;
    }

    /// <summary>Converts a MIDI file into an MML song of the project and prints the import report.</summary>
    private static int ImportMidi(string[] args)
    {
        var path = RequireArgument(args, "project file");
        var midiPath = args.Length >= 3 && !args[2].StartsWith("--", StringComparison.Ordinal)
            ? args[2]
            : throw new ArgumentException("Missing MIDI file.");
        var folder = ProjectFolder.Load(path);
        var key = ProjectFolder.Slug(Option(args, "--name") ?? Path.GetFileNameWithoutExtension(midiPath));
        if (folder.Songs.ContainsKey(key) && Array.IndexOf(args, "--force") < 0)
        {
            throw new ArgumentException($"The song '{key}' exists already; use --force to replace it or --name for another name.");
        }
        var programs = new Dictionary<int, int>();
        foreach (var pair in (Option(args, "--programs") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=');
            if (parts.Length != 2 || !int.TryParse(parts[0], CultureInfo.InvariantCulture, out var program) ||
                !int.TryParse(parts[1], CultureInfo.InvariantCulture, out var instrument))
            {
                throw new ArgumentException($"--programs expects PROGRAM=INSTRUMENT pairs, not '{pair}'.");
            }
            programs[program] = instrument;
        }
        var options = new MidiImportOptions
        {
            Quantize = Option(args, "--quantize") is { } q ? int.Parse(q, CultureInfo.InvariantCulture) : 6,
            Triplets = Array.IndexOf(args, "--no-triplets") < 0,
            Programs = programs,
            InstrumentNames = [.. folder.Audio.Instruments.Select(i => i.Name)],
        };
        var result = MidiImporter.Import(File.ReadAllBytes(midiPath), options);
        foreach (var line in result.Report)
        {
            Console.WriteLine(line);
        }
        folder.Songs[key] = result.Mml;
        folder.Save();
        Console.WriteLine($"Wrote {ProjectFolder.SongFolder}/{key}{ProjectFolder.SongExtension}");
        var errors = new List<string>();
        SongBuilder.Compile(folder, errors);
        foreach (var error in errors.Where(e => e.StartsWith($"{ProjectFolder.SongFolder}/{key}.", StringComparison.Ordinal)))
        {
            Console.WriteLine($"warning: {error}");
        }
        return 0;
    }

    private static int CheckOpcodes()
    {
        var toolchain = Toolchain.Locate();
        var work = Path.Combine(toolchain.RootDirectory, "build", "opcode-check");
        var mismatches = new Ca65CrossCheck(toolchain.Ca65Path, toolchain.Ld65Path)
            .Run(OpcodeDatabase.Default, work);
        foreach (var mismatch in mismatches)
        {
            Console.WriteLine(mismatch);
        }
        Console.WriteLine(mismatches.Count == 0
            ? "Opcode database matches ca65 (256 opcodes, 8- and 16-bit immediates)."
            : $"{mismatches.Count} mismatch(es).");
        return mismatches.Count == 0 ? 0 : 1;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"Unknown command '{command}'.");
        PrintUsage();
        return 1;
    }

    private static string RequireArgument(string[] args, string what) =>
        args.Length >= 2 && !args[1].StartsWith("--", StringComparison.Ordinal)
            ? args[1]
            : throw new ArgumentException($"Missing {what}.");

    private static string? Option(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static void PrintUsage() => Console.WriteLine(
        """
        RetroForge Studio command-line tool

        Usage:
          retroforge new <file.rfproj> [--title TITLE] [--template NAME]
                                                         create a project from a template (default: starter)
          retroforge build <file.rfproj> [--out DIR]     build the ROM
          retroforge run <file.rfproj> [--out DIR]       build and open in Mesen 2
          retroforge info <rom.sfc> [--map lorom|hirom|exhirom|sa1]
                                                         show header, checksum and vectors
          retroforge song <file.rfproj> <song> [--wav FILE] [--spc FILE] [--seconds N]
                                                         render a song (WAV), export it (SPC), check it
          retroforge sound <file.rfproj> <effect> [--wav FILE] [--seconds N]
                                                         render a sound effect (WAV)
          retroforge import-midi <file.rfproj> <file.mid> [--name SONG] [--quantize TICKS] [--no-triplets]
                                 [--programs P=I,...] [--force]
                                                         convert a MIDI file into a song (data/songs)
          retroforge check-opcodes                       verify the opcode database against ca65
        """);
}
