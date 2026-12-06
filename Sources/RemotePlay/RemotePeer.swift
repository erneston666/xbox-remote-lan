import Foundation
import WebRTC

/// The WebRTC signaling and protocol channels are based on iGreenLight.
final class RemotePeer: NSObject, RTCPeerConnectionDelegate, @unchecked Sendable {
    private static let factory: RTCPeerConnectionFactory = {
        RTCInitializeSSL()
        return RTCPeerConnectionFactory(
            encoderFactory: RTCDefaultVideoEncoderFactory(),
            decoderFactory: RTCDefaultVideoDecoderFactory()
        )
    }()

    private let connection: RTCPeerConnection
    private let queue = DispatchQueue(label: "com.erneston666.XboxRemoteLAN.peer")
    private let control: ControlChannel
    private let input: InputChannel
    private let message: MessageChannel
    private let chat: ChatChannel
    private let gathering = NSLock()
    private var gathered = false
    private var candidates: [RTCIceCandidate] = []
    private var handshakeAcknowledged = false
    private var controlReady = false
    private var inputReady = false
    private var resolution: StreamResolution

    var onVideo: ((RTCVideoTrack) -> Void)?
    var onAudio: ((RTCAudioTrack) -> Void)?
    var onICEFailure: (() -> Void)?
    var onServerClose: (() -> Void)?
    var onDialog: ((String, String, String, [String]) -> Void)?

    init(resolution: StreamResolution, configuration: RTCConfiguration = RTCConfiguration()) throws {
        self.resolution = resolution
        configuration.sdpSemantics = .unifiedPlan
        configuration.bundlePolicy = .maxBundle
        configuration.rtcpMuxPolicy = .require
        configuration.continualGatheringPolicy = .gatherOnce
        configuration.iceServers = []

        let constraints = RTCMediaConstraints(mandatoryConstraints: nil, optionalConstraints: nil)
        guard let connection = Self.factory.peerConnection(with: configuration, constraints: constraints, delegate: nil) else {
            throw DataChannel.SetupError(what: "WebRTC")
        }
        self.connection = connection
        for media in [RTCRtpMediaType.audio, .video] {
            let options = RTCRtpTransceiverInit()
            options.direction = .recvOnly
            connection.addTransceiver(of: media, init: options)
        }
        control = try ControlChannel(pc: connection, queue: queue)
        input = try InputChannel(pc: connection, queue: queue)
        message = try MessageChannel(pc: connection, queue: queue)
        chat = try ChatChannel(pc: connection, queue: queue)

        super.init()
        connection.delegate = self
        message.requestedSize = resolution.size
        message.onHandshake = { [weak self] in
            self?.handshakeAcknowledged = true
            self?.prepareInputIfReady()
        }
        message.onServerDisconnect = { [weak self] in self?.onServerClose?() }
        message.onDialog = { [weak self] in self?.onDialog?($0, $1, $2, $3) }
        control.onOpen = { [weak self] in self?.prepareInputIfReady() }
        input.onOpen = { [weak self] in self?.prepareInputIfReady() }
    }

