using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CacheCleaner;

internal sealed record LockingProcessInfo(int Pid, string ProcessName, string AppName, bool CanCloseSafely);

internal static class ProcessLockDetector
{
    private const int RmRebootReasonNone = 0;
    private const int ErrorMoreData = 234;
    private const int CchRmMaxAppName = 255;
    private const int CchRmMaxSvcName = 63;

    private static readonly HashSet<string> CriticalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "services",
        "lsass", "svchost", "dwm", "explorer", "winlogon", "fontdrvhost",
        "SearchIndexer", "MsMpEng", "SecurityHealthService", "NisSrv",
        "spoolsv", "WmiPrvSE", "audiodg", "conhost", "sihost", "ctfmon",
        "ShellExperienceHost", "StartMenuExperienceHost", "RuntimeBroker",
        "CacheCleaner"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    private enum RM_APP_TYPE
    {
        RmUnknownApp = 0,
        RmMainWindow = 1,
        RmOtherWindow = 2,
        RmService = 3,
        RmExplorer = 4,
        RmConsole = 5,
        RmCritical = 1000
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxAppName + 1)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxSvcName + 1)]
        public string strServiceShortName;
        public RM_APP_TYPE ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames,
        uint nApplications, [In] RM_UNIQUE_PROCESS[]? rgApplications, uint nServices, string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[]? rgAffectedApps, ref uint lpdwRebootReasons);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    internal static HashSet<string> GetRunningProcessNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Process[] procs;
        try { procs = Process.GetProcesses(); }
        catch { return names; }

        foreach (var p in procs)
        {
            try { names.Add(p.ProcessName); }
            catch { }
            finally { p.Dispose(); }
        }
        return names;
    }

    internal static bool IsSafeToClose(string processName) =>
        !string.IsNullOrWhiteSpace(processName) && !CriticalProcesses.Contains(processName);

    internal static List<LockingProcessInfo> FindLockingProcesses(IEnumerable<string> paths)
    {
        var fileList = new List<string>();
        foreach (var p in paths)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            if (File.Exists(p)) fileList.Add(p);
            else if (Directory.Exists(p))
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(p, "*", new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        RecurseSubdirectories = true,
                        MaxRecursionDepth = 3,
                        AttributesToSkip = FileAttributes.ReparsePoint
                    }))
                    {
                        fileList.Add(f);
                        if (fileList.Count >= 64) break;
                    }
                }
                catch { }
            }
            if (fileList.Count >= 64) break;
        }

        if (fileList.Count == 0) return [];

        uint sessionHandle = 0;
        var key = Guid.NewGuid().ToString("N");
        int res;
        try { res = RmStartSession(out sessionHandle, 0, key); }
        catch { return []; }
        if (res != 0) return [];

        var results = new List<LockingProcessInfo>();
        var seenPids = new HashSet<int>();
        try
        {
            res = RmRegisterResources(sessionHandle, (uint)fileList.Count, fileList.ToArray(), 0, null, 0, null);
            if (res != 0) return results;

            uint needed = 0, count = 0, rebootReasons = RmRebootReasonNone;
            res = RmGetList(sessionHandle, out needed, ref count, null, ref rebootReasons);
            if (res != ErrorMoreData || needed == 0) return results;

            var infos = new RM_PROCESS_INFO[needed];
            count = needed;
            res = RmGetList(sessionHandle, out needed, ref count, infos, ref rebootReasons);
            if (res != 0) return results;

            for (int i = 0; i < count; i++)
            {
                var info = infos[i];
                int pid = info.Process.dwProcessId;
                if (!seenPids.Add(pid)) continue;
                string procName = "";
                try
                {
                    using var p = Process.GetProcessById(pid);
                    procName = p.ProcessName;
                }
                catch { procName = info.strAppName; }

                bool safe = info.ApplicationType != RM_APP_TYPE.RmCritical
                    && info.ApplicationType != RM_APP_TYPE.RmService
                    && IsSafeToClose(procName);
                string appName = string.IsNullOrWhiteSpace(info.strAppName) ? procName : info.strAppName;
                results.Add(new LockingProcessInfo(pid, procName, appName, safe));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"RestartManager 查询失败: {ex.Message}");
        }
        finally
        {
            try { RmEndSession(sessionHandle); } catch { }
        }

        return results;
    }

    internal static (int Closed, List<string> Remaining) CloseProcesses(
        IEnumerable<string> processNames, bool forceAfterGraceful = false, int waitMs = 3500)
    {
        var targets = new HashSet<string>(processNames.Where(IsSafeToClose), StringComparer.OrdinalIgnoreCase);
        if (targets.Count == 0) return (0, []);

        var matched = new List<Process>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (targets.Contains(p.ProcessName)) matched.Add(p);
                else p.Dispose();
            }
            catch { p.Dispose(); }
        }

        if (matched.Count == 0) return (0, []);

        int closed = 0;
        foreach (var p in matched)
        {
            try { p.CloseMainWindow(); } catch { }
        }

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < waitMs)
        {
            bool anyAlive = false;
            foreach (var p in matched)
            {
                try { if (!p.HasExited) anyAlive = true; } catch { }
            }
            if (!anyAlive) break;
            Thread.Sleep(150);
        }

        var remaining = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in matched)
        {
            try
            {
                if (p.HasExited) { closed++; continue; }
                if (forceAfterGraceful)
                {
                    p.Kill(entireProcessTree: false);
                    if (p.WaitForExit(2000)) { closed++; continue; }
                }
                remaining.Add(p.ProcessName);
            }
            catch { }
            finally { p.Dispose(); }
        }

        return (closed, remaining.ToList());
    }
}
