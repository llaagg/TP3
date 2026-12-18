namespace TP3.Protocol.Crud;

public static class TP3Path
{
    public const char Separator = '/';

    public static string[] Split(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return [];
        }

        var segments = path.Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var segment in segments)
        {
            Validate(segment);
        }
        return segments;
    }

    public static string Join(IEnumerable<string> segments)
    {
        var list = segments.ToArray();
        foreach (var segment in list)
        {
            Validate(segment);
        }
        return string.Join(Separator, list);
    }

    private static void Validate(string segment)
    {
        if (segment is "." or ".." || segment.Contains('\\'))
        {
            throw new ArgumentException($"Invalid path segment: {segment}");
        }
    }
}
