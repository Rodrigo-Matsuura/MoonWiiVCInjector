using System;
using System.IO;
using System.Text;
using SkiaSharp;
using Xunit;

namespace Moon_WiiVC_Injector.Tests;

public sealed class TgaReaderTests
{
    private static readonly byte[] ExpectedFooter =
    [
        0, 0, 0, 0, 0, 0, 0, 0,
        (byte)'T', (byte)'R', (byte)'U', (byte)'E', (byte)'V', (byte)'I', (byte)'S', (byte)'I', (byte)'O', (byte)'N',
        (byte)'-', (byte)'X', (byte)'F', (byte)'I', (byte)'L', (byte)'E', (byte)'.', 0
    ];

    [Fact]
    public void SaveAsTga_32BitIcon_WritesWiiUDescriptorUnpremulPixelsAndTga2Footer()
    {
        string dir = Path.Combine(Path.GetTempPath(), "moon_test_tga_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var src = new SKBitmap(new SKImageInfo(256, 256, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(src))
            {
                canvas.Clear(new SKColor(200, 100, 50, 128));
            }

            string outPath = Path.Combine(dir, "iconTex.tga");
            TgaReader.SaveAsTga(src, outPath, 128, 128, 32);

            byte[] data = File.ReadAllBytes(outPath);
            Assert.Equal(18 + (128 * 128 * 4) + 26, data.Length);
            Assert.Equal(2, data[2]);   // uncompressed true-color
            Assert.Equal(32, data[16]); // 32-bit
            Assert.Equal(8, data[17]);  // 8-bit alpha descriptor

            // Verify straight (unpremultiplied) BGRA pixel (B=50, G=100, R~200, A=128)
            Assert.InRange(data[18], (byte)48, (byte)52);
            Assert.InRange(data[19], (byte)98, (byte)102);
            Assert.InRange(data[20], (byte)197, (byte)202);
            Assert.Equal(128, data[21]);

            // Mandatory 26-byte TGA 2.0 footer for Wii U Menu validation
            Assert.Equal(ExpectedFooter, data[^26..]);

            using var reloaded = TgaReader.LoadTga(outPath);
            Assert.Equal(128, reloaded.Width);
            Assert.Equal(128, reloaded.Height);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SaveAsTga_24BitBanner_WritesZeroDescriptorAndTga2Footer()
    {
        string dir = Path.Combine(Path.GetTempPath(), "moon_test_tga24_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var src = new SKBitmap(new SKImageInfo(64, 36, SKColorType.Bgra8888, SKAlphaType.Opaque));
            using (var canvas = new SKCanvas(src))
            {
                canvas.Clear(new SKColor(10, 20, 30, 255));
            }

            string outPath = Path.Combine(dir, "bootTvTex.tga");
            TgaReader.SaveAsTga(src, outPath, 64, 36, 24);

            byte[] data = File.ReadAllBytes(outPath);
            Assert.Equal(18 + (64 * 36 * 3) + 26, data.Length);
            Assert.Equal(24, data[16]);
            Assert.Equal(0, data[17]);
            Assert.Equal(ExpectedFooter, data[^26..]);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
