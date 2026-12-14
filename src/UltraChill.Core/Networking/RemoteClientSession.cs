using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using UltraChill.Core.Protocol;
using UltraChill.Core.Security;

namespace UltraChill.Core.Networking;

/// <summary>
/// Client-side encrypted remote desktop session for controlling a remote UltraChill host.
/// </summary>
public sealed class RemoteClientSession : IAsyncDisposable
{
    private readonly DeviceIdentity _identity;
    private TcpClient? _tcp;
    private EncryptedChannel? _channel;
    private CancellationTokenSource? _cts;
    private Task? _recvTask;
    private TaskCompletionSource<bool>? _fileAcceptTcs;

    public PeerInfo? RemotePeer => _channel?.RemotePeer;
    public bool IsConnected => _channel is not null && _tcp?.Connected == true;

    public event EventHandler<(int Width, int Height, byte[] JpegBytes)>? FrameReceived;
    public event EventHandler<long>? LatencyMeasured;
    public event EventHandler<string>? Disconnected;

    public RemoteClientSession(DeviceIdentity identity)
    {
        _identity = identity;
    }

    public async Task ConnectAsync(
        string host,
        int port,
        string? expectedPublicKeyBase64,
        Func<Task<string?>> pinPromptCallback,
        CancellationToken ct = default)
    {
        _tcp = new TcpClient { NoDelay = true };
        await _tcp.ConnectAsync(host, port, ct).ConfigureAwait(false);

        NetworkStream stream = _tcp.GetStream();
        _channel = await EncryptedChannel.HandshakeAsync(
            stream,
            _identity,
            Environment.MachineName,
            isServer: false,
            ct).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(expectedPublicKeyBase64) &&
            !string.Equals(_channel.RemotePeer.PublicKeyBase64, expectedPublicKeyBase64, StringComparison.Ordinal))
        {
            throw new CryptographicException("Remote host public key does not match the pinned key!");
        }

        // Authentication phase
        while (true)
        {
            var (type, payload) = await _channel.ReceivePacketAsync(ct).ConfigureAwait(false);
            if (type == PacketType.AuthPinRequest)
            {
                string? pin = await pinPromptCallback().ConfigureAwait(false);
                if (string.IsNullOrEmpty(pin))
                    throw new UnauthorizedAccessException("PIN entry cancelled.");
                await _channel.SendPacketAsync(PacketType.AuthPinResponse, Encoding.UTF8.GetBytes(pin), ct).ConfigureAwait(false);
            }
            else if (type == PacketType.AuthResult)
            {
                if (payload.Length == 0 || payload[0] != 1)
                    throw new UnauthorizedAccessException("Authentication rejected by remote host.");
                break;
            }
            else
            {
                throw new InvalidDataException($"Unexpected packet during auth: {type}");
            }
        }

