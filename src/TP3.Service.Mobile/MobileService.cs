using System.Text.Json;
using TP3.Interfaces;
using TP3.Protocol;
using TP3.Protocol.Base;

namespace TP3.Service.Mobile;

public sealed class MobileService : BaseDirectoryNode, IService
{
    public MobileService(Func<string, string, Task> sendSms) : base("mobile")
    {
        ArgumentNullException.ThrowIfNull(sendSms);
        var control = new BaseDirectoryNode("control");
        control.AddChild(new SendSms(sendSms));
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
            var request = await JsonSerializer.DeserializeAsync<SmsRequest>(input);
            if (request is null || string.IsNullOrWhiteSpace(request.To) || string.IsNullOrWhiteSpace(request.Message))
                throw new ArgumentException("SMS requires non-empty 'to' and 'message' fields.");

            await sendSms(request.To, request.Message);
            using var writer = new StreamWriter(output, leaveOpen: true);
            await writer.WriteAsync("SMS submitted to Android; delivery is not confirmed.");
        }
    }

    private sealed class SmsRequest
    {
        [System.Text.Json.Serialization.JsonPropertyName("to")]
        public string? To { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("message")]
        public string? Message { get; set; }
    }
}
