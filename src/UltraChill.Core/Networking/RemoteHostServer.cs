using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using UltraChill.Core.Native;
using UltraChill.Core.Protocol;
using UltraChill.Core.Security;

namespace UltraChill.Core.Networking;

public sealed class HostSessionEventArgs : EventArgs
{
    public required PeerInfo Peer { get; init; }
    public required string Message { get; init; }
}

/// <summary>
/// Listens for incoming encrypted remote-control connections, authenticates peers
/// via Ed25519/ECDSA whitelist or Master PIN, streams desktop frames, and executes
/// remote input / privacy controls.
/// </summary>
public sealed class RemoteHostServer : IAsyncDisposable
{
    private readonly DeviceIdentity _identity;
    private readonly ConfigStore _configStore;
    private readonly InputBlocker _inputBlocker = new();
    private readonly BlankScreenManager _blankScreen = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private int _activeSessions;

    public bool IsRunning => _listener is not null;
    public int ActiveSessionCount => _activeSessions;

    public event EventHandler<string>? LogMessage;
    public event EventHandler<HostSessionEventArgs>? ClientConnected;
    public event EventHandler<HostSessionEventArgs>? ClientDisconnected;

    public RemoteHostServer(DeviceIdentity identity, ConfigStore configStore)
    {
        _identity = identity;
        _configStore = configStore;
    }

    public void Start()
    {
        if (_listener is not null) return;

        int port = _configStore.Config.ListenPort;
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        Log($"Listening on 0.0.0.0:{port} (Device ID: {_identity.DeviceId})");
        _acceptTask = AcceptLoopAsync(_cts.Token);
    }

