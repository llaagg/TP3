using System.Text;
using TP3.Service.Mobile;
using TP3.Tests.Integration;

namespace TP3.Tests;

public class MobileServiceTests
{
    [Fact]
    public async Task MobilePermissionStatusReportsMissingPermissionsAndRefreshes()
    {
        var permissions = new MobilePermissions(false, true, null);
        using var service = new MobileService((_, _) => Task.CompletedTask, getPermissions: () => permissions);
        var state = service.Children!.Single(node => node.Name == "state");

        var status = await ReadFile(state, "permissions");
        Assert.Contains("SMS: not granted", status);
        Assert.Contains("Phone state: granted", status);
        Assert.Contains("Phone numbers: not required", status);
        Assert.Contains("system settings", status);

        permissions = new MobilePermissions(true, false, false);
        status = await ReadFile(state, "permissions");
        Assert.Contains("SMS: granted", status);
        Assert.Contains("Phone state: not granted", status);
        Assert.Contains("Phone numbers: not granted", status);
    }

    [Fact]
    public async Task SimCardsStateUsesSmsSlotNumbersAndRefreshes()
    {
        var cards = new List<SimCard>
        {
            new(2, "Network B", "Travel", () => "+222"),
            new(1, "Network A", null, () => "+111")
        };
        using var service = new MobileService((_, _) => Task.CompletedTask, (_, _, _) => Task.CompletedTask,
            () => new SimCardsState(true, cards), () => Task.CompletedTask);
        var simCards = service.Children!.Single(node => node.Name == "state").Children!.Single(node => node.Name == "sim-cards");

        Assert.Equal(new[] { "status", "1", "2" }, simCards.Children!.Select(node => node.Name));
        var sim = simCards.Children!.Single(node => node.Name == "2");
        Assert.Equal("+222", await ReadFile(sim, "number"));
        Assert.Equal("Network B", await ReadFile(sim, "network"));
        Assert.Equal("Travel", await ReadFile(sim, "alias"));
        Assert.Equal("", await ReadFile(simCards.Children!.Single(node => node.Name == "1"), "alias"));

        cards.RemoveAt(0);
        Assert.Equal(new[] { "status", "1" }, simCards.Children!.Select(node => node.Name));
    }

    [Fact]
    public async Task SimCardsPermissionIsExplicitAndCanBeRequested()
    {
        var granted = false;
        using var service = new MobileService((_, _) => Task.CompletedTask, null,
            () => new SimCardsState(granted, []), () =>
            {
                granted = true;
                return Task.CompletedTask;
            });
        var simCards = service.Children!.Single(node => node.Name == "state").Children!.Single(node => node.Name == "sim-cards");
        Assert.Equal(new[] { "status" }, simCards.Children!.Select(node => node.Name));
        Assert.Contains("permission required", await ReadFile(simCards, "status"));
        var command = service.Children!.Single(node => node.Name == "control").Children!.Single(node => node.Name == "authorize-sim-cards");
        var stream = (await command.Get())!;
        await stream.Open();
        Assert.False(granted);
        Assert.Equal("SIM permissions granted.", Encoding.UTF8.GetString(await stream.Read(0, 4096)));
        Assert.True(granted);
        Assert.Contains("permission granted", await ReadFile(simCards, "status"));
        stream.Close();
    }

