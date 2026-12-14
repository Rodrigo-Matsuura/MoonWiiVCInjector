using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Moon_WiiVC_Injector.Core.NusPacker;
using Xunit;

namespace Moon_WiiVC_Injector.Tests;

public sealed class NusPackerTests
{
    private const string TestCommonKey = "D7B00402659BA2ABD2CB0DB27FA2B656";

    [Fact]
    public async Task PackAsync_RoundTrip_VerifiesTicketTmdFstHashesAndDeterministicOrder()
    {
        string workDir = Path.Combine(Path.GetTempPath(), "moon_test_nus_" + Guid.NewGuid().ToString("N"));
        try
        {
            string inDir = Path.Combine(workDir, "input");
            string outDir = Path.Combine(workDir, "output");
            byte[] metaXmlBytes = Encoding.UTF8.GetBytes("<menu><longname_en>Super Smash Bros. Brawl</longname_en></menu>");
            byte[] iconBytes = RandomNumberGenerator.GetBytes(18 + (128 * 128 * 4) + 26);
            // Exact multiple of 16 * 0xFC00 (16 hash blocks) to stress H0/H1/H2/H3 ceiling division edge case
            byte[] nfsBytes = RandomNumberGenerator.GetBytes(16 * 0xFC00);

            CreateMinimalWiiVcTree(inDir, "0005000252534250", "52534250", metaXmlBytes, iconBytes, nfsBytes);

            await NusPackerEngine.PackAsync(inDir, outDir, TestCommonKey);

            // 1. Decrypt title key from title.tik
            byte[] tik = File.ReadAllBytes(Path.Combine(outDir, "title.tik"));
            byte[] tmd = File.ReadAllBytes(Path.Combine(outDir, "title.tmd"));
            Assert.Equal(0x350, tik.Length);
            Assert.True(File.Exists(Path.Combine(outDir, "title.cert")));

            byte[] encTitleKey = tik.AsSpan(0x1BF, 16).ToArray();
            byte[] tikTitleId = tik.AsSpan(0x1DC, 8).ToArray();
            Assert.Equal("0005000252534250", Convert.ToHexString(tikTitleId));

            byte[] titleKeyIv = new byte[16];
            tikTitleId.CopyTo(titleKeyIv, 0);
            using var aes = Aes.Create();
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.None;
            aes.Key = Convert.FromHexString(TestCommonKey);
            byte[] decTitleKey = aes.DecryptCbc(encTitleKey, titleKeyIv, PaddingMode.None);
            Assert.Equal(NusPackerSettings.DefaultEncryptionKey, Convert.ToHexString(decTitleKey));

            // 2. Verify TMD ContentInfo SHA256 and TMD header SHA256
            short contentCount = BinaryPrimitives.ReadInt16BigEndian(tmd.AsSpan(0x1DE, 2));
            Assert.True(contentCount >= 6);
            byte[] tmdHeaderSha2 = tmd.AsSpan(0x1E4, 32).ToArray();
            byte[] contentInfosData = tmd.AsSpan(0x204, 0x40 * 0x24).ToArray();
            Assert.Equal(SHA256.HashData(contentInfosData), tmdHeaderSha2);

            byte[] contentRecordsData = tmd.AsSpan(0xB04, contentCount * 48).ToArray();
            byte[] contentInfo0Sha2 = tmd.AsSpan(0x204 + 4, 32).ToArray();
            Assert.Equal(SHA256.HashData(contentRecordsData), contentInfo0Sha2);

            // 3. Decrypt every content and verify SHA-1 / H0 / H1 / H2 / H3
            aes.Key = decTitleKey;
            var decryptedContents = new Dictionary<int, byte[]>();

            for (int i = 0; i < contentCount; i++)
            {
                int off = 0xB04 + (i * 48);
                int cid = BinaryPrimitives.ReadInt32BigEndian(tmd.AsSpan(off, 4));
                short ctype = BinaryPrimitives.ReadInt16BigEndian(tmd.AsSpan(off + 6, 2));
                long csize = BinaryPrimitives.ReadInt64BigEndian(tmd.AsSpan(off + 8, 8));
                byte[] csha1 = tmd.AsSpan(off + 16, 20).ToArray();
                bool isHashed = (ctype & 2) != 0;

                byte[] appData = File.ReadAllBytes(Path.Combine(outDir, $"{cid:X8}.app"));
                Assert.Equal(csize, appData.Length);

                if (!isHashed)
                {
                    byte[] iv = new byte[16];
                    BinaryPrimitives.WriteInt16BigEndian(iv.AsSpan(0, 2), (short)cid);
                    byte[] dec = aes.DecryptCbc(appData, iv, PaddingMode.None);
                    Assert.Equal(csha1, SHA1.HashData(dec));
                    decryptedContents[cid] = dec;
                }
                else
                {
                    byte[] h3 = File.ReadAllBytes(Path.Combine(outDir, $"{cid:X8}.h3"));
                    Assert.Equal(csha1, SHA1.HashData(h3));

                    int blocks = appData.Length / 0x10000;
                    using var plainOut = new MemoryStream(blocks * 0xFC00);
                    for (int b = 0; b < blocks; b++)
                    {
                        byte[] iv = new byte[16];
                        BinaryPrimitives.WriteInt16BigEndian(iv.AsSpan(0, 2), (short)cid);
                        byte[] decHashes = aes.DecryptCbc(appData.AsSpan(b * 0x10000, 0x400), iv, PaddingMode.None);
                        decHashes[1] ^= (byte)cid;

                        byte[] chunkIv = decHashes.AsSpan((b % 16) * 20, 16).ToArray();
                        byte[] decData = aes.DecryptCbc(appData.AsSpan(b * 0x10000 + 0x400, 0xFC00), chunkIv, PaddingMode.None);
                        Assert.Equal(decHashes.AsSpan((b % 16) * 20, 20).ToArray(), SHA1.HashData(decData));
                        plainOut.Write(decData);
                    }
                    decryptedContents[cid] = plainOut.ToArray();
                }
            }

            // 4. Parse decrypted FST and verify deterministic alphabetical ordering (code, content, meta) + exact file recovery
            byte[] fst = decryptedContents[0];
            int fstContentCount = BinaryPrimitives.ReadInt32BigEndian(fst.AsSpan(8, 4));
            int entriesStart = 0x20 + (fstContentCount * 0x20);
            int entryCount = BinaryPrimitives.ReadInt32BigEndian(fst.AsSpan(entriesStart + 8, 4));
            int stringsStart = entriesStart + (entryCount * 0x10);

            var topLevelDirs = new List<string>();
            byte[]? extractedMetaXml = null;
            byte[]? extractedIcon = null;

            for (int e = 1; e < entryCount; e++)
            {
                int eo = entriesStart + (e * 0x10);
                byte type = fst[eo];
                int nameOff = (fst[eo + 1] << 16) | (fst[eo + 2] << 8) | fst[eo + 3];
                int val1 = BinaryPrimitives.ReadInt32BigEndian(fst.AsSpan(eo + 4, 4));
                int val2 = BinaryPrimitives.ReadInt32BigEndian(fst.AsSpan(eo + 8, 4));
                short cid = BinaryPrimitives.ReadInt16BigEndian(fst.AsSpan(eo + 14, 2));

                int end = Array.IndexOf(fst, (byte)0, stringsStart + nameOff);
                string name = Encoding.ASCII.GetString(fst, stringsStart + nameOff, end - (stringsStart + nameOff));

                if ((type & 1) != 0 && val1 == 0)
                    topLevelDirs.Add(name);

                if (name == "meta.xml")
                    extractedMetaXml = decryptedContents[cid].AsSpan(val1 << 5, val2).ToArray();
                else if (name == "iconTex.tga")
                    extractedIcon = decryptedContents[cid].AsSpan(val1 << 5, val2).ToArray();
            }

            Assert.Equal(["code", "content", "meta"], topLevelDirs);
            Assert.Equal(metaXmlBytes, extractedMetaXml);
            Assert.Equal(iconBytes, extractedIcon);
        }
        finally
        {
            if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
        }
    }

