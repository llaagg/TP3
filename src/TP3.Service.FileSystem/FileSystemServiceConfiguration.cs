using System.Text;
using TP3.Interfaces;

namespace TP3.Service.FileSystem;

public sealed class FileSystemServiceConfiguration(string directory) : IServiceConfiguration
{
    private readonly string directory = Path.GetFullPath(directory);

    public async Task EnsureDefaultsAsync(string serviceName, IReadOnlyDictionary<string, string> files)
    {
        ValidateName(serviceName);
        foreach (var name in files.Keys)
            ValidateName(name);
        EnsureNotLink(directory);
        var serviceDirectory = Path.Combine(directory, serviceName);
        Directory.CreateDirectory(serviceDirectory);
        EnsureNotLink(serviceDirectory);
        foreach (var (name, content) in files)
        {
            var filePath = Path.Combine(serviceDirectory, name);
            FileStream file;
            try
            {
                file = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            }
            catch (IOException) when (File.Exists(filePath))
            {
                EnsureNotLink(filePath);
                continue;
            }
            await using (file)
            await using (var writer = new StreamWriter(file, new UTF8Encoding(false, true)))
                await writer.WriteAsync(content);
        }
    }

    public async Task<string> ReadTextAsync(string serviceName, string fileName)
    {
        ValidateName(serviceName);
        ValidateName(fileName);
        EnsureNotLink(directory);
        var serviceDirectory = Path.Combine(directory, serviceName);
        EnsureNotLink(serviceDirectory);
        var path = Path.Combine(serviceDirectory, fileName);
        EnsureNotLink(path);
        return await File.ReadAllTextAsync(path, new UTF8Encoding(false, true));
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.Contains('/') || name.Contains('\\') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException($"Invalid configuration name: {name}");
    }

    private static void EnsureNotLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Configuration links are not supported: {path}");
    }
}
