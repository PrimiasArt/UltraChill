using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using UltraChill.Core.Protocol;

namespace UltraChill.Core.Security;

public sealed record PeerInfo(
    string DeviceId,
    string DeviceName,
    byte[] PublicKeySpki,
    string Fingerprint)
{
    public string PublicKeyBase64 => Convert.ToBase64String(PublicKeySpki);
}

/// <summary>
/// End-to-end encrypted binary channel using ECDH P-256 key exchange,
/// ECDSA P-256 mutual identity authentication, and AES-256-GCM framing.
/// </summary>
public sealed class EncryptedChannel : IAsyncDisposable
{
    private const byte ProtocolVersion = 1;
    private const int MaxPacketSize = 32 * 1024 * 1024; // 32 MB
    private const int TagSize = 16;
    private const int NonceSize = 12;

    private readonly Stream _stream;
    private readonly AesGcm _txGcm;
    private readonly AesGcm _rxGcm;
    private readonly uint _txPrefix;
    private readonly uint _rxPrefix;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _recvLock = new(1, 1);

    private ulong _txCounter;
    private ulong _rxCounter;
    private bool _disposed;

    public PeerInfo RemotePeer { get; }

    private EncryptedChannel(
        Stream stream,
        byte[] txKey,
        byte[] rxKey,
        uint txPrefix,
        uint rxPrefix,
        PeerInfo remotePeer)
    {
        _stream = stream;
        _txGcm = new AesGcm(txKey, TagSize);
        _rxGcm = new AesGcm(rxKey, TagSize);
        _txPrefix = txPrefix;
        _rxPrefix = rxPrefix;
        RemotePeer = remotePeer;
    }

    /// <summary>
    /// Performs mutual authenticated ECDH handshake over the given stream.
    /// </summary>
    public static async Task<EncryptedChannel> HandshakeAsync(
        Stream stream,
        DeviceIdentity localIdentity,
        string localDeviceName,
        bool isServer,
        CancellationToken ct = default)
    {
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] ephPub = ecdh.ExportSubjectPublicKeyInfo();
        byte[] nonce = RandomNumberGenerator.GetBytes(32);

        byte[] signedData = BuildSignedTranscript(ProtocolVersion, localIdentity.DeviceId, ephPub, nonce);
        byte[] signature = localIdentity.SignData(signedData);

        byte[] localHello = SerializeHello(
            localIdentity.DeviceId,
            localDeviceName,
            localIdentity.PublicKeySpki,
            ephPub,
            nonce,
            signature);

        await WriteRawFrameAsync(stream, localHello, ct).ConfigureAwait(false);
        byte[] remoteHelloBytes = await ReadRawFrameAsync(stream, 64 * 1024, ct).ConfigureAwait(false);

        var remote = DeserializeHello(remoteHelloBytes);
        if (remote.Version != ProtocolVersion)
            throw new CryptographicException($"Unsupported protocol version: {remote.Version}");

        string expectedId = DeviceIdentity.DeriveDeviceId(remote.IdentityPub);
        if (!string.Equals(expectedId, remote.DeviceId, StringComparison.Ordinal))
            throw new CryptographicException("Peer DeviceId does not match its public key.");

        byte[] remoteTranscript = BuildSignedTranscript(remote.Version, remote.DeviceId, remote.EphemeralPub, remote.Nonce);
        if (!DeviceIdentity.VerifySignature(remote.IdentityPub, remoteTranscript, remote.Signature))
            throw new CryptographicException("Peer identity signature verification failed.");

        using var peerEcdh = ECDiffieHellman.Create();
        peerEcdh.ImportSubjectPublicKeyInfo(remote.EphemeralPub, out _);
        byte[] sharedSecret = ecdh.DeriveRawSecretAgreement(peerEcdh.PublicKey);

        // Combine both nonces deterministically (server nonce || client nonce)
        byte[] salt = new byte[64];
        if (isServer)
        {
            nonce.CopyTo(salt.AsSpan(0, 32));
            remote.Nonce.CopyTo(salt.AsSpan(32, 32));
        }
        else
        {
            remote.Nonce.CopyTo(salt.AsSpan(0, 32));
            nonce.CopyTo(salt.AsSpan(32, 32));
        }

