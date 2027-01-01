using System.Text;
using TP3.Service.FileSystem;
using TP3.Service.Pgp;

public interface ILocalConfigService
{
    string ConfigDirectory { get; }
    Task<IReadOnlyList<string>> ListFilesAsync(CancellationToken cancellationToken = default);
    Task<string> ReadFileAsync(string relativePath, CancellationToken cancellationToken = default);
    Task WriteFileAsync(string relativePath, string content, CancellationToken cancellationToken = default);
    Task DeleteFileAsync(string relativePath, CancellationToken cancellationToken = default);
    Task ApproveRequestAsync(string fingerprint, string template, CancellationToken cancellationToken = default);
    Task RejectRequestAsync(string fingerprint, CancellationToken cancellationToken = default);
    Task ReplaceFileAsync(string relativePath, string originalContent, string content, CancellationToken cancellationToken = default);
}

public sealed class LocalConfigService(string configDirectory) : ILocalConfigService
{
    private static readonly UTF8Encoding Utf8NoBom = new(false, true);
    private readonly string root = Path.GetFullPath(configDirectory);

    public string ConfigDirectory => root;
    private FileSystemServiceConfiguration IncomingConfiguration => new(root);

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

    public async Task ReplaceFileAsync(string relativePath, string originalContent, string content, CancellationToken cancellationToken = default)
    {
        if (relativePath is not ("incoming/peers.list" or "incoming/requests.list"))
        {
            await WriteFileAsync(relativePath, content, cancellationToken);
            return;
        }
        await IncomingConfiguration.UpdateTextAsync("incoming", relativePath["incoming/".Length..], text =>
        {
            if (text != originalContent)
                throw new InvalidOperationException("The file changed since it was opened. Refresh before saving.");
            _ = PeerApprovalRegistry.Parse(content);
            return Task.FromResult(content);
        }, cancellationToken);
    }

    public Task ApproveRequestAsync(string fingerprint, string template, CancellationToken cancellationToken = default) =>
        IncomingConfiguration.UpdateTextAsync("incoming", "requests.list", async requests =>
        {
            if (PeerApprovalRegistry.Parse(requests).Find(fingerprint) is null)
                throw new InvalidOperationException("The request is no longer pending.");
            _ = PeerApprovalRegistry.Parse($"{fingerprint} {template}");
            await IncomingConfiguration.UpdateTextAsync("incoming", "peers.list", peers =>
            {
                var existing = PeerApprovalRegistry.Parse(peers).Find(fingerprint);
                if (existing is not null && existing != template)
                    throw new InvalidOperationException("The peer is already approved with a different template.");
                return Task.FromResult(existing is not null ? peers :
                    peers + (peers.Length > 0 && !peers.EndsWith('\n') ? "\n" : "") + $"{fingerprint} {template}\n");
            }, cancellationToken);
            return RemoveRequest(requests, fingerprint);
        }, cancellationToken);

    public Task RejectRequestAsync(string fingerprint, CancellationToken cancellationToken = default) =>
        IncomingConfiguration.UpdateTextAsync("incoming", "requests.list", requests =>
        {
            if (PeerApprovalRegistry.Parse(requests).Find(fingerprint) is null)
                throw new InvalidOperationException("The request is no longer pending.");
            return Task.FromResult(RemoveRequest(requests, fingerprint));
        }, cancellationToken);

    private static string RemoveRequest(string text, string fingerprint) =>
        string.Join('\n', text.Split('\n').Where(line =>
        {
            var trimmed = line.Trim();
            return trimmed.Length == 0 || trimmed.StartsWith('#') ||
                !trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0]
                    .Equals(fingerprint, StringComparison.OrdinalIgnoreCase);
        }));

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