    public async Task StopAsync()
    {
        if (_listener is null) return;

        _cts?.Cancel();
        _listener.Stop();
        _listener = null;

        if (_acceptTask is not null)
        {
            try { await _acceptTask.ConfigureAwait(false); } catch { }
        }

        _inputBlocker.SetBlocking(false);
        _blankScreen.SetBlankScreen(false);
        Log("Host server stopped.");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try
            {
                TcpClient tcp = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                tcp.NoDelay = true;
                _ = Task.Run(() => HandleClientAsync(tcp, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log($"Accept error: {ex.Message}");
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken ct)
    {
        PeerInfo? peer = null;
        string remoteIp = tcp.Client.RemoteEndPoint?.ToString() ?? "unknown";
        try
        {
            using var _ = tcp;
            await using var stream = tcp.GetStream();
            string hostDisplayName = string.IsNullOrWhiteSpace(_configStore.Config.CustomFixedId)
                ? Environment.MachineName
                : $"{Environment.MachineName} [{_configStore.Config.CustomFixedId}]";

            await using var channel = await EncryptedChannel.HandshakeAsync(
                stream,
                _identity,
                hostDisplayName,
                isServer: true,
                ct).ConfigureAwait(false);

            peer = channel.RemotePeer;
            Log($"Handshake OK from {peer.DeviceName} ({peer.DeviceId}) @ {remoteIp}");

            if (!await AuthenticatePeerAsync(channel, peer, remoteIp, ct).ConfigureAwait(false))
            {
                Log($"Authentication denied for {peer.DeviceName} ({peer.DeviceId}) @ {remoteIp}");
                return;
            }

            Interlocked.Increment(ref _activeSessions);
            ClientConnected?.Invoke(this, new HostSessionEventArgs { Peer = peer, Message = "Connected" });
            Log($"Session started with {peer.DeviceName} ({peer.DeviceId}) @ {remoteIp}");

            await RunSessionAsync(channel, peer, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log($"Session ended ({peer?.DeviceId ?? "unknown"}): {ex.Message}");
        }
        finally
        {
            if (peer is not null)
            {
                int remaining = Interlocked.Decrement(ref _activeSessions);
                if (remaining <= 0)
                {
                    _inputBlocker.SetBlocking(false);
                    _blankScreen.SetBlankScreen(false);
                }
                ClientDisconnected?.Invoke(this, new HostSessionEventArgs { Peer = peer, Message = "Disconnected" });
            }
        }
    }

    private async Task<bool> AuthenticatePeerAsync(EncryptedChannel channel, PeerInfo peer, string remoteIp, CancellationToken ct)
    {
        _configStore.Reload();
        var cfg = _configStore.Config;

        if (_configStore.IsTrustedPublicKey(peer.PublicKeySpki))
        {
            _configStore.TouchTrustedDevice(peer.PublicKeySpki);
            AuditLogger.Log("HOST", $"Auth OK (Trusted Whitelist): {peer.DeviceName} ({peer.DeviceId}) @ {remoteIp}");
            await channel.SendPacketAsync(PacketType.AuthResult, new byte[] { 1 }, ct).ConfigureAwait(false);
            return true;
        }

        bool hasFixedPass = !string.IsNullOrEmpty(cfg.FixedAccessPasswordHash);
        bool hasMasterPin = !string.IsNullOrEmpty(cfg.MasterPinHash);

        if (cfg.AllowPinFallbackAuth && (hasFixedPass || hasMasterPin))
        {
            await channel.SendPacketAsync(PacketType.AuthPinRequest, ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false);
            var (type, payload) = await channel.ReceivePacketAsync(ct).ConfigureAwait(false);
            if (type == PacketType.AuthPinResponse)
            {
                string secret = Encoding.UTF8.GetString(payload);
                bool fixedOk = hasFixedPass && PinProtector.VerifyPin(secret, cfg.FixedAccessPasswordHash);
                bool pinOk = hasMasterPin && PinProtector.VerifyPin(secret, cfg.MasterPinHash);

                if (fixedOk || pinOk)
                {
                    AuditLogger.Log("HOST", $"Auth OK ({(fixedOk ? "Fixed Password" : "Master PIN")}): {peer.DeviceName} ({peer.DeviceId}) @ {remoteIp}");
                    await channel.SendPacketAsync(PacketType.AuthResult, new byte[] { 1 }, ct).ConfigureAwait(false);
                    return true;
                }
            }
        }

        AuditLogger.Log("HOST", $"Auth DENIED: {peer.DeviceName} ({peer.DeviceId}) @ {remoteIp}");
        await channel.SendPacketAsync(PacketType.AuthResult, new byte[] { 0 }, ct).ConfigureAwait(false);
        return false;
    }

    private async Task RunSessionAsync(EncryptedChannel channel, PeerInfo peer, CancellationToken ct)
    {
        var cfg = _configStore.Config;
        int quality = Math.Clamp(cfg.JpegQuality, 15, 95);
        int targetFps = Math.Clamp(cfg.TargetFps, 5, 60);
        bool forceFullNext = true;

        if (cfg.AutoBlockInputOnConnect)
            _inputBlocker.SetBlocking(true);
        if (cfg.AutoBlankScreenOnConnect)
            _blankScreen.SetBlankScreen(true);

        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var capturer = new ScreenCapturer();

        string? incomingFileName = null;
        FileStream? incomingFileStream = null;
        string downloadsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "UltraChill");

        // Bounded channel (capacity 1, DropOldest) decouples GDI capture from network send
        var frameChannel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true
        });

        // Dedicated windowless OS thread for GDI capture so SetThreadDesktop(Winlogon) always succeeds
        var captureThread = new Thread(() =>
        {
            int delayMs = Math.Max(10, 1000 / targetFps);
            try
            {
                while (!sessionCts.IsCancellationRequested)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        var frame = capturer.CaptureFrame(Volatile.Read(ref quality), Volatile.Read(ref forceFullNext));
                        if (frame is not null)
                        {
                            bool wasFull = Volatile.Read(ref forceFullNext);
                            Volatile.Write(ref forceFullNext, false);
                            byte[] encoded = FrameCodec.EncodeScreenFrame(frame.Value.Width, frame.Value.Height, wasFull, frame.Value.JpegBytes);
                            frameChannel.Writer.TryWrite(encoded);
                        }
                    }
                    catch
                    {
                        // Transient desktop switch error (Default <-> Winlogon): reset cache and keep running!
                        capturer.ResetCache();
                        Thread.Sleep(200);
                    }

                    int remaining = delayMs - (int)sw.ElapsedMilliseconds;
                    if (remaining > 1)
                        Thread.Sleep(remaining);
                }
            }
            finally
            {
                frameChannel.Writer.TryComplete();
                DesktopHelper.CleanupThreadDesktop();
            }
        })
        {
            IsBackground = true,
            Name = "UltraChill-Capture"
        };
        captureThread.Start();

