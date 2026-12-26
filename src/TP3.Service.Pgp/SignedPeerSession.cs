using Google.Protobuf;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Protocol;

namespace TP3.Service.Pgp;

/// <summary>Signs and verifies traffic after both peers authenticate a fresh session ID.</summary>
public sealed class SignedPeerSession
{
    private readonly ICryptography cryptography;
    private readonly byte[] sessionId;
    private readonly byte[] ownFingerprint;
    private readonly byte[] peerFingerprint;
    private readonly string peerPublicKey;
    private readonly TP3MessageDirection outgoingDirection;
    private readonly TP3MessageDirection incomingDirection;
    private readonly object sync = new();
    private ulong outgoingSequence = 1;
    private ulong incomingSequence = 1;
    private bool invalidated;

    public SignedPeerSession(ICryptography cryptography, ReadOnlySpan<byte> sessionId,
        string ownPublicKey, string peerPublicKey, TP3MessageDirection outgoingDirection)
    {
        this.cryptography = cryptography ?? throw new ArgumentNullException(nameof(cryptography));
        if (sessionId.Length != 32)
            throw new ArgumentException("Session IDs must be 32 bytes.", nameof(sessionId));
        if (outgoingDirection is not (TP3MessageDirection.Request or TP3MessageDirection.Response))
            throw new ArgumentOutOfRangeException(nameof(outgoingDirection));

        this.sessionId = sessionId.ToArray();
        ownFingerprint = Convert.FromHexString(PeerApprovalRegistry.GetFingerprint(ownPublicKey));
        peerFingerprint = Convert.FromHexString(PeerApprovalRegistry.GetFingerprint(peerPublicKey));
        this.peerPublicKey = peerPublicKey;
        this.outgoingDirection = outgoingDirection;
        incomingDirection = outgoingDirection == TP3MessageDirection.Request
            ? TP3MessageDirection.Response : TP3MessageDirection.Request;
    }

    public byte[] Sign(TP3Message message)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (sync)
        {
            EnsureValid();
            var success = false;
            try
            {
                if (message.Signature is not null)
                    throw new InvalidDataException("A message to sign must not already have a signature.");
                var context = new TP3SigningContext
                {
                    Version = 1,
                    SessionId = ByteString.CopyFrom(sessionId),
                    Sequence = outgoingSequence,
                    SignerFingerprint = ByteString.CopyFrom(ownFingerprint),
                    Direction = outgoingDirection
                }.ToByteArray();
                var unsigned = message.ToByteArray();
                var signature = cryptography.Sign(SignedMessageFrame.CreateSigningInput(context, unsigned));
                ValidateSignatureAlgorithm(signature);
                var signed = message.Clone();
                signed.Signature = new TP3MessageSignature
                {
                    Context = ByteString.CopyFrom(context),
                    Value = ByteString.CopyFrom(signature)
                };
                var payload = signed.ToByteArray();
                var frame = SignedMessageFrame.Parse(payload);
                if (!frame.UnsignedPayload.Span.SequenceEqual(unsigned) ||
                    !frame.Context.Span.SequenceEqual(context))
                    throw new InvalidDataException("Signed message serialization changed its contents.");
                outgoingSequence = checked(outgoingSequence + 1);
                success = true;
                return payload;
            }
            finally
            {
                if (!success)
                    invalidated = true;
            }
        }
    }

    public TP3Message Verify(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        lock (sync)
        {
            EnsureValid();
            var success = false;
            try
            {
                var frame = SignedMessageFrame.Parse(payload);
                var context = TP3SigningContext.Parser.ParseFrom(frame.Context.Span);
                if (context.Version != 1 || context.Direction != incomingDirection ||
                    context.Sequence != incomingSequence ||
                    !context.SessionId.Span.SequenceEqual(sessionId) ||
                    !context.SignerFingerprint.Span.SequenceEqual(peerFingerprint))
                    throw new InvalidDataException("Signed message context does not match the session.");
                ValidateSignatureAlgorithm(frame.Signature);
                if (!cryptography.Verify(frame.GetSigningInput(), frame.Signature, peerPublicKey))
                    throw new InvalidDataException("Signed message verification failed.");
                var message = TP3Message.Parser.ParseFrom(frame.UnsignedPayload.Span);
                incomingSequence = checked(incomingSequence + 1);
                success = true;
                return message;
            }
            finally
            {
                if (!success)
                    invalidated = true;
            }
        }
    }

    private void EnsureValid()
    {
        if (invalidated)
            throw new InvalidOperationException("The signed peer session is invalid.");
    }

    private static void ValidateSignatureAlgorithm(ReadOnlyMemory<byte> signature)
    {
        using var stream = new MemoryStream(signature.ToArray());
        var factory = new PgpObjectFactory(PgpUtilities.GetDecoderStream(stream));
        if (factory.NextPgpObject() is not PgpSignatureList signatures ||
            signatures.Count != 1 || factory.NextPgpObject() is not null ||
            signatures[0].SignatureType != PgpSignature.BinaryDocument ||
            signatures[0].HashAlgorithm != HashAlgorithmTag.Sha256 ||
            signatures[0].KeyAlgorithm is not (PublicKeyAlgorithmTag.RsaGeneral or PublicKeyAlgorithmTag.RsaSign))
            throw new InvalidDataException("Unsupported PGP signature.");
    }
}