        byte[] keyMaterial = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            sharedSecret,
            64,
            salt,
            "UltraChill-E2EE-v1"u8.ToArray());

        byte[] serverToClientKey = keyMaterial.AsSpan(0, 32).ToArray();
        byte[] clientToServerKey = keyMaterial.AsSpan(32, 32).ToArray();

        CryptographicOperations.ZeroMemory(sharedSecret);
        CryptographicOperations.ZeroMemory(keyMaterial);

        byte[] txKey = isServer ? serverToClientKey : clientToServerKey;
        byte[] rxKey = isServer ? clientToServerKey : serverToClientKey;
        uint txPrefix = isServer ? 0x53525631u : 0x434C4E31u;
        uint rxPrefix = isServer ? 0x434C4E31u : 0x53525631u;

        var peerInfo = new PeerInfo(
            remote.DeviceId,
            remote.DeviceName,
            remote.IdentityPub,
            DeviceIdentity.ComputeFingerprint(remote.IdentityPub));

        return new EncryptedChannel(stream, txKey, rxKey, txPrefix, rxPrefix, peerInfo);
    }

    public async Task SendPacketAsync(PacketType type, ReadOnlyMemory<byte> payload, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ulong counter = _txCounter++;
            byte[] frame = EncryptFrame(type, counter, payload.Span);
            await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private byte[] EncryptFrame(PacketType type, ulong counter, ReadOnlySpan<byte> payload)
    {
        byte[] nonce = new byte[NonceSize];
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(0, 4), _txPrefix);
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4, 8), counter);

        byte[] aad = new byte[9];
        aad[0] = (byte)type;
        BinaryPrimitives.WriteUInt64BigEndian(aad.AsSpan(1, 8), counter);

        int bodyLen = 1 + 8 + TagSize + payload.Length;
        byte[] frame = new byte[4 + bodyLen];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, 4), bodyLen);
        frame[4] = (byte)type;
        BinaryPrimitives.WriteUInt64BigEndian(frame.AsSpan(5, 8), counter);

        Span<byte> tag = frame.AsSpan(13, TagSize);
        Span<byte> ciphertext = frame.AsSpan(13 + TagSize, payload.Length);
        _txGcm.Encrypt(nonce, payload, ciphertext, tag, aad);
        return frame;
    }

    public async Task<(PacketType Type, byte[] Payload)> ReceivePacketAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _recvLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            byte[] lenBuf = new byte[4];
            await ReadExactlyAsync(_stream, lenBuf, ct).ConfigureAwait(false);
            int bodyLen = BinaryPrimitives.ReadInt32BigEndian(lenBuf);

            if (bodyLen < 1 + 8 + TagSize || bodyLen > MaxPacketSize)
                throw new InvalidDataException($"Invalid encrypted frame length: {bodyLen}");

            byte[] body = new byte[bodyLen];
            await ReadExactlyAsync(_stream, body, ct).ConfigureAwait(false);

            return DecryptFrame(body);
        }
        finally
        {
            _recvLock.Release();
        }
    }

    private (PacketType Type, byte[] Payload) DecryptFrame(byte[] body)
    {
        PacketType type = (PacketType)body[0];
        ulong counter = BinaryPrimitives.ReadUInt64BigEndian(body.AsSpan(1, 8));

        if (counter != _rxCounter)
            throw new CryptographicException($"Replay or out-of-order packet detected. Expected {_rxCounter}, got {counter}.");
        _rxCounter++;

        byte[] nonce = new byte[NonceSize];
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(0, 4), _rxPrefix);
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4, 8), counter);

        byte[] aad = new byte[9];
        aad[0] = (byte)type;
        BinaryPrimitives.WriteUInt64BigEndian(aad.AsSpan(1, 8), counter);

        ReadOnlySpan<byte> tag = body.AsSpan(9, TagSize);
        ReadOnlySpan<byte> ciphertext = body.AsSpan(9 + TagSize);
        byte[] plaintext = new byte[ciphertext.Length];

        _rxGcm.Decrypt(nonce, ciphertext, tag, plaintext, aad);
        return (type, plaintext);
    }

    private static byte[] BuildSignedTranscript(byte version, string deviceId, byte[] ephPub, byte[] nonce)
    {
        byte[] idBytes = Encoding.UTF8.GetBytes(deviceId);
        byte[] buf = new byte[1 + 4 + idBytes.Length + 4 + ephPub.Length + nonce.Length];
        int offset = 0;
        buf[offset++] = version;
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(offset, 4), idBytes.Length); offset += 4;
        idBytes.CopyTo(buf.AsSpan(offset)); offset += idBytes.Length;
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(offset, 4), ephPub.Length); offset += 4;
        ephPub.CopyTo(buf.AsSpan(offset)); offset += ephPub.Length;
        nonce.CopyTo(buf.AsSpan(offset));
        return buf;
    }

    private static byte[] SerializeHello(
        string deviceId,
        string deviceName,
        byte[] identityPub,
        byte[] ephPub,
        byte[] nonce,
        byte[] signature)
    {
        byte[] idBytes = Encoding.UTF8.GetBytes(deviceId);
        byte[] nameBytes = Encoding.UTF8.GetBytes(deviceName);

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(ProtocolVersion);
        WriteBytes(bw, idBytes);
        WriteBytes(bw, nameBytes);
        WriteBytes(bw, identityPub);
        WriteBytes(bw, ephPub);
        WriteBytes(bw, nonce);
        WriteBytes(bw, signature);
        return ms.ToArray();

        static void WriteBytes(BinaryWriter w, byte[] data)
        {
            w.Write(data.Length);
            w.Write(data);
        }
    }

    private static (byte Version, string DeviceId, string DeviceName, byte[] IdentityPub, byte[] EphemeralPub, byte[] Nonce, byte[] Signature) DeserializeHello(byte[] data)
    {
        using var ms = new MemoryStream(data);
        using var br = new BinaryReader(ms);
        byte version = br.ReadByte();
        string deviceId = Encoding.UTF8.GetString(ReadBytes(br, 128));
        string deviceName = Encoding.UTF8.GetString(ReadBytes(br, 256));
        byte[] idPub = ReadBytes(br, 2048);
        byte[] ephPub = ReadBytes(br, 2048);
        byte[] nonce = ReadBytes(br, 64);
        byte[] sig = ReadBytes(br, 512);
        return (version, deviceId, deviceName, idPub, ephPub, nonce, sig);

        static byte[] ReadBytes(BinaryReader r, int maxLen)
        {
            int len = r.ReadInt32();
            if (len < 0 || len > maxLen)
                throw new InvalidDataException($"Invalid handshake field length: {len}");
            byte[] buf = r.ReadBytes(len);
            if (buf.Length != len)
                throw new EndOfStreamException();
            return buf;
        }
    }

    private static async Task WriteRawFrameAsync(Stream stream, byte[] payload, CancellationToken ct)
    {
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, payload.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadRawFrameAsync(Stream stream, int maxSize, CancellationToken ct)
    {
        byte[] header = new byte[4];
        await ReadExactlyAsync(stream, header, ct).ConfigureAwait(false);
        int len = BinaryPrimitives.ReadInt32BigEndian(header);
        if (len <= 0 || len > maxSize)
            throw new InvalidDataException($"Invalid handshake frame length: {len}");
        byte[] buf = new byte[len];
        await ReadExactlyAsync(stream, buf, ct).ConfigureAwait(false);
        return buf;
    }

    private static async Task ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int readTotal = 0;
        while (readTotal < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(readTotal), ct).ConfigureAwait(false);
            if (n == 0)
                throw new EndOfStreamException("Connection closed by remote peer.");
            readTotal += n;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _txGcm.Dispose();
        _rxGcm.Dispose();
        _sendLock.Dispose();
        _recvLock.Dispose();
        await _stream.DisposeAsync().ConfigureAwait(false);
    }
}
