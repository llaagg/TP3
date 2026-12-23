using System.Security.Cryptography;
using System.Text;
using FakeItEasy;
using TP3.Interfaces;
using TP3.Messages;
using TP3.Service.Pgp;

namespace TP3.Tests;

public sealed class SignedPeerSessionTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"tp3-signed-tests-{Guid.NewGuid():N}");

    [Fact]
    public async Task AuthenticatedTrafficRejectsReplayAndInvalidatesSession()
    {
        using var clientKey = new PgpService(Path.Combine(directory, "client"));
        using var serverKey = new PgpService(Path.Combine(directory, "server"));
        await clientKey.EnsureInitializedAsync();
        await serverKey.EnsureInitializedAsync();
        var clientPublic = await PublicKey(clientKey);
        var serverPublic = await PublicKey(serverKey);
        var id = RandomNumberGenerator.GetBytes(32);
        var client = new SignedPeerSession(clientKey, id, clientPublic, serverPublic, TP3MessageDirection.Request);
        var server = new SignedPeerSession(serverKey, id, serverPublic, clientPublic, TP3MessageDirection.Response);

        var request = client.Sign(new TP3Message { Tag = "root", AttachRequest = new TP3AttachRequest() });
        Assert.Equal(TP3Message.PayloadOneofCase.AttachRequest, server.Verify(request).PayloadCase);
        var response = server.Sign(new TP3Message { Tag = "root", AttachResponse = new TP3AttachResponse() });
        Assert.Equal(TP3Message.PayloadOneofCase.AttachResponse, client.Verify(response).PayloadCase);

        Assert.Throws<InvalidDataException>(() => server.Verify(request));
        var next = client.Sign(new TP3Message { Tag = "root", ReadRequest = new TP3ReadRequest() });
        Assert.Throws<InvalidOperationException>(() => server.Verify(next));
    }

    [Fact]
    public async Task TamperingAndDifferentSessionIdsAreRejected()
    {
        using var clientKey = new PgpService(Path.Combine(directory, "client"));
        using var serverKey = new PgpService(Path.Combine(directory, "server"));
        await clientKey.EnsureInitializedAsync();
        await serverKey.EnsureInitializedAsync();
        var clientPublic = await PublicKey(clientKey);
        var serverPublic = await PublicKey(serverKey);
        var id = RandomNumberGenerator.GetBytes(32);
        var client = new SignedPeerSession(clientKey, id, clientPublic, serverPublic, TP3MessageDirection.Request);
        var server = new SignedPeerSession(serverKey, id, serverPublic, clientPublic, TP3MessageDirection.Response);
        var payload = client.Sign(new TP3Message { Tag = "root", AttachRequest = new TP3AttachRequest() });
        payload[2] ^= 1;
        Assert.Throws<InvalidDataException>(() => server.Verify(payload));

        var newClient = new SignedPeerSession(clientKey, id, clientPublic, serverPublic, TP3MessageDirection.Request);
        var otherServer = new SignedPeerSession(serverKey, RandomNumberGenerator.GetBytes(32),
            serverPublic, clientPublic, TP3MessageDirection.Response);
        var original = newClient.Sign(new TP3Message { Tag = "root", AttachRequest = new TP3AttachRequest() });
        Assert.Throws<InvalidDataException>(() => otherServer.Verify(original));
    }

    private static async Task<string> PublicKey(PgpService service)
    {
        var node = service.Children!.Single(child => child.Name == "state").Children!
            .Single(child => child.Name == "public-key");
        var stream = (await node.Get())!;
        try
        {
            await stream.Open();
            return Encoding.UTF8.GetString(await stream.Read(0, 16384));
        }
        finally
        {
            stream.Close();
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
