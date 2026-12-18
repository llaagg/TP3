using TP3.Interfaces;
using TP3.Protocol;
using TP3.Protocol.Base;

namespace TP3.Service.Mobile;

public sealed class MobileService : BaseDirectoryNode, IService
{
    public MobileService(Func<string, string, Task> sendSms) : base("mobile")
    {
        ArgumentNullException.ThrowIfNull(sendSms);
        this.Meta(MetaField.Description, "Send SMS messages from the mobile device.");
        var control = new BaseDirectoryNode("control");
        control.Meta(MetaField.Description, "Mobile SMS commands. Write the request, then read the response to execute.");
        control.AddChild(new SendSms(sendSms)
            .Meta(MetaField.Description, "Send an SMS. Input: recipient number followed by whitespace and the message text. Leading whitespace before the recipient and message is ignored. Output: submission status; delivery is not confirmed.")
            .Meta(MetaField.Arguments, "+1234567890 Hello world")
            .Meta(MetaField.SampleOutput, "SMS submitted to Android; delivery is not confirmed."));
        this.AddMetaNodes(control);
        AddChild(control);
    }

    public Task Init(IAgent me) => Task.CompletedTask;
    public Task Start() => Task.CompletedTask;
    public Task Stop() => Task.CompletedTask;
    public void Dispose() { }

    private sealed class SendSms(Func<string, string, Task> sendSms) : BaseControlCommand
    {
        protected override async Task HandleStreamCommand(Stream input, Stream output)
        {
            using var reader = new StreamReader(input, leaveOpen: true);
            var request = (await reader.ReadToEndAsync()).TrimStart();
            var separator = 0;
            while (separator < request.Length && !char.IsWhiteSpace(request[separator]))
                separator++;

            var to = request[..separator];
            var message = request[separator..].TrimStart();
            if (string.IsNullOrWhiteSpace(to) || string.IsNullOrWhiteSpace(message))
                throw new ArgumentException("SMS requires a recipient number followed by message text.");

            await sendSms(to, message);
            using var writer = new StreamWriter(output, leaveOpen: true);
            await writer.WriteAsync("SMS submitted to Android; delivery is not confirmed.");
        }
    }

}