    [Fact]
    public async Task PackAsync_ParallelInvocations_DoNotCorruptFstOrContentState()
    {
        string workDir = Path.Combine(Path.GetTempPath(), "moon_test_parallel_" + Guid.NewGuid().ToString("N"));
        try
        {
            string in1 = Path.Combine(workDir, "in1");
            string in2 = Path.Combine(workDir, "in2");
            string out1 = Path.Combine(workDir, "out1");
            string out2 = Path.Combine(workDir, "out2");

            CreateMinimalWiiVcTree(in1, "0005000241414141", "41414141", Encoding.UTF8.GetBytes("<menu>A</menu>"), new byte[128], new byte[4096]);
            CreateMinimalWiiVcTree(in2, "0005000242424242", "42424242", Encoding.UTF8.GetBytes("<menu>BBBBBB</menu>"), new byte[256], new byte[8192]);

            await Task.WhenAll(
                NusPackerEngine.PackAsync(in1, out1, TestCommonKey),
                NusPackerEngine.PackAsync(in2, out2, TestCommonKey));

            byte[] tmd1 = File.ReadAllBytes(Path.Combine(out1, "title.tmd"));
            byte[] tmd2 = File.ReadAllBytes(Path.Combine(out2, "title.tmd"));
            Assert.Equal("0005000241414141", Convert.ToHexString(tmd1.AsSpan(0x18C, 8)));
            Assert.Equal("0005000242424242", Convert.ToHexString(tmd2.AsSpan(0x18C, 8)));
        }
        finally
        {
            if (Directory.Exists(workDir)) Directory.Delete(workDir, true);
        }
    }

    private static void CreateMinimalWiiVcTree(string inDir, string titleId, string groupId, byte[] metaXml, byte[] iconBytes, byte[] nfsBytes)
    {
        Directory.CreateDirectory(Path.Combine(inDir, "code"));
        Directory.CreateDirectory(Path.Combine(inDir, "meta"));
        Directory.CreateDirectory(Path.Combine(inDir, "content"));

        File.WriteAllText(Path.Combine(inDir, "code", "app.xml"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <app type="complex" access="777">
              <version type="unsignedInt" length="4">16</version>
              <os_version type="hexBinary" length="8">000500101000400A</os_version>
              <title_id type="hexBinary" length="8">{titleId}</title_id>
              <title_version type="hexBinary" length="2">0000</title_version>
              <sdk_version type="unsignedInt" length="4">21204</sdk_version>
              <app_type type="hexBinary" length="4">8000002E</app_type>
              <group_id type="hexBinary" length="4">{groupId}</group_id>
              <os_mask type="hexBinary" length="32">0000000000000000000000000000000000000000000000000000000000000000</os_mask>
              <common_id type="hexBinary" length="8">0000000000000000</common_id>
            </app>
            """);
        File.WriteAllText(Path.Combine(inDir, "code", "cos.xml"), "<cos/>");
        File.WriteAllBytes(Path.Combine(inDir, "code", "frisbiiU.rpx"), new byte[2048]);
        File.WriteAllBytes(Path.Combine(inDir, "meta", "meta.xml"), metaXml);
        File.WriteAllBytes(Path.Combine(inDir, "meta", "iconTex.tga"), iconBytes);
        File.WriteAllBytes(Path.Combine(inDir, "content", "hif_000000.nfs"), nfsBytes);
    }
}
