import Testing

struct VideoRecoveryTests {
    @Test func requestsUpToThreeKeyframesWhenOnlyAudioArrives() {
        var recovery = VideoRecovery()
        let requests = [0.0, 1, 2, 3, 4, 6, 8, 10].map { recovery.observe(nil, at: $0) }

        #expect(requests == [false, false, true, false, true, true, false, false])
        #expect(recovery.status == .stalled(hasVideoPackets: false))
    }

    @Test func newFramesResetRecoveryAndStallsDistinguishVideoTraffic() {
        var recovery = VideoRecovery()
        let incoming = InboundVideoSample(id: "video", bytesReceived: 80, framesDecoded: 0, size: nil)
        let decoded = InboundVideoSample(id: "video", bytesReceived: 800, framesDecoded: 30, size: nil)

        let beforeStall = recovery.observe(incoming, at: 0)
        let firstRequest = recovery.observe(incoming, at: 2)
        #expect(!beforeStall)
        #expect(firstRequest)
        #expect(recovery.status == .stalled(hasVideoPackets: true))

        let afterFrame = recovery.observe(decoded, at: 3)
        #expect(!afterFrame)
        #expect(recovery.status == .playing)
        let nextStall = recovery.observe(decoded, at: 5)
        #expect(nextStall)
        #expect(recovery.status == .stalled(hasVideoPackets: false))
    }

    @Test func retryKeepsThePreviousFrameCountAsBaseline() {
        var recovery = VideoRecovery()
        let frame = InboundVideoSample(id: "video", bytesReceived: 80, framesDecoded: 30, size: nil)
        _ = recovery.observe(frame, at: 0)
        recovery.retry(at: 10)
        let next = recovery.observe(frame, at: 11)
        #expect(!next)
        #expect(recovery.status == .waiting)
    }
}
