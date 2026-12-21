using Google.Protobuf;
using TP3.Agent.Logic.Protocol;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Tests.Integration;

namespace TP3.Tests;

public class SignedMessageTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignatureCanAccompanyAnyPayloadButIsNotAcceptedYet(bool response)
    {
        var context = new TP3SigningContext
        {
            Version = 1,
            SessionId = ByteString.CopyFromUtf8("session"),
            Sequence = 1,
            SignerFingerprint = ByteString.CopyFromUtf8("fingerprint"),
            Direction = response ? TP3MessageDirection.Response : TP3MessageDirection.Request
        }.ToByteString();
        var message = new TP3Message
        {
            Tag = "handle",
            Signature = new TP3MessageSignature
            {
                Context = context,
                Value = ByteString.CopyFromUtf8("signature")
            }
        };
        if (response)
            message.ReadResponse = new TP3ReadResponse { Data = ByteString.CopyFromUtf8("data") };
        else
            message.AttachRequest = new TP3AttachRequest();

        var parsed = TP3Message.Parser.ParseFrom(message.ToByteArray());
        Assert.Equal(message, parsed);
        Assert.Equal(context, parsed.Signature.Context);
        using var stream = new MemoryStream(TP3Serializer.SerializeBytes(message));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            TP3Serializer.ReadMessageAsync(stream, CancellationToken.None));

        TP3Message? reply = null;
        var (pipe, agent) = await FlowTest.InitilizeTP3(new List<INode>(), sent =>
        {
            reply = sent;
            return Task.CompletedTask;
        });
        using (agent)
        {
            await agent.Handle(pipe, parsed);
            Assert.Equal("signed_messages_not_supported", reply!.Error.Message);
        }
    }
}
