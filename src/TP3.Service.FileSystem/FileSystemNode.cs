using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol;

namespace TP3.Service.FileSystem;

public class FileSystemNode : INode
{
    public FileSystemNode(string absolutePath, string qid)
    {
        this.AbsolutePath = absolutePath;
        this.Id = qid;
        this.IsDirectory = Directory.Exists(absolutePath);
        this.Name = Path.GetFileName(absolutePath);

        if (string.IsNullOrWhiteSpace(this.Name))
        {
            this.Name = absolutePath;
        }
    }

    public string Id { get; }

    public string Name { get; set; }

    public NodeType NodeType => IsDirectory ? NodeType.Directory : NodeType.File;

    public string AbsolutePath { get; private set; }

    public bool IsDirectory { get; private set; }

    public IEnumerable<INode>? Children
    {
        get
        {
            if (!IsDirectory)
            {
                yield break;
            }

            var directories = Directory.GetDirectories(this.AbsolutePath);
            foreach (var directory in directories)
            {
                yield return new FileSystemNode(directory, $"fs:{Guid.NewGuid():N}");
            }

            var files = Directory.GetFiles(this.AbsolutePath);
            foreach (var file in files)
            {
                yield return new FileSystemNode(file, $"fs:{Guid.NewGuid():N}");
            }
        }
    }

    public INode? FindChild(string name)
    {
        if (!IsDirectory || string.IsNullOrEmpty(name) || name is "." or ".." ||
            name.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0)
        {
            return null;
        }

        var candidate = Path.Combine(this.AbsolutePath, name);
        if (Directory.Exists(candidate) || File.Exists(candidate))
        {
            return new FileSystemNode(candidate, $"fs:{Guid.NewGuid():N}");
        }

        try
        {
            return Children?.FirstOrDefault(child => child.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public ulong Length
    {
        get
        {
            if (IsDirectory)
            {
                return 0;
            }

            var fileInfo = new FileInfo(this.AbsolutePath);
            ulong length = 0;
            try
            {
                length = Convert.ToUInt64(fileInfo.Length);
            }catch (Exception ex)
            {
                // Handle the exception (e.g., log it) if needed
                length = 0;
            }
            return length;
        }
    }

    public Task<ITP3DataStream?> Get()
    {
        if (this.NodeType == NodeType.Directory)
        {
            return Task.FromResult<ITP3DataStream?>(null);
        }

        return Task.FromResult<ITP3DataStream?>(new FileSystemStream(this.AbsolutePath));
    }

    private sealed class FileSystemStream : ITP3DataStream
    {
        private readonly string path;
        private FileStream file;
        private TP3Stream stream;

        public FileSystemStream(string path)
        {
            this.path = path;
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream = new TP3Stream(file);
        }

        public uint Iounit => stream.Iounit;
        public ulong Position => stream.Position;
        public Task Open() => stream.Open();
        public Task<byte[]> Read(ulong offset, ulong maxCount) => stream.Read(offset, maxCount);

        public async Task<ulong> Write(ulong offset, byte[] data)
        {
            if (!file.CanWrite)
            {
                var writable = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                file.Dispose();
                file = writable;
                stream = new TP3Stream(file);
            }

            var count = await stream.Write(offset, data);
            if (offset == 0)
                file.SetLength((long)count);
            await file.FlushAsync();
            return count;
        }

        public void Close() => stream.Close();
    }
}
