using System.Text;
using TP3.Service.Mobile;

namespace TP3.Tests;

public class MobileServiceTests
{
    [Fact]
    public async Task SendSms_SubmitsMessageOnceAndReportsSubmission()
    {
        var calls = new List<(string To, string Message)>();
        using var service = new MobileService((to, message) =>
        {
            calls.Add((to, message));
            return Task.CompletedTask;
        });
        var command = service.Children!.Single().Children!.Single();
        var stream = (await command.Get())!;
        await stream.Open();
        var input = Encoding.UTF8.GetBytes("""{"to":"+1234567890","message":"Hello world"}""");
        await stream.Write(0, input);

        var response = Encoding.UTF8.GetString(await stream.Read(0, 4096));
        await stream.Read(0, 4096);

        Assert.Equal("send-sms", command.Name);
        Assert.Equal("SMS submitted to Android; delivery is not confirmed.", response);
        Assert.Equal(new[] { ("+1234567890", "Hello world") }, calls);
        stream.Close();
    }

    [Theory]
    [InlineData("""{"to":"","message":"hello"}""")]
    [InlineData("""{"to":"+123","message":" "}""")]
    [InlineData("""{"to":"+123"}""")]
    [InlineData("not json")]
    public async Task SendSms_RejectsInvalidInput(string input)
    {
        var called = false;
        using var service = new MobileService((_, _) =>
        {
            called = true;
            return Task.CompletedTask;
        });
        var stream = (await service.Children!.Single().Children!.Single().Get())!;
        await stream.Open();
        await stream.Write(0, Encoding.UTF8.GetBytes(input));

        await Assert.ThrowsAnyAsync<Exception>(() => stream.Read(0, 4096));
        Assert.False(called);
        stream.Close();
    }

    [Fact]
    public async Task SendSms_PropagatesSenderFailure()
    {
        using var service = new MobileService((_, _) => throw new UnauthorizedAccessException("SMS permission denied."));
        var stream = (await service.Children!.Single().Children!.Single().Get())!;
        await stream.Open();
        await stream.Write(0, Encoding.UTF8.GetBytes("""{"to":"+123","message":"hello"}"""));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => stream.Read(0, 4096));
        stream.Close();
    }
}
