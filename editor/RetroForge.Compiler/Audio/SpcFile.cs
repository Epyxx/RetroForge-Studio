// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Text;

namespace RetroForge.Compiler.Audio;

/// <summary>
/// Writes SPC files (the SNES-SPC700 sound file format, version 0.30 with an ID666 text tag):
/// the ARAM image with the driver, the samples and one song, and the sound CPU starting at the
/// driver's SpcStart entry, which plays the song without the S-CPU. SPC players and emulators
/// run the real driver.
/// </summary>
public static class SpcFile
{
    public const int Size = 0x10200;

    public static byte[] Write(CompiledAudio audio, int songNumber, string title, string game, int seconds, int fadeMs = 5000)
    {
        if (!audio.Driver.Symbols.TryGetValue("SpcStart", out var start))
        {
            throw new InvalidOperationException("The sound driver has no SpcStart entry.");
        }
        var ram = AudioRenderer.AramImage(audio, audio.SongImages[songNumber]);
        var file = new byte[Size];
        Encoding.ASCII.GetBytes("SNES-SPC700 Sound File Data v0.30").CopyTo(file, 0);
        file[0x21] = 26;
        file[0x22] = 26;
        file[0x23] = 26;                                // ID666 tag present
        file[0x24] = 30;                                // minor version
        file[0x25] = (byte)start;
        file[0x26] = (byte)(start >> 8);
        file[0x2B] = 0xFF;                              // SP
        Text(file, 0x2E, 32, title);
        Text(file, 0x4E, 32, game);
        Text(file, 0x6E, 16, "RetroForge");
        Text(file, 0x9E, 11, DateTime.UtcNow.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture));
        Text(file, 0xA9, 3, Math.Clamp(seconds, 1, 999).ToString(CultureInfo.InvariantCulture));
        Text(file, 0xAC, 5, Math.Clamp(fadeMs, 0, 99999).ToString(CultureInfo.InvariantCulture));
        ram.AsSpan(0, 0x10000).CopyTo(file.AsSpan(0x100));
        file[0x100 + 0xF1] = 0x80;                      // CONTROL: IPL ROM readable, timers off
        for (var port = 0xF4; port <= 0xF7; port++)
        {
            file[0x100 + port] = 0;                     // no commands from the S-CPU
        }
        file[0x10100 + 0x6C] = 0xE0;                    // DSP: reset and mute until the driver starts
        file[0x10100 + 0x5C] = 0xFF;
        ram.AsSpan(0xFFC0, 0x40).CopyTo(file.AsSpan(0x101C0));   // RAM under the IPL ROM
        return file;
    }

    private static void Text(byte[] file, int offset, int length, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(new string(text.Select(c => c is >= ' ' and <= '~' ? c : '?').ToArray()));
        bytes.AsSpan(0, Math.Min(length, bytes.Length)).CopyTo(file.AsSpan(offset));
    }
}
