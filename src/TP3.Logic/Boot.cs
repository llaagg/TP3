using System.Runtime.InteropServices;
using System.Text;
using TP3.Interfaces;
using TP3.Protocol.Crud;
using TP3.Service.FileSystem;

public static class Boot
{
    public static string CreateInitFileIfMissing(
        string? initFile = null, 
        ITP3Logger? logger = null)
    {
        var path = Path.GetFullPath(initFile ?? Path.Combine(AppContext.BaseDirectory, "init"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // create mising init file if it does not exist
        if (!File.Exists(path))
        {
            // binding for config folder
            
            var configDir = initFile is null
                ? Path.Combine(AppContext.BaseDirectory, "config")
                : Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(configDir);
            var configDirBinding = $"bind {TP3PathArguments.Escape(FileSystemService.ToServicePath(configDir))} /config";

            CreateIfMissing(path, string.Join(Environment.NewLine,
                "# TP3 init file",
                "#",
                "# This is started by init service, in the order as in boot.tp3.",
                "#",
                "# Before this service i think you should have filesystem service initialized.",
                "#",
                "# All services where created in memory, init function wasn't called on them yet.",
                "# It is expected that you will mount /config tree node for all service to be able to access",
                "# theirs configuration.",
                "# Add your bindings below.",
                "",
                "# Most important binding with configs",
                configDirBinding,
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

    public static BootServices ExecBootTp3File(string path, List<IServiceDescriptor>  available)
    {
        path = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        if (!File.Exists(path))
            CreateBootTp3File(path, available);

        var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = File.ReadAllLines(path, new UTF8Encoding(false, true));
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !parts[0].Equals("service", StringComparison.OrdinalIgnoreCase) || !available.Any(s => s.ServiceName == parts[1]))
                throw new InvalidDataException($"Invalid boot configuration line {i + 1}: {line}");
            if (!enabled.Add(parts[1]))
                throw new InvalidDataException($"Duplicate service on boot configuration line {i + 1}: {parts[1]}");
        }

        return new BootServices(path, enabled);
    }

    private static void CreateBootTp3File(string path, List<IServiceDescriptor> available)
    {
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
            foreach (var service in available)
            {
                writer.WriteLine($"{(service.DefaultEnabled ? "" : "# ")}service {service.ServiceName}");
            }
        }
    }

    public static (Tp3ServiceProvider, BootServices Boot) ServiceInitizalization(string bootFile,
        ITP3Logger logger, List<IServiceDescriptor> listOfServiceFactories)
    {   

        var bootResult = Boot.ExecBootTp3File(bootFile, listOfServiceFactories);


        var services = new Tp3ServiceProvider();
        foreach (var service in listOfServiceFactories)
        {
            if (bootResult.IsEnabled(service.ServiceName))
            {
                try
                {
                    services.Add(service.Create());
                }
                catch (Exception ex)
                {
                    logger.LogError($"Failed to initialize service {service.ServiceName}: {ex.Message}");
                }
            }
        }

        Boot.CreateInitFileIfMissing(bootResult.InitFile, logger);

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
