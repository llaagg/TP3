namespace TP3.Interfaces;

public static class ServiceSettings
{
    public static Dictionary<string, string> Parse(string text, params string[] allowedKeys)
    {
        var allowed = new HashSet<string>(allowedKeys, StringComparer.OrdinalIgnoreCase);
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StringReader(text);
        var lineNumber = 0;
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            var value = line.Trim();
            if (value.Length == 0 || value.StartsWith('#'))
                continue;
            var parts = value.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !allowed.Contains(parts[0]) ||
                parts[1].Length == 0 || !settings.TryAdd(parts[0], parts[1]))
                throw new InvalidDataException($"Invalid configuration line {lineNumber}: {line}");
        }
        return settings;
    }

    public static int Port(IReadOnlyDictionary<string, string> settings, int defaultPort)
    {
        if (!settings.TryGetValue("port", out var value))
            return defaultPort;
        if (!int.TryParse(value, out var port) || port is < 1 or > 65535)
            throw new InvalidDataException("Port must be an integer between 1 and 65535.");
        return port;
    }
}
