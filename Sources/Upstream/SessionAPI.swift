import Foundation

/// gssv session endpoints: /v5/sessions/{home|cloud}/... (Greenlight player/src/server/index.ts + desktop xcloudapi.ts).
struct SessionAPI {
    enum ProvisioningError: LocalizedError {
        case rejected(code: String?)
        case timedOut

        var errorDescription: String? {
            switch self {
            case .rejected(let code):
                code.map { "Xbox no pudo preparar la sesión de juego remoto (\($0))." }
                    ?? "Xbox no pudo preparar la sesión de juego remoto."
            case .timedOut:
                "Xbox aceptó la conexión, pero la consola no quedó lista para transmitir dentro del tiempo de espera."
            }
        }
    }

    let baseURL: String
    let gsToken: String
    let deviceInfo: String
    private(set) var sessionPath = ""

    private var headers: [String: String] {
        ["Accept": "application/json", "Content-Type": "application/json",
         "X-Gssv-Client": "XboxComBrowser", "X-MS-Device-Info": deviceInfo,
         "Authorization": "Bearer " + gsToken]
    }

    private func url(_ suffix: String) -> String { baseURL + "/" + sessionPath + suffix }

    mutating func play(target: String, locale: String) async throws -> String {
        let tz = TimeZone.current.secondsFromGMT() / 60
        let body: [String: Any] = [
            "clientSessionId": "",
            "titleId": "",
            "systemUpdateGroup": "",
            "settings": ["nanoVersion": "V3;WebrtcTransport.dll", "enableOptionalDataCollection": false,
                         "enableTextToSpeech": false, "highContrast": 0, "locale": locale,
                         "useIceConnection": false, "timezoneOffsetMinutes": tz, "sdkType": "web", "osName": DeviceInfo.remotePlayOS],
            "serverId": target,
            "fallbackRegionNames": [],
        ]
        let r = try await HTTP.request("POST", baseURL + "/v5/sessions/home/play", headers: headers, body: HTTP.jsonBody(body))
        guard let obj = r.object as? [String: Any], let path = obj["sessionPath"] as? String,
              Self.isHomeSessionPath(path) else {
            throw HTTPError(status: r.status, url: "play", body: r.text)
        }
        sessionPath = path
        return path
    }

    static func isHomeSessionPath(_ path: String) -> Bool {
        let components = path.split(separator: "/", omittingEmptySubsequences: false)
        return components.count == 4 && components.prefix(3).joined(separator: "/") == "v5/sessions/home"
            && !components[3].isEmpty
            && components[3].utf8.allSatisfy { byte in
                (48...57).contains(byte) || (65...90).contains(byte) || (97...122).contains(byte) || byte == 45 || byte == 95
            }
    }

    func state() async throws -> [String: Any] {
        let r = try await HTTP.request("GET", url("/state"), headers: headers)
        return r.object as? [String: Any] ?? [:]
    }

    /// Polls `/state` until the session is Provisioned, sending the console transfer token once when it asks
    /// (ReadyToConnect). `onState` sees every state on the way; a Failed session or running out of polls throws.
    @MainActor
    func waitForProvisioned(pollNanoseconds: UInt64 = 1_000_000_000, maxPolls: Int = .max,
                            transferToken: () async throws -> String,
                            onState: (String) async -> Void = { _ in }) async throws {
        var sentConnect = false
        var lastState: String?
        for _ in 0..<maxPolls {
            try Task.checkCancellation()
            let s = try await state()
            let state = Self.diagnosticCode(s["state"]) ?? "Unknown"
            if state != lastState {
                lastState = state
                connectionEvent("Xbox provisioning state: \(state)")
                await onState(state)
            }
            switch state {
            case "Provisioned":
                return
            case "Failed":
                let details = s["errorDetails"] as? [String: Any]
                let code = Self.diagnosticCode(details?["code"] ?? details?["errorCode"])
                if let code { connectionEvent("Xbox provisioning error: \(code)") }
                throw ProvisioningError.rejected(code: code)
            case "ReadyToConnect":
                if !sentConnect {
                    sentConnect = true
                    try await connect(userToken: try await transferToken())
                    log("Session", "sent /connect transfer token")
                }
            default:
                break
            }
            try await Task.sleep(nanoseconds: pollNanoseconds)
        }
        throw ProvisioningError.timedOut
    }

