using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Moon_WiiVC_Injector.Services;

internal sealed record DiscMetadata(
    int TitleIdInt,
    string TitleIdHex,
    string TitleIdText,
    string CucholixRepoId,
    string InternalGameName,
    long GameType,
    bool IsWbfs);

/// <summary>
/// Reads disc header metadata (Title ID, internal name, platform magic) from Wii/GameCube ISO, WBFS, NASOS, and DOL files.
/// </summary>
internal static class DiscMetadataReader
{
    public const long WiiGameType = 2745048157;
    public const long GcGameType = 4440324665927270400;

    public static DiscMetadata Read(string filePath, string systemType)
    {
        using var fs = File.OpenRead(filePath);
        return Read(fs, systemType);
    }

    public static DiscMetadata Read(Stream stream, string systemType)
    {
        byte[] idBytes = new byte[4];
        stream.Position = 0;
        stream.ReadExactly(idBytes);

        int titleIdInt = BitConverter.ToInt32(idBytes);
        string idString = Encoding.ASCII.GetString(idBytes);

        bool isWbfs = false;
        long gameType = 0;
        string internalGameName = string.Empty;
        string cucholixRepoId = string.Empty;

        if (idString == "WBFS")
        {
            isWbfs = true;
            stream.Position = 0x200;
            stream.ReadExactly(idBytes);
            titleIdInt = BitConverter.ToInt32(idBytes);

            stream.Position = 0x218;
            byte[] tempLong = new byte[8];
            stream.ReadExactly(tempLong);
            gameType = BitConverter.ToInt64(tempLong);

            stream.Position = 0x220;
            internalGameName = ReadNullTerminatedString(stream);

            stream.Position = 0x200;
            cucholixRepoId = ReadNullTerminatedString(stream);
            if (cucholixRepoId.Length > 6) cucholixRepoId = cucholixRepoId[..6];
        }
        else if (titleIdInt == 65536 || systemType == "dol")
        {
            stream.Position = 0x2A0;
            stream.ReadExactly(idBytes);
            titleIdInt = BitConverter.ToInt32(idBytes);
            internalGameName = "N/A";
        }
        else
        {
            uint startOffset = idString switch
            {
                "WII5" => 0x1182800u,
                "WII9" => 0x1FB5000u,
                "GCML" => 0x2B8800u,
                _ => 0u
            };

            stream.Position = startOffset;
            stream.ReadExactly(idBytes);
            titleIdInt = BitConverter.ToInt32(idBytes);

            stream.Position = startOffset + 0x18;
            byte[] tempLong = new byte[8];
            stream.ReadExactly(tempLong);
            gameType = BitConverter.ToInt64(tempLong);

            stream.Position = startOffset + 0x20;
            internalGameName = ReadNullTerminatedString(stream);

            stream.Position = startOffset + 0x00;
            cucholixRepoId = ReadNullTerminatedString(stream);
            if (cucholixRepoId.Length > 6) cucholixRepoId = cucholixRepoId[..6];
        }

        byte[] titleIdBytes = BitConverter.GetBytes(titleIdInt);
        if (!BitConverter.IsLittleEndian)
        {
            Array.Reverse(titleIdBytes);
        }

        string titleIdHex = Convert.ToHexString(titleIdBytes);
        string titleIdText = systemType == "dol"
            ? "BOOT"
            : Encoding.ASCII.GetString(Convert.FromHexString(titleIdHex));

        return new DiscMetadata(titleIdInt, titleIdHex, titleIdText, cucholixRepoId, internalGameName, gameType, isWbfs);
    }

    public static bool IsValidGameCubeDisc(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        byte[] magic = new byte[4];
        fs.ReadExactly(magic);
        string idStr = Encoding.ASCII.GetString(magic);
        uint startOffset = idStr == "GCML" ? 0x2B8800u : 0u;

        fs.Position = startOffset + 0x18;
        byte[] typeBytes = new byte[8];
        fs.ReadExactly(typeBytes);
        return BitConverter.ToInt64(typeBytes) == GcGameType;
    }

    private static string ReadNullTerminatedString(Stream stream)
    {
        List<byte> bytes = [];
        int b;
        while (stream.Position < stream.Length && (b = stream.ReadByte()) > 0)
        {
            bytes.Add((byte)b);
        }
        return Encoding.UTF8.GetString([.. bytes]);
    }
}
