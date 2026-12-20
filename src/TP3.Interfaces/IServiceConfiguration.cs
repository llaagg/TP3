namespace TP3.Interfaces;

public interface IServiceConfiguration
{
    Task EnsureDefaultsAsync(string serviceName, IReadOnlyDictionary<string, string> files);
    Task<string> ReadTextAsync(string serviceName, string fileName);
}
