import Foundation

struct LinkSample {
    let id: String
    let address: String
    let type: String
    let timestamp: TimeInterval
    let latencyMs: Double?
    let bytesReceived: UInt64?
    let bytesSent: UInt64?
    var video: InboundVideoSample?
    var estimatedReceivingBitsPerSecond: Double?

    var videoSize: VideoSize? { video?.size }

    func activity(since previous: LinkSample?) -> LinkActivity {
        let elapsed = previous.map { timestamp - $0.timestamp } ?? 0
        let comparable = previous?.id == id && elapsed > 0

        func bitRate(_ current: UInt64?, _ earlier: UInt64?) -> Double? {
            guard comparable, let current, let earlier, current >= earlier else { return nil }
            return Double(current - earlier) * 8 / elapsed
        }

        return LinkActivity(
            latencyMs: latencyMs,
            receivingBitsPerSecond: bitRate(bytesReceived, previous?.bytesReceived),
            sendingBitsPerSecond: bitRate(bytesSent, previous?.bytesSent)
        )
    }
}

struct LinkActivity: Equatable {
    var latencyMs: Double?
    var receivingBitsPerSecond: Double?
    var sendingBitsPerSecond: Double?
}
