using System;
using System.IO;
using Moon_WiiVC_Injector.Services;

namespace Moon_WiiVC_Injector;

internal static class FileUtil
{
    public static void SafeDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warning($"[FileUtil] Failed to delete directory '{path}': {ex.Message}");
        }
    }

    public static void SafeDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warning($"[FileUtil] Failed to delete file '{path}': {ex.Message}");
        }
    }
}
