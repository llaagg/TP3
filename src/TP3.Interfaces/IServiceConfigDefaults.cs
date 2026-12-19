namespace TP3.Interfaces;

public interface IServiceConfigDefaults
{
    IReadOnlyDictionary<string, string> DefaultConfigFiles { get; }
}

public static class ServiceConfigDefaultsExtensions
{
    public static Task EnsureDefaultsAsync<T>(this T service, IAgent agent)
        where T : IService, IServiceConfigDefaults
    {
        var configuration = agent.Configuration
            ?? throw new InvalidOperationException($"Configuration is unavailable for service '{service.Name}'.");
        return configuration.EnsureDefaultsAsync(service.Name, service.DefaultConfigFiles);
    }
}
