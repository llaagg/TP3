using TP3.Service.Pgp;

namespace TP3.Tests;

public sealed class PeerApprovalRegistryTests
{
    private const string Fingerprint = "0123456789ABCDEF0123456789ABCDEF01234567";

    [Fact]
    public void ReadsCommentsWhitespaceAndCaseInsensitiveFingerprints()
    {
        var registry = PeerApprovalRegistry.Parse($"# Approved peers\n\n {Fingerprint.ToLowerInvariant()}\tro \n");
        Assert.Equal(PeerTemplate.ReadOnly, registry.Find(Fingerprint));
        Assert.Null(registry.Find(new string('F', 40)));
    }

    [Theory]
    [InlineData("123 min")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF01234567 full")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF01234567 ro extra")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF01234567 ro\n0123456789abcdef0123456789abcdef01234567 min")]
    public void InvalidConfigurationIsRejected(string text) =>
        Assert.Throws<InvalidDataException>(() => PeerApprovalRegistry.Parse(text));
}
