using System.Buffers.Binary;
using System.Text;
using Google.Protobuf;
using TP3.Messages;

namespace TP3.Protocol;

public sealed class SignedMessageFrame
{
    private static readonly byte[] Domain = Encoding.ASCII.GetBytes("TP3-SIGNED-MESSAGE-v1\0");
    private readonly byte[] context;
    private readonly byte[] signature;
    private readonly byte[] unsignedPayload;

    private SignedMessageFrame(byte[] context, byte[] signature, byte[] unsignedPayload)
    {
        this.context = context;
        this.signature = signature;
        this.unsignedPayload = unsignedPayload;
    }

    public ReadOnlyMemory<byte> Context => context;
    public ReadOnlyMemory<byte> Signature => signature;
    public ReadOnlyMemory<byte> UnsignedPayload => unsignedPayload;

    public byte[] GetSigningInput() => CreateSigningInput(context, unsignedPayload);

    public static SignedMessageFrame Parse(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var input = new CodedInputStream(payload);
        var signatureStart = -1;
        var signatureEnd = -1;
        while (true)
        {
            var start = checked((int)input.Position);
            var tag = input.ReadTag();
            if (tag == 0)
                break;
            if ((tag >> 3) == 3)
            {
                if (tag != 26 || signatureStart != -1)
                    throw new InvalidDataException("A signed message must contain exactly one signature field.");
                signatureStart = start;
                input.SkipLastField();
                signatureEnd = checked((int)input.Position);
            }
            else
            {
                input.SkipLastField();
            }
        }

        if (signatureStart < 0)
            throw new InvalidDataException("A signed message must contain a signature field.");
        var message = TP3Message.Parser.ParseFrom(payload);
        if (message.Signature is null || message.Signature.Context.IsEmpty || message.Signature.Value.IsEmpty)
            throw new InvalidDataException("A signed message must contain a context and signature.");

        var unsignedPayload = new byte[payload.Length - (signatureEnd - signatureStart)];
        payload.AsSpan(0, signatureStart).CopyTo(unsignedPayload);
        payload.AsSpan(signatureEnd).CopyTo(unsignedPayload.AsSpan(signatureStart));
        return new SignedMessageFrame(message.Signature.Context.ToByteArray(),
            message.Signature.Value.ToByteArray(), unsignedPayload);
    }

    public static byte[] CreateSigningInput(ReadOnlySpan<byte> context, ReadOnlySpan<byte> unsignedPayload)
    {
        var result = new byte[checked(Domain.Length + sizeof(ulong) + context.Length +
            sizeof(ulong) + unsignedPayload.Length)];
        var offset = 0;
        Domain.CopyTo(result, offset);
        offset += Domain.Length;
        BinaryPrimitives.WriteUInt64BigEndian(result.AsSpan(offset), (ulong)context.Length);
        offset += sizeof(ulong);
        context.CopyTo(result.AsSpan(offset));
        offset += context.Length;
        BinaryPrimitives.WriteUInt64BigEndian(result.AsSpan(offset), (ulong)unsignedPayload.Length);
        offset += sizeof(ulong);
        unsignedPayload.CopyTo(result.AsSpan(offset));
        return result;
    }
}
