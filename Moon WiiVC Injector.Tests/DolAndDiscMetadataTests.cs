using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using Moon_WiiVC_Injector.Core;
using Moon_WiiVC_Injector.Services;
using Xunit;

namespace Moon_WiiVC_Injector.Tests;

public sealed class DolAndDiscMetadataTests
{
    [Fact]
    public void DolPatcher_PatchVideoMode_PatchesNtscToPalAndBack()
    {
        string path = Path.Combine(Path.GetTempPath(), "moon_test_dol_" + Guid.NewGuid().ToString("N") + ".dol");
        try
        {
            byte[] dol = new byte[0x200];
            // Place synthetic GXRModeObj at 0x110 (mode byte at 0x113, fbWidth at 0x114)
            int fbWidthOff = 0x114;
            dol[fbWidthOff - 1] = 0x00; // NTSC 480i
            BinaryPrimitives.WriteUInt16BigEndian(dol.AsSpan(fbWidthOff, 2), 640);      // fbWidth
            BinaryPrimitives.WriteUInt16BigEndian(dol.AsSpan(fbWidthOff + 2, 2), 480);  // efbHeight
            BinaryPrimitives.WriteUInt16BigEndian(dol.AsSpan(fbWidthOff + 4, 2), 480);  // xfbHeight
            BinaryPrimitives.WriteUInt16BigEndian(dol.AsSpan(fbWidthOff + 6, 2), 40);   // viXOrigin
            BinaryPrimitives.WriteUInt16BigEndian(dol.AsSpan(fbWidthOff + 8, 2), 0);    // viYOrigin
            BinaryPrimitives.WriteUInt16BigEndian(dol.AsSpan(fbWidthOff + 10, 2), 640); // viWidth
            File.WriteAllBytes(path, dol);

            int patched = DolPatcher.PatchVideoMode(path, VideoPatchMode.NtscToPal);
            Assert.Equal(1, patched);
            byte[] afterPal = File.ReadAllBytes(path);
            Assert.Equal(0x14, afterPal[fbWidthOff - 1]); // EURGB60 / PAL60 480i

            int patchedBack = DolPatcher.PatchVideoMode(path, VideoPatchMode.PalToNtsc);
            Assert.Equal(1, patchedBack);
            byte[] afterNtsc = File.ReadAllBytes(path);
            Assert.Equal(0x00, afterNtsc[fbWidthOff - 1]); // NTSC 480i
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void DiscMetadataReader_ReadsWiiIsoAndWbfsHeadersAccurately()
    {
        // Synthetic Wii ISO
        byte[] wiiIso = new byte[0x100];
        Encoding.ASCII.GetBytes("RSBP01").CopyTo(wiiIso, 0x00);
        BitConverter.GetBytes(DiscMetadataReader.WiiGameType).CopyTo(wiiIso, 0x18);
        Encoding.UTF8.GetBytes("Super Smash Bros. Brawl").CopyTo(wiiIso, 0x20);

        using (var ms = new MemoryStream(wiiIso))
        {
            DiscMetadata meta = DiscMetadataReader.Read(ms, "wii");
            Assert.Equal("RSBP", meta.TitleIdText);
            Assert.Equal("52534250", meta.TitleIdHex);
            Assert.Equal("RSBP01", meta.CucholixRepoId);
            Assert.Equal("Super Smash Bros. Brawl", meta.InternalGameName);
            Assert.Equal(DiscMetadataReader.WiiGameType, meta.GameType);
            Assert.False(meta.IsWbfs);
        }

        // Synthetic WBFS
        byte[] wbfs = new byte[0x300];
        Encoding.ASCII.GetBytes("WBFS").CopyTo(wbfs, 0x00);
        Encoding.ASCII.GetBytes("GZLP01").CopyTo(wbfs, 0x200);
        BitConverter.GetBytes(DiscMetadataReader.GcGameType).CopyTo(wbfs, 0x218);
        Encoding.UTF8.GetBytes("The Wind Waker").CopyTo(wbfs, 0x220);

        using (var ms = new MemoryStream(wbfs))
        {
            DiscMetadata meta = DiscMetadataReader.Read(ms, "gcn");
            Assert.Equal("GZLP", meta.TitleIdText);
            Assert.Equal("475A4C50", meta.TitleIdHex);
            Assert.Equal("GZLP01", meta.CucholixRepoId);
            Assert.Equal("The Wind Waker", meta.InternalGameName);
            Assert.Equal(DiscMetadataReader.GcGameType, meta.GameType);
            Assert.True(meta.IsWbfs);
        }
    }
}
