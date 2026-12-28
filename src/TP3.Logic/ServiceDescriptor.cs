using TP3.Protocol.Base;


public delegate T ServiceCreator<T>()
    where T : IService;

public class ServiceDescriptor<T> : IServiceDescriptor
    where T : IService
{
    public bool DefaultEnabled { get; set; }
    public ServiceCreator<T> Creator { get; set; }
    private string? ServiceNameOverride { get; set; }

    public ServiceDescriptor(bool defaultEnabled,
        ServiceCreator<T> creator, string name = null!)
    {
        DefaultEnabled = defaultEnabled;
        Creator = creator;
        if (!string.IsNullOrEmpty(name))
            ServiceNameOverride = name;
    }
    public string ServiceName
    {
        get
        {
            return ServiceNameOverride
            ?? BaseDirectoryNode.NameCreator(typeof(T));
        }
    }

    public IService Create() => Creator();
}
