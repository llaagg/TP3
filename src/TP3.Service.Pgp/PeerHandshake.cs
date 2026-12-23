using System.Buffers.Binary;
using System.Security.Cryptography;
using Google.Protobuf;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol;

namespace TP3.Service.Pgp;

public sealed record PeerHandshakeResult(
    string Fingerprint, PeerTemplate? Template, SignedPeerSession? Session);

public static class PeerHandshake
{
    private const int MaxPacketLength = 1024 * 1024;
    private static readonly byte[] Header = "TP30"u8.ToArray();
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ConfirmationTimeout = TimeSpan.FromMinutes(2);

    public static async Task<PeerHandshakeResult> AcceptAsync(Stream stream, ICryptography identity,
        string publicKey, PeerApprovalRegistry registry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(registry);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        var token = timeout.Token;

        var hello = TP3Message.Parser.ParseFrom(await ReadPacket(stream, token));
        if (hello.Signature is not null || hello.PayloadCase != TP3Message.PayloadOneofCase.AuthHello ||
            hello.AuthHello.Nonce.Length != 32 || hello.Tag.Length != 0)
            throw new InvalidDataException("Invalid authentication hello.");
        var peerKey = hello.AuthHello.PublicKey;
        var peerFingerprint = PeerApprovalRegistry.GetFingerprint(peerKey);
        var ownFingerprint = PeerApprovalRegistry.GetFingerprint(publicKey);
        var sessionId = RandomNumberGenerator.GetBytes(32);
        var session = new SignedPeerSession(identity, sessionId, publicKey, peerKey, TP3MessageDirection.Response);
        var challenge = new TP3Message
        {
            AuthChallenge = new TP3AuthChallenge
            {
                PublicKey = publicKey,
                Nonce = hello.AuthHello.Nonce,
                ClientFingerprint = ByteString.CopyFrom(Convert.FromHexString(peerFingerprint))
            }
        };
        await WritePacket(stream, session.Sign(challenge), token);

        timeout.CancelAfter(ConfirmationTimeout);
        var proof = session.Verify(await ReadPacket(stream, token));
        if (proof.PayloadCase != TP3Message.PayloadOneofCase.AuthProof || proof.Tag.Length != 0 ||
            !proof.AuthProof.Nonce.Equals(hello.AuthHello.Nonce) ||
            !proof.AuthProof.ServerFingerprint.Span.SequenceEqual(Convert.FromHexString(ownFingerprint)))
            throw new InvalidDataException("Invalid authentication proof.");

        var template = registry.Find(peerFingerprint);
        var approved = template is not null;
        var result = new TP3Message
        {
            AuthResult = new TP3AuthResult
            {
                Approved = approved,
                Template = approved ? FormatTemplate(template!.Value) : ""
            }
        };
        await WritePacket(stream, session.Sign(result), token);
        return new PeerHandshakeResult(peerFingerprint, template, approved ? session : null);
    }

    public static async Task<PeerHandshakeResult> ConnectAsync(Stream stream, ICryptography identity,
        string publicKey, string pinnedServerFingerprint, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pinnedServerFingerprint);
        return await ConnectAsync(stream, identity, publicKey, (fingerprint, _) =>
        {
            if (!fingerprint.Equals(pinnedServerFingerprint, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Server fingerprint does not match the pinned fingerprint.");
            return Task.FromResult(true);
        }, cancellationToken);
    }

    public static async Task<PeerHandshakeResult> ConnectAsync(Stream stream, ICryptography identity,
        string publicKey, Func<string, CancellationToken, Task<bool>> confirmServerFingerprint,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(confirmServerFingerprint);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        var token = timeout.Token;
        var ownFingerprint = PeerApprovalRegistry.GetFingerprint(publicKey);
        var nonce = ByteString.CopyFrom(RandomNumberGenerator.GetBytes(32));
        var hello = new TP3Message
        {
            AuthHello = new TP3AuthHello { PublicKey = publicKey, Nonce = nonce }
        };
        await WritePacket(stream, hello.ToByteArray(), token);

        var rawChallenge = await ReadPacket(stream, token);
        var frame = SignedMessageFrame.Parse(rawChallenge);
        var unverified = TP3Message.Parser.ParseFrom(frame.UnsignedPayload.Span);
        var context = TP3SigningContext.Parser.ParseFrom(frame.Context.Span);
        if (unverified.PayloadCase != TP3Message.PayloadOneofCase.AuthChallenge)
            throw new InvalidDataException("Expected an authentication challenge.");
        var serverKey = unverified.AuthChallenge.PublicKey;
        var serverFingerprint = PeerApprovalRegistry.GetFingerprint(serverKey);
        var session = new SignedPeerSession(identity, context.SessionId.Span,
            publicKey, serverKey, TP3MessageDirection.Request);
        var challenge = session.Verify(rawChallenge);
        if (challenge.Tag.Length != 0 || !challenge.AuthChallenge.Nonce.Equals(nonce) ||
            !challenge.AuthChallenge.ClientFingerprint.Span.SequenceEqual(Convert.FromHexString(ownFingerprint)))
            throw new InvalidDataException("Invalid authentication challenge.");

        timeout.CancelAfter(ConfirmationTimeout);
        if (!await confirmServerFingerprint(serverFingerprint, token))
            throw new UnauthorizedAccessException("Server fingerprint was not approved.");
        timeout.CancelAfter(Timeout);
        var proof = new TP3Message
        {
            AuthProof = new TP3AuthProof
            {
                Nonce = nonce,
                ServerFingerprint = ByteString.CopyFrom(Convert.FromHexString(serverFingerprint))
            }
        };
        await WritePacket(stream, session.Sign(proof), token);
        var result = session.Verify(await ReadPacket(stream, token));
        if (result.PayloadCase != TP3Message.PayloadOneofCase.AuthResult || result.Tag.Length != 0)
            throw new InvalidDataException("Invalid authentication result.");
        if (!result.AuthResult.Approved)
        {
            if (result.AuthResult.Template.Length != 0)
                throw new InvalidDataException("An unapproved peer cannot have a template.");
            return new PeerHandshakeResult(serverFingerprint, null, null);
        }
        var template = ParseTemplate(result.AuthResult.Template);
        return new PeerHandshakeResult(serverFingerprint, template, session);
    }

    private static string FormatTemplate(PeerTemplate template) => template switch
    {
        PeerTemplate.Min => "min",
        PeerTemplate.ReadOnly => "ro",
        _ => throw new InvalidDataException("Unsupported peer template.")
    };

    private static PeerTemplate ParseTemplate(string template) => template switch
    {
        "min" => PeerTemplate.Min,
        "ro" => PeerTemplate.ReadOnly,
        _ => throw new InvalidDataException("Unsupported peer template.")
    };

    internal static async Task<byte[]> ReadPacket(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[8];
        await stream.ReadExactlyAsync(header, cancellationToken);
        if (!header.AsSpan(0, 4).SequenceEqual(Header))
            throw new InvalidDataException("Invalid TP3 packet header.");
        var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4));
        if (length <= 0 || length > MaxPacketLength)
            throw new InvalidDataException("Invalid authentication packet length.");
        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken);
        return payload;
    }

    internal static async Task WritePacket(Stream stream, byte[] payload, CancellationToken cancellationToken)
    {
        if (payload.Length == 0 || payload.Length > MaxPacketLength)
            throw new InvalidDataException("Invalid authentication packet length.");
        var header = new byte[8];
        Header.CopyTo(header, 0);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), payload.Length);
        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }
}
