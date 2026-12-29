public sealed class Tp3ServiceProvider
{
    private readonly List<IService> services;

    public Tp3ServiceProvider(IEnumerable<IService> services = null!)
    {
        this.services = new List<IService>(services ?? Enumerable.Empty<IService>());
        Services = this.services.AsReadOnly();
    }

    public IReadOnlyList<IService> Services { get; }

    public void Add(IService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        services.Add(service);
    }
}
