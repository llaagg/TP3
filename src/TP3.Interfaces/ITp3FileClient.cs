using TP3.Messages;

namespace TP3.Interfaces;

public sealed record Tp3DirectoryEntry(string Name, NodeType Type);

public interface ITp3FileClient
{
    Task<byte[]> ReadAllBytesAsync(string path);
    Task WriteBytesAsync(string path, byte[] data);
    Task<byte[]> ExecuteAsync(string path, byte[] input);
    Task<IReadOnlyList<Tp3DirectoryEntry>> ListDirectoryAsync(string path);
}

public static class Tp3FileClientExtensions
{
    public static async Task<string> ReadAllTextAsync(this ITp3FileClient client, string path)
    {
        using var reader = new StreamReader(new MemoryStream(await client.ReadAllBytesAsync(path)));
        return await reader.ReadToEndAsync();
    }

    public static Task WriteTextAsync(this ITp3FileClient client, string path, string value) =>
        client.WriteBytesAsync(path, System.Text.Encoding.UTF8.GetBytes(value));

    public static async Task<string> ExecuteTextAsync(this ITp3FileClient client, string path, string input)
    {
        using var reader = new StreamReader(new MemoryStream(
            await client.ExecuteAsync(path, System.Text.Encoding.UTF8.GetBytes(input))));
        return await reader.ReadToEndAsync();
    }
}
