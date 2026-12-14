using System.Buffers.Binary;
using System.Text;

namespace UltraChill.Core.Protocol;

public enum PacketType : byte
{
    Ping = 0x01,
    Pong = 0x02,

    AuthPinRequest = 0x10,
    AuthPinResponse = 0x11,
    AuthResult = 0x12,

    ScreenFrame = 0x20,
    ScreenConfig = 0x21,

    MouseEvent = 0x30,
    KeyEvent = 0x31,
    SpecialKey = 0x32,

    ControlCommand = 0x40,
    StatusUpdate = 0x41,

    ClipboardText = 0x50,
    FileOffer = 0x60,
    FileAccept = 0x61,
    FileChunk = 0x62,
    FileComplete = 0x63
}

public enum MouseAction : byte
{
    Move = 0,
    LeftDown = 1,
    LeftUp = 2,
    RightDown = 3,
    RightUp = 4,
    MiddleDown = 5,
    MiddleUp = 6,
    Wheel = 7
}

public enum SpecialKeyType : byte
{
    CtrlAltDel = 1,
    WinLock = 2,
    AltTab = 3
}

public enum RemoteControlCommand : byte
{
    SetBlockInput = 1,
    SetBlankScreen = 2,
    SetQuality = 3,
    RequestFullFrame = 4,
    Disconnect = 5
}

public readonly record struct MouseInputPayload(
    MouseAction Action,
    double NormalizedX,
    double NormalizedY,
    int WheelDelta)
{
    public byte[] ToBytes()
    {
        byte[] buf = new byte[1 + 8 + 8 + 4];
        buf[0] = (byte)Action;
        BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(1, 8), NormalizedX);
        BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(9, 8), NormalizedY);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(17, 4), WheelDelta);
        return buf;
    }

    public static MouseInputPayload FromBytes(ReadOnlySpan<byte> data)
    {
        return new MouseInputPayload(
            (MouseAction)data[0],
            BinaryPrimitives.ReadDoubleLittleEndian(data.Slice(1, 8)),
            BinaryPrimitives.ReadDoubleLittleEndian(data.Slice(9, 8)),
            BinaryPrimitives.ReadInt32LittleEndian(data.Slice(17, 4)));
    }
}

public readonly record struct KeyInputPayload(
    ushort VirtualKey,
    ushort ScanCode,
    bool IsKeyUp,
    bool IsExtended)
{
    public byte[] ToBytes()
    {
        byte[] buf = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), VirtualKey);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2, 2), ScanCode);
        buf[4] = IsKeyUp ? (byte)1 : (byte)0;
        buf[5] = IsExtended ? (byte)1 : (byte)0;
        return buf;
    }

    public static KeyInputPayload FromBytes(ReadOnlySpan<byte> data)
    {
        return new KeyInputPayload(
            BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2, 2)),
            data[4] != 0,
            data[5] != 0);
    }
}

public static class FrameCodec
{
    public static byte[] EncodeScreenFrame(int width, int height, bool isFullFrame, ReadOnlySpan<byte> imageBytes)
    {
        byte[] buf = new byte[9 + imageBytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4, 4), height);
        buf[8] = isFullFrame ? (byte)1 : (byte)0;
        imageBytes.CopyTo(buf.AsSpan(9));
        return buf;
    }

    public static (int Width, int Height, bool IsFullFrame, ReadOnlyMemory<byte> ImageBytes) DecodeScreenFrame(byte[] payload)
    {
        int w = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(0, 4));
        int h = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(4, 4));
        bool full = payload[8] != 0;
        return (w, h, full, payload.AsMemory(9));
    }

    public static byte[] EncodeControlCommand(RemoteControlCommand cmd, int arg)
    {
        byte[] buf = new byte[5];
        buf[0] = (byte)cmd;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(1, 4), arg);
        return buf;
    }

    public static (RemoteControlCommand Command, int Arg) DecodeControlCommand(ReadOnlySpan<byte> payload)
    {
        return ((RemoteControlCommand)payload[0], BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(1, 4)));
    }

    public static byte[] EncodeString(string value) => Encoding.UTF8.GetBytes(value);
    public static string DecodeString(ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetString(bytes);
}
