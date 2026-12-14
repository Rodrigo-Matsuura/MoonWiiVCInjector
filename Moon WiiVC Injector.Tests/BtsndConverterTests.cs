using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using Moon_WiiVC_Injector.Utilities;
using Xunit;

namespace Moon_WiiVC_Injector.Tests;

public sealed class BtsndConverterTests
{
    [Fact]
    public void ConvertWavToBtsnd_NonLoopingAndLooping_WritesAuthentic8ByteHeader()
    {
        string dir = Path.Combine(Path.GetTempPath(), "moon_test_btsnd_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string wavPath = Path.Combine(dir, "test.wav");
            const int sampleCount = 480; // 10ms at 48kHz
            WritePcm16StereoWav(wavPath, 48000, sampleCount);

            string nonLoopOut = Path.Combine(dir, "noloop.btsnd");
            BtsndConverter.ConvertWavToBtsnd(wavPath, nonLoopOut, loop: false);
            byte[] nonLoopBytes = File.ReadAllBytes(nonLoopOut);

            Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(nonLoopBytes.AsSpan(0, 4)));
            Assert.Equal((uint)sampleCount, BinaryPrimitives.ReadUInt32BigEndian(nonLoopBytes.AsSpan(4, 4)));
            // Must include trailing silence frames after sampleCount
            Assert.True(nonLoopBytes.Length > 8 + (sampleCount * 4));

            string loopOut = Path.Combine(dir, "loop.btsnd");
            BtsndConverter.ConvertWavToBtsnd(wavPath, loopOut, loop: true);
            byte[] loopBytes = File.ReadAllBytes(loopOut);

            Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(loopBytes.AsSpan(0, 4)));
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32BigEndian(loopBytes.AsSpan(4, 4)));
            Assert.Equal(8 + (sampleCount * 4), loopBytes.Length);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void WritePcm16StereoWav(string path, int sampleRate, int frames)
    {
        int dataSize = frames * 4;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataSize);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)2); // Stereo
        bw.Write(sampleRate);
        bw.Write(sampleRate * 4);
        bw.Write((short)4);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataSize);
        for (int i = 0; i < frames; i++)
        {
            bw.Write((short)1000);
            bw.Write((short)-1000);
        }
    }
}
