using System.Text;
using TP3.Agent.Logic.Agent;

public sealed class BootServices
{
    private readonly HashSet<string> enabled;

    private BootServices(string path, HashSet<string> enabled)
    {
        Path = path;
        this.enabled = enabled;
    }

    public string Path { get; }
    public string ConfigDirectory => System.IO.Path.GetDirectoryName(Path)!;
    public string InitFile => System.IO.Path.Combine(ConfigDirectory, "init");
    public bool IsEnabled(string name) => enabled.Contains(name);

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

    public void Bind(Agent agent)
    {
        if (!IsEnabled("filesystem"))
            return;
        if (agent.GetTrunk() is not Trunk trunk)
            throw new InvalidOperationException("The agent does not support shared namespace bindings.");
        trunk.Bind("/services/filesystem/state/config", "/config");
    }
}
