using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CacheCleaner;

internal static class ServiceHelper
{
    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;
    private const uint SERVICE_CONTROL_STOP = 0x00000001;
    private const uint SERVICE_STOPPED = 0x00000001;
    private const uint SERVICE_RUNNING = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint dwAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartService(IntPtr hService, int dwNumServiceArgs, string[]? lpServiceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    internal static bool StopIfRunning(string serviceName, int timeoutMs, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return false;
        try
        {
            var svc = OpenService(scm, serviceName, SERVICE_QUERY_STATUS | SERVICE_STOP);
            if (svc == IntPtr.Zero) return false;
            try
            {
                if (!QueryServiceStatus(svc, out var status) || status.dwCurrentState == SERVICE_STOPPED)
                    return false;

                ControlService(svc, SERVICE_CONTROL_STOP, out _);
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    token.ThrowIfCancellationRequested();
                    if (QueryServiceStatus(svc, out status) && status.dwCurrentState == SERVICE_STOPPED)
                        return true;
                    Thread.Sleep(200);
                }
                return false;
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    internal static void StartServiceBestEffort(string serviceName, int timeoutMs)
    {
        var scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return;
        try
        {
            var svc = OpenService(scm, serviceName, SERVICE_QUERY_STATUS | SERVICE_START);
            if (svc == IntPtr.Zero) return;
            try
            {
                if (QueryServiceStatus(svc, out var status) && status.dwCurrentState == SERVICE_RUNNING)
                    return;
                if (!StartService(svc, 0, null)) return;
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    if (QueryServiceStatus(svc, out status) && status.dwCurrentState == SERVICE_RUNNING)
                        return;
                    Thread.Sleep(200);
                }
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }
}
