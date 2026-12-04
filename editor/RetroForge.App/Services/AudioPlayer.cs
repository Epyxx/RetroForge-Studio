// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.InteropServices;
using RetroForge.Compiler.Audio;

namespace RetroForge.App.Services;

/// <summary>
/// Plays rendered previews (32 kHz stereo). On Windows through the system's waveOut API
/// (winmm.dll, no extra library); elsewhere the WAV file opens in the default player.
/// </summary>
public sealed partial class AudioPlayer : IDisposable
{
    private const int WaveMapper = -1;
    private const uint HeaderSize = 48;              // WAVEHDR on 64-bit Windows

    private IntPtr _device;
    private IntPtr _header;
    private IntPtr _data;

    public void Play(RenderedAudio audio)
    {
        Stop();
        if (!OperatingSystem.IsWindows())
        {
            var path = Path.Combine(Path.GetTempPath(), "retroforge-preview.wav");
            File.WriteAllBytes(path, audio.ToWav());
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return;
        }
        var bytes = new byte[audio.Left.Length * 4];
        for (var i = 0; i < audio.Left.Length; i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), audio.Left[i]);
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 4 + 2), audio.Right[i]);
        }
        var format = new WaveFormat
        {
            FormatTag = 1,
            Channels = 2,
            SamplesPerSecond = SDsp.SampleRate,
            AverageBytesPerSecond = SDsp.SampleRate * 4,
            BlockAlign = 4,
            BitsPerSample = 16,
        };
        if (waveOutOpen(out _device, WaveMapper, ref format, IntPtr.Zero, IntPtr.Zero, 0) != 0)
        {
            _device = IntPtr.Zero;
            throw new InvalidOperationException("No sound output device is available.");
        }
        _data = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, _data, bytes.Length);
        _header = Marshal.AllocHGlobal((int)HeaderSize);
        var header = new byte[HeaderSize];
        BitConverter.TryWriteBytes(header.AsSpan(0), _data.ToInt64());              // lpData
        BitConverter.TryWriteBytes(header.AsSpan(8), (uint)bytes.Length);           // dwBufferLength
        Marshal.Copy(header, 0, _header, header.Length);
        waveOutPrepareHeader(_device, _header, HeaderSize);
        waveOutWrite(_device, _header, HeaderSize);
    }

    public void Stop()
    {
        if (_device != IntPtr.Zero)
        {
            waveOutReset(_device);
            waveOutUnprepareHeader(_device, _header, HeaderSize);
            waveOutClose(_device);
            _device = IntPtr.Zero;
        }
        if (_header != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_header);
            _header = IntPtr.Zero;
        }
        if (_data != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_data);
            _data = IntPtr.Zero;
        }
    }

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public short FormatTag;
        public short Channels;
        public int SamplesPerSecond;
        public int AverageBytesPerSecond;
        public short BlockAlign;
        public short BitsPerSample;
        public short ExtraSize;
    }

    [LibraryImport("winmm.dll")]
    private static partial int waveOutOpen(out IntPtr device, int deviceId, ref WaveFormat format, IntPtr callback, IntPtr instance, int flags);

    [LibraryImport("winmm.dll")]
    private static partial int waveOutPrepareHeader(IntPtr device, IntPtr header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial int waveOutUnprepareHeader(IntPtr device, IntPtr header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial int waveOutWrite(IntPtr device, IntPtr header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial int waveOutReset(IntPtr device);

    [LibraryImport("winmm.dll")]
    private static partial int waveOutClose(IntPtr device);
}
