using System.Text;

public interface ILocalConfigService
{
    string ConfigDirectory { get; }
    Task<IReadOnlyList<string>> ListFilesAsync(CancellationToken cancellationToken = default);
    Task<string> ReadFileAsync(string relativePath, CancellationToken cancellationToken = default);
    Task WriteFileAsync(string relativePath, string content, CancellationToken cancellationToken = default);
    Task DeleteFileAsync(string relativePath, CancellationToken cancellationToken = default);
}

public sealed class LocalConfigService(string configDirectory) : ILocalConfigService
{
    private static readonly UTF8Encoding Utf8NoBom = new(false, true);
    private readonly string root = Path.GetFullPath(configDirectory);

    public string ConfigDirectory => root;

    public Task<IReadOnlyList<string>> ListFilesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(root))
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        IReadOnlyList<string> files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(path => !path.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        return Task.FromResult(files);
    }

    public async Task<string> ReadFileAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        var fullPath = ResolvePath(relativePath);
        return await File.ReadAllTextAsync(fullPath, Utf8NoBom, cancellationToken).ConfigureAwait(false);
    }

    public async Task WriteFileAsync(string relativePath, string content, CancellationToken cancellationToken = default)
    {
        var fullPath = ResolvePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await File.WriteAllTextAsync(fullPath, content ?? string.Empty, Utf8NoBom, cancellationToken).ConfigureAwait(false);
    }

    public Task DeleteFileAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = ResolvePath(relativePath);
        if (File.Exists(fullPath))
            File.Delete(fullPath);
        return Task.CompletedTask;
    }

    private string ResolvePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new InvalidDataException("Config path cannot be empty.");

        var normalized = relativePath.Trim().Replace('\\', '/').TrimStart('/');
        if (normalized.Length == 0 || Path.IsPathRooted(normalized))
            throw new InvalidDataException($"Invalid config path: {relativePath}");

        var combined = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!combined.StartsWith(rootWithSep, StringComparison.Ordinal))
            throw new InvalidDataException($"Config path escapes config directory: {relativePath}");

        return combined;
    }
}