        _cts = new CancellationTokenSource();
        _recvTask = ReceiveLoopAsync(_cts.Token);
        AuditLogger.Log("CTRL", $"Connected to {host}:{port} ({_channel.RemotePeer.DeviceName} / {_channel.RemotePeer.DeviceId})");
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        string reason = "Connection closed";
        try
        {
            while (!ct.IsCancellationRequested && _channel is not null)
            {
                var (type, payload) = await _channel.ReceivePacketAsync(ct).ConfigureAwait(false);
                switch (type)
                {
                    case PacketType.ScreenFrame:
                        var (w, h, _, img) = FrameCodec.DecodeScreenFrame(payload);
                        FrameReceived?.Invoke(this, (w, h, img.ToArray()));
                        break;

                    case PacketType.Pong:
                        if (payload.Length == 8)
                        {
                            long sentTicks = BitConverter.ToInt64(payload);
                            long rttMs = (long)(DateTime.UtcNow.Ticks - sentTicks) / TimeSpan.TicksPerMillisecond;
                            LatencyMeasured?.Invoke(this, Math.Max(0, rttMs));
                        }
                        break;

                    case PacketType.FileAccept:
                        _fileAcceptTcs?.TrySetResult(payload.Length > 0 && payload[0] == 1);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            reason = "Disconnected by user";
        }
        catch (Exception ex)
        {
            reason = ex.Message;
        }

        AuditLogger.Log("CTRL", $"Disconnected from {RemotePeer?.DeviceName ?? "remote"} ({RemotePeer?.DeviceId ?? "?"}): {reason}");
        Disconnected?.Invoke(this, reason);
    }

    public Task SendMouseAsync(MouseInputPayload mouse, CancellationToken ct = default) =>
        SendIfConnectedAsync(PacketType.MouseEvent, mouse.ToBytes(), ct);

    public Task SendKeyAsync(KeyInputPayload key, CancellationToken ct = default) =>
        SendIfConnectedAsync(PacketType.KeyEvent, key.ToBytes(), ct);

    public Task SendSpecialKeyAsync(SpecialKeyType special, CancellationToken ct = default) =>
        SendIfConnectedAsync(PacketType.SpecialKey, new[] { (byte)special }, ct);

    public Task SetRemoteBlockInputAsync(bool enabled, CancellationToken ct = default)
    {
        AuditLogger.Log("CTRL", $"SetBlockInput={enabled} on {RemotePeer?.DeviceId}");
        return SendIfConnectedAsync(PacketType.ControlCommand,
            FrameCodec.EncodeControlCommand(RemoteControlCommand.SetBlockInput, enabled ? 1 : 0), ct);
    }

    public Task SetRemoteBlankScreenAsync(bool enabled, CancellationToken ct = default)
    {
        AuditLogger.Log("CTRL", $"SetBlankScreen={enabled} on {RemotePeer?.DeviceId}");
        return SendIfConnectedAsync(PacketType.ControlCommand,
            FrameCodec.EncodeControlCommand(RemoteControlCommand.SetBlankScreen, enabled ? 1 : 0), ct);
    }

    public Task SetQualityAsync(int quality, CancellationToken ct = default) =>
        SendIfConnectedAsync(PacketType.ControlCommand,
            FrameCodec.EncodeControlCommand(RemoteControlCommand.SetQuality, quality), ct);

    public Task SendClipboardAsync(string text, CancellationToken ct = default) =>
        SendIfConnectedAsync(PacketType.ClipboardText, FrameCodec.EncodeString(text), ct);

    public Task SendPingAsync(CancellationToken ct = default) =>
        SendIfConnectedAsync(PacketType.Ping, BitConverter.GetBytes(DateTime.UtcNow.Ticks), ct);

    public async Task<bool> SendFileAsync(string filePath, CancellationToken ct = default)
    {
        if (_channel is null) return false;
        _fileAcceptTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        string fileName = Path.GetFileName(filePath);
        await _channel.SendPacketAsync(PacketType.FileOffer, FrameCodec.EncodeString(fileName), ct).ConfigureAwait(false);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        bool accepted = await _fileAcceptTcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        if (!accepted) return false;

        byte[] buffer = new byte[64 * 1024];
        await using var fs = File.OpenRead(filePath);
        int read;
        while ((read = await fs.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await _channel.SendPacketAsync(PacketType.FileChunk, buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        await _channel.SendPacketAsync(PacketType.FileComplete, ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false);
        return true;
    }

    private async Task SendIfConnectedAsync(PacketType type, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        if (_channel is not null)
            await _channel.SendPacketAsync(type, payload, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_channel is not null)
            {
                await _channel.SendPacketAsync(
                    PacketType.ControlCommand,
                    FrameCodec.EncodeControlCommand(RemoteControlCommand.Disconnect, 0)).ConfigureAwait(false);
            }
        }
        catch { }

        _cts?.Cancel();
        if (_recvTask is not null)
        {
            try { await _recvTask.ConfigureAwait(false); } catch { }
        }
        if (_channel is not null)
            await _channel.DisposeAsync().ConfigureAwait(false);
        _tcp?.Dispose();
        _cts?.Dispose();
    }
}
