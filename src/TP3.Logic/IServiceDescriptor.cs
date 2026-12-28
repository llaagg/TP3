

public interface IServiceDescriptor
{
    string ServiceName { get; }
    bool DefaultEnabled { get; }
    IService Create();
}