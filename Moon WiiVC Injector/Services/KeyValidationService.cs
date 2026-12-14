using System;
using System.Security.Cryptography;
using System.Text;
using Moon_WiiVC_Injector.Models;

namespace Moon_WiiVC_Injector.Services;

/// <summary>
/// Validates Wii U encryption keys (Common Key, Base Title Key, Ancast Key) using their expected MD5 hashes.
/// </summary>
internal static class KeyValidationService
{
    private const string CommonKeyExpectedHash = "35-AC-59-94-97-22-79-33-1D-97-09-4F-A2-FB-97-FC";
    private const string AncastKeyExpectedHash = "31-8D-1F-9D-98-FB-08-E7-7C-7F-E1-77-AA-49-05-43";

    public static bool IsCommonKeyValid(string? key) => ValidateKeyHash(key, CommonKeyExpectedHash);

    public static bool IsAncastKeyValid(string? key) => ValidateKeyHash(key, AncastKeyExpectedHash);

    public static BaseGameInfo? ResolveBaseFromTitleKey(string? titleKey)
    {
        if (string.IsNullOrWhiteSpace(titleKey))
            return null;

        return BaseGameInfo.FindByKeyHash(ComputeKeyMd5(titleKey));
    }

    public static string ComputeKeyMd5(string key)
    {
        byte[] data = MD5.HashData(Encoding.ASCII.GetBytes(key.Trim().ToUpperInvariant()));
        return BitConverter.ToString(data);
    }

    private static bool ValidateKeyHash(string? key, string expectedHash)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;

        return string.Equals(ComputeKeyMd5(key), expectedHash, StringComparison.OrdinalIgnoreCase);
    }
}
