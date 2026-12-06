using System.Buffers.Binary;

namespace XboxRemoteLAN.Core;

// Xbox Remote LAN's Swift format is based on Greenlight. See Licenses/Greenlight.txt.
public readonly record struct GamepadFrame(ushort Buttons, float LeftX, float LeftY,
    float RightX, float RightY, float LeftTrigger, float RightTrigger);

public static class InputPacket
{
    public static byte[] Metadata(double timestampMs)
    {
        var packet = new byte[15];
        WriteHeader(packet, 8, 0, timestampMs);
        packet[14] = 0; // No touch points
        return packet;
    }

    public static byte[] Report(uint sequence, double timestampMs, GamepadFrame frame)
    {
        var packet = new byte[38];
        WriteHeader(packet, 2, sequence, timestampMs);
        packet[14] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(16), frame.Buttons);
        BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(18), Axis(frame.LeftX));
        BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(20), Axis(frame.LeftY));
        BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(22), Axis(frame.RightX));
        BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(24), Axis(frame.RightY));
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(26), Trigger(frame.LeftTrigger));
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(28), Trigger(frame.RightTrigger));
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(30), PhysicalInput(frame));
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(34), 0); // No virtual input
        return packet;
    }

    // The physical-input field uses the GameInput bit order, distinct from the report buttons.
    private static uint PhysicalInput(GamepadFrame frame)
    {
        uint buttons = frame.Buttons;
        uint mask =
            ((buttons & 0x0f00) >> 8) | // D-pad
            ((buttons & 0x000c) << 2) | // Menu/View
            ((buttons & 0xc000) >> 8) | // Stick clicks
            ((buttons & 0x3000) >> 4) | // Shoulders
            ((buttons & 0x0002) << 9) | // Xbox button
            ((buttons & 0x00f0) << 8);  // A/B/X/Y
        if (Trigger(frame.LeftTrigger) != 0) mask |= 0x010000;
        if (Trigger(frame.RightTrigger) != 0) mask |= 0x020000;
        if (Axis(frame.LeftX) != 0 || Axis(frame.LeftY) != 0) mask |= 0x0c0000;
        if (Axis(frame.RightX) != 0 || Axis(frame.RightY) != 0) mask |= 0x300000;
        return mask;
    }

    private static void WriteHeader(Span<byte> packet, ushort type, uint sequence, double timestampMs)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(packet, type);
        BinaryPrimitives.WriteUInt32LittleEndian(packet[2..], sequence);
        BinaryPrimitives.WriteDoubleLittleEndian(packet[6..], timestampMs);
    }

    private static short Axis(float value) => float.IsNaN(value) ? (short)0
        : (short)MathF.Round(Math.Clamp(value, -1f, 1f) * 32767f, MidpointRounding.AwayFromZero);

    private static ushort Trigger(float value) => float.IsNaN(value) ? (ushort)0
        : (ushort)(Math.Clamp(value, 0f, 1f) * 65535f);
}
