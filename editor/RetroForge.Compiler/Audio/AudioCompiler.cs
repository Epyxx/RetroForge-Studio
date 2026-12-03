// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Asm.Spc700;

namespace RetroForge.Compiler.Audio;

/// <summary>Bytes for one ARAM range, with a name for the ARAM map.</summary>
public sealed record AramBlock(string Name, int Address, byte[] Data)
{
    public int End => Address + Data.Length;
}

/// <summary>The assembled sound driver and the data uploaded after it.</summary>
public sealed class CompiledAudio
{
    public required Spc700Program Driver { get; init; }

    /// <summary>Driver start address in ARAM.</summary>
    public required int Start { get; init; }

    /// <summary>The driver blocks with the layout bytes filled in.</summary>
    public required IReadOnlyList<AramBlock> DriverBlocks { get; init; }

    /// <summary>The driver in the IPL ROM data-block format (see <see cref="AudioCompiler.IplStream"/>).</summary>
    public required byte[] IplStream { get; init; }

    /// <summary>Data the engine uploads through the driver after it started (directory, instruments, samples).</summary>
    public required IReadOnlyList<AramBlock> Uploads { get; init; }

    public required AramPlan Plan { get; init; }

    /// <summary>The songs for ROM, each relocated to the song address (the engine uploads one at a time).</summary>
    public IReadOnlyList<byte[]> SongImages { get; init; } = [];
}

/// <summary>Sound data for <see cref="AudioCompiler.Compile"/>.</summary>
public sealed record AudioInput
{
    /// <summary>Samples in directory order; null gives the built-in test tone.</summary>
    public IReadOnlyList<BrrSample>? Samples { get; init; }

    /// <summary>The driver's instrument table (<see cref="InstrumentCompiler.EntrySize"/> bytes per instrument).</summary>
    public byte[] InstrumentTable { get; init; } = [];

    /// <summary>Echo delay reserved in ARAM (EDL).</summary>
    public int EchoDelay { get; init; }

    /// <summary>A song uploaded at boot to the song address (tests).</summary>
    public CompiledSong? BootSong { get; init; }

    /// <summary>The songs the engine can play (number = position).</summary>
    public IReadOnlyList<CompiledSong> Songs { get; init; } = [];

    /// <summary>The sound effects (number = position); they stay in ARAM.</summary>
    public IReadOnlyList<CompiledSong> Effects { get; init; } = [];
}

/// <summary>
/// Builds the sound part of the ROM: the driver
/// (engine/spc/driver.s, assembled with RetroForge's SPC700 assembler) for the IPL ROM
/// upload, and the data the engine sends afterwards with the driver's own upload command.
/// <see cref="AramPlanner"/> places the data; the addresses go into the driver's layout
/// bytes (<see cref="LayoutSymbols"/>), so the driver finds everything without constants.
/// </summary>
public static class AudioCompiler
{
    public const string IplBlobName = "audio_ipl";

    /// <summary>Driver labels the build fills in: byte = page or value, word = address.</summary>
    public static readonly IReadOnlyList<(string Symbol, bool Word)> LayoutSymbols =
    [
        ("LayoutDir", false), ("LayoutEcho", false), ("LayoutEchoDelay", false),
        ("LayoutInstruments", true), ("LayoutSongs", true), ("LayoutEffects", true),
    ];

