import Foundation
import Testing

struct LANSpeedTestTests {
    @Test func maximumResolutionUsesThe1440pProfileInTheSessionHeader() throws {
        let resolution = StreamResolution.maximum
        #expect(StreamResolution.allCases.first == resolution)
        #expect(resolution.size == VideoSize(width: 2560, height: 1440))
        #expect(resolution.alias == "1440")
        #expect(StreamResolution.p1080.alias == "1080HQ")
        #expect(StreamResolution.p720.alias == "720HQ")

        let header = DeviceInfo.header(osName: resolution.deviceProfile,
                                       width: resolution.size.width, height: resolution.size.height)
        let json = try #require(JSONSerialization.jsonObject(with: Data(header.utf8)) as? [String: Any])
        let device = try #require(json["dev"] as? [String: Any])
        let display = try #require(device["displayInfo"] as? [String: Any])
        let dimensions = try #require(display["dimensions"] as? [String: Int])
        let os = try #require(device["os"] as? [String: String])
        #expect(dimensions == ["widthInPixels": 2560, "heightInPixels": 1440])
        #expect(os["name"] == "tizen")
    }

    @Test func tenSecondTestCalculatesWeightedTrafficAndPeak() throws {
        var test = LANSpeedTest(first: sample(time: 0, received: 0, sent: 0, ping: 4))
        let firstAccepted = test.add(sample(time: 3, received: 3_000_000, sent: 30_000, ping: 6))
        #expect(firstAccepted)
        #expect(test.progress == 0.3)
        #expect(test.result == nil)
        let lastAccepted = test.add(sample(time: 10, received: 17_000_000, sent: 100_000, ping: 8, estimate: 25_000_000))
        #expect(lastAccepted)
        let result = try #require(test.result)
        #expect(result.measuredSeconds == 10)
        #expect(result.average == LinkActivity(latencyMs: 6, receivingBitsPerSecond: 13_600_000,
                                              sendingBitsPerSecond: 80_000))
        #expect(result.peakReceivingBitsPerSecond == 16_000_000)
        #expect(result.estimatedReceivingBitsPerSecond == 25_000_000)
    }

    @Test func theTestRejectsRouteChangesAndCounterResets() {
        var test = LANSpeedTest(first: sample(time: 0, received: 10_000, sent: 500))
        let switched = test.add(sample(time: 1, received: 20_000, id: "new"))
        let reset = test.add(sample(time: 2, received: 8_000))
        let repeated = test.add(sample(time: 0, received: 20_000))
        let uploadReset = test.add(sample(time: 3, received: 20_000, sent: 400))
        #expect(!switched)
        #expect(!reset)
        #expect(!repeated)
        #expect(!uploadReset)
        #expect(test.progress == 0)
    }

    @Test func absentLatencyAndUploadStayUnavailable() throws {
        var test = LANSpeedTest(first: sample(time: 0, received: 1_000))
        let accepted = test.add(sample(time: 10, received: 11_000))
        #expect(accepted)
        let result = try #require(test.result)
        #expect(result.average.receivingBitsPerSecond == 8_000)
        #expect(result.average.sendingBitsPerSecond == nil)
        #expect(result.average.latencyMs == nil)
        #expect(result.estimatedReceivingBitsPerSecond == nil)
    }

    private func sample(time: TimeInterval, received: UInt64, sent: UInt64? = nil,
                        ping: Double? = nil, estimate: Double? = nil, id: String = "lan") -> LinkSample {
        LinkSample(id: id, address: "192.168.1.30", type: "host", timestamp: time,
                   latencyMs: ping, bytesReceived: received, bytesSent: sent,
                   estimatedReceivingBitsPerSecond: estimate)
    }
}
