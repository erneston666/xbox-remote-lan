import Foundation

enum SpeedTestState: Equatable {
    case idle
    case waitingForVideo
    case measuring(Double)
    case result(SpeedTestResult)
    case interrupted(String)

    var isRunning: Bool {
        switch self {
        case .waitingForVideo, .measuring: true
        default: false
        }
    }
}

struct SpeedTestResult: Equatable {
    let average: LinkActivity
    let peakReceivingBitsPerSecond: Double?
    let estimatedReceivingBitsPerSecond: Double?
    let measuredSeconds: TimeInterval
}

struct LANSpeedTest {
    static let duration: TimeInterval = 10

    private let first: LinkSample
    private var latest: LinkSample
    private var peakReceiving: Double?
    private var estimatedReceiving: Double?
    private var latencyTotal: Double
    private var latencySamples: Int

    init(first: LinkSample) {
        self.first = first
        latest = first
        estimatedReceiving = first.estimatedReceivingBitsPerSecond
        latencyTotal = first.latencyMs ?? 0
        latencySamples = first.latencyMs == nil ? 0 : 1
    }

    var progress: Double { min(1, (latest.timestamp - first.timestamp) / Self.duration) }

    mutating func add(_ sample: LinkSample) -> Bool {
        let activity = sample.activity(since: latest)
        guard let receiving = activity.receivingBitsPerSecond else { return false }
        if sample.bytesSent != nil, latest.bytesSent != nil, activity.sendingBitsPerSecond == nil { return false }
        peakReceiving = max(peakReceiving ?? 0, receiving)
        if let estimate = sample.estimatedReceivingBitsPerSecond {
            estimatedReceiving = estimate
        }
        if let latency = sample.latencyMs {
            latencyTotal += latency
            latencySamples += 1
        }
        latest = sample
        return true
    }

    var result: SpeedTestResult? {
        guard progress == 1 else { return nil }
        var average = latest.activity(since: first)
        average.latencyMs = latencySamples > 0 ? latencyTotal / Double(latencySamples) : nil
        return SpeedTestResult(
            average: average,
            peakReceivingBitsPerSecond: peakReceiving,
            estimatedReceivingBitsPerSecond: estimatedReceiving,
            measuredSeconds: latest.timestamp - first.timestamp
        )
    }
}