    public static CompiledAudio? Compile(string driverSource, ICollection<string> errors, AudioInput? input = null)
    {
        input ??= new AudioInput();
        Spc700Program driver;
        try
        {
            driver = new Spc700Assembler().AssembleFile(driverSource);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add($"Sound driver {driverSource} cannot be read: {ex.Message}");
            return null;
        }
        foreach (var error in driver.Errors)
        {
            errors.Add($"sound driver: {error}");
        }
        if (!driver.Success)
        {
            return null;
        }
        if (!driver.Symbols.TryGetValue("Start", out var start))
        {
            errors.Add("The sound driver must define the label Start.");
            return null;
        }

        var blocks = driver.Blocks.Select(b => new AramBlock("driver", b.Address, [.. b.Data])).ToList();
        var main = blocks.FirstOrDefault(b => b.Address <= start && start < b.End) ?? blocks[0];
        var driverEnd = driver.Symbols.TryGetValue("DriverEnd", out var end) ? end : main.End;
        var samples = input.Samples ?? [TestTone()];
        var effects = SequenceCompiler.EffectTable(input.Effects);
        var plan = AramPlanner.Plan(blocks, driverEnd, new AramContent
        {
            Samples = samples,
            InstrumentCount = input.InstrumentTable.Length / InstrumentCompiler.EntrySize,
            EchoDelay = input.EchoDelay,
            SongBytes = Math.Max(input.Songs.Select(s => s.Size).DefaultIfEmpty(0).Max(), input.BootSong?.Size ?? 0),
            SoundEffectBytes = effects.Size,
        });
        foreach (var error in plan.Errors)
        {
            errors.Add(error);
        }
        if (plan.Errors.Count > 0)
        {
            return null;
        }

        var layout = new Dictionary<string, int>
        {
            ["LayoutDir"] = plan.DirectoryAddress >> 8,
            ["LayoutEcho"] = plan.EchoAddress >> 8,
            ["LayoutEchoDelay"] = plan.EchoDelay,
            ["LayoutInstruments"] = plan.InstrumentAddress,
            ["LayoutSongs"] = plan.SongAddress,
            ["LayoutEffects"] = plan.SoundEffectAddress,
        };
        foreach (var (symbol, word) in LayoutSymbols)
        {
            if (driver.Symbols.TryGetValue(symbol, out var address))
            {
                Patch(blocks, address, (byte)layout[symbol]);
                if (word)
                {
                    Patch(blocks, address + 1, (byte)(layout[symbol] >> 8));
                }
            }
        }

        var entries = new byte[samples.Count * 4];
        for (var i = 0; i < samples.Count; i++)
        {
            var sampleStart = plan.SampleAddresses[i];
            var loop = sampleStart + samples[i].LoopOffset;
            entries[i * 4] = (byte)sampleStart;
            entries[i * 4 + 1] = (byte)(sampleStart >> 8);
            entries[i * 4 + 2] = (byte)loop;
            entries[i * 4 + 3] = (byte)(loop >> 8);
        }
        var uploads = new List<AramBlock> { new("sample directory", plan.DirectoryAddress, entries) };
        if (input.InstrumentTable.Length > 0)
        {
            uploads.Add(new AramBlock("instrument table", plan.InstrumentAddress, input.InstrumentTable));
        }
        uploads.AddRange(samples.Select((sample, i) => new AramBlock($"sample {i}", plan.SampleAddresses[i], sample.Data)));
        uploads.Add(new AramBlock("sound effects", plan.SoundEffectAddress, effects.Relocate(plan.SoundEffectAddress)));
        if (input.BootSong is { } song)
        {
            uploads.Add(new AramBlock("song", plan.SongAddress, song.Relocate(plan.SongAddress)));
        }
        return new CompiledAudio
        {
            Driver = driver,
            Start = start,
            DriverBlocks = blocks,
            IplStream = IplStream(blocks, start),
            Uploads = uploads,
            Plan = plan,
            SongImages = [.. input.Songs.Select(s => s.Relocate(plan.SongAddress))],
        };
    }

    private static void Patch(List<AramBlock> blocks, int address, byte value)
    {
        var block = blocks.First(b => b.Address <= address && address < b.End);
        block.Data[address - block.Address] = value;
    }

    /// <summary>
    /// IPL ROM data blocks (Book I, D.3): length (word), ARAM address (word), data; then a
    /// block with length 0 and the start address.
    /// </summary>
    public static byte[] IplStream(IEnumerable<AramBlock> blocks, int start)
    {
        var stream = new List<byte>();
        foreach (var block in blocks)
        {
            stream.AddRange([(byte)block.Data.Length, (byte)(block.Data.Length >> 8), (byte)block.Address, (byte)(block.Address >> 8)]);
            stream.AddRange(block.Data);
        }
        stream.AddRange([0, 0, (byte)start, (byte)(start >> 8)]);
        return [.. stream];
    }

    /// <summary>
    /// The test tone for projects without instruments: one looping period of a sine wave with a
    /// little third harmonic, 32 samples long (1 kHz at pitch $1000), through the BRR encoder.
    /// </summary>
    public static BrrSample TestTone()
    {
        var pcm = new short[32];
        for (var i = 0; i < pcm.Length; i++)
        {
            var phase = 2 * Math.PI * i / pcm.Length;
            pcm[i] = (short)Math.Round(24000 * Math.Sin(phase) + 4000 * Math.Sin(3 * phase));
        }
        return BrrEncoder.Encode(pcm, loopStart: 0);
    }
}
