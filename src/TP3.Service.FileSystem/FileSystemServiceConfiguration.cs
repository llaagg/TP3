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
            ValidateFilePath(name);
        EnsureNotLink(directory);
        var serviceDirectory = Path.Combine(directory, serviceName);
        Directory.CreateDirectory(serviceDirectory);
        EnsureNotLink(serviceDirectory);
        foreach (var (name, content) in files)
        {
            var filePath = ResolveFilePath(serviceDirectory, name, createDirectories: true);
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
        ValidateFilePath(fileName);
        EnsureNotLink(directory);
        var serviceDirectory = Path.Combine(directory, serviceName);
        EnsureNotLink(serviceDirectory);
        var path = ResolveFilePath(serviceDirectory, fileName, createDirectories: false);
        EnsureNotLink(path);
        return await File.ReadAllTextAsync(path, new UTF8Encoding(false, true));
    }

    public Task EnsureDirectoryAsync(string serviceName, string directoryName)
    {
        ValidateName(serviceName);
        ValidateFilePath(directoryName);
        EnsureNotLink(directory);
        var serviceDirectory = Path.Combine(directory, serviceName);
        Directory.CreateDirectory(serviceDirectory);
        EnsureNotLink(serviceDirectory);
        var path = ResolveFilePath(serviceDirectory, directoryName, createDirectories: true);
        Directory.CreateDirectory(path);
        EnsureNotLink(path);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> ListFilesAsync(string serviceName, string directoryName)
    {
        ValidateName(serviceName);
        ValidateFilePath(directoryName);
        EnsureNotLink(directory);
        var serviceDirectory = Path.Combine(directory, serviceName);
        EnsureNotLink(serviceDirectory);
        var path = ResolveFilePath(serviceDirectory, directoryName, createDirectories: false);
        EnsureNotLink(path);
        var entries = Directory.GetFileSystemEntries(path);
        foreach (var entry in entries)
        {
            EnsureNotLink(entry);
            if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0)
                throw new InvalidDataException($"Expected a configuration file: {entry}");
        }
        IReadOnlyList<string> names = entries.Select(Path.GetFileName).Select(name => name!).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        return Task.FromResult(names);
    }

    public async Task<bool> CreateTextIfAbsentAsync(string serviceName, string fileName, string content)
    {
        ValidateName(serviceName);
        ValidateFilePath(fileName);
        EnsureNotLink(directory);
        var serviceDirectory = Path.Combine(directory, serviceName);
        EnsureNotLink(serviceDirectory);
        var path = ResolveFilePath(serviceDirectory, fileName, createDirectories: false);
        FileStream file;
        try
        {
            file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }
        catch (IOException) when (File.Exists(path))
        {
            EnsureNotLink(path);
            return false;
        }
        await using (file)
        await using (var writer = new StreamWriter(file, new UTF8Encoding(false, true)))
            await writer.WriteAsync(content);
        return true;
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.Contains('/') || name.Contains('\\') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException($"Invalid configuration name: {name}");
    }

    private static void ValidateFilePath(string fileName)
    {
        foreach (var component in fileName.Split('/'))
            ValidateName(component);
    }

    private static string ResolveFilePath(string serviceDirectory, string fileName, bool createDirectories)
    {
        var components = fileName.Split('/');
        var parent = serviceDirectory;
        for (var i = 0; i < components.Length - 1; i++)
        {
            parent = Path.Combine(parent, components[i]);
            if (createDirectories)
                Directory.CreateDirectory(parent);
            EnsureNotLink(parent);
        }
        return Path.Combine(parent, components[^1]);
    }

    private static void EnsureNotLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Configuration links are not supported: {path}");
    }
}