        Task frameSendTask = Task.Run(async () =>
        {
            try
            {
                await foreach (byte[] encoded in frameChannel.Reader.ReadAllAsync(sessionCts.Token).ConfigureAwait(false))
                {
                    await channel.SendPacketAsync(PacketType.ScreenFrame, encoded, sessionCts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log($"Frame send stopped: {ex.Message}");
                sessionCts.Cancel();
            }
        }, sessionCts.Token);

        // Dedicated windowless OS thread for SendInput so SetThreadDesktop(Winlogon) always succeeds
        using var inputQueue = new BlockingCollection<Action>(boundedCapacity: 256);
        var inputThread = new Thread(() =>
        {
            try
            {
                foreach (Action act in inputQueue.GetConsumingEnumerable(sessionCts.Token))
                {
                    try { act(); } catch { }
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                DesktopHelper.CleanupThreadDesktop();
            }
        })
        {
            IsBackground = true,
            Name = "UltraChill-Input"
        };
        inputThread.Start();

        try
        {
            while (!sessionCts.IsCancellationRequested)
            {
                var (type, payload) = await channel.ReceivePacketAsync(sessionCts.Token).ConfigureAwait(false);
                switch (type)
                {
                    case PacketType.Ping:
                        await channel.SendPacketAsync(PacketType.Pong, payload, sessionCts.Token).ConfigureAwait(false);
                        break;

                    case PacketType.MouseEvent:
                        var mouse = MouseInputPayload.FromBytes(payload);
                        inputQueue.TryAdd(() => InputInjector.InjectMouse(mouse));
                        break;

                    case PacketType.KeyEvent:
                        var key = KeyInputPayload.FromBytes(payload);
                        inputQueue.TryAdd(() => InputInjector.InjectKey(key));
                        break;

                    case PacketType.SpecialKey:
                        if (payload.Length >= 1)
                        {
                            var sk = (SpecialKeyType)payload[0];
                            AuditLogger.Log("HOST", $"SpecialKey {sk} from {peer.DeviceId}");
                            inputQueue.TryAdd(() => InputInjector.InjectSpecialKey(sk));
                        }
                        break;

                    case PacketType.ControlCommand:
                        var (cmd, arg) = FrameCodec.DecodeControlCommand(payload);
                        switch (cmd)
                        {
                            case RemoteControlCommand.SetBlockInput:
                                AuditLogger.Log("HOST", $"BlockInput={(arg != 0)} by {peer.DeviceId}");
                                _inputBlocker.SetBlocking(arg != 0);
                                break;
                            case RemoteControlCommand.SetBlankScreen:
                                AuditLogger.Log("HOST", $"BlankScreen={(arg != 0)} by {peer.DeviceId}");
                                _blankScreen.SetBlankScreen(arg != 0);
                                break;
                            case RemoteControlCommand.SetQuality:
                                Volatile.Write(ref quality, Math.Clamp(arg, 15, 95));
                                break;
                            case RemoteControlCommand.RequestFullFrame:
                                Volatile.Write(ref forceFullNext, true);
                                break;
                            case RemoteControlCommand.Disconnect:
                                sessionCts.Cancel();
                                break;
                        }
                        break;

                    case PacketType.ClipboardText:
                        string text = FrameCodec.DecodeString(payload);
                        SetClipboardTextSta(text);
                        break;

                    case PacketType.FileOffer:
                        incomingFileName = Path.GetFileName(FrameCodec.DecodeString(payload));
                        if (!string.IsNullOrWhiteSpace(incomingFileName))
                        {
                            Directory.CreateDirectory(downloadsDir);
                            string dest = Path.Combine(downloadsDir, incomingFileName);
                            incomingFileStream?.Dispose();
                            incomingFileStream = File.Create(dest);
                            await channel.SendPacketAsync(PacketType.FileAccept, new byte[] { 1 }, sessionCts.Token).ConfigureAwait(false);
                        }
                        break;

                    case PacketType.FileChunk:
                        if (incomingFileStream is not null)
                            await incomingFileStream.WriteAsync(payload, sessionCts.Token).ConfigureAwait(false);
                        break;

                    case PacketType.FileComplete:
                        if (incomingFileStream is not null)
                        {
                            await incomingFileStream.DisposeAsync().ConfigureAwait(false);
                            incomingFileStream = null;
                            Log($"File received: {incomingFileName}");
                        }
                        break;
                }
            }
        }
        finally
        {
            sessionCts.Cancel();
            inputQueue.CompleteAdding();
            incomingFileStream?.Dispose();
            captureThread.Join(TimeSpan.FromSeconds(2));
            inputThread.Join(TimeSpan.FromSeconds(2));
            try { await frameSendTask.ConfigureAwait(false); } catch { }
        }
    }

    private static void SetClipboardTextSta(string text)
    {
        var t = new Thread(() =>
        {
            try { System.Windows.Forms.Clipboard.SetText(text); } catch { }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join(500);
    }

    private void Log(string msg)
    {
        AuditLogger.Log("HOST", msg);
        LogMessage?.Invoke(this, msg);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _inputBlocker.Dispose();
        _blankScreen.Dispose();
        _cts?.Dispose();
    }
}
