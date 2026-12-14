using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moon_WiiVC_Injector.Core;
using Moon_WiiVC_Injector.Models;
using Moon_WiiVC_Injector.Properties;
using Moon_WiiVC_Injector.Services;
using Moon_WiiVC_Injector.Utilities;
using SkiaSharp;

namespace Moon_WiiVC_Injector.ViewModels;

internal sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    private const long WiiGameType = 2745048157;
    private const long GCGameType = 4440324665927270400;

    private const string CommonKeyExpectedHash = "35-AC-59-94-97-22-79-33-1D-97-09-4F-A2-FB-97-FC";
    private const string AncastKeyExpectedHash = "31-8D-1F-9D-98-FB-08-E7-7C-7F-E1-77-AA-49-05-43";

    private static string TempRootPath => Path.TrimEndingDirectorySeparator(Settings.Default.GetEffectiveTempPath()) + Path.DirectorySeparatorChar;
    private static string TempSourcePath => Path.Combine(TempRootPath, "SOURCETEMP") + Path.DirectorySeparatorChar;
    private static string TempBuildPath => Path.Combine(TempRootPath, "BUILDDIR") + Path.DirectorySeparatorChar;
    private static string TempToolsPath => Path.Combine(TempRootPath, "TOOLDIR") + Path.DirectorySeparatorChar;
    private static readonly string JNUSToolDownloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "JNUSToolDownloads") + Path.DirectorySeparatorChar;

    private static string TempIconPath => Path.Combine(TempSourcePath, "iconTex.png");
    private static string TempBannerPath => Path.Combine(TempSourcePath, "bootTvTex.png");
    private static string TempDrcPath => Path.Combine(TempSourcePath, "bootDrcTex.png");
    private static string TempLogoPath => Path.Combine(TempSourcePath, "bootLogoTex.png");
    private static string TempSoundWavPath => Path.Combine(TempSourcePath, "bootSound.wav");
    private static string TempSoundBtsndPath => Path.Combine(TempSourcePath, "bootSound.btsnd");

    private readonly IDialogService _dialogService;
    private readonly Lock _logLock = new();
    private readonly StringBuilder _logBuffer = new(16384);
    private bool _logFlushScheduled;
    private Task _setupTask;
    private CancellationTokenSource? _buildCts;

    // Internal resolution fields
    private string _systemType = "wii";
    private string _titleIdHex = string.Empty;
    private string _titleIdText = string.Empty;
    private string _internalGameName = string.Empty;
    private string _cucholixRepoId = string.Empty;
    private string _selectedGamePath = string.Empty;
    private string _resolvedSoundPath = string.Empty;
    private int _titleIdInt;
    private long _gameType;
    private bool _flagGameSpecified;
    private bool _flagIconSpecified;
    private bool _flagBannerSpecified;
    private bool _flagDrcSpecified;
    private bool _flagLogoSpecified;
    private bool _flagBootSoundSpecified;
    private bool _flagGc2Specified;
    private bool _flagWbfs;

    // Observable Properties: System Type Selection
    public bool IsWiiRetail
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnIsWiiRetailChanged(value);
            }
        }
    } = true;

    public bool IsWiiHomebrew
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnIsWiiHomebrewChanged(value);
            }
        }
    }

    public bool IsGCRetail
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnIsGCRetailChanged(value);
            }
        }
    }

    public bool IsWiiNAND
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnIsWiiNANDChanged(value);
            }
        }
    }

    // Observable Properties: Source Files
    public string GameSourceText
    {
        get;
        set => SetProperty(ref field, value);
    } = "Game file has not been specified";

    public string IconSourceText
    {
        get;
        set => SetProperty(ref field, value);
    } = "Icon has not been specified";

    public string BannerSourceText
    {
        get;
        set => SetProperty(ref field, value);
    } = "Banner has not been specified";

    public string GC2SourceText
    {
        get;
        set => SetProperty(ref field, value);
    } = "N/A";

    public string BootSoundText
    {
        get;
        set => SetProperty(ref field, value);
    } = "Boot Sound has not been specified";

    public string LogoSourceText
    {
        get;
        set => SetProperty(ref field, value);
    } = "Boot Logo has not been specified";

    public string DrcSourceText
    {
        get;
        set => SetProperty(ref field, value);
    } = "GamePad Banner has not been specified";

    // Observable Properties: Previews
    public Bitmap? IconPreview
    {
        get;
        set => SetProperty(ref field, value);
    }

    public Bitmap? BannerPreview
    {
        get;
        set => SetProperty(ref field, value);
    }

    public Bitmap? LogoPreview
    {
        get;
        set => SetProperty(ref field, value);
    }

    public Bitmap? DrcPreview
    {
        get;
        set => SetProperty(ref field, value);
    }

    // Observable Properties: Game Metadata
    public string InternalGameNameDisplay
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public string InternalGameIDDisplay
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public string PackedTitleLine1
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPackedTitleLine1Changed();
            }
        }
    } = string.Empty;

    public string PackedTitleLine2
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public bool EnablePackedLine2
    {
        get;
        set => SetProperty(ref field, value);
    }

    public string PackedTitleIDLine
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPackedTitleIDLineChanged();
            }
        }
    } = string.Empty;

    // Observable Properties: Emulation / Controller
    public bool NoGamePadEmu
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && value)
            {
                LrPatch = false;
                OnPropertyChanged(nameof(CanUseLrPatch));
            }
        }
    } = true;

    public bool ForceCC
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                if (value)
                {
                    DisableTrimming = false;
                }
                OnPropertyChanged(nameof(CanUseLrPatch));
                OnPropertyChanged(nameof(CanDisableTrimming));
            }
        }
    }

    public bool CcEmu
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(CanUseLrPatch));
            }
        }
    }

    public bool ForceNoCC
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && value)
            {
                LrPatch = false;
                OnPropertyChanged(nameof(CanUseLrPatch));
            }
        }
    }

    public bool HorWiiMote
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && value)
            {
                LrPatch = false;
                OnPropertyChanged(nameof(CanUseLrPatch));
            }
        }
    }

    public bool VerWiiMote
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && value)
            {
                LrPatch = false;
                OnPropertyChanged(nameof(CanUseLrPatch));
            }
        }
    }

    public bool LrPatch
    {
        get;
        set => SetProperty(ref field, value);
    }

    // Observable Properties: Advanced Options
    public bool Wiimmfi
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                if (value) DisableTrimming = false;
                OnPropertyChanged(nameof(CanDisableTrimming));
            }
        }
    }

    public bool WiiVMC
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                if (value) DisableTrimming = false;
                OnPropertyChanged(nameof(CanDisableTrimming));
            }
        }
    }

    public int WiiVmcModeIndex
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool DisableGamePad
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool DisableTrimming
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool DisableNintendontAutoboot
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool C2WPatchFlag
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnC2WPatchFlagChanged();
            }
        }
    }

    public bool ToggleBootSoundLoop
    {
        get;
        set => SetProperty(ref field, value);
    }

    // Observable Properties: Base Game & Keys
    public BaseGameInfo SelectedBase
    {
        get;
        set => SetProperty(ref field, value);
    } = BaseGameInfo.USA;

    public string WiiUCommonKey
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                ValidateKeys();
            }
        }
    } = string.Empty;

    public string TitleKey
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                ValidateKeys();
            }
        }
    } = string.Empty;

    public string AncastKey
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                ValidateKeys();
            }
        }
    } = string.Empty;

    public bool IsCommonKeyValid
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool IsTitleKeyValid
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool IsAncastKeyValid
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool IsCommonKeyReadOnly
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(CanSaveCommonKey));
            }
        }
    }

    public bool IsTitleKeyReadOnly
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(CanSaveTitleKey));
            }
        }
    }

    public bool IsAncastKeyReadOnly
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(CanSaveAncastKey));
            }
        }
    }

    public string CommonKeyStatusText
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public string CommonKeyStatusColor
    {
        get;
        set => SetProperty(ref field, value);
    } = "#7f8c8d";

    public string CommonKeyBorderBrush
    {
        get;
        set => SetProperty(ref field, value);
    } = "#a0a0a0";

    public string TitleKeyStatusText
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public string TitleKeyStatusColor
    {
        get;
        set => SetProperty(ref field, value);
    } = "#7f8c8d";

    public string TitleKeyBorderBrush
    {
        get;
        set => SetProperty(ref field, value);
    } = "#a0a0a0";

    public string AncastKeyStatusText
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public string AncastKeyStatusColor
    {
        get;
        set => SetProperty(ref field, value);
    } = "#7f8c8d";

    public string AncastKeyBorderBrush
    {
        get;
        set => SetProperty(ref field, value);
    } = "#a0a0a0";

    public bool CanSaveCommonKey => !IsCommonKeyReadOnly && IsCommonKeyValid;
    public bool CanSaveTitleKey => !IsTitleKeyReadOnly && IsTitleKeyValid;
    public bool CanSaveAncastKey => !IsAncastKeyReadOnly && IsAncastKeyValid;

    // Observable Properties: Checklist & Build Status
    public bool SourceCheck
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool MetaCheck
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool KeysCheck
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool AdvanceCheck
    {
        get;
        set => SetProperty(ref field, value);
    } = true;

    public bool CanBuild
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool IsBuilding
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool CanCancel
    {
        get;
        set => SetProperty(ref field, value);
    }

    public double BuildProgress
    {
        get;
        set => SetProperty(ref field, value);
    }

    public string BuildStatus
    {
        get;
        set => SetProperty(ref field, value);
    } = "Ready";

    public string LogOutput
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public bool IsRepoDownloading
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(CanRetryDownloadRepo));
                OnPropertyChanged(nameof(RepoDownloadButtonText));
            }
        }
    }

    public bool RepoDownloadFailed
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(CanRetryDownloadRepo));
                OnPropertyChanged(nameof(RepoDownloadButtonText));
            }
        }
    }

    // UI Capability bindings
    public string WindowTitle => $"Moon WiiVC Injector - [{GetType().Assembly.GetName().Version?.ToString(3) ?? "3.1.0"}]";
    public bool CanSelectGame => !IsWiiNAND;
    public bool IsGCSelected => IsGCRetail;
    public bool IsWiiRetailSelected => IsWiiRetail;
    public bool IsGamePadEmuEnabled => IsWiiRetail || IsWiiNAND;
    public bool CanUseLrPatch => IsGamePadEmuEnabled && (CcEmu || ForceCC);
    public bool CanDisableTrimming => IsWiiRetail && !ForceCC && !Wiimmfi && !WiiVMC;
    public bool CanDownloadRepo => IsWiiRetail || IsGCRetail || IsWiiNAND;
    public bool CanRetryDownloadRepo => (IsWiiRetail || IsGCRetail || IsWiiNAND) && _flagGameSpecified && (RepoDownloadFailed || !_flagIconSpecified || !_flagBannerSpecified) && !IsRepoDownloading;
    public string RepoDownloadButtonText
    {
        get
        {
            if (IsRepoDownloading) return "Downloading...";
            if (RepoDownloadFailed || !_flagIconSpecified || !_flagBannerSpecified) return "Retry Download";
            return "Assets Loaded";
        }
    }
    public bool IsAncastKeyVisible => C2WPatchFlag;

    public MainViewModel(IDialogService dialogService)
    {
        _dialogService = dialogService;
        AppLogger.SetListener(AppendLogMessage);
        AppLogger.Info("Moon WiiVC Injector initialized.");
        _setupTask = SetupEnvironmentAsync(forceReextractTools: false);
        LoadStoredKeys();
    }

    private static async Task SetupEnvironmentAsync(bool forceReextractTools)
    {
        await Task.Run(() =>
        {
            AppLogger.DebugLog($"Setting up temporary environment in: {TempRootPath}");
            try { Directory.CreateDirectory(TempRootPath); } catch (Exception ex) { AppLogger.Error("Failed to create TempRootPath", ex); }

            string expectedWitBinary = OperatingSystem.IsWindows()
                ? Path.Combine(TempToolsPath, "WIT", "wit.exe")
                : OperatingSystem.IsMacOS()
                    ? Path.Combine(TempToolsPath, "WIT", "wit-mac")
                    : Path.Combine(TempToolsPath, "WIT", "wit");

            if (forceReextractTools || !File.Exists(expectedWitBinary))
            {
                try
                {
                    FileUtil.SafeDeleteDirectory(TempToolsPath);
                    const string toolResourceName = "Moon_WiiVC_Injector.Resources.TOOLDIR.zip";
                    using (var stream = typeof(MainViewModel).Assembly.GetManifestResourceStream(toolResourceName))
                    {
                        if (stream == null)
                        {
                            throw new FileNotFoundException($"Embedded tool archive '{toolResourceName}' not found.");
                        }

                        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                        archive.ExtractToDirectory(TempRootPath, overwriteFiles: true);
                    }

                    if (!OperatingSystem.IsWindows())
                    {
                        string witLinuxPath = Path.Combine(TempToolsPath, "WIT", "wit");
                        string witMacPath = Path.Combine(TempToolsPath, "WIT", "wit-mac");

                        foreach (string toolPath in new[] { witLinuxPath, witMacPath })
                        {
                            if (File.Exists(toolPath))
                            {
                                try
                                {
#pragma warning disable CA1416
                                    File.SetUnixFileMode(toolPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                                                   UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                                                   UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
#pragma warning restore CA1416
                                }
                                catch
                                {
                                    try { Process.Start("chmod", $"+x \"{toolPath}\"")?.WaitForExit(); } catch { }
                                }
                            }
                        }
                    }

                    AppLogger.DebugLog("Tool directory extracted.");
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Failed to extract tools from resources", ex);
                }
            }
            else
            {
                AppLogger.DebugLog("Cached WIT toolchain verified; skipping extraction.");
            }

            FileUtil.SafeDeleteDirectory(TempSourcePath);
            FileUtil.SafeDeleteDirectory(TempBuildPath);

            try
            {
                Directory.CreateDirectory(TempSourcePath);
                Directory.CreateDirectory(TempBuildPath);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Failed to create Source/Build directories", ex);
            }
        });
    }

    private void LoadStoredKeys()
    {
        WiiUCommonKey = Settings.Default.WiiUCommonKey?.ToUpperInvariant() ?? string.Empty;
        AncastKey = Settings.Default.AncastKey?.ToUpperInvariant() ?? string.Empty;

        string rawKey = !string.IsNullOrWhiteSpace(Settings.Default.TitleKey)
            ? Settings.Default.TitleKey
            : Settings.Default.GetTitleKeyForRegion(Settings.Default.BaseRegion);

        if (!string.IsNullOrWhiteSpace(rawKey))
        {
            byte[] data = MD5.HashData(Encoding.ASCII.GetBytes(rawKey.Trim().ToUpperInvariant()));
            string keyHash = BitConverter.ToString(data);
            var matchedBase = BaseGameInfo.FindByKeyHash(keyHash);
            if (matchedBase != null)
            {
                SelectedBase = matchedBase;
                Settings.Default.BaseRegion = matchedBase.RegionCode;
                Settings.Default.SetTitleKeyForRegion(matchedBase.RegionCode, rawKey);
            }
            else
            {
                SelectedBase = BaseGameInfo.FindByRegion(Settings.Default.BaseRegion);
            }
        }
        else
        {
            SelectedBase = BaseGameInfo.FindByRegion(Settings.Default.BaseRegion);
        }

        TitleKey = Settings.Default.GetTitleKeyForRegion(SelectedBase.RegionCode)?.ToUpperInvariant() ?? string.Empty;

        ValidateKeys();

        IsCommonKeyReadOnly = IsCommonKeyValid;
        IsTitleKeyReadOnly = IsTitleKeyValid;
        IsAncastKeyReadOnly = IsAncastKeyValid;
        OnPropertyChanged(nameof(CanSaveCommonKey));
        OnPropertyChanged(nameof(CanSaveTitleKey));
        OnPropertyChanged(nameof(CanSaveAncastKey));
    }

    private void ValidateKeys()
    {
        // 1. Common Key
        IsCommonKeyValid = ValidateKeyHash(WiiUCommonKey, CommonKeyExpectedHash);
        if (string.IsNullOrWhiteSpace(WiiUCommonKey))
        {
            CommonKeyStatusText = string.Empty;
            CommonKeyStatusColor = "#7f8c8d";
            CommonKeyBorderBrush = "#a0a0a0";
        }
        else if (IsCommonKeyValid)
        {
            CommonKeyStatusText = "✓ Valid Wii U Common Key";
            CommonKeyStatusColor = "#27ae60";
            CommonKeyBorderBrush = "#27ae60";
        }
        else
        {
            CommonKeyStatusText = "✗ Invalid Common Key";
            CommonKeyStatusColor = "#c0392b";
            CommonKeyBorderBrush = "#c0392b";
        }

        // 2. Base & Title Key
        if (string.IsNullOrWhiteSpace(TitleKey))
        {
            IsTitleKeyValid = false;
            TitleKeyStatusText = string.Empty;
            TitleKeyStatusColor = "#7f8c8d";
            TitleKeyBorderBrush = "#a0a0a0";
        }
        else
        {
            string trimmed = TitleKey.Trim().ToUpperInvariant();
            byte[] data = MD5.HashData(Encoding.ASCII.GetBytes(trimmed));
            string keyHash = BitConverter.ToString(data);

            var matchedBase = BaseGameInfo.FindByKeyHash(keyHash);
            if (matchedBase != null)
            {
                SelectedBase = matchedBase;
                IsTitleKeyValid = true;
                TitleKeyStatusText = $"✓ Title: {matchedBase.GameName} ({matchedBase.RegionCode}) | Version: {matchedBase.Version} | Title ID: {matchedBase.TitleId}";
                TitleKeyStatusColor = "#27ae60";
                TitleKeyBorderBrush = "#27ae60";
            }
            else
            {
                IsTitleKeyValid = false;
                TitleKeyStatusText = "✗ Invalid Title Key (Must match USA or EUR Rhythm Heaven base)";
                TitleKeyStatusColor = "#c0392b";
                TitleKeyBorderBrush = "#c0392b";
            }
        }

        // 3. Ancast Key
        IsAncastKeyValid = ValidateKeyHash(AncastKey, AncastKeyExpectedHash);
        if (string.IsNullOrWhiteSpace(AncastKey))
        {
            AncastKeyStatusText = string.Empty;
            AncastKeyStatusColor = "#7f8c8d";
            AncastKeyBorderBrush = "#a0a0a0";
        }
        else if (IsAncastKeyValid)
        {
            AncastKeyStatusText = "✓ Valid Wii U Ancast Key";
            AncastKeyStatusColor = "#27ae60";
            AncastKeyBorderBrush = "#27ae60";
        }
        else
        {
            AncastKeyStatusText = "✗ Invalid Ancast Key";
            AncastKeyStatusColor = "#c0392b";
            AncastKeyBorderBrush = "#c0392b";
        }

        OnPropertyChanged(nameof(CanSaveCommonKey));
        OnPropertyChanged(nameof(CanSaveTitleKey));
        OnPropertyChanged(nameof(CanSaveAncastKey));

        UpdateChecklist();
    }

    private static bool ValidateKeyHash(string key, string expectedHash)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        byte[] data = MD5.HashData(Encoding.ASCII.GetBytes(key.Trim().ToUpperInvariant()));
        string hash = BitConverter.ToString(data);
        return string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateChecklist()
    {
        SourceCheck = _flagGameSpecified && _flagIconSpecified && _flagBannerSpecified;
        MetaCheck = !string.IsNullOrEmpty(PackedTitleLine1) && PackedTitleIDLine?.Length == 16;
        AdvanceCheck = true;

        bool skipAncast = !C2WPatchFlag;
        bool requireTitleKey = !Settings.Default.OfflineMode;
        bool titleKeyOk = !requireTitleKey || IsTitleKeyValid;
        KeysCheck = skipAncast ? (IsCommonKeyValid && titleKeyOk) : (IsCommonKeyValid && titleKeyOk && IsAncastKeyValid);

        CanBuild = SourceCheck && MetaCheck && AdvanceCheck && KeysCheck && !IsBuilding;
    }

    private void OnIsWiiRetailChanged(bool value)
    {
        if (value) SetSystemType("wii");
    }

    private void OnIsWiiHomebrewChanged(bool value)
    {
        if (value) SetSystemType("dol");
    }

    private void OnIsGCRetailChanged(bool value)
    {
        if (value) SetSystemType("gcn");
    }

    private void OnIsWiiNANDChanged(bool value)
    {
        if (value)
        {
            _systemType = "wiiware";
            ApplySystemTypeDefaults();
            NotifySystemTypeChanged();
            _ = HandleWiiNandSelectionAsync();
        }
    }

    private void SetSystemType(string systemType)
    {
        _systemType = systemType;
        ApplySystemTypeDefaults();
        NotifySystemTypeChanged();
        ResetGameSelection();
    }

    private void ApplySystemTypeDefaults()
    {
        if (_systemType != "wii")
        {
            Wiimmfi = false;
            WiiVMC = false;
            DisableTrimming = false;
        }

        if (_systemType is "gcn" or "dol")
        {
            LrPatch = false;
        }
        else if (!NoGamePadEmu && !CcEmu && !HorWiiMote && !VerWiiMote && !ForceCC && !ForceNoCC)
        {
            NoGamePadEmu = true;
        }
    }

    private void NotifySystemTypeChanged()
    {
        OnPropertyChanged(nameof(CanSelectGame));
        OnPropertyChanged(nameof(IsGCSelected));
        OnPropertyChanged(nameof(IsWiiRetailSelected));
        OnPropertyChanged(nameof(IsGamePadEmuEnabled));
        OnPropertyChanged(nameof(CanUseLrPatch));
        OnPropertyChanged(nameof(CanDisableTrimming));
        OnPropertyChanged(nameof(CanDownloadRepo));
        OnPropertyChanged(nameof(CanRetryDownloadRepo));
        OnPropertyChanged(nameof(RepoDownloadButtonText));
    }

    private void ResetGameSelection()
    {
        _flagGameSpecified = false;
        _selectedGamePath = string.Empty;
        _titleIdInt = 0;
        _titleIdHex = string.Empty;
        _titleIdText = string.Empty;
        _gameType = 0;
        _cucholixRepoId = string.Empty;
        RepoDownloadFailed = false;
        IsRepoDownloading = false;

        GameSourceText = "Game file has not been specified";
        InternalGameNameDisplay = string.Empty;
        InternalGameIDDisplay = string.Empty;
        PackedTitleLine1 = string.Empty;
        PackedTitleIDLine = string.Empty;

        CleanUpAssets();
        UpdateChecklist();
    }

    private async Task HandleWiiNandSelectionAsync()
    {
        ResetGameSelection();

        var inputId = await _dialogService.PromptAsync(
            "Enter your installed Wii Channel's 4-letter Title ID. If you don't know it, open a WAD for the channel in something like ShowMiiWads to view it.",
            "Enter your WAD's Title ID", "XXXX");

        if (string.IsNullOrEmpty(inputId))
        {
            GameSourceText = "Title ID specification cancelled, reselect vWii NAND Title Launcher to specify";
            _flagGameSpecified = false;
            UpdateChecklist();
            return;
        }

        inputId = inputId.Trim().ToUpperInvariant();
        if (inputId.Length == 4)
        {
            GameSourceText = inputId;
            _flagGameSpecified = true;
            _titleIdText = inputId;
            _cucholixRepoId = inputId;

            StringBuilder sb = new(8);
            foreach (char c in _titleIdText)
            {
                sb.Append(((short)c).ToString("X2"));
            }
            _titleIdHex = sb.ToString();
            PackedTitleIDLine = "00050002" + _titleIdHex;
            PackedTitleLine1 = RemoveSpecialChars(GameTdb.GetName(_cucholixRepoId) ?? string.Empty);
            InternalGameNameDisplay = PackedTitleLine1;
            InternalGameIDDisplay = $"{inputId} / {_titleIdHex}";
            _ = FetchRepoAssetsAsync(silent: true);
        }
        else
        {
            GameSourceText = "Invalid Title ID";
            _flagGameSpecified = false;
            await _dialogService.ShowMessageAsync(
                "Only 4 characters can be used, try again. Example: The Star Fox 64 (USA) Channel's Title ID is NADE01, so you would specify NADE as the Title ID",
                "Invalid Title ID", MessageBoxButtons.Ok);
        }
        UpdateChecklist();
    }

    private void OnPackedTitleLine1Changed() => UpdateChecklist();
    private void OnPackedTitleIDLineChanged() => UpdateChecklist();
    private void OnC2WPatchFlagChanged()
    {
        OnPropertyChanged(nameof(IsAncastKeyVisible));
        UpdateChecklist();
    }

    [RelayCommand]
    public async Task SelectGameAsync()
    {
        string title = "Select game file";
        var filters = new List<FilePickerFileType>();

        if (_systemType == "wii")
        {
            title = "Select Wii game dump (ISO, WBFS, NKit, NASOS)";
            filters.Add(new FilePickerFileType("Wii Game Dumps") { Patterns = ["*.iso", "*.wbfs", "*.dec"] });
        }
        else if (_systemType == "gcn")
        {
            title = "Select GameCube game dump (ISO, GCM, NKit, NASOS)";
            filters.Add(new FilePickerFileType("GameCube Game Dumps") { Patterns = ["*.iso", "*.gcm", "*.dec"] });
        }
        else if (_systemType == "dol")
        {
            title = "Select Homebrew executable (DOL)";
            filters.Add(new FilePickerFileType("DOL Executable") { Patterns = ["*.dol"] });
        }

        var path = await _dialogService.OpenFileDialogAsync(title, [.. filters]);
        if (!string.IsNullOrEmpty(path))
        {
            await LoadGameFromFileAsync(path);
        }
    }

    private async Task LoadGameFromFileAsync(string gamePath)
    {
        await _setupTask;
        _selectedGamePath = gamePath;
        CleanUpAssets();

        GameSourceText = _selectedGamePath;
        _flagGameSpecified = true;
        byte[] idBytes = new byte[4];

        try
        {
            using (var fs = File.OpenRead(_selectedGamePath))
            {
                fs.Position = 0;
                fs.ReadExactly(idBytes);
                _titleIdInt = BitConverter.ToInt32(idBytes);
                string idString = Encoding.ASCII.GetString(idBytes);

                if (idString == "WBFS")
                {
                    _flagWbfs = true;
                    fs.Position = 0x200;
                    fs.ReadExactly(idBytes);
                    _titleIdInt = BitConverter.ToInt32(idBytes);

                    fs.Position = 0x218;
                    byte[] tempLong = new byte[8];
                    fs.ReadExactly(tempLong);
                    _gameType = BitConverter.ToInt64(tempLong);

                    fs.Position = 0x220;
                    _internalGameName = ReadNullTerminatedString(fs);

                    fs.Position = 0x200;
                    _cucholixRepoId = ReadNullTerminatedString(fs);
                    if (_cucholixRepoId.Length > 6) _cucholixRepoId = _cucholixRepoId[..6];
                }
                else
                {
                    _flagWbfs = false;
                    if (_titleIdInt == 65536 || _systemType == "dol")
                    {
                        fs.Position = 0x2A0;
                        fs.ReadExactly(idBytes);
                        _titleIdInt = BitConverter.ToInt32(idBytes);
                        _internalGameName = "N/A";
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

                        fs.Position = startOffset;
                        fs.ReadExactly(idBytes);
                        _titleIdInt = BitConverter.ToInt32(idBytes);

                        fs.Position = startOffset + 0x18;
                        byte[] tempLong = new byte[8];
                        fs.ReadExactly(tempLong);
                        _gameType = BitConverter.ToInt64(tempLong);

                        fs.Position = startOffset + 0x20;
                        _internalGameName = ReadNullTerminatedString(fs);

                        fs.Position = startOffset + 0x00;
                        _cucholixRepoId = ReadNullTerminatedString(fs);
                        if (_cucholixRepoId.Length > 6) _cucholixRepoId = _cucholixRepoId[..6];
                    }
                }
            }

            if ((_systemType == "wii" && _gameType != WiiGameType) || (_systemType == "gcn" && _gameType != GCGameType))
            {
                string err = _systemType == "wii" ? "This is not a Wii image. It will not be loaded." : "This is not a GameCube image. It will not be loaded.";
                ResetGameSelection();
                await _dialogService.ShowMessageAsync(err, "Error", MessageBoxButtons.Ok);
                return;
            }

            byte[] titleIdBytes = BitConverter.GetBytes(_titleIdInt);
            if (!BitConverter.IsLittleEndian)
            {
                Array.Reverse(titleIdBytes);
            }
            _titleIdHex = Convert.ToHexString(titleIdBytes);

            if (_systemType == "dol")
            {
                InternalGameIDDisplay = _titleIdHex;
                PackedTitleIDLine = $"00050002{_titleIdHex}";
                _titleIdText = "BOOT";
            }
            else
            {
                _titleIdText = Encoding.ASCII.GetString(Convert.FromHexString(_titleIdHex));
                InternalGameIDDisplay = $"{_titleIdText} / {_titleIdHex}";
                PackedTitleIDLine = $"00050002{_titleIdHex}";
            }

            InternalGameNameDisplay = _internalGameName;
            string? matchedDbName = GameTdb.GetName(_cucholixRepoId) ?? GameTdb.GetName(_titleIdText);
            var dbName = RemoveSpecialChars(matchedDbName ?? string.Empty);
            PackedTitleLine1 = !string.IsNullOrEmpty(dbName) ? dbName : _internalGameName;

            UpdateChecklist();

            // Auto-fetch assets from repo in the background
            _ = FetchRepoAssetsAsync(silent: true);
        }
        catch (Exception ex)
        {
            await _dialogService.ShowMessageAsync($"Failed to read game file metadata: {ex.Message}", "Error", MessageBoxButtons.Ok);
            ResetGameSelection();
        }

        UpdateChecklist();
    }

    private void CleanUpAssets()
    {
        FileUtil.SafeDeleteDirectory(TempSourcePath);
        FileUtil.SafeDeleteDirectory(TempBuildPath);
        try
        {
            Directory.CreateDirectory(TempSourcePath);
            Directory.CreateDirectory(TempBuildPath);
        }
        catch { }

        IconPreview = null;
        BannerPreview = null;
        DrcPreview = null;
        LogoPreview = null;

        _flagIconSpecified = false;
        _flagBannerSpecified = false;
        _flagDrcSpecified = false;
        _flagLogoSpecified = false;
        _flagBootSoundSpecified = false;
        _flagGc2Specified = false;
        _resolvedSoundPath = string.Empty;

        IconSourceText = "Icon has not been specified";
        BannerSourceText = "Banner has not been specified";
        DrcSourceText = "GamePad Banner has not been specified";
        LogoSourceText = "Boot Logo has not been specified";
        BootSoundText = "Boot Sound has not been specified";
        GC2SourceText = (_systemType == "gcn") ? "2nd GameCube Disc Image has not been specified" : "N/A";
    }

    private async Task<bool> ProcessImageFileAsync(string imageType, string path, string tempPath, Action<Bitmap?> setPreview, Action<string> setSourceText)
    {
        try
        {
            await _setupTask;
            if (!TgaReader.TryGetImageDimensions(path, out _, out _, out string? error))
            {
                await _dialogService.ShowMessageAsync($"The selected file for {imageType.ToLowerInvariant()} is invalid or unsupported:\n{error}", "Invalid Image", MessageBoxButtons.Ok);
                return false;
            }

            FileUtil.SafeDeleteFile(tempPath);

            if (Path.GetExtension(path).Equals(".tga", StringComparison.OrdinalIgnoreCase))
            {
                using var bmp = TgaReader.LoadTga(path);
                using var image = SKImage.FromBitmap(bmp);
                using var pngData = image.Encode(SKEncodedImageFormat.Png, 100)
                    ?? throw new InvalidOperationException("Failed to encode TGA image for preview.");
                await using var outStream = File.Create(tempPath);
                pngData.SaveTo(outStream);
            }
            else
            {
                File.Copy(path, tempPath, true);
            }

            using (var stream = File.OpenRead(tempPath))
            {
                setPreview(new Bitmap(stream));
            }

            setSourceText(path);
            return true;
        }
        catch (Exception ex)
        {
            await _dialogService.ShowMessageAsync($"Failed to load {imageType.ToLowerInvariant()}: {ex.Message}", "Error", MessageBoxButtons.Ok);
            return false;
        }
    }

    private async Task<bool> SaveSoundBytesAsync(byte[] soundBytes, string displayLabel)
    {
        await _setupTask;
        bool isWav = BtsndConverter.IsWavBytes(soundBytes);
        if (!isWav && !BtsndConverter.IsValidBtsndBytes(soundBytes))
        {
            return false;
        }

        string targetPath = isWav ? TempSoundWavPath : TempSoundBtsndPath;
        FileUtil.SafeDeleteFile(TempSoundWavPath);
        FileUtil.SafeDeleteFile(TempSoundBtsndPath);
        await File.WriteAllBytesAsync(targetPath, soundBytes);

        _resolvedSoundPath = targetPath;
        _flagBootSoundSpecified = true;
        BootSoundText = displayLabel;
        return true;
    }

    [RelayCommand]
    public async Task SelectIconAsync()
    {
        var path = await _dialogService.OpenFileDialogAsync("Select Icon Image (128x128 recommended)", [new FilePickerFileType("Images") { Patterns = ["*.png", "*.tga", "*.jpg", "*.jpeg", "*.bmp", "*.webp"] }]);
        if (!string.IsNullOrEmpty(path))
        {
            if (await ProcessImageFileAsync("Icon", path, TempIconPath, b => IconPreview = b, s => IconSourceText = s))
            {
                _flagIconSpecified = true;
                OnPropertyChanged(nameof(CanRetryDownloadRepo));
                OnPropertyChanged(nameof(RepoDownloadButtonText));
                UpdateChecklist();
            }
        }
    }

    [RelayCommand]
    public async Task SelectBannerAsync()
    {
        var path = await _dialogService.OpenFileDialogAsync("Select TV Banner Image (1280x720 recommended)", [new FilePickerFileType("Images") { Patterns = ["*.png", "*.tga", "*.jpg", "*.jpeg", "*.bmp", "*.webp"] }]);
        if (!string.IsNullOrEmpty(path))
        {
            if (await ProcessImageFileAsync("Banner", path, TempBannerPath, b => BannerPreview = b, s => BannerSourceText = s))
            {
                _flagBannerSpecified = true;
                OnPropertyChanged(nameof(CanRetryDownloadRepo));
                OnPropertyChanged(nameof(RepoDownloadButtonText));
                UpdateChecklist();
            }
        }
    }

    [RelayCommand]
    public async Task SelectGC2Async()
    {
        var path = await _dialogService.OpenFileDialogAsync("Select 2nd GameCube Disc Image", [new FilePickerFileType("GameCube Disc") { Patterns = ["*.iso", "*.gcm", "*.dec"] }]);
        if (!string.IsNullOrEmpty(path))
        {
            try
            {
                using var fs = File.OpenRead(path);
                byte[] magic = new byte[4];
                fs.ReadExactly(magic);
                string idStr = Encoding.ASCII.GetString(magic);
                uint startOffset = idStr == "GCML" ? 0x2B8800u : 0u;

                fs.Position = startOffset + 0x18;
                byte[] typeBytes = new byte[8];
                fs.ReadExactly(typeBytes);
                long gc2GameType = BitConverter.ToInt64(typeBytes);

                if (gc2GameType != GCGameType)
                {
                    await _dialogService.ShowMessageAsync("This is not a GameCube image. It will not be loaded.", "Error", MessageBoxButtons.Ok);
                    GC2SourceText = "2nd GameCube Disc Image has not been specified";
                    _flagGc2Specified = false;
                }
                else
                {
                    GC2SourceText = path;
                    _flagGc2Specified = true;
                }
            }
            catch (Exception ex)
            {
                await _dialogService.ShowMessageAsync($"Failed to read 2nd disc: {ex.Message}", "Error", MessageBoxButtons.Ok);
            }
        }
    }

    [RelayCommand]
    public async Task SelectBootSoundAsync()
    {
        var path = await _dialogService.OpenFileDialogAsync("Select Boot Sound (WAV or BTSND, max 6s)", [new FilePickerFileType("Boot Sound") { Patterns = ["*.wav", "*.btsnd"] }]);
        if (!string.IsNullOrEmpty(path))
        {
            try
            {
                await _setupTask;
                bool isWav = BtsndConverter.IsWavFile(path);
                bool isBtsnd = !isWav && BtsndConverter.IsValidBtsndFile(path);

                if (isWav || isBtsnd)
                {
                    string targetPath = isWav ? TempSoundWavPath : TempSoundBtsndPath;
                    FileUtil.SafeDeleteFile(TempSoundWavPath);
                    FileUtil.SafeDeleteFile(TempSoundBtsndPath);
                    File.Copy(path, targetPath, true);

                    _resolvedSoundPath = targetPath;
                    _flagBootSoundSpecified = true;
                    BootSoundText = path;
                }
                else
                {
                    await _dialogService.ShowMessageAsync("This is not a valid WAV or BTSND audio file. It will not be loaded.", "Invalid Audio File", MessageBoxButtons.Ok);
                    _flagBootSoundSpecified = false;
                    _resolvedSoundPath = string.Empty;
                    BootSoundText = "Boot Sound has not been specified";
                }
            }
            catch (Exception ex)
            {
                await _dialogService.ShowMessageAsync($"Failed to read boot sound: {ex.Message}", "Error", MessageBoxButtons.Ok);
            }
        }
    }

    [RelayCommand]
    public async Task SelectLogoAsync()
    {
        var path = await _dialogService.OpenFileDialogAsync("Select Boot Logo Image (170x42 recommended)", [new FilePickerFileType("Images") { Patterns = ["*.png", "*.tga", "*.jpg", "*.jpeg", "*.bmp", "*.webp"] }]);
        if (!string.IsNullOrEmpty(path))
        {
            if (await ProcessImageFileAsync("Logo", path, TempLogoPath, b => LogoPreview = b, s => LogoSourceText = s))
            {
                _flagLogoSpecified = true;
            }
        }
    }

    [RelayCommand]
    public async Task SelectDrcAsync()
    {
        var path = await _dialogService.OpenFileDialogAsync("Select GamePad Banner Image (854x480 recommended)", [new FilePickerFileType("Images") { Patterns = ["*.png", "*.tga", "*.jpg", "*.jpeg", "*.bmp", "*.webp"] }]);
        if (!string.IsNullOrEmpty(path))
        {
            if (await ProcessImageFileAsync("GamePad Banner", path, TempDrcPath, b => DrcPreview = b, s => DrcSourceText = s))
            {
                _flagDrcSpecified = true;
            }
        }
    }

    [RelayCommand]
    public async Task DownloadRepoAsync() => await FetchRepoAssetsAsync(silent: false);

    private async Task FetchRepoAssetsAsync(bool silent = false)
    {
        if (Settings.Default.OfflineMode)
        {
            if (!silent)
            {
                await _dialogService.ShowMessageAsync(
                    "Offline Mode is enabled. Disable Offline Mode in Settings to download banners/icons from the online repository.",
                    "Offline Mode", MessageBoxButtons.Ok);
            }
            return;
        }

        if (string.IsNullOrEmpty(_cucholixRepoId))
        {
            if (!silent)
            {
                await _dialogService.ShowMessageAsync("Could not identify game to download repository files for", "Error", MessageBoxButtons.Ok);
            }
            return;
        }

        await _setupTask;

        string cucholixBaseUrl = "https://raw.githubusercontent.com/cucholix/wiivc-bis/master";
        string uwuvciBaseUrl = GetUwuvciBaseUrl();

        string[] cucholixPlatforms = _systemType switch
        {
            "wii" => ["wii", "wiiware"],
            "gcn" => ["gcn"],
            _ => ["wii", "gcn", "wiiware"]
        };

        string[] uwuvciPlatforms = _systemType switch
        {
            "wii" => ["wii"],
            "gcn" => ["gcn"],
            _ => ["wii", "gcn"]
        };

        List<string> candidateIds = [];
        foreach (var id in GameTdb.GetAlternativeIds(_cucholixRepoId))
        {
            if (!candidateIds.Contains(id)) candidateIds.Add(id);
            if (id.Length > 4)
            {
                string id4 = id[..4];
                if (!candidateIds.Contains(id4)) candidateIds.Add(id4);
            }
        }

        bool downloadedIcon = _flagIconSpecified;
        bool downloadedBanner = _flagBannerSpecified;
        bool downloadedDrc = _flagDrcSpecified;
        bool downloadedLogo = _flagLogoSpecified;
        bool downloadedSound = _flagBootSoundSpecified;

        static async Task<byte[]?> DownloadIfAvailableAsync(string url)
        {
            try
            {
                using var response = await Program.Client.GetAsync(new Uri(url), HttpCompletionOption.ResponseHeadersRead);
                if (response.IsSuccessStatusCode)
                {
                    return await response.Content.ReadAsByteArrayAsync();
                }
            }
            catch { }
            return null;
        }

        IsRepoDownloading = true;
        try
        {
            // 1. Primary search: cucholix/wiivc-bis ({cucholixBaseUrl}/{platform}/image/{id})
            foreach (var platform in cucholixPlatforms)
            {
                foreach (var id in candidateIds)
                {
                    string gameBaseUrl = $"{cucholixBaseUrl}/{platform}/image/{id}";

                    if (!downloadedIcon)
                    {
                        byte[]? iconBytes = await DownloadIfAvailableAsync($"{gameBaseUrl}/iconTex.png");
                        if (iconBytes != null)
                        {
                            await File.WriteAllBytesAsync(TempIconPath, iconBytes);
                            using var ms = new MemoryStream(iconBytes);
                            IconPreview = new Bitmap(ms);
                            IconSourceText = $"Downloaded from cucholix ({id})";
                            _flagIconSpecified = true;
                            downloadedIcon = true;
                            AppLogger.DebugLog($"[AutoDownload] Icon downloaded for {id} (from cucholix)");
                        }
                    }

                    if (!downloadedBanner)
                    {
                        byte[]? bannerBytes = await DownloadIfAvailableAsync($"{gameBaseUrl}/bootTvTex.png");
                        if (bannerBytes != null)
                        {
                            await File.WriteAllBytesAsync(TempBannerPath, bannerBytes);
                            using var ms = new MemoryStream(bannerBytes);
                            BannerPreview = new Bitmap(ms);
                            BannerSourceText = $"Downloaded from cucholix ({id})";
                            _flagBannerSpecified = true;
                            downloadedBanner = true;
                            AppLogger.DebugLog($"[AutoDownload] TV Banner downloaded for {id} (from cucholix)");
                        }
                    }

                    if (!downloadedDrc)
                    {
                        byte[]? drcBytes = await DownloadIfAvailableAsync($"{gameBaseUrl}/bootDrcTex.png");
                        if (drcBytes != null)
                        {
                            await File.WriteAllBytesAsync(TempDrcPath, drcBytes);
                            using var ms = new MemoryStream(drcBytes);
                            DrcPreview = new Bitmap(ms);
                            DrcSourceText = $"Downloaded from cucholix ({id})";
                            _flagDrcSpecified = true;
                            downloadedDrc = true;
                            AppLogger.DebugLog($"[AutoDownload] GamePad Banner downloaded for {id} (from cucholix)");
                        }
                    }

                    if (!downloadedLogo)
                    {
                        byte[]? logoBytes = await DownloadIfAvailableAsync($"{gameBaseUrl}/bootLogoTex.png");
                        if (logoBytes != null)
                        {
                            await File.WriteAllBytesAsync(TempLogoPath, logoBytes);
                            using var ms = new MemoryStream(logoBytes);
                            LogoPreview = new Bitmap(ms);
                            LogoSourceText = $"Downloaded from cucholix ({id})";
                            _flagLogoSpecified = true;
                            downloadedLogo = true;
                            AppLogger.DebugLog($"[AutoDownload] Logo downloaded for {id} (from cucholix)");
                        }
                    }

                    if (!downloadedSound)
                    {
                        byte[]? soundBytes = await DownloadIfAvailableAsync($"{gameBaseUrl}/bootSound.btsnd")
                                          ?? await DownloadIfAvailableAsync($"{gameBaseUrl}/bootSound.wav");
                        if (soundBytes != null && await SaveSoundBytesAsync(soundBytes, $"Downloaded from cucholix ({id})"))
                        {
                            downloadedSound = true;
                            AppLogger.DebugLog($"[AutoDownload] Boot Sound downloaded for {id} (from cucholix)");
                        }
                    }

                    if (downloadedIcon && downloadedBanner)
                    {
                        break;
                    }
                }

                if (downloadedIcon && downloadedBanner)
                {
                    break;
                }
            }

            // 2. Fallback search: UWUVCI-IMAGES ({uwuvciBaseUrl}/{platform}/{id})
            if (!downloadedIcon || !downloadedBanner || !downloadedDrc || !downloadedLogo || !downloadedSound)
            {
                AppLogger.DebugLog($"[AutoDownload] Missing assets after cucholix check. Querying fallback repo: {uwuvciBaseUrl}");
                foreach (var platform in uwuvciPlatforms)
                {
                    foreach (var id in candidateIds)
                    {
                        string gameBaseUrl = $"{uwuvciBaseUrl}/{platform}/{id}";

                        if (!downloadedIcon)
                        {
                            byte[]? iconBytes = await DownloadIfAvailableAsync($"{gameBaseUrl}/iconTex.png")
                                             ?? await DownloadIfAvailableAsync($"{gameBaseUrl}/iconTex.jpg")
                                             ?? await DownloadIfAvailableAsync($"{gameBaseUrl}/iconTex.jpeg");
                            if (iconBytes != null)
                            {
                                await File.WriteAllBytesAsync(TempIconPath, iconBytes);
                                using var ms = new MemoryStream(iconBytes);
                                IconPreview = new Bitmap(ms);
                                IconSourceText = $"Downloaded from UWUVCI ({id})";
                                _flagIconSpecified = true;
                                downloadedIcon = true;
                                AppLogger.DebugLog($"[AutoDownload] Icon downloaded for {id} (from UWUVCI)");
                            }
                        }

                        if (!downloadedBanner)
                        {
                            byte[]? bannerBytes = await DownloadIfAvailableAsync($"{gameBaseUrl}/bootTvTex.png")
                                               ?? await DownloadIfAvailableAsync($"{gameBaseUrl}/bootTvTex.jpg")
                                               ?? await DownloadIfAvailableAsync($"{gameBaseUrl}/bootTvTex.jpeg");
                            if (bannerBytes != null)
                            {
                                await File.WriteAllBytesAsync(TempBannerPath, bannerBytes);
                                using var ms = new MemoryStream(bannerBytes);
                                BannerPreview = new Bitmap(ms);
                                BannerSourceText = $"Downloaded from UWUVCI ({id})";
                                _flagBannerSpecified = true;
                                downloadedBanner = true;
                                AppLogger.DebugLog($"[AutoDownload] TV Banner downloaded for {id} (from UWUVCI)");
                            }
                        }

                        if (!downloadedDrc)
                        {
                            byte[]? drcBytes = await DownloadIfAvailableAsync($"{gameBaseUrl}/bootDrcTex.png")
                                            ?? await DownloadIfAvailableAsync($"{gameBaseUrl}/bootDrcTex.jpg");
                            if (drcBytes != null)
                            {
                                await File.WriteAllBytesAsync(TempDrcPath, drcBytes);
                                using var ms = new MemoryStream(drcBytes);
                                DrcPreview = new Bitmap(ms);
                                DrcSourceText = $"Downloaded from UWUVCI ({id})";
                                _flagDrcSpecified = true;
                                downloadedDrc = true;
                                AppLogger.DebugLog($"[AutoDownload] GamePad Banner downloaded for {id} (from UWUVCI)");
                            }
                        }

                        if (!downloadedLogo)
                        {
                            byte[]? logoBytes = await DownloadIfAvailableAsync($"{gameBaseUrl}/bootLogoTex.png");
                            if (logoBytes != null)
                            {
                                await File.WriteAllBytesAsync(TempLogoPath, logoBytes);
                                using var ms = new MemoryStream(logoBytes);
                                LogoPreview = new Bitmap(ms);
                                LogoSourceText = $"Downloaded from UWUVCI ({id})";
                                _flagLogoSpecified = true;
                                downloadedLogo = true;
                                AppLogger.DebugLog($"[AutoDownload] Logo downloaded for {id} (from UWUVCI)");
                            }
                        }

                        if (!downloadedSound)
                        {
                            byte[]? soundBytes = await DownloadIfAvailableAsync($"{gameBaseUrl}/bootSound.btsnd")
                                              ?? await DownloadIfAvailableAsync($"{gameBaseUrl}/bootSound.wav")
                                              ?? await DownloadIfAvailableAsync($"{gameBaseUrl}/BootSound");
                            if (soundBytes != null && await SaveSoundBytesAsync(soundBytes, $"Downloaded from UWUVCI ({id})"))
                            {
                                downloadedSound = true;
                                AppLogger.DebugLog($"[AutoDownload] Boot Sound downloaded for {id} (from UWUVCI)");
                            }
                        }

                        if (downloadedIcon && downloadedBanner)
                        {
                            break;
                        }
                    }

                    if (downloadedIcon && downloadedBanner)
                    {
                        break;
                    }
                }
            }

            // 3. Fallback for platform default bootSound (e.g. GameCube jingle)
            if (!downloadedSound)
            {
                foreach (var platform in cucholixPlatforms)
                {
                    byte[]? soundBytes = await DownloadIfAvailableAsync($"{cucholixBaseUrl}/{platform}/sound/bootSound.btsnd")
                                      ?? await DownloadIfAvailableAsync($"{cucholixBaseUrl}/{platform}/sound/gcnboot/bootSound.wav");
                    if (soundBytes != null && await SaveSoundBytesAsync(soundBytes, $"Downloaded default from cucholix ({platform})"))
                    {
                        downloadedSound = true;
                        AppLogger.DebugLog($"[AutoDownload] Default boot sound downloaded for {platform}");
                        break;
                    }
                }
            }

            bool anyDownloaded = downloadedIcon || downloadedBanner || downloadedDrc || downloadedLogo || downloadedSound;
            RepoDownloadFailed = !downloadedIcon || !downloadedBanner;

            if (!anyDownloaded && !silent)
            {
                await _dialogService.ShowMessageAsync(
                    $"Could not find any files matching '{_cucholixRepoId}' (or regional alternatives) in cucholix or UWUVCI repositories.",
                    "Error",
                    MessageBoxButtons.Ok);
            }
        }
        catch (Exception ex)
        {
            RepoDownloadFailed = true;
            AppLogger.Error("[AutoDownload] Error downloading assets from repository", ex);
            if (!silent)
            {
                await _dialogService.ShowMessageAsync($"Failed to download from repository: {ex.Message}", "Error", MessageBoxButtons.Ok);
            }
        }
        finally
        {
            IsRepoDownloading = false;
            UpdateChecklist();
        }
    }

    private static string GetUwuvciBaseUrl()
    {
        string repoSetting = Settings.Default.BannersRepository?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(repoSetting))
        {
            return "https://raw.githubusercontent.com/UWUVCI-PRIME/UWUVCI-IMAGES/master";
        }

        if (repoSetting.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            string clean = repoSetting["https://github.com/".Length..].TrimEnd('/');
            if (!clean.Contains("/tree/"))
            {
                clean += "/master";
            }
            else
            {
                clean = clean.Replace("/tree/", "/");
            }
            return $"https://raw.githubusercontent.com/{clean}";
        }

        if (repoSetting.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            repoSetting.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return repoSetting.TrimEnd('/');
        }

        return $"https://raw.githubusercontent.com/{repoSetting.Trim('/')}/master";
    }

    [RelayCommand]
    public void SaveCommonKey()
    {
        if (!IsCommonKeyValid || string.IsNullOrWhiteSpace(WiiUCommonKey)) return;
        WiiUCommonKey = WiiUCommonKey.Trim().ToUpperInvariant();
        Settings.Default.WiiUCommonKey = WiiUCommonKey;
        Settings.Default.Save();
        IsCommonKeyReadOnly = true;
        OnPropertyChanged(nameof(CanSaveCommonKey));
    }

    [RelayCommand]
    public void SaveTitleKey()
    {
        if (!IsTitleKeyValid || string.IsNullOrWhiteSpace(TitleKey)) return;
        TitleKey = TitleKey.Trim().ToUpperInvariant();

        Settings.Default.SetTitleKeyForRegion(SelectedBase.RegionCode, TitleKey);
        Settings.Default.BaseRegion = SelectedBase.RegionCode;
        Settings.Default.Save();
        IsTitleKeyReadOnly = true;
        OnPropertyChanged(nameof(CanSaveTitleKey));
    }

    [RelayCommand]
    public void SaveAncastKey()
    {
        if (!IsAncastKeyValid || string.IsNullOrWhiteSpace(AncastKey)) return;
        AncastKey = AncastKey.Trim().ToUpperInvariant();
        Settings.Default.AncastKey = AncastKey;
        Settings.Default.Save();
        IsAncastKeyReadOnly = true;
        OnPropertyChanged(nameof(CanSaveAncastKey));
    }

    public void UnlockKey(string keyName)
    {
        switch (keyName)
        {
            case "WiiUCommonKey":
                IsCommonKeyReadOnly = false;
                OnPropertyChanged(nameof(CanSaveCommonKey));
                break;
            case "TitleKey":
                IsTitleKeyReadOnly = false;
                OnPropertyChanged(nameof(CanSaveTitleKey));
                break;
            case "AncastKey":
                IsAncastKeyReadOnly = false;
                OnPropertyChanged(nameof(CanSaveAncastKey));
                break;
        }
    }

    [RelayCommand]
    public async Task BuildAsync()
    {
        IsBuilding = true;
        CanCancel = true;
        BuildProgress = 0;
        BuildStatus = "Initializing Build Process...";

        if (IsCommonKeyValid && !IsCommonKeyReadOnly)
        {
            SaveCommonKey();
        }
        if (IsTitleKeyValid && !IsTitleKeyReadOnly)
        {
            SaveTitleKey();
        }
        if (IsAncastKeyValid && !IsAncastKeyReadOnly)
        {
            SaveAncastKey();
        }

        await _setupTask;

        if (_systemType == "wii" || _systemType == "gcn")
        {
            long gamesize = 0;
            try
            {
                if (File.Exists(_selectedGamePath))
                    gamesize = new FileInfo(_selectedGamePath).Length;
            }
            catch { }

            try
            {
                var drive = new DriveInfo(TempRootPath);
                long freeSpaceInBytes = drive.AvailableFreeSpace;
                long limit = _systemType == "wii" ? (gamesize * 2 + 5000000000) : (gamesize * 2 + 6000000000);
                AppLogger.DebugLog($"Disk space check for '{TempRootPath}' ({drive.Name}): {freeSpaceInBytes / (1024 * 1024 * 1024.0):F2} GB available, {limit / (1024 * 1024 * 1024.0):F2} GB needed.");
                if (freeSpaceInBytes < limit)
                {
                    var res = await _dialogService.ShowMessageAsync(
                        $"Your drive holding temporary files ({drive.Name}) may be low on space:\n• Available: {freeSpaceInBytes / (1024 * 1024 * 1024.0):F1} GB\n• Recommended: {limit / (1024 * 1024 * 1024.0):F1} GB\n\nThe conversion process involves temporary files that can amount to more than double the size of your game. You can customize the Temporary Directory in Settings.\n\nDo you want to continue anyway?",
                        "Check your hard drive space", MessageBoxButtons.YesNo);
                    if (res == MessageBoxResult.No)
                    {
                        IsBuilding = false;
                        CanCancel = false;
                        BuildStatus = "Ready";
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Drive space check skipped or failed for '{TempRootPath}': {ex.Message}");
            }
        }

        string selectedOutputPath;
        if (!string.IsNullOrEmpty(Settings.Default.OutputPathFixed))
        {
            selectedOutputPath = Settings.Default.OutputPathFixed;
        }
        else
        {
            var folder = await _dialogService.OpenFolderDialogAsync("Specify your output folder");
            if (string.IsNullOrEmpty(folder))
            {
                await _dialogService.ShowMessageAsync("Output folder selection has been cancelled, conversion will not continue.", "Cancelled", MessageBoxButtons.Ok);
                IsBuilding = false;
                CanCancel = false;
                BuildStatus = "Ready";
                return;
            }
            selectedOutputPath = folder;
            Settings.Default.OutputPath = selectedOutputPath;
            Settings.Default.Save();
        }

        BuildProgress = 2;

        string gc2Path = (_systemType == "gcn" && _flagGc2Specified) ? GC2SourceText : string.Empty;

        string nfsPatchFlag = string.Empty;
        if (_systemType is "wii" or "wiiware")
        {
            if (HorWiiMote) nfsPatchFlag = " -horizontal";
            else if (VerWiiMote) nfsPatchFlag = " -wiimote";
            else if (CcEmu) nfsPatchFlag = string.Empty;
            else if (ForceCC) nfsPatchFlag = " -instantcc";
            else if (ForceNoCC) nfsPatchFlag = " -nocc";
        }

        // Wii U meta.xml <drc_use>:
        //   "1"     = Display-only / Wii Remotes only (no GamePad controller prompt)
        //   "65537" = Enable Wii U GamePad controller input (Classic Controller / Wiimote emu / Nintendont / Homebrew)
        string drcuse = _systemType is "gcn" or "dol"
            ? (DisableGamePad ? "1" : "65537")
            : ((NoGamePadEmu || DisableGamePad) ? "1" : "65537");

        VideoPatchMode wiiVmcMode = (_systemType == "wii" && WiiVMC)
            ? (WiiVmcModeIndex == 0 ? VideoPatchMode.NtscToPal : VideoPatchMode.PalToNtsc)
            : VideoPatchMode.None;

        var options = new BuildOptions
        {
            SystemType = _systemType,
            SelectedGamePath = _selectedGamePath,
            SelectedOutputPath = selectedOutputPath,
            WiiUCommonKey = WiiUCommonKey,
            TitleKey = TitleKey,
            BaseTitleId = SelectedBase.TitleId,
            BaseFolderName = SelectedBase.FolderName,
            BaseHtkHash = SelectedBase.HtkHash,
            AncastKey = AncastKey,
            PackedTitleIDLine = PackedTitleIDLine,
            PackedTitleLine1 = PackedTitleLine1,
            PackedTitleLine2 = PackedTitleLine2,
            EnablePackedLine2 = EnablePackedLine2,
            Wiimmfi = _systemType == "wii" && Wiimmfi,
            WiiVmcMode = wiiVmcMode,
            DisableTrimming = CanDisableTrimming && DisableTrimming,
            DisableNintendontAutoboot = DisableNintendontAutoboot,
            C2WPatch = C2WPatchFlag,
            LRPatch = CanUseLrPatch && LrPatch,
            FlagBootSoundSpecified = _flagBootSoundSpecified,
            FlagLogoSpecified = _flagLogoSpecified,
            FlagDrcSpecified = _flagDrcSpecified,
            SoundPath = _resolvedSoundPath,
            Gc2Path = gc2Path,
            ToggleBootSoundLoop = ToggleBootSoundLoop,
            NfsPatchFlag = nfsPatchFlag,
            DrcUse = drcuse,
            TitleIdHex = _titleIdHex,
            TitleIdText = _titleIdText,
            FlagGc2Specified = _flagGc2Specified,
            FlagWbfs = _flagWbfs,
            TempRootPath = TempRootPath,
            TempSourcePath = TempSourcePath,
            TempBuildPath = TempBuildPath,
            TempToolsPath = TempToolsPath,
            JNUSToolDownloads = JNUSToolDownloads,
            OfflineMode = Settings.Default.OfflineMode,
            LocalBasePath = Settings.Default.LocalBasePath,
            TempIconPath = TempIconPath,
            TempBannerPath = TempBannerPath,
            TempDrcPath = TempDrcPath,
            TempLogoPath = TempLogoPath
        };

        bool success = false;
        string finalOutputPath = "";
        string errorMsg = "";

        var progress = new Progress<(string Message, double Progress)>(update =>
        {
            BuildStatus = update.Message;
            BuildProgress = update.Progress;
        });

        _buildCts?.Dispose();
        _buildCts = new CancellationTokenSource();
        var builder = new BuildEngine(options, progress, onLogMessage: AppendLogMessage);

        try
        {
            finalOutputPath = await Task.Run(() => builder.RunAsync(_buildCts.Token));
            success = true;
        }
        catch (OperationCanceledException)
        {
            errorMsg = "Build operation was cancelled by user.";
        }
        catch (Exception ex)
        {
            errorMsg = ex.Message;
        }
        finally
        {
            CanCancel = false;
            await builder.SaveLogAsync(selectedOutputPath);
            await builder.SaveLogAsync(TempRootPath);
        }

        IsBuilding = false;
        BuildProgress = success ? 100 : 0;
        BuildStatus = success ? "Conversion complete!" : (_buildCts?.IsCancellationRequested == true ? "Conversion cancelled." : "Conversion failed.");

        if (success)
        {
            var res = await _dialogService.ShowMessageAsync(
                $"Conversion Complete! Your packed game can be found here:\n{finalOutputPath}\n\nInstall your title using WUP Installer GX2 with signature patches enabled.\n\nOpen the output folder now?",
                "Conversion Complete", MessageBoxButtons.YesNo);
            if (res == MessageBoxResult.Yes)
            {
                _dialogService.OpenPathWithDefaultApp(finalOutputPath);
            }
        }
        else if (_buildCts?.IsCancellationRequested == true)
        {
            await _dialogService.ShowMessageAsync("The build operation was cancelled. Temporary files were cleaned up.", "Operation Cancelled", MessageBoxButtons.Ok);
        }
        else
        {
            await _dialogService.ShowMessageAsync($"Conversion Failed!\n{errorMsg}\n\nA detailed log has been saved in the output directory (and temporary folder).", "Conversion Failed", MessageBoxButtons.Ok);
        }

        UpdateChecklist();
    }

    [RelayCommand]
    public void CancelBuild()
    {
        if (_buildCts != null && !_buildCts.IsCancellationRequested)
        {
            _buildCts.Cancel();
            BuildStatus = "Cancelling build...";
            CanCancel = false;
            AppendLogMessage("[USER] Build cancellation requested.");
        }
    }

    private void AppendLogMessage(string message)
    {
        bool shouldSchedule = false;
        lock (_logLock)
        {
            if (_logBuffer.Length > 0)
            {
                _logBuffer.AppendLine();
            }
            _logBuffer.Append(message);

            if (_logBuffer.Length > 512 * 1024)
            {
                _logBuffer.Remove(0, 128 * 1024);
            }

            if (!_logFlushScheduled)
            {
                _logFlushScheduled = true;
                shouldSchedule = true;
            }
        }

        if (shouldSchedule)
        {
            _ = FlushLogsDelayedAsync();
        }
    }

    private async Task FlushLogsDelayedAsync()
    {
        await Task.Delay(60).ConfigureAwait(false);
        string snapshot;
        lock (_logLock)
        {
            snapshot = _logBuffer.ToString();
            _logFlushScheduled = false;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            LogOutput = snapshot;
        });
    }

    [RelayCommand]
    public async Task CopyLogsAsync()
    {
        if (!string.IsNullOrEmpty(LogOutput))
        {
            await _dialogService.SetClipboardTextAsync(LogOutput);
            await _dialogService.ShowMessageAsync("Logs copied to clipboard.", "Logs Copied", MessageBoxButtons.Ok);
        }
    }

    [RelayCommand]
    public void ClearLogs()
    {
        lock (_logLock)
        {
            _logBuffer.Clear();
        }
        AppLogger.Clear();
        LogOutput = string.Empty;
    }

    [RelayCommand]
    public async Task OpenLogFolderAsync()
    {
        string logFolder = !string.IsNullOrEmpty(Settings.Default.OutputPath) && Directory.Exists(Settings.Default.OutputPath)
            ? Settings.Default.OutputPath
            : TempRootPath;

        if (Directory.Exists(logFolder))
        {
            _dialogService.OpenPathWithDefaultApp(logFolder);
        }
        else
        {
            await _dialogService.ShowMessageAsync($"Log folder '{logFolder}' does not exist.", "Notice", MessageBoxButtons.Ok);
        }
    }

    [RelayCommand]
    public async Task OpenSettingsAsync()
    {
        string prevTemp = Settings.Default.GetEffectiveTempPath();
        await _dialogService.ShowSettingsDialogAsync();
        string newTemp = Settings.Default.GetEffectiveTempPath();
        if (!string.Equals(prevTemp, newTemp, StringComparison.OrdinalIgnoreCase))
        {
            AppLogger.Info($"Temporary directory changed to: {newTemp}");
            _setupTask = SetupEnvironmentAsync(forceReextractTools: false);
            await _setupTask;
        }
        UpdateChecklist();
    }

    [RelayCommand]
    public async Task OpenSdCardMenuAsync()
    {
        await _dialogService.ShowSdCardMenuDialogAsync();
    }

    public async Task LoadDroppedFilesAsync(IEnumerable<string> paths)
    {
        var pathList = paths.ToList();
        var gameFile = pathList.FirstOrDefault(p =>
            Path.GetExtension(p).ToLowerInvariant() is ".iso" or ".wbfs" or ".gcm" or ".dol" or ".dec");

        if (!string.IsNullOrEmpty(gameFile))
        {
            await LoadGameFromFileAsync(gameFile);
        }

        foreach (var path in pathList)
        {
            if (string.Equals(path, gameFile, StringComparison.Ordinal))
                continue;

            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".png" or ".tga" or ".jpg" or ".jpeg" or ".bmp" or ".webp")
            {
                if (!_flagIconSpecified)
                {
                    if (await ProcessImageFileAsync("Icon", path, TempIconPath, b => IconPreview = b, s => IconSourceText = s))
                    {
                        _flagIconSpecified = true;
                        UpdateChecklist();
                    }
                }
                else
                {
                    if (await ProcessImageFileAsync("Banner", path, TempBannerPath, b => BannerPreview = b, s => BannerSourceText = s))
                    {
                        _flagBannerSpecified = true;
                        UpdateChecklist();
                    }
                }
            }
            else if (ext is ".wav" or ".btsnd")
            {
                try
                {
                    byte[] soundBytes = await File.ReadAllBytesAsync(path);
                    await SaveSoundBytesAsync(soundBytes, path);
                }
                catch { }
            }
        }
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

    private static string RemoveSpecialChars(string v)
    {
        if (string.IsNullOrEmpty(v)) return v;
        string s = RemoveDiacritics(v);
        return new string([.. s.Where(c => c < 128)]);
    }

    private static string RemoveDiacritics(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var normalizedString = text.Normalize(NormalizationForm.FormD);
        var stringBuilder = new StringBuilder(capacity: normalizedString.Length);
        for (int i = 0; i < normalizedString.Length; i++)
        {
            char c = normalizedString[i];
            var unicodeCategory = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
            if (unicodeCategory != System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                stringBuilder.Append(c);
            }
        }
        return stringBuilder.ToString().Normalize(NormalizationForm.FormC);
    }

    public void Dispose()
    {
        _buildCts?.Dispose();
        _buildCts = null;
    }
}
