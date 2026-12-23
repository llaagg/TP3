using Google.Protobuf;
using System.Buffers.Binary;
using System.Text;
using TP3.Agent.Logic.Protocol;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol;
using TP3.Tests.Integration;

namespace TP3.Tests;

public class SignedMessageTests
{
    [Fact]
    public void SigningInputPreservesOriginalUnsignedBytes()
    {
        var context = new byte[] { 1, 2, 3 };
        var message = new TP3Message
        {
            Tag = "handle",
            AttachRequest = new TP3AttachRequest(),
            Signature = new TP3MessageSignature
            {
                Context = ByteString.CopyFrom(context),
                Value = ByteString.CopyFromUtf8("signature")
            }
        };
        var unknownField = new byte[] { 0xA0, 0x06, 0x07 };
        var payload = unknownField.Concat(message.ToByteArray()).ToArray();
        var unsignedMessage = message.Clone();
        unsignedMessage.Signature = null;
        var unsignedPayload = unknownField.Concat(unsignedMessage.ToByteArray()).ToArray();

        var frame = SignedMessageFrame.Parse(payload);
        Assert.Equal(unsignedPayload, frame.UnsignedPayload.ToArray());
        var signingInput = frame.GetSigningInput();
        var domain = Encoding.ASCII.GetBytes("TP3-SIGNED-MESSAGE-v1\0");
        Assert.Equal(domain, signingInput[..domain.Length]);
        var offset = domain.Length;
        Assert.Equal((ulong)context.Length, BinaryPrimitives.ReadUInt64BigEndian(signingInput.AsSpan(offset)));
        offset += sizeof(ulong);
        Assert.Equal(context, signingInput.AsSpan(offset, context.Length).ToArray());
        offset += context.Length;
        Assert.Equal((ulong)unsignedPayload.Length, BinaryPrimitives.ReadUInt64BigEndian(signingInput.AsSpan(offset)));
        offset += sizeof(ulong);
        Assert.Equal(unsignedPayload, signingInput[offset..]);
    }

    [Fact]
    public void SignedFrameRejectsMissingDuplicateAndMalformedSignatures()
    {
        var signature = new TP3MessageSignature
        {
            Context = ByteString.CopyFromUtf8("context"),
            Value = ByteString.CopyFromUtf8("signature")
        };
        var message = new TP3Message { AttachRequest = new TP3AttachRequest(), Signature = signature };
        var duplicate = message.ToByteArray().Concat(new TP3Message { Signature = signature }.ToByteArray()).ToArray();
        Assert.Throws<InvalidDataException>(() => SignedMessageFrame.Parse(duplicate));
        Assert.Throws<InvalidDataException>(() => SignedMessageFrame.Parse(new TP3Message().ToByteArray()));
        Assert.Throws<InvalidDataException>(() => SignedMessageFrame.Parse(
            new TP3Message { Signature = new TP3MessageSignature() }.ToByteArray()));
        Assert.Throws<InvalidProtocolBufferException>(() => SignedMessageFrame.Parse(new byte[] { 0x1A, 0x05, 0x01 }));
    }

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
