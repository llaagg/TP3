namespace TP3.Tests;

public class MauiLoggerTests
{
    [Fact]
    public void LoggersKeepSeparateHistoryInNewestFirstOrder()
    {
        var client = new MauiLogger();
        var server = new ServerLogger();
        client.LogInformation("Client {Value}", 1);
        server.LogInformation("Server started");
        client.LogError("Client error");

        var clientLines = client.GetLogLines().Split('\n');

        Assert.Equal(2, clientLines.Length);
        Assert.EndsWith("Client error", clientLines[0]);
        Assert.EndsWith("Client 1", clientLines[1]);
        Assert.DoesNotContain("Server started", client.GetLogLines());
        Assert.EndsWith("Server started", server.GetLogLines());
        Assert.DoesNotContain("Client", server.GetLogLines());
    }

    [Fact]
    public void KeepsOnlyMostRecentMessages()
    {
        var logger = new MauiLogger();
        for (var i = 0; i < 1001; i++)
            logger.LogInformation("Message {Index}", i);

        var lines = logger.GetLogLines().Split('\n');

        Assert.Equal(1000, lines.Length);
        Assert.EndsWith("Message 1000", lines[0]);
        Assert.EndsWith("Message 1", lines[^1]);
    }

    [Fact]
    public void TailscaleSignInIsShownUntilListenerStarts()
    {
        var logger = new ServerLogger();
        var changes = 0;
        logger.TailscaleSignInChanged += () => changes++;

        logger.LogDebug("Tailscale: {Message}", "Authenticate at https://login.tailscale.com/a/abc123");
        Assert.Equal("https://login.tailscale.com/a/abc123", logger.TailscaleSignInUrl);
        logger.LogInformation("Tailscale listener started on port {Port}", 5000);
        Assert.Null(logger.TailscaleSignInUrl);
        Assert.Equal(2, changes);
    }

    [Theory]
    [InlineData("https://example.com/a/abc123")]
    [InlineData("https://login.tailscale.com.evil.example/a/abc123")]
    public void DoesNotTreatOtherUrlsAsTailscaleSignIn(string url)
    {
        var logger = new ServerLogger();
        logger.LogDebug("Tailscale: {Message}", url);
        Assert.Null(logger.TailscaleSignInUrl);
    }
}
