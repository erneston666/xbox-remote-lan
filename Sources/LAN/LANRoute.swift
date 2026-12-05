import Foundation

struct LANAddress: Equatable, CustomStringConvertible {
    let description: String

    init?(_ value: String) {
        let parts = value.split(separator: ".", omittingEmptySubsequences: false)
        let bytes = parts.compactMap { part -> UInt8? in
            guard let byte = UInt8(part), String(byte) == part else { return nil }
            return byte
        }
        guard parts.count == 4, bytes.count == 4 else { return nil }
        let isPrivate = bytes[0] == 10
            || (bytes[0] == 172 && (16...31).contains(bytes[1]))
            || (bytes[0] == 192 && bytes[1] == 168)
        guard isPrivate else { return nil }
        description = value
    }
}

struct LANRoute {
    let override: LANAddress?

    struct Candidate {
        let sdp: String
        let mid: String
        let index: Int32
    }

    func allows(_ address: String, type: String) -> Bool {
        guard let address = LANAddress(address), type == "host" || type == "prflx" else { return false }
        return override.map { $0 == address } ?? true
    }

    func filteredAnswer(_ answer: String) -> String {
        answer.components(separatedBy: "\n").filter { line in
            if line.trimmingCharacters(in: .whitespacesAndNewlines) == "a=end-of-candidates" { return false }
            guard line.hasPrefix("a=candidate:") else { return true }
            return isAllowedCandidate(String(line.dropFirst(2)))
        }.joined(separator: "\n")
    }

    func candidates(from response: [[String: Any]], details: [String: Any]) -> [Candidate] {
        let signaled = response.compactMap(Self.decodeCandidate)
        var candidates = signaled.filter { isAllowedCandidate($0.sdp) }
        let mid = signaled.first?.mid ?? "0"
        let index = signaled.first?.index ?? 0
        var endpoints = [Endpoint]()
        if let ip = details["ipV4Address"] as? String, let port = Self.port(details["ipV4Port"]) {
            endpoints.append(Endpoint(ip: ip, port: port))
        }
        if let ip = details["ipAddress"] as? String {
            if let port = Self.port(details["port"]) { endpoints.append(Endpoint(ip: ip, port: port)) }
            endpoints.append(Endpoint(ip: ip, port: 9002))
        }
        if let override {
            let ip = override.description
            endpoints = endpoints.map { Endpoint(ip: ip, port: $0.port) }
            endpoints += signaled.compactMap { candidate in
                guard let fields = Self.udpFields(candidate.sdp), fields[7] == "host",
                      let port = Self.port(String(fields[5])) else { return nil }
                return Endpoint(ip: ip, port: port)
            }
            endpoints.append(Endpoint(ip: ip, port: 9002))
        }

        var seen = Set<Endpoint>()
        for endpoint in endpoints where allows(endpoint.ip, type: "host") && seen.insert(endpoint).inserted {
            candidates.append(Candidate(
                sdp: "candidate:\(100 + candidates.count) 1 UDP 2130706431 \(endpoint.ip) \(endpoint.port) typ host",
                mid: mid,
                index: index
            ))
        }
        return candidates
    }

    private struct Endpoint: Hashable {
        let ip: String
        let port: Int
    }

    private static func port(_ value: Any?) -> Int? {
        guard let port = (value as? Int) ?? (value as? String).flatMap(Int.init),
              (1...65535).contains(port) else { return nil }
        return port
    }

    private static func decodeCandidate(_ item: [String: Any]) -> Candidate? {
        guard let raw = item["candidate"] as? String else { return nil }
        let sdp = raw.hasPrefix("a=") ? String(raw.dropFirst(2)) : raw
        guard sdp.hasPrefix("candidate:") else { return nil }
        let mid = (item["sdpMid"] as? String) ?? (item["sdpMid"] as? Int).map(String.init) ?? "0"
        let index = (item["sdpMLineIndex"] as? Int) ?? (item["sdpMLineIndex"] as? String).flatMap(Int.init) ?? 0
        guard index >= 0, let index = Int32(exactly: index) else { return nil }
        return Candidate(sdp: sdp, mid: mid, index: index)
    }

    private static func udpFields(_ sdp: String) -> [Substring]? {
        let fields = sdp.split(whereSeparator: \.isWhitespace)
        guard fields.count >= 8, fields[1] == "1", fields[2].lowercased() == "udp",
              fields[6] == "typ", port(String(fields[5])) != nil else { return nil }
        return fields
    }

    private func isAllowedCandidate(_ sdp: String) -> Bool {
        guard let fields = Self.udpFields(sdp) else { return false }
        return allows(String(fields[4]), type: String(fields[7]))
    }
}
