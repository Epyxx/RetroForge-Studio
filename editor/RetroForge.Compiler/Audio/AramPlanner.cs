// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using static System.FormattableString;

namespace RetroForge.Compiler.Audio;

public enum AramRegionKind
{
    /// <summary>Driver variables, I/O registers and stack ($0000-$01FF).</summary>
    System,
    Driver,
    /// <summary>Unused bytes up to the next page boundary (the sample directory starts on a page).</summary>
    Padding,
    SampleDirectory,
    Instruments,
    Sample,
    Songs,
    SoundEffects,
    Free,
    Echo,
    /// <summary>$FFC0-$FFFF: the IPL ROM covers the RAM there while the driver runs.</summary>
    IplRom,
}

public sealed record AramRegion(AramRegionKind Kind, string Name, int Address, int Size)
{
    public int End => Address + Size;
}

/// <summary>What the planner places in ARAM besides the driver.</summary>
public sealed record AramContent
{
    public IReadOnlyList<BrrSample> Samples { get; init; } = [];

    public int InstrumentCount { get; init; }

    /// <summary>Bytes kept free for the song being played.</summary>
    public int SongBytes { get; init; }

    /// <summary>Bytes kept free for sound effects.</summary>
    public int SoundEffectBytes { get; init; }

    /// <summary>Echo delay to reserve (EDL 0-15, 2 KB each).</summary>
    public int EchoDelay { get; init; }
}

/// <summary>The planned ARAM: every region from $0000 to $FFFF, and what the driver needs to know.</summary>
public sealed class AramPlan
{
    public const int Size = 0x10000;

    public required IReadOnlyList<AramRegion> Regions { get; init; }

    /// <summary>Address of each sample (directory order).</summary>
    public required IReadOnlyList<int> SampleAddresses { get; init; }

    public required int DirectoryAddress { get; init; }

    public required int InstrumentAddress { get; init; }

    public required int SongAddress { get; init; }

    public required int SoundEffectAddress { get; init; }

    public required int EchoAddress { get; init; }

    public required int EchoDelay { get; init; }

    public required IReadOnlyList<string> Errors { get; init; }

    public required IReadOnlyList<string> Warnings { get; init; }

    public int FreeBytes => Regions.Where(r => r.Kind == AramRegionKind.Free).Sum(r => r.Size);

    public int Bytes(AramRegionKind kind) => Regions.Where(r => r.Kind == kind).Sum(r => r.Size);

    /// <summary>One line per region, for the build log and the editor.</summary>
    public string Text()
    {
        var text = new StringBuilder();
        foreach (var region in Regions)
        {
            text.Append(Invariant($"${region.Address:X4}-${region.End - 1:X4} {region.Size,6}  {region.Name}\n"));
        }
        return text.ToString();
    }
}

/// <summary>
/// Lays out the sound CPU's 64 KB: after the driver, on the next page, the
/// sample directory (4 bytes per sample), the instrument table and the samples; then room for
/// the song and the sound effects; the echo buffer at the top below the IPL ROM. The driver
/// learns the addresses through its layout bytes, which the build fills in.
/// </summary>
public static class AramPlanner
{
    public const int SystemEnd = 0x0200;
    public const int IplRom = 0xFFC0;
    public const int EchoBlock = 0x800;
    public const int MaxSamples = 256;

    /// <summary>Warn when less than this is left (songs and effects still need room).</summary>
    public const int LowFreeBytes = 2048;

    /// <param name="driverBlocks">The driver's code and data.</param>
    /// <param name="driverEnd">First byte after the driver's main block; the directory starts on the page after it.</param>
    public static AramPlan Plan(IReadOnlyList<AramBlock> driverBlocks, int driverEnd, AramContent content)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var regions = new List<AramRegion> { new(AramRegionKind.System, "driver variables, I/O registers, stack", 0, SystemEnd) };
        regions.AddRange(driverBlocks.Select(b => new AramRegion(AramRegionKind.Driver, b.Name, b.Address, b.Data.Length)));

        if (content.Samples.Count > MaxSamples)
        {
            errors.Add(Invariant($"{content.Samples.Count} different samples: the S-DSP can address at most {MaxSamples}."));
        }
        if (content.EchoDelay is < 0 or > 15)
        {
            errors.Add(Invariant($"Echo delay {content.EchoDelay} is outside 0-15."));
        }
        var echoDelay = Math.Clamp(content.EchoDelay, 0, 15);
        var echoSize = echoDelay * EchoBlock;
        var echoAddress = (IplRom - echoSize) & ~0xFF;       // ESA is a page number

