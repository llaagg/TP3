using System.Text;
using Org.BouncyCastle.Bcpg;
using Org.BouncyCastle.Bcpg.OpenPgp;

using TP3.Interfaces;

namespace TP3.Service.Pgp;

public sealed class PeerApprovalRegistry : IPeerApprovalRegistry
{
    private const int MaxPublicKeyBytes = 65536;
    private readonly Dictionary<string, string> approvals;

    private PeerApprovalRegistry(Dictionary<string, string> approvals) => this.approvals = approvals;
    public IEnumerable<string> Templates => approvals.Values.Distinct(StringComparer.Ordinal);

    public static bool IsValidTemplateName(string name) =>
        name.Length is > 0 and <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static PeerApprovalRegistry Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var approvals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = text.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || parts[0].Length != 40 ||
                parts[0].Any(character => !Uri.IsHexDigit(character)))
                throw new InvalidDataException($"Invalid peer fingerprint or entry on line {index + 1}.");
            if (!IsValidTemplateName(parts[1]))
                throw new InvalidDataException($"Invalid peer template name on line {index + 1}.");
            var template = parts[1];
            if (!approvals.TryAdd(parts[0], template))
                throw new InvalidDataException($"Duplicate peer fingerprint on line {index + 1}.");
        }
        return new PeerApprovalRegistry(approvals);
    }

    public string? Find(string fingerprint) =>
        approvals.TryGetValue(fingerprint, out var template) ? template : null;

    public static string GetFingerprint(string publicKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKey);
        var bytes = Encoding.UTF8.GetBytes(publicKey);
        if (bytes.Length > MaxPublicKeyBytes)
            throw new ArgumentException("Public key is too large.", nameof(publicKey));
        using var input = new MemoryStream(bytes);
        var rings = new PgpPublicKeyRingBundle(PgpUtilities.GetDecoderStream(input))
            .GetKeyRings().Cast<PgpPublicKeyRing>().ToArray();
        if (rings.Length != 1)
            throw new ArgumentException("Expected exactly one PGP public key ring.", nameof(publicKey));
        var key = rings[0].GetPublicKey()
            ?? throw new ArgumentException("PGP public key ring has no primary key.", nameof(publicKey));
        if (key.Algorithm is not (PublicKeyAlgorithmTag.RsaGeneral or PublicKeyAlgorithmTag.RsaSign) ||
            key.BitStrength < 2048)
            throw new ArgumentException("The PGP primary key must be RSA with at least 2048 bits.", nameof(publicKey));
        return Convert.ToHexString(key.GetFingerprint());
    }
}