    static func diagnosticCode(_ value: Any?) -> String? {
        guard let code = (value as? String) ?? (value as? Int).map(String.init),
              !code.isEmpty, code.utf8.count <= 48,
              code.utf8.allSatisfy({ byte in
                  (48...57).contains(byte) || (65...90).contains(byte) || (97...122).contains(byte)
                      || byte == 45 || byte == 95
              }) else { return nil }
        return code
    }

    func connect(userToken: String) async throws {
        try await HTTP.request("POST", url("/connect"), headers: headers, body: HTTP.jsonBody(["userToken": userToken]))
    }

    func configuration() async throws -> [String: Any] {
        let r = try await HTTP.request("GET", url("/configuration"), headers: headers)
        return r.object as? [String: Any] ?? [:]
    }

    /// Posts the SDP offer, then polls until the answer is ready.
    func exchangeSDP(offer: String) async throws -> String {
        let config: [String: Any] = [
            "chatConfiguration": ["bytesPerSample": 2, "expectedClipDurationMs": 20,
                                  "format": ["codec": "opus", "container": "webm"],
                                  "numChannels": 1, "sampleFrequencyHz": 24000],
            "chat": ["minVersion": 1, "maxVersion": 1],
            "control": ["minVersion": 1, "maxVersion": 3],
            // Greenlight desktop (the shipping app) negotiates input v1-8 on a single `input` channel.
            // Offering v9 also needs the `reliableinput`/`unreliableinput` channels, which we don't open: what goes on
            // which of them, and in what format, is not known yet (probes/unreliable-input.json is there to find out).
            "input": ["minVersion": 1, "maxVersion": 8],
            "message": ["minVersion": 1, "maxVersion": 1],
        ]
        try await HTTP.request("POST", url("/sdp"), headers: headers,
                               body: HTTP.jsonBody(["messageType": "offer", "sdp": offer, "requestId": "1", "configuration": config]))
        let obj = try await pollExchange("/sdp")
        guard let exchange = obj["exchangeResponse"] as? String,
              let answer = try JSONSerialization.jsonObject(with: Data(exchange.utf8)) as? [String: Any],
              let sdp = answer["sdp"] as? String else {
            throw HTTPError(status: 0, url: "sdp", body: "No SDP answer")
        }
        return sdp
    }

    /// Posts local ICE candidates, polls for the console's candidates.
    func exchangeICE(_ candidates: [[String: Any]]) async throws -> [[String: Any]] {
        // Sending the same candidates twice does no harm, so a dropped connection is worth a second try.
        try await HTTP.request("POST", url("/ice"), headers: headers,
                               body: HTTP.jsonBody(["messageType": "iceCandidate", "candidate": candidates]), retryDropped: true)
        let obj = try await pollExchange("/ice")
        guard let exchange = obj["exchangeResponse"] as? String,
              let list = (try? JSONSerialization.jsonObject(with: Data(exchange.utf8))) as? [[String: Any]] else {
            throw HTTPError(status: 0, url: "ice", body: "No ICE answer: \(obj)")
        }
        return list
    }

    private func pollExchange(_ suffix: String) async throws -> [String: Any] {
        for _ in 0..<60 {
            let r = try await HTTP.request("GET", url(suffix), headers: headers)
            if r.status == 200, let obj = r.object as? [String: Any] {
                if let err = obj["errorDetails"] as? [String: Any], let msg = err["message"] as? String, !msg.isEmpty {
                    log("Session", "\(suffix) errorDetails: \(err)")
                }
                return obj
            }
            try await Task.sleep(nanoseconds: 750_000_000)
        }
        throw HTTPError(status: 204, url: suffix, body: "Timed out waiting for exchange")
    }

    func keepalive() async throws {
        try await HTTP.request("POST", url("/keepalive"), headers: headers, body: HTTP.jsonBody([String: String]()))
    }

    func stop() async {
        guard !sessionPath.isEmpty else { return }
        _ = try? await HTTP.request("DELETE", url(""), headers: headers)
    }
}
