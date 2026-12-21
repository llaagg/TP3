using TP3.Security;

namespace TP3.Tests;

public class PgpCryptTests
{
    [Fact]
    public async Task GeneratedKeysCanBeRecoveredAndUsedForEncryption()
    {
        var sender = PgpCrypt.GenerateKeyPair("sender@example.test");
        var recipient = PgpCrypt.GenerateKeyPair("recipient@example.test");
        var recovered = PgpCrypt.RecoverKeyPair(recipient.mnemonic, "recipient@example.test");

        Assert.True(PgpCrypt.IsValidMnemonic(recipient.mnemonic));
        Assert.True(PgpCrypt.IsSamePublicKey(recipient.publicKey, recovered.publicKey));
        Assert.False(PgpCrypt.IsSamePublicKey(sender.publicKey, recipient.publicKey));

        var encrypted = await PgpCrypt.Encrypt([recipient.publicKey], sender.privateKey, "hello TP3");
        Assert.Equal("hello TP3", await PgpCrypt.Decrypt(recovered.privateKey, encrypted));
        await Assert.ThrowsAsync<InvalidOperationException>(() => PgpCrypt.Decrypt(sender.privateKey, encrypted));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            PgpCrypt.Encrypt([recipient.publicKey, ""], sender.privateKey, "hello TP3"));
    }

    [Fact]
    public void InvalidMnemonicCannotBeRecovered()
    {
        const string invalid = "not a valid mnemonic";
        Assert.False(PgpCrypt.IsValidMnemonic(invalid));
        Assert.Throws<ArgumentException>(() => PgpCrypt.RecoverKeyPair(invalid, "user@example.test"));
    }
}
