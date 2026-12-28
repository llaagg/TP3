using System.Runtime.InteropServices;
using System.Text;
using TP3.Interfaces;
using TP3.Protocol.Crud;
using TP3.Service.FileSystem;

public static class Boot
{
    public static string Run(
        string? initFile = null, 
        ITP3Logger? logger = null)
    {
        var path = Path.GetFullPath(initFile ?? Path.Combine(AppContext.BaseDirectory, "init"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path))
        {
            var binding = $"bind {TP3PathArguments.Escape(FileSystemService.ToServicePath(path))} /config/init";

            CreateIfMissing(path, string.Join(Environment.NewLine,
                "#####",
                "# TP3",
                "#####",
                "# Selected by server boot.",
                "# Executed by /services/init-service/control/init.",
                binding,
                ""), logger);
        }
        return path;
    }

    private static void CreateIfMissing(string path, string content, ITP3Logger? logger)
    {
        FileStream file;
        try { file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
        catch (IOException) when (File.Exists(path))
        {
            return;
        }
        using (file)
        using (var writer = new StreamWriter(file, new UTF8Encoding(false, true)))
            writer.Write(content);
        logger?.LogInformation("Created init file: {InitFile}", path);
    }

     public static BootServices Load(string path, IReadOnlyList<(string Name, bool Enabled)> available)
    {
        path = System.IO.Path.GetFullPath(path);
        if (string.Equals(System.IO.Path.GetFileName(path), "init",
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("The boot file cannot be named init.", nameof(path));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var known = new HashSet<string>(available.Select(service => service.Name), StringComparer.OrdinalIgnoreCase);
        if (known.Count != available.Count)
            throw new ArgumentException("Service names must be unique.", nameof(available));

        FileStream? newFile;
        try
        {
            newFile = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }
        catch (IOException) when (File.Exists(path))
        {
            newFile = null;
        }
        if (newFile is not null)
        {
            using var file = newFile;
            using var writer = new StreamWriter(file, new UTF8Encoding(false, true));
            writer.WriteLine("# TP3 services. Comment out a service to disable it; restart to apply changes.");
            foreach (var (name, enabledByDefault) in available)
                writer.WriteLine($"{(enabledByDefault ? "" : "# ")}service {name}");
        }

        var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = File.ReadAllLines(path, new UTF8Encoding(false, true));
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !parts[0].Equals("service", StringComparison.OrdinalIgnoreCase) || !known.Contains(parts[1]))
                throw new InvalidDataException($"Invalid boot configuration line {i + 1}: {line}");
            if (!enabled.Add(parts[1]))
                throw new InvalidDataException($"Duplicate service on boot configuration line {i + 1}: {parts[1]}");
        }

        return new BootServices(path, enabled);
    }

    public static (Tp3ServiceProvider, BootServices Boot) ServiceInitizalization(string bootFile,
        ITP3Logger logger, List<IServiceDescriptor> listOfServiceFactories)
    {   
        

        var availbleServiceName = 
            listOfServiceFactories.Select(f => (Name: f.ServiceName, Enabled:f.DefaultEnabled)).ToList();

        var bootResult = Boot.Load(bootFile, availbleServiceName);

        Boot.Run(bootResult.InitFile, logger);

        var enabledServices = listOfServiceFactories
            .Where(f => bootResult.IsEnabled(f.ServiceName))
            .Select(f => f.Create())
            .ToArray();

        var services = new Tp3ServiceProvider(enabledServices);

        return (services, bootResult);
    }


    public static async Task<PosixSignalRegistration?> MainLoop(ITP3Logger logger, IAgent ah)
    {
        var shutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            shutdown.TrySetResult();
        };
        Console.CancelKeyPress += onCancel;
        var sigterm = !OperatingSystem.IsWindows()
                    ? PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
                    {
                        context.Cancel = true;
                        shutdown.TrySetResult();
                    })
                    : null;

        try
        {
            logger.LogInformation("Starting agent host...");
            await ah.Start();
            logger.LogInformation("Agent services started; listeners may still be connecting. Press Ctrl+C to exit.");
            await shutdown.Task;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
            await ah.Stop();
        }

        return sigterm;
    }
}
