using System.Text;
using TP3.Agent.Logic.Agent;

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

   
    public void Bind(Agent agent)
    {
        if (!IsEnabled("filesystem"))
            return;
        if (agent.GetTrunk() is not Trunk trunk)
            throw new InvalidOperationException("The agent does not support shared namespace bindings.");
        trunk.Bind("/services/filesystem/state/config", "/config");
    }
}