    func offer() async throws -> String {
        let constraints = RTCMediaConstraints(
            mandatoryConstraints: ["OfferToReceiveAudio": "true", "OfferToReceiveVideo": "true"],
            optionalConstraints: nil
        )
        let offer: RTCSessionDescription = try await withCheckedThrowingContinuation { continuation in
            connection.offer(for: constraints) { offer, error in
                if let offer { continuation.resume(returning: offer) }
                else { continuation.resume(throwing: error ?? URLError(.cannotParseResponse)) }
            }
        }
        let sdp = offer.sdp.replacingOccurrences(of: "useinbandfec=1", with: "useinbandfec=1;stereo=1")
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            connection.setLocalDescription(RTCSessionDescription(type: .offer, sdp: sdp)) {
                if let error = $0 { continuation.resume(throwing: error) }
                else { continuation.resume() }
            }
        }
        return sdp
    }

    func applyAnswer(_ answer: String) async throws {
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            connection.setRemoteDescription(RTCSessionDescription(type: .answer, sdp: answer)) {
                if let error = $0 { continuation.resume(throwing: error) }
                else { continuation.resume() }
            }
        }
        for transceiver in connection.transceivers { attach(transceiver.receiver.track) }
    }

    func localCandidates() async throws -> [[String: Any]] {
        let clock = ContinuousClock()
        let deadline = clock.now + .seconds(3)
        while !gathering.withLock({ gathered }), clock.now < deadline {
            try await Task.sleep(for: .milliseconds(50))
        }
        let gathered = gathering.withLock { candidates }
        var payload = gathered.map { candidate -> [String: Any] in
            var entry: [String: Any] = [
                "candidate": candidate.sdp,
                "sdpMid": candidate.sdpMid ?? "0",
                "sdpMLineIndex": candidate.sdpMLineIndex,
            ]
            let fields = candidate.sdp.split(separator: " ")
            if let index = fields.firstIndex(of: "ufrag"), index + 1 < fields.count {
                entry["usernameFragment"] = String(fields[index + 1])
            }
            return entry
        }
        payload.append(["candidate": "a=end-of-candidates", "sdpMid": "0", "sdpMLineIndex": 0])
        return payload
    }

    func add(_ candidate: LANRoute.Candidate) async {
        let ice = RTCIceCandidate(sdp: candidate.sdp, sdpMLineIndex: candidate.index, sdpMid: candidate.mid)
        await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
            connection.add(ice) { error in
                if let error { log("WebRTC", "ICE: \(error.localizedDescription)") }
                continuation.resume()
            }
        }
    }

    func selectedRemote() async -> LinkSample? {
        let report: RTCStatisticsReport = await withCheckedContinuation { continuation in
            connection.statistics { continuation.resume(returning: $0) }
        }
        let stats = report.statistics
        for transport in stats.values where transport.type == "transport" {
            guard let pairID = transport.values["selectedCandidatePairId"] as? String,
                  let pair = stats[pairID]?.values,
                  let remoteID = pair["remoteCandidateId"] as? String,
                  let remote = stats[remoteID]?.values,
                  let address = (remote["address"] ?? remote["ip"]) as? String,
                  let type = remote["candidateType"] as? String else { continue }
            let roundTripTime = (pair["currentRoundTripTime"] as? NSNumber)?.doubleValue
            let milliseconds = roundTripTime.flatMap { $0.isFinite && $0 >= 0 ? $0 * 1_000 : nil }
            let estimate = (pair["availableIncomingBitrate"] as? NSNumber)?.doubleValue
            return LinkSample(
                id: pairID,
                address: address,
                type: type,
                timestamp: ProcessInfo.processInfo.systemUptime,
                latencyMs: milliseconds,
                bytesReceived: ((pair["bytesReceived"] ?? transport.values["bytesReceived"]) as? NSNumber)?.uint64Value,
                bytesSent: ((pair["bytesSent"] ?? transport.values["bytesSent"]) as? NSNumber)?.uint64Value,
                video: inboundVideo(in: stats.values, transportID: transport.id),
                estimatedReceivingBitsPerSecond: estimate.flatMap { $0.isFinite && $0 > 0 ? $0 : nil }
            )
        }
        return nil
    }

    private func inboundVideo(in stats: Dictionary<String, RTCStatistics>.Values, transportID: String) -> InboundVideoSample? {
        let video = stats.filter {
            $0.type == "inbound-rtp"
                && (($0.values["kind"] ?? $0.values["mediaType"]) as? String) == "video"
                && ($0.values["transportId"] as? String ?? transportID) == transportID
        }.max {
            (($0.values["lastPacketReceivedTimestamp"] as? NSNumber)?.doubleValue ?? 0)
                < (($1.values["lastPacketReceivedTimestamp"] as? NSNumber)?.doubleValue ?? 0)
        }
        guard let video else { return nil }
        let width = (video.values["frameWidth"] as? NSNumber)?.intValue ?? 0
        let height = (video.values["frameHeight"] as? NSNumber)?.intValue ?? 0
        return InboundVideoSample(
            id: video.id,
            bytesReceived: (video.values["bytesReceived"] as? NSNumber)?.uint64Value ?? 0,
            framesDecoded: (video.values["framesDecoded"] as? NSNumber)?.uint64Value ?? 0,
            size: width > 0 && height > 0 ? VideoSize(width: width, height: height) : nil
        )
    }

    private func attach(_ track: RTCMediaStreamTrack?) {
        if let video = track as? RTCVideoTrack { onVideo?(video) }
        if let audio = track as? RTCAudioTrack { onAudio?(audio) }
    }

    private func prepareInputIfReady() {
        guard handshakeAcknowledged, control.isOpen else { return }
        if !controlReady {
            controlReady = true
            control.sendAuthorization()
            control.gamepadChanged(index: 0, added: true)
            control.requestResolution(resolution.alias)
        }
        guard input.isOpen, !inputReady else { return }
        inputReady = true
        input.sendClientMetadata()
    }

    func requestResolution(_ resolution: StreamResolution) {
        queue.async {
            self.resolution = resolution
            self.message.requestedSize = resolution.size
            if self.controlReady {
                self.message.sendDimensions()
                self.control.requestResolution(resolution.alias)
            }
        }
    }

    func requestKeyframe() {
        queue.async {
            guard self.controlReady, self.control.isOpen else { return }
            self.control.requestKeyframe()
            connectionEvent("Requested a video keyframe")
        }
    }

    func send(_ gamepad: GamepadFrame) {
        queue.async {
            if self.inputReady { self.input.send(gamepad: gamepad) }
        }
    }

    func answer(_ id: String, button: Int) {
        queue.async { self.message.completeTransaction(id, ["Result": button]) }
    }

    func close() {
        queue.async {
            self.inputReady = false
            for channel in [self.control, self.input, self.message, self.chat] as [DataChannel] { channel.close() }
            self.connection.close()
        }
    }

    func peerConnection(_ peerConnection: RTCPeerConnection, didChange stateChanged: RTCSignalingState) {}
    func peerConnection(_ peerConnection: RTCPeerConnection, didAdd stream: RTCMediaStream) {}
    func peerConnection(_ peerConnection: RTCPeerConnection, didRemove stream: RTCMediaStream) {}
    func peerConnectionShouldNegotiate(_ peerConnection: RTCPeerConnection) {}
    func peerConnection(_ peerConnection: RTCPeerConnection, didRemove candidates: [RTCIceCandidate]) {}
    func peerConnection(_ peerConnection: RTCPeerConnection, didOpen dataChannel: RTCDataChannel) {}
    func peerConnection(_ peerConnection: RTCPeerConnection, didChange newState: RTCIceConnectionState) {
        connectionEvent("ICE state \(newState.rawValue)")
        if newState == .failed { onICEFailure?() }
    }

    func peerConnection(_ peerConnection: RTCPeerConnection, didChange newState: RTCIceGatheringState) {
        if newState == .complete { gathering.withLock { gathered = true } }
    }

    func peerConnection(_ peerConnection: RTCPeerConnection, didGenerate candidate: RTCIceCandidate) {
        gathering.withLock { candidates.append(candidate) }
    }

    func peerConnection(_ peerConnection: RTCPeerConnection, didAdd receiver: RTCRtpReceiver, streams: [RTCMediaStream]) {
        attach(receiver.track)
    }
}
