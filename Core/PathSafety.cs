namespace CacheCleaner;

internal static class PathSafety
{
    private static readonly string SysRootNorm = CacheScanner.SysRoot.TrimEnd('\\');
    private static readonly string WindowsDirNorm = Normalize(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
    private static readonly string ProgramDataNorm = Normalize(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));

    private static readonly string[] CriticalExactOrSubtreeDeny =
    [
        Path.Combine(WindowsDirNorm, "System32", "config"),
        Path.Combine(WindowsDirNorm, "System32", "drivers"),
        Path.Combine(WindowsDirNorm, "SysWOW64"),
        Path.Combine(WindowsDirNorm, "WinSxS"),
        Path.Combine(WindowsDirNorm, "Boot"),
        Path.Combine(WindowsDirNorm, "Fonts"),
        Path.Combine(WindowsDirNorm, "SystemApps"),
        Path.Combine(WindowsDirNorm, "servicing"),
        Path.Combine(WindowsDirNorm, "Registration"),
        Path.Combine(SysRootNorm, "Program Files"),
        Path.Combine(SysRootNorm, "Program Files (x86)"),
        Path.Combine(SysRootNorm, "System Volume Information"),
        Path.Combine(SysRootNorm, "Recovery")
    ];

    private static readonly string[] AllowedWindowsSubPaths =
    [
        Path.Combine(WindowsDirNorm, "Temp"),
        Path.Combine(WindowsDirNorm, "Prefetch"),
        Path.Combine(WindowsDirNorm, "Minidump"),
        Path.Combine(WindowsDirNorm, "LiveKernelReports"),
        Path.Combine(WindowsDirNorm, "Logs"),
        Path.Combine(WindowsDirNorm, "Panther"),
        Path.Combine(WindowsDirNorm, "SoftwareDistribution"),
        Path.Combine(WindowsDirNorm, "Memory.dmp"),
        Path.Combine(WindowsDirNorm, @"ServiceProfiles\LocalService\AppData\Local\FontCache"),
        Path.Combine(WindowsDirNorm, @"System32\SleepStudy")
    ];

    private static readonly string[] AllowedProgramDataSubPaths =
    [
        Path.Combine(ProgramDataNorm, @"Microsoft\Windows\WER"),
        Path.Combine(ProgramDataNorm, @"Microsoft\Windows Defender\Support"),
        Path.Combine(ProgramDataNorm, @"Microsoft\Windows Defender\Scans\History"),
        Path.Combine(ProgramDataNorm, @"Microsoft\Windows Defender\Definition Updates\Backup"),
        Path.Combine(ProgramDataNorm, @"NVIDIA Corporation\Downloader"),
        Path.Combine(ProgramDataNorm, @"NVIDIA Corporation\NV_Cache"),
        Path.Combine(ProgramDataNorm, @"AMD"),
        Path.Combine(ProgramDataNorm, @"USOShared\Logs"),
        Path.Combine(ProgramDataNorm, @"Chocolatey\cache"),
        Path.Combine(ProgramDataNorm, @"Thunder Network\XLLiveUD\Download"),
        Path.Combine(ProgramDataNorm, @"Anaconda3\pkgs"),
        Path.Combine(ProgramDataNorm, @"Miniconda3\pkgs")
    ];

    private static readonly string[] AllowedDriveRootPaths =
    [
        Path.Combine(SysRootNorm, "$Recycle.Bin"),
        Path.Combine(SysRootNorm, "NVIDIA"),
        Path.Combine(SysRootNorm, "AMD"),
        Path.Combine(SysRootNorm, @"Intel\Logs"),
        Path.Combine(SysRootNorm, "anaconda3"),
        Path.Combine(SysRootNorm, "miniconda3")
    ];

    internal static bool IsSafeToClean(string path, bool allowCrossDrive = false)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string fullPath;
        try { fullPath = Path.GetFullPath(path).TrimEnd('\\'); }
        catch { return false; }

        if (fullPath.Length <= 3) return false;
        if (PathProtection.IsProtected(fullPath) || PathProtection.HasLinkedAncestor(fullPath))
            return false;

        if (IsCriticalSystemPath(fullPath))
            return false;

        if (!fullPath.StartsWith(SysRootNorm + "\\", StringComparison.OrdinalIgnoreCase))
        {
            if (!allowCrossDrive) return false;
            var root = Path.GetPathRoot(fullPath)?.TrimEnd('\\') ?? "";
            if (fullPath.Equals(root, StringComparison.OrdinalIgnoreCase)) return false;
            return fullPath.Split('\\').Length >= 3;
        }

        var userProfile = Normalize(Environment.GetEnvironmentVariable("USERPROFILE")
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var localAppData = Normalize(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var appData = Normalize(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

        if (!string.IsNullOrEmpty(userProfile)
            && !fullPath.Equals(userProfile, StringComparison.OrdinalIgnoreCase)
            && PathProtection.IsWithin(fullPath, userProfile))
            return true;

        if (!string.IsNullOrEmpty(localAppData)
            && !fullPath.Equals(localAppData, StringComparison.OrdinalIgnoreCase)
            && PathProtection.IsWithin(fullPath, localAppData))
            return true;

        if (!string.IsNullOrEmpty(appData)
            && !fullPath.Equals(appData, StringComparison.OrdinalIgnoreCase)
            && PathProtection.IsWithin(fullPath, appData))
            return true;

        var usersRoot = Path.Combine(SysRootNorm, "Users");
        if (PathProtection.IsWithin(fullPath, usersRoot) && fullPath.Split('\\').Length >= 4)
            return true;

        foreach (var allowed in AllowedWindowsSubPaths)
            if (PathProtection.IsWithin(fullPath, allowed)) return true;

        foreach (var allowed in AllowedProgramDataSubPaths)
            if (PathProtection.IsWithin(fullPath, allowed)) return true;

        foreach (var allowed in AllowedDriveRootPaths)
            if (PathProtection.IsWithin(fullPath, allowed)) return true;

        return false;
    }

    private static bool IsCriticalSystemPath(string fullPath)
    {
        if (fullPath.Equals(WindowsDirNorm, StringComparison.OrdinalIgnoreCase)
            || fullPath.Equals(ProgramDataNorm, StringComparison.OrdinalIgnoreCase)
            || fullPath.Equals(Path.Combine(SysRootNorm, "Users"), StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var denied in CriticalExactOrSubtreeDeny)
        {
            if (PathProtection.IsWithin(fullPath, denied))
                return true;
        }

        if (PathProtection.IsWithin(fullPath, Path.Combine(WindowsDirNorm, "System32"))
            && !PathProtection.IsWithin(fullPath, Path.Combine(WindowsDirNorm, @"System32\SleepStudy")))
            return true;

        return false;
    }

    private static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFullPath(path).TrimEnd('\\'); }
        catch { return path.TrimEnd('\\'); }
    }
}
