import Foundation

struct InboundVideoSample {
    let id: String
    let bytesReceived: UInt64
    let framesDecoded: UInt64
    let size: VideoSize?
}

struct VideoRecovery {
    enum Status: Equatable {
        case waiting
        case playing
        case stalled(hasVideoPackets: Bool)
    }

    private(set) var status: Status = .waiting
    private var previous: InboundVideoSample?
    private var lastFrameAt: TimeInterval?
    private var lastRequestAt: TimeInterval?
    private var attempts = 0
    private var receivedPacketsSinceFrame = false

    mutating func observe(_ video: InboundVideoSample?, at time: TimeInterval) -> Bool {
        let sameStream = previous?.id == video?.id
        let lastCount = sameStream ? previous?.framesDecoded ?? 0 : 0
        let lastBytes = sameStream ? previous?.bytesReceived ?? 0 : 0
        let receivedFrame = (video?.framesDecoded ?? 0) > lastCount
        let receivedPackets = (video?.bytesReceived ?? 0) > lastBytes
        previous = video

        if receivedFrame {
            status = .playing
            lastFrameAt = time
            lastRequestAt = nil
            attempts = 0
            receivedPacketsSinceFrame = false
            return false
        }

        if receivedPackets { receivedPacketsSinceFrame = true }
        if lastFrameAt == nil { lastFrameAt = time }
        guard let lastFrameAt, time - lastFrameAt >= 2 else { return false }

        status = .stalled(hasVideoPackets: receivedPacketsSinceFrame)
        guard attempts < 3, lastRequestAt.map({ time - $0 >= 2 }) ?? true else { return false }
        lastRequestAt = time
        attempts += 1
        return true
    }

    mutating func retry(at time: TimeInterval) {
        lastFrameAt = time
        lastRequestAt = time
        attempts = 0
        receivedPacketsSinceFrame = false
        status = .waiting
    }
}
