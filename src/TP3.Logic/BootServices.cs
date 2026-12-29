public sealed class BootServices
{
    private readonly HashSet<string> enabled;

    public BootServices(string path, HashSet<string> enabled)
    {
        Path = path;
        this.enabled = enabled;
    }

    public string Path { get; }
    public string ConfigDirectory => System.IO.Path.GetDirectoryName(Path)!;
    public string InitFile => System.IO.Path.Combine(ConfigDirectory, "init");
    public bool IsEnabled(string name) => enabled.Contains(name);

}