        var directory = (driverEnd + 0xFF) & ~0xFF;
        if (directory > driverEnd)
        {
            regions.Add(new AramRegion(AramRegionKind.Padding, "unused (the directory starts on a page)", driverEnd, directory - driverEnd));
        }
        var address = directory;
        void Place(AramRegionKind kind, string name, int size)
        {
            if (size > 0)
            {
                regions.Add(new AramRegion(kind, name, address, size));
            }
            address += size;
        }
        Place(AramRegionKind.SampleDirectory, Invariant($"sample directory ({content.Samples.Count} samples)"), content.Samples.Count * 4);
        var instruments = address;
        Place(AramRegionKind.Instruments, Invariant($"instrument table ({content.InstrumentCount} instruments)"), content.InstrumentCount * InstrumentCompiler.EntrySize);
        var sampleAddresses = new List<int>();
        for (var i = 0; i < content.Samples.Count; i++)
        {
            sampleAddresses.Add(address);
            var sample = content.Samples[i];
            Place(AramRegionKind.Sample, Invariant($"sample {i} ({sample.BlockCount} blocks{(sample.LoopBlock is null ? "" : ", loops")})"), sample.Data.Length);
        }
        var songs = address;
        Place(AramRegionKind.Songs, "song", content.SongBytes);
        var effects = address;
        Place(AramRegionKind.SoundEffects, "sound effects", content.SoundEffectBytes);

        var limit = echoSize > 0 ? echoAddress : IplRom;
        if (address > limit)
        {
            errors.Add(Invariant($"The sound data does not fit into ARAM: {address - limit} bytes too many ") +
                       Invariant($"(samples {content.Samples.Sum(s => s.Data.Length)} bytes, data from ${directory:X4} to ${address:X4}") +
                       (echoSize > 0 ? Invariant($", echo buffer {echoSize} bytes from ${echoAddress:X4}") : "") +
                       "). Use fewer or shorter samples, lower sample rates" + (echoSize > 0 ? " or a shorter echo." : "."));
        }
        else
        {
            if (limit > address)
            {
                regions.Add(new AramRegion(AramRegionKind.Free, "free", address, limit - address));
            }
            if (limit - address < LowFreeBytes)
            {
                warnings.Add(Invariant($"Only {limit - address} bytes of ARAM are left for songs and sound effects."));
            }
        }
        if (echoSize > 0)
        {
            regions.Add(new AramRegion(AramRegionKind.Echo, Invariant($"echo buffer (delay {echoDelay} × 16 ms)"), echoAddress, echoSize));
            if (echoAddress + echoSize < IplRom)
            {
                regions.Add(new AramRegion(AramRegionKind.Padding, "unused (the echo buffer starts on a page)", echoAddress + echoSize, IplRom - echoAddress - echoSize));
            }
        }
        regions.Add(new AramRegion(AramRegionKind.IplRom, "IPL ROM", IplRom, AramPlan.Size - IplRom));

        // the driver may only touch planned data where it put its own blocks (test programs)
        foreach (var block in regions.Where(r => r.Kind == AramRegionKind.Driver))
        {
            var clash = regions.FirstOrDefault(r => r.Kind is AramRegionKind.SampleDirectory or AramRegionKind.Instruments or AramRegionKind.Sample
                or AramRegionKind.Songs or AramRegionKind.SoundEffects or AramRegionKind.Echo or AramRegionKind.System
                && r.Address < block.End && block.Address < r.End);
            if (clash is not null)
            {
                errors.Add(Invariant($"The sound driver at ${block.Address:X4}-${block.End - 1:X4} overlaps the {clash.Name} at ${clash.Address:X4}."));
            }
        }

        regions.Sort((a, b) => a.Address != b.Address ? a.Address.CompareTo(b.Address) : a.Kind.CompareTo(b.Kind));
        return new AramPlan
        {
            Regions = regions,
            SampleAddresses = sampleAddresses,
            DirectoryAddress = directory,
            InstrumentAddress = instruments,
            SongAddress = songs,
            SoundEffectAddress = effects,
            EchoAddress = echoSize > 0 ? echoAddress : 0xFF00,
            EchoDelay = echoDelay,
            Errors = errors,
            Warnings = warnings,
        };
    }
}
