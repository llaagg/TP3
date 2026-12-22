using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TP3.Service.WebDav;

internal sealed class LinuxWebDavMount
{
    private readonly string prefix;
    private readonly string mountPath;
    private readonly ITP3Logger? logger;
    private Process? process;
    private Task<string>? stderrTask;
    private Task? monitorTask;
    private volatile bool stopping;

    public LinuxWebDavMount(string prefix, string mountPath, ITP3Logger? logger)
    {
        this.prefix = prefix;
        this.logger = logger;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (mountPath == "~")
            mountPath = home;
        else if (mountPath.StartsWith("~/", StringComparison.Ordinal))
            mountPath = Path.Combine(home, mountPath[2..]);
        if (!Path.IsPathFullyQualified(mountPath))
            throw new InvalidDataException("WebDAV linux-mount-path must be absolute or start with ~/.");
        this.mountPath = Path.GetFullPath(mountPath);
    }

    public async Task StartAsync()
    {
        Directory.CreateDirectory(mountPath);
        if (IsMounted() || Directory.EnumerateFileSystemEntries(mountPath).Any())
            throw new IOException($"WebDAV mount path is already mounted or not empty: {mountPath}");

        var start = new ProcessStartInfo("rclone")
        {
            UseShellExecute = false,
            RedirectStandardError = true
        };
        foreach (var argument in new[]
        {
            "mount", ":webdav:", mountPath, "--webdav-url", prefix, "--webdav-vendor", "other",
            "--dir-cache-time", "1s", "--poll-interval", "0"
        })
            start.ArgumentList.Add(argument);

        process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start rclone.");
        stderrTask = process.StandardError.ReadToEndAsync();
        monitorTask = MonitorAsync(process);
        var timeout = Stopwatch.StartNew();
        while (!IsMounted())
        {
            if (process.HasExited)
            {
                var error = await stderrTask.ConfigureAwait(false);
                throw new InvalidOperationException($"rclone mount failed with exit code {process.ExitCode}: {error.Trim()}");
            }
            if (timeout.Elapsed >= TimeSpan.FromSeconds(15))
                throw new TimeoutException($"rclone did not mount WebDAV at {mountPath} within 15 seconds.");
            await Task.Delay(100).ConfigureAwait(false);
        }
        logger?.LogInformation("WebDAV mounted at {MountPath}.", mountPath);
    }

    public async Task StopAsync()
    {
        if (process is null)
            return;

        stopping = true;
        try
        {
            if (!process.HasExited)
            {
                if (Kill(process.Id, 2) != 0 && !process.HasExited)
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "Failed to stop rclone.");
                try
                {
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    process.Kill();
                    await process.WaitForExitAsync().ConfigureAwait(false);
                    throw new TimeoutException("rclone did not stop gracefully and was terminated.");
                }
            }
            if (monitorTask is not null)
                await monitorTask.ConfigureAwait(false);
            if (IsMounted())
                throw new IOException($"WebDAV mount remains mounted at {mountPath}.");
        }
        finally
        {
            process.Dispose();
            process = null;
        }
    }

    private async Task MonitorAsync(Process mountedProcess)
    {
        await mountedProcess.WaitForExitAsync().ConfigureAwait(false);
        var error = await stderrTask!.ConfigureAwait(false);
        if (!stopping)
        {
            var message = $"rclone WebDAV mount exited unexpectedly with code {mountedProcess.ExitCode}: {error.Trim()}";
            if (logger is null)
                Console.Error.WriteLine(message);
            else
                logger.LogError("{Message}", message);
        }
    }

    private bool IsMounted()
    {
        return File.ReadLines("/proc/self/mountinfo").Any(line =>
        {
            var parts = line.Split(' ');
            return parts.Length > 4 && parts[4]
                .Replace(@"\040", " ", StringComparison.Ordinal)
                .Replace(@"\011", "\t", StringComparison.Ordinal)
                .Replace(@"\012", "\n", StringComparison.Ordinal)
                .Replace(@"\134", @"\", StringComparison.Ordinal) == mountPath;
        });
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int Kill(int pid, int signal);
}
