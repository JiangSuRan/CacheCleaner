using System.Diagnostics;
using System.Text;

namespace CacheCleaner;

internal static class CommandRunner
{
    internal static (bool Ok, string Output) Run(string fileName, string arguments, int timeoutMs,
        CancellationToken token = default, IProgress<string>? progress = null) =>
        RunStreaming(fileName, arguments, timeoutMs, token, progress, null);

    internal static (bool Ok, string Output) RunStreaming(string fileName, string arguments, int timeoutMs,
        CancellationToken token, IProgress<string>? progress, Action<string>? onOutputLine)
    {
        using var metric = ScanDiagnostics.Command();
        token.ThrowIfCancellationRequested();
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        var output = new StringBuilder();
        var gate = new object();
        Task stdout = Task.CompletedTask, stderr = Task.CompletedTask;
        bool detached = false;

        async Task Drain(StreamReader reader)
        {
            try
            {
                while (await reader.ReadLineAsync() is { } line)
                {
                    lock (gate)
                        if (output.Length < 65536) output.AppendLine(line[..Math.Min(line.Length, 65536 - output.Length)]);
                    if (!string.IsNullOrWhiteSpace(line))
                        onOutputLine?.Invoke(line);
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        void LeaveRunning()
        {
            detached = true;
            CleanLog.NoteFailure($"命令仍在后台运行（PID {process.Id}）: {fileName} {arguments}");
            _ = Task.Run(async () =>
            {
                try { await process.WaitForExitAsync(); await Task.WhenAll(stdout, stderr); }
                finally { process.Dispose(); }
            });
        }

        try
        {
            process.Start();
            stdout = Drain(process.StandardOutput);
            stderr = Drain(process.StandardError);
            var watch = Stopwatch.StartNew();
            long lastUpdate = -1;
            while (!process.WaitForExit(100))
            {
                if (token.IsCancellationRequested)
                {
                    LeaveRunning();
                    throw new OperationCanceledException($"已停止等待 {fileName}；命令仍在后台运行（PID {process.Id}）", token);
                }
                if (watch.ElapsedMilliseconds >= timeoutMs)
                {
                    LeaveRunning();
                    return (false, $"等待 {fileName} 超时，命令仍在后台运行（PID {process.Id}）");
                }
                long elapsedSec = (long)watch.Elapsed.TotalSeconds;
                if (elapsedSec != lastUpdate)
                {
                    lastUpdate = elapsedSec;
                    progress?.Report($"{fileName} 执行中 · 已用时 {watch.Elapsed:hh\\:mm\\:ss}");
                }
            }
            Task.WaitAll([stdout, stderr], 1000);
            lock (gate) return (process.ExitCode == 0, output.ToString());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return (false, ex.Message); }
        finally { if (!detached) process.Dispose(); }
    }
}
