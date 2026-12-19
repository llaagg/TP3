using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol.Base;

namespace TP3.Service.FileSystem;

public class StateNode : BaseNodeWithMeta
{
    private readonly string? configDirectory;

    public StateNode(string qid, string? configDirectory = null)
    {
        this.Id = qid;
        this.Name = "state";
        this.configDirectory = configDirectory;
    }

    public override string Id { get; }

    public override string Name { get; }

    public override NodeType NodeType => NodeType.Directory;

    public override IEnumerable<INode>? Children
    {
        get
        {
            if (configDirectory is not null)
                yield return new FileSystemNode(configDirectory, $"fs:{Guid.NewGuid():N}") { Name = "config" };
            var drives = DriveInfo.GetDrives();
            foreach (var drive in drives)
            {
                var normalized = drive.Name.TrimEnd(Path.DirectorySeparatorChar);
                var qid = $"fs:{normalized}:{Guid.NewGuid():N}";
                var node = new FileSystemNode(drive.Name, qid);
                if (drive.Name == Path.GetPathRoot(drive.Name))
                    node.Name = DriveName(drive.Name);
                yield return node;
            }
        }
    }

    public override ulong Length => 0;

    internal static string DriveName(string path) =>
        OperatingSystem.IsWindows() ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : "root";

    public override Task<ITP3DataStream?> Get()
    {
        return Task.FromResult<ITP3DataStream?>(null);
    }
}
