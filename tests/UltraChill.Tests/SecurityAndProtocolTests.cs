using System.Net;
using System.Net.Sockets;
using System.Text;
using UltraChill.Core.Protocol;
using UltraChill.Core.Security;
using UltraChill.Core.Updates;

namespace UltraChill.Tests;

public class SecurityAndProtocolTests
{
    [Fact]
    public void DeviceIdentity_SignAndVerify_Succeeds()
    {
        using var id = DeviceIdentity.CreateNew();
        Assert.StartsWith("UC-", id.DeviceId);
        Assert.Equal(12, id.DeviceId.Length); // UC-XXXX-XXXX

        byte[] message = "hello ultrachill"u8.ToArray();
        byte[] sig = id.SignData(message);

        Assert.True(DeviceIdentity.VerifySignature(id.PublicKeySpki, message, sig));
        Assert.False(DeviceIdentity.VerifySignature(id.PublicKeySpki, "tampered"u8, sig));
    }

    [Fact]
    public void PinProtector_HashAndVerify_Works()
    {
        string hash = PinProtector.HashPin("MySecretPin@2026");
        Assert.True(PinProtector.VerifyPin("MySecretPin@2026", hash));
        Assert.False(PinProtector.VerifyPin("WrongPin", hash));
        Assert.False(PinProtector.VerifyPin("MySecretPin@2026", "invalid-format"));
    }

    [Fact]
    public void ConfigStore_TrustedDevices_PersistAndVerify()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"uc-test-{Guid.NewGuid()}.json");
        try
        {
            using var peerId = DeviceIdentity.CreateNew();
            var store = new ConfigStore(tempFile);
            Assert.False(store.IsTrustedPublicKey(peerId.PublicKeySpki));

            store.AddOrUpdateTrustedDevice("Test Laptop", peerId.PublicKeySpki);
            Assert.True(store.IsTrustedPublicKey(peerId.PublicKeySpki));

            var reloaded = new ConfigStore(tempFile);
            Assert.True(reloaded.IsTrustedPublicKey(peerId.PublicKeySpki));

            Assert.True(reloaded.RemoveTrustedDevice(peerId.DeviceId));
            Assert.False(reloaded.IsTrustedPublicKey(peerId.PublicKeySpki));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task EncryptedChannel_MutualHandshakeAndPackets_Succeed()
    {
        using var serverId = DeviceIdentity.CreateNew();
        using var clientId = DeviceIdentity.CreateNew();

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        try
        {
            var acceptTask = Task.Run(async () =>
            {
                using var tcp = await listener.AcceptTcpClientAsync();
                await using var stream = tcp.GetStream();
                await using var ch = await EncryptedChannel.HandshakeAsync(stream, serverId, "ServerPC", isServer: true);
                Assert.Equal(clientId.DeviceId, ch.RemotePeer.DeviceId);

                var (type, payload) = await ch.ReceivePacketAsync();
                Assert.Equal(PacketType.MouseEvent, type);
                var mouse = MouseInputPayload.FromBytes(payload);
                Assert.Equal(MouseAction.LeftDown, mouse.Action);

                byte[] frame = FrameCodec.EncodeScreenFrame(1920, 1080, true, new byte[] { 1, 2, 3, 4 });
                await ch.SendPacketAsync(PacketType.ScreenFrame, frame);
            });

            using var clientTcp = new TcpClient();
            await clientTcp.ConnectAsync(IPAddress.Loopback, port);
            await using var clientStream = clientTcp.GetStream();
            await using var clientCh = await EncryptedChannel.HandshakeAsync(clientStream, clientId, "ClientPC", isServer: false);
            Assert.Equal(serverId.DeviceId, clientCh.RemotePeer.DeviceId);

            await clientCh.SendPacketAsync(PacketType.MouseEvent, new MouseInputPayload(MouseAction.LeftDown, 0.5, 0.5, 0).ToBytes());
            var (respType, respPayload) = await clientCh.ReceivePacketAsync();
            Assert.Equal(PacketType.ScreenFrame, respType);
            var decoded = FrameCodec.DecodeScreenFrame(respPayload);
            Assert.Equal(1920, decoded.Width);
            Assert.Equal(1080, decoded.Height);
            Assert.True(decoded.IsFullFrame);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, decoded.ImageBytes.ToArray());

            await acceptTask;
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void GitHubUpdater_VersionComparison_Works()
    {
        var current = new Version(1, 0, 0);
        var newer = GitHubUpdater.ParseTagVersion("v1.0.1");
        var same = GitHubUpdater.ParseTagVersion("1.0.0");
        var prerelease = GitHubUpdater.ParseTagVersion("v1.2.0-beta.1");

        Assert.NotNull(newer);
        Assert.True(GitHubUpdater.IsNewerVersion(current, newer));
        Assert.False(GitHubUpdater.IsNewerVersion(current, same));
        Assert.Equal(new Version(1, 2, 0), prerelease);
    }

    [Fact]
    public void AuditLogger_WritesAndReadsEntries()
    {
        string marker = $"TestEntry-{Guid.NewGuid():N}";
        AuditLogger.Log("TEST", marker);
        var entries = AuditLogger.ReadRecentEntries(20);
        Assert.Contains(entries, e => e.Contains(marker, StringComparison.Ordinal));
    }
}
