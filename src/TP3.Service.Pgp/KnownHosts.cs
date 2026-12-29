using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TP3.Service.Pgp;

[JsonSerializable(typeof(Dictionary<string, string>))]
internal partial class KnownHostsJsonContext : JsonSerializerContext;

public sealed class KnownHosts(string directory)
{
    private readonly string directory = Path.GetFullPath(directory);

    public async Task<bool> ConfirmAsync(string host, string fingerprint,
        Func<CancellationToken, Task<bool>> prompt, CancellationToken cancellationToken)
    {
        var key = NormalizeHost(host);
        ValidateFingerprint(fingerprint);
        using (Lock())
        {
            var pins = Load();
            if (pins.TryGetValue(key, out var saved))
                return Match(saved, fingerprint);
        }

        if (!await prompt(cancellationToken))
            return false;
        cancellationToken.ThrowIfCancellationRequested();
        using (Lock())
        {
            var pins = Load();
            if (pins.TryGetValue(key, out var saved))
                return Match(saved, fingerprint);
            pins.Add(key, fingerprint.ToUpperInvariant());
            Save(pins);
        }
        return true;
    }

    public async Task<bool> ConfirmAsync(string host, string fingerprint,
        Func<string?, CancellationToken, Task<bool>> prompt, CancellationToken cancellationToken)
    {
        var key = NormalizeHost(host);
        ValidateFingerprint(fingerprint);
        string? saved;
        using (Lock())
        {
            var pins = Load();
            if (pins.TryGetValue(key, out saved) &&
                saved.Equals(fingerprint, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!await prompt(saved, cancellationToken))
            return false;
        cancellationToken.ThrowIfCancellationRequested();
        using (Lock())
        {
            var pins = Load();
            pins[key] = fingerprint.ToUpperInvariant();
            Save(pins);
        }
        return true;
    }

    private static bool Match(string saved, string fingerprint)
    {
        if (!saved.Equals(fingerprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Server fingerprint differs from the saved fingerprint. Verify the change before updating known-hosts.json.");
        return true;
    }

    private static string NormalizeHost(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return host.Trim().TrimEnd('.').ToLowerInvariant();
    }

    private static void ValidateFingerprint(string fingerprint)
    {
        if (fingerprint is null || fingerprint.Length != 40 || fingerprint.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidDataException("Invalid server fingerprint in known hosts.");
    }

    private FileStream Lock()
    {
        Directory.CreateDirectory(directory);
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(Path.Combine(directory, "known-hosts.lock"), options); }
            catch (IOException) when (timer.Elapsed < TimeSpan.FromSeconds(3)) { Thread.Sleep(10); }
        }
    }

    private Dictionary<string, string> Load()
    {
        var path = Path.Combine(directory, "known-hosts.json");
        FileStream file;
        try { file = File.OpenRead(path); }
        catch (FileNotFoundException) { return new Dictionary<string, string>(StringComparer.Ordinal); }
        using (file)
        using (var document = JsonDocument.Parse(file))
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Known hosts must be a JSON object.");
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in document.RootElement.EnumerateObject())
            {
                var key = NormalizeHost(entry.Name);
                if (entry.Value.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("Known hosts contains an invalid fingerprint.");
                var fingerprint = entry.Value.GetString()!;
                if (key.Length == 0 || !result.TryAdd(key, fingerprint))
                    throw new InvalidDataException("Known hosts contains an invalid or duplicate host.");
                ValidateFingerprint(fingerprint);
            }
            return result;
        }
    }

    private void Save(Dictionary<string, string> pins)
    {
        var path = Path.Combine(directory, "known-hosts.json");
        var temporary = Path.Combine(directory, $".known-hosts-{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(file, pins, KnownHostsJsonContext.Default.DictionaryStringString);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
