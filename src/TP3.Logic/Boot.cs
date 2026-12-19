using System.Text;
using TP3.Protocol.Crud;
using TP3.Service.FileSystem;

public static class Boot
{
    public static string Run(string? initFile = null, ITP3Logger? logger = null, bool bindSelf = true)
    {
        var path = Path.GetFullPath(initFile ?? Path.Combine(AppContext.BaseDirectory, "init"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path))
        {
            var binding = bindSelf
                ? $"bind {TP3PathArguments.Escape(FileSystemService.ToServicePath(path))} /config/init"
                : "# Add TP3 commands to run at startup.";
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
}
