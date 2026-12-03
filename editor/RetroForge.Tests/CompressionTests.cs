// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Compiler.Compression;
using RetroForge.Core.Project;

namespace RetroForge.Tests;

public sealed class CompressionTests
{
    public static TheoryData<string> Inputs => ["random", "zeros", "pattern", "text", "single", "long-literals"];

    private static byte[] Input(string kind)
    {
        var rng = new Random(42);
        return kind switch
        {
            "random" => Enumerable.Range(0, 5000).Select(_ => (byte)rng.Next(256)).ToArray(),
            "zeros" => new byte[40000],
            "pattern" => Enumerable.Range(0, 20000).Select(i => (byte)(i % 7 * 3 + i / 1000)).ToArray(),
            "text" => System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("the quick brown fox jumps over the lazy dog. ", 80))),
            "single" => [0xAB],
            "long-literals" => Enumerable.Range(0, 1000).Select(i => (byte)(i * 37 + i / 256)).ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Round_trip(string kind)
    {
        var data = Input(kind);

        var packed = Rflz.Compress(data);

        Assert.Equal(data, Rflz.Decompress(packed));
    }

    [Fact]
    public void Format_details()
    {
        // 5 literals, then a run copied from distance 1 (overlapping)
        var packed = Rflz.Compress([1, 2, 3, 4, 5, 5, 5, 5, 5, 5, 5, 5]);

        Assert.Equal(new byte[] { 12, 0, 4, 1, 2, 3, 4, 5, 0x80 | (7 - 3), 1, 0 }, packed);
        Assert.Equal(new byte[] { 9, 9, 9, 9 }, Rflz.Decompress([4, 0, 0, 9, 0x80, 1, 0]));
    }

    [Fact]
    public void Compressed_data_is_smaller_where_it_should_be()
    {
        Assert.True(Rflz.Compress(Input("zeros")).Length < 1000);
        Assert.True(Rflz.Compress(Input("random")).Length <= 5000 + 5000 / 128 + 3);   // worst case: literal runs

        var starter = ProjectFolder.Load(Path.Combine(TestPaths.Root, "templates", "starter", "Starter.rfproj"));
        var lower = starter.Maps["map001"].Lower;
        var packedSize = Rflz.Compress(lower).Length;
        Assert.True(packedSize < lower.Length / 3, $"the starter map should compress well: {packedSize} of {lower.Length} bytes");
    }

    [Fact]
    public void Corrupt_data_is_rejected()
    {
        Assert.Throws<InvalidDataException>(() => Rflz.Decompress([5, 0, 0x80, 1, 0]));     // copy before the start
        Assert.Throws<InvalidDataException>(() => Rflz.Decompress([5, 0, 1, 7]));           // truncated literals
        Assert.Throws<ArgumentException>(() => Rflz.Compress([]));
    }
}
