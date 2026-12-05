import Foundation

/// Binary input report format used on the `input` data channel.
/// Port of Greenlight player/src/client/lib/channel/input/packet.ts.
struct GamepadFrame: Equatable {
    var nexus = false, menu = false, view = false
    var a = false, b = false, x = false, y = false
    var dpadUp = false, dpadDown = false, dpadLeft = false, dpadRight = false
    var leftShoulder = false, rightShoulder = false, leftThumb = false, rightThumb = false
    /// -1...1, +Y is up (Xbox convention).
    var leftX: Float = 0, leftY: Float = 0, rightX: Float = 0, rightY: Float = 0
    /// 0...1
    var leftTrigger: Float = 0, rightTrigger: Float = 0

    var buttonMask: UInt16 {
        var m: UInt16 = 0
        if nexus { m |= 2 }; if menu { m |= 4 }; if view { m |= 8 }
        if a { m |= 16 }; if b { m |= 32 }; if x { m |= 64 }; if y { m |= 128 }
        if dpadUp { m |= 256 }; if dpadDown { m |= 512 }; if dpadLeft { m |= 1024 }; if dpadRight { m |= 2048 }
        if leftShoulder { m |= 4096 }; if rightShoulder { m |= 8192 }
        if leftThumb { m |= 16384 }; if rightThumb { m |= 32768 }
        return m
    }
}

private struct ByteWriter {
    var data = Data()
    mutating func u8(_ v: UInt8) { data.append(v) }
    mutating func u16(_ v: UInt16) { withUnsafeBytes(of: v.littleEndian) { data.append(contentsOf: $0) } }
    mutating func i16(_ v: Int16) { withUnsafeBytes(of: v.littleEndian) { data.append(contentsOf: $0) } }
    mutating func u32(_ v: UInt32) { withUnsafeBytes(of: v.littleEndian) { data.append(contentsOf: $0) } }
    mutating func u32be(_ v: UInt32) { withUnsafeBytes(of: v.bigEndian) { data.append(contentsOf: $0) } }
    mutating func f64(_ v: Double) { withUnsafeBytes(of: v.bitPattern.littleEndian) { data.append(contentsOf: $0) } }
}

enum InputPacket {
    private static func axis(_ v: Float) -> Int16 {
        let s = (v * 32767).rounded()
        return Int16(max(-32767, min(32767, s.isNaN ? 0 : s)))
    }

    private static func trigger(_ v: Float) -> UInt16 {
        if v <= 0 || v.isNaN { return 0 }
        if v >= 1 { return 65535 }
        return UInt16(v * 65535)
    }

    private static func header(_ w: inout ByteWriter, type: UInt16, sequence: UInt32, timestampMs: Double) {
        w.u16(type)
        w.u32(sequence)
        w.f64(timestampMs)
    }

    /// Client metadata report sent once when the input channel starts (15 bytes).
    static func clientMetadata(timestampMs: Double) -> Data {
        var writer = ByteWriter()
        header(&writer, type: 8, sequence: 0, timestampMs: timestampMs)
        writer.u8(1)
        return writer.data
    }

    static func report(sequence: UInt32, timestampMs: Double, gamepad: GamepadFrame) -> Data {
        var writer = ByteWriter()
        header(&writer, type: 2, sequence: sequence, timestampMs: timestampMs)
        writer.u8(1)   // Number of controllers
        writer.u8(0)   // Controller slot
        writer.u16(gamepad.buttonMask)
        writer.i16(axis(gamepad.leftX))
        writer.i16(axis(gamepad.leftY))
        writer.i16(axis(gamepad.rightX))
        writer.i16(axis(gamepad.rightY))
        writer.u16(trigger(gamepad.leftTrigger))
        writer.u16(trigger(gamepad.rightTrigger))
        writer.u32(1)   // Physical controller
        writer.u32be(1) // Virtual controller
        return writer.data
    }
}
