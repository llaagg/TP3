namespace TP3.Tests;

public sealed class BootFileRenameTests
{
    [Fact]
    public void ExistingOldBootFileIsIgnored()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tp3-boot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var oldPath = Path.Combine(directory, "boot.tp3");
            var newPath = Path.Combine(directory, "boot");
            File.WriteAllText(oldPath, "# preserved\n");

            var result = Boot.ExecBootTp3File(newPath, []);

            Assert.Equal(newPath, result.Path);
            Assert.Equal("# preserved\n", File.ReadAllText(oldPath));
            Assert.Contains("# TP3 services.", File.ReadAllText(newPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ExistingNewBootFileTakesPrecedence()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tp3-boot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var oldPath = Path.Combine(directory, "boot.tp3");
            var newPath = Path.Combine(directory, "boot");
            File.WriteAllText(oldPath, "# old\n");
            File.WriteAllText(newPath, "# new\n");

            Boot.ExecBootTp3File(newPath, []);

            Assert.Equal("# old\n", File.ReadAllText(oldPath));
            Assert.Equal("# new\n", File.ReadAllText(newPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CustomBootFileDoesNotRenameExistingBootFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tp3-boot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var oldPath = Path.Combine(directory, "boot.tp3");
            var customPath = Path.Combine(directory, "custom.conf");
            File.WriteAllText(oldPath, "# old\n");

            Boot.ExecBootTp3File(customPath, []);

            Assert.True(File.Exists(customPath));
            Assert.Equal("# old\n", File.ReadAllText(oldPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
