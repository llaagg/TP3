using System.Globalization;
using TP3.Interfaces;
using TP3.Protocol;
using TP3.Protocol.Base;

namespace TP3.Service.Mobile;

public sealed record SimCard(int Slot, string? Network, string? Alias, Func<string> ReadNumber);
public sealed record SimCardsState(bool PermissionGranted, IReadOnlyList<SimCard> Cards);
public sealed record MobilePermissions(bool Sms, bool PhoneState, bool? PhoneNumbers);

public sealed class MobileService : BaseDirectoryNode, IService
{
    public MobileService(Func<string, string, Task> sendSms, Func<int, string, string, Task>? sendSmsOnSim = null,
        Func<SimCardsState>? getSimCards = null, Func<Task>? authorizeSimCards = null,
        Func<MobilePermissions>? getPermissions = null) : base("mobile")
    {
        ArgumentNullException.ThrowIfNull(sendSms);
        this.Meta(MetaField.Description, "Send SMS messages from the mobile device.");
        var control = new BaseDirectoryNode("control");
        control.Meta(MetaField.Description, "Mobile SMS commands. Write the request, then read the response to execute.");
        control.AddChild(new SendSms("send-sms", false, (_, to, message) => sendSms(to, message))
            .Meta(MetaField.Description, "Send an SMS. Input: recipient number followed by whitespace and the message text. Leading whitespace before the recipient and message is ignored. Output: submission status; delivery is not confirmed.")
            .Meta(MetaField.Arguments, "+1234567890 Hello world")
            .Meta(MetaField.SampleOutput, "SMS submitted to Android; delivery is not confirmed."));
        if (sendSmsOnSim is not null)
        {
            control.AddChild(new SendSms("send-sms-on-sim", true, (slot, to, message) => sendSmsOnSim(slot!.Value, to, message))
                .Meta(MetaField.Description, "Send an SMS using an active SIM slot. Input: 1-based SIM slot number, recipient number and message text, separated by whitespace. Output: submission status; delivery is not confirmed.")
                .Meta(MetaField.Arguments, "1 +1234567890 Hello world")
                .Meta(MetaField.SampleOutput, "SMS submitted to Android; delivery is not confirmed."));
        }
        if ((getSimCards is not null && authorizeSimCards is not null) || getPermissions is not null)
        {
            var state = new BaseDirectoryNode("state");
            if (getSimCards is not null && authorizeSimCards is not null)
            {
                control.AddChild(new AuthorizeSimCards(authorizeSimCards)
                    .Meta(MetaField.Description, "Request phone-state and phone-number permissions for SIM information. Read to execute; open the app to grant permissions.")
                    .Meta(MetaField.Arguments, "(none)")
                    .Meta(MetaField.SampleOutput, "SIM permissions granted."));
                state.AddChild(new SimCardsDirectory(getSimCards));
            }
            if (getPermissions is not null)
                state.AddChild(new StreamNode(() => DescribePermissions(getPermissions()), "permissions"));
            AddChild(state);
        }
        this.AddMetaNodes(control);
        AddChild(control);
    }

    public Task Init(IAgent me) => Task.CompletedTask;
    public Task Start() => Task.CompletedTask;
    public Task Stop() => Task.CompletedTask;
    public void Dispose() { }

    private static string DescribePermissions(MobilePermissions permissions)
    {
        static string Status(bool granted) => granted ? "granted" : "not granted";
        var phoneNumbers = permissions.PhoneNumbers is bool granted ? Status(granted) : "not required";
        return $"SMS: {Status(permissions.Sms)}\n" +
               $"Phone state: {Status(permissions.PhoneState)}\n" +
               $"Phone numbers: {phoneNumbers}\n" +
               "SMS requires SMS permission; sending on a SIM also requires phone-state permission. " +
               "Phone-number permission is only needed to read the SIM number. " +
               "Open the Android app or its system settings to grant missing permissions.\n";
    }

    private sealed class SimCardsDirectory(Func<SimCardsState> getSimCards) : BaseNodeWithMeta
    {
        public override string Id { get; } = Guid.NewGuid().ToString()[..8];
        public override string Name => "sim-cards";
        public override TP3.Messages.NodeType NodeType => TP3.Messages.NodeType.Directory;
        public override ulong Length => 0;
        public override IEnumerable<INode> Children
        {
            get
            {
                var state = getSimCards();
                var nodes = new List<INode>
                {
                    new StreamNode(() => state.PermissionGranted
                        ? "Phone-state permission granted."
                        : "Phone-state permission required. Read control/authorize-sim-cards to request it.", "status")
                };
                if (state.PermissionGranted)
                {
                    foreach (var sim in state.Cards.OrderBy(sim => sim.Slot))
                    {
                        var directory = new BaseDirectoryNode(sim.Slot.ToString(CultureInfo.InvariantCulture));
                        directory.AddChild(new StreamNode(sim.ReadNumber, "number"));
                        directory.AddChild(new StreamNode(() => sim.Network ?? "", "network"));
                        directory.AddChild(new StreamNode(() => sim.Alias ?? "", "alias"));
                        nodes.Add(directory);
                    }
                }
                return nodes;
            }
        }
        public override Task<ITP3DataStream?> Get() => Task.FromResult<ITP3DataStream?>(null);
    }

    private sealed class AuthorizeSimCards(Func<Task> authorize) : BaseControlCommand
    {
        protected override async Task HandleStreamCommand(Stream input, Stream output)
        {
            using var reader = new StreamReader(input, leaveOpen: true);
            if (!string.IsNullOrWhiteSpace(await reader.ReadToEndAsync()))
                throw new ArgumentException("authorize-sim-cards takes no arguments.");
            await authorize();
            using var writer = new StreamWriter(output, leaveOpen: true);
            await writer.WriteAsync("SIM permissions granted.");
        }
    }

    private sealed class SendSms(string name, bool requiresSlot, Func<int?, string, string, Task> sendSms) : BaseControlCommand
    {
        public override string Name => name;

        protected override async Task HandleStreamCommand(Stream input, Stream output)
        {
            using var reader = new StreamReader(input, leaveOpen: true);
            var request = (await reader.ReadToEndAsync()).TrimStart();
            int? slot = null;
            if (requiresSlot)
            {
                var slotEnd = 0;
                while (slotEnd < request.Length && !char.IsWhiteSpace(request[slotEnd]))
                    slotEnd++;
                if (!int.TryParse(request[..slotEnd], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedSlot) || parsedSlot < 1)
                    throw new ArgumentException("SIM slot must be a positive 1-based number.");
                slot = parsedSlot;
                request = request[slotEnd..].TrimStart();
            }
            var separator = 0;
            while (separator < request.Length && !char.IsWhiteSpace(request[separator]))
                separator++;

            var to = request[..separator];
            var message = request[separator..].TrimStart();
            if (string.IsNullOrWhiteSpace(to) || string.IsNullOrWhiteSpace(message))
                throw new ArgumentException("SMS requires a recipient number followed by message text.");

            await sendSms(slot, to, message);
            using var writer = new StreamWriter(output, leaveOpen: true);
            await writer.WriteAsync("SMS submitted to Android; delivery is not confirmed.");
        }
    }

}