    [Fact]
    public async Task SimNumberPermissionFailureIsReported()
    {
        using var service = new MobileService((_, _) => Task.CompletedTask, null,
            () => new SimCardsState(true, [new SimCard(1, null, null, () => throw new UnauthorizedAccessException("Phone-number permission required."))]),
            () => Task.CompletedTask);
        var sim = service.Children!.Single(node => node.Name == "state").Children!
            .Single(node => node.Name == "sim-cards").Children!.Single(node => node.Name == "1");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ReadFile(sim, "number"));
    }

    [Fact]
    public async Task SimStateCanBeReadThroughTp3()
    {
        using var service = new MobileService((_, _) => Task.CompletedTask, null,
            () => new SimCardsState(true, [new SimCard(2, "Network B", "Travel", () => "+222")]),
            () => Task.CompletedTask);
        TP3.Messages.TP3Message response = null!;
        var (pipe, agent) = await FlowTest.InitilizeTP3(new List<TP3.Interfaces.INode> { service }, message =>
        {
            response = message;
            return Task.CompletedTask;
        });
        await agent.Handle(pipe, FlowTest.AttachMessage("root"));
        await agent.Handle(pipe, FlowTest.WalkMessage("root", "sim", "services", "service1", "mobile", "state", "sim-cards", "2", "number"));
        Assert.Equal(7, response.WalkResponse.Infos.Count);
        await agent.Handle(pipe, FlowTest.OpenMessage("sim"));
        await agent.Handle(pipe, FlowTest.ReadMessage("sim", 0, 4096));
        Assert.Equal("+222", response.ReadResponse.Data.ToStringUtf8());
        await agent.Handle(pipe, FlowTest.ClunkMessage("sim"));
    }

    private static async Task<string> ReadFile(TP3.Interfaces.INode directory, string name)
    {
        var stream = (await directory.Children!.Single(node => node.Name == name).Get())!;
        try
        {
            await stream.Open();
            return Encoding.UTF8.GetString(await stream.Read(0, 4096));
        }
        finally
        {
            stream.Close();
        }
    }

    [Theory]
    [InlineData("+1234567890 Hello world", "+1234567890", "Hello world")]
    [InlineData("  +1234567890\t \r\nHello\nworld  ", "+1234567890", "Hello\nworld  ")]
    public async Task SendSms_SubmitsMessageOnceAndReportsSubmission(string input, string to, string message)
    {
        var calls = new List<(string To, string Message)>();
        using var service = new MobileService((to, message) =>
        {
            calls.Add((to, message));
            return Task.CompletedTask;
        });
        var command = service.Children!.Single().Children!.Single(node => node.Name == "send-sms");
        var stream = (await command.Get())!;
        await stream.Open();
        await stream.Write(0, Encoding.UTF8.GetBytes(input));

        var response = Encoding.UTF8.GetString(await stream.Read(0, 4096));
        await stream.Read(0, 4096);

        Assert.Equal("send-sms", command.Name);
        Assert.Equal("SMS submitted to Android; delivery is not confirmed.", response);
        Assert.Equal(new[] { (to, message) }, calls);
        stream.Close();
    }

    [Theory]
    [InlineData("1 +1234567890 Hello world", 1, "+1234567890", "Hello world")]
    [InlineData("  2\t+1234567890\nHello\nworld  ", 2, "+1234567890", "Hello\nworld  ")]
    public async Task SendSmsOnSim_UsesSelectedSlot(string input, int slot, string to, string message)
    {
        var calls = new List<(int Slot, string To, string Message)>();
        using var service = new MobileService(
            (_, _) => throw new InvalidOperationException("Default sender must not be used."),
            (selectedSlot, destination, text) =>
            {
                calls.Add((selectedSlot, destination, text));
                return Task.CompletedTask;
            });
        var command = service.Children!.Single().Children!.Single(node => node.Name == "send-sms-on-sim");
        var stream = (await command.Get())!;
        await stream.Open();
        await stream.Write(0, Encoding.UTF8.GetBytes(input));
        Assert.Empty(calls);

        var response = Encoding.UTF8.GetString(await stream.Read(0, 4096));
        await stream.Read(0, 4096);

        Assert.Equal("SMS submitted to Android; delivery is not confirmed.", response);
        Assert.Equal(new[] { (slot, to, message) }, calls);
        stream.Close();
    }

    [Theory]
    [InlineData("")]
    [InlineData("0 +123 hello")]
    [InlineData("-1 +123 hello")]
    [InlineData("slot1 +123 hello")]
    [InlineData("1")]
    [InlineData("1 +123")]
    public async Task SendSmsOnSim_RejectsInvalidInput(string input)
    {
        var called = false;
        using var service = new MobileService((_, _) => Task.CompletedTask, (_, _, _) =>
        {
            called = true;
            return Task.CompletedTask;
        });
        var command = service.Children!.Single().Children!.Single(node => node.Name == "send-sms-on-sim");
        var stream = (await command.Get())!;
        await stream.Open();
        await stream.Write(0, Encoding.UTF8.GetBytes(input));

        await Assert.ThrowsAsync<ArgumentException>(() => stream.Read(0, 4096));
        Assert.False(called);
        stream.Close();
    }

    [Fact]
    public async Task SendSmsOnSim_PropagatesSenderFailure()
    {
        using var service = new MobileService((_, _) => Task.CompletedTask, (_, _, _) =>
            throw new InvalidOperationException("No active subscription in SIM slot 2."));
        var command = service.Children!.Single().Children!.Single(node => node.Name == "send-sms-on-sim");
        var stream = (await command.Get())!;
        await stream.Open();
        await stream.Write(0, Encoding.UTF8.GetBytes("2 +123 hello"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => stream.Read(0, 4096));
        stream.Close();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n ")]
    [InlineData("+123")]
    [InlineData("+123 \t\r\n")]
    public async Task SendSms_RejectsInvalidInput(string input)
    {
        var called = false;
        using var service = new MobileService((_, _) =>
        {
            called = true;
            return Task.CompletedTask;
        });
        var stream = (await service.Children!.Single().Children!.Single(node => node.Name == "send-sms").Get())!;
        await stream.Open();
        await stream.Write(0, Encoding.UTF8.GetBytes(input));

        await Assert.ThrowsAsync<ArgumentException>(() => stream.Read(0, 4096));
        Assert.False(called);
        stream.Close();
    }

    [Fact]
    public async Task SendSms_PropagatesSenderFailure()
    {
        using var service = new MobileService((_, _) => throw new UnauthorizedAccessException("SMS permission denied."));
        var stream = (await service.Children!.Single().Children!.Single(node => node.Name == "send-sms").Get())!;
        await stream.Open();
        await stream.Write(0, Encoding.UTF8.GetBytes("+123 hello"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => stream.Read(0, 4096));
        stream.Close();
    }

    [Theory]
    [InlineData("Description", "recipient number")]
    [InlineData("Arguments", "+1234567890 Hello world")]
    [InlineData("SampleOutput", "delivery is not confirmed")]
    public async Task SendSms_MetadataIsAccessibleThroughMetaGet(string field, string expected)
    {
        using var service = new MobileService((_, _) => Task.CompletedTask);
        var control = service.Children!.Single(node => node.Name == "control");
        var stream = (await control.Children!.Single(node => node.Name == "meta-get").Get())!;
        await stream.Open();
        await stream.Write(0, Encoding.UTF8.GetBytes($"{field} control send-sms"));

        var response = Encoding.UTF8.GetString(await stream.Read(0, 4096));

        Assert.Contains(expected, response);
        stream.Close();
    }
}
