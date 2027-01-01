namespace TP3.Interfaces;

public interface IServiceConfiguration
{
    // File names may contain /-separated paths within the service directory.
    Task EnsureDefaultsAsync(string serviceName, IReadOnlyDictionary<string, string> files);
    Task<string> ReadTextAsync(string serviceName, string fileName);
    Task EnsureDirectoryAsync(string serviceName, string directoryName);
    Task<IReadOnlyList<string>> ListFilesAsync(string serviceName, string directoryName);
    Task<bool> CreateTextIfAbsentAsync(string serviceName, string fileName, string content);
    Task UpdateTextAsync(string serviceName, string fileName, Func<string, Task<string>> update, CancellationToken cancellationToken = default);
}
