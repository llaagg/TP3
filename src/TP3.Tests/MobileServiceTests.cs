using System.Text;
using TP3.Service.Mobile;

namespace TP3.Tests;

public class MobileServiceTests
{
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
