import Testing

struct LANRouteTests {
    @Test func onlyCanonicalPrivateAddresses() {
        for address in ["10.0.0.1", "172.16.0.1", "172.31.255.255", "192.168.1.5"] {
            #expect(LANAddress(address)?.description == address)
        }
        for address in ["192.168.01.5", "192.168..5", "192.168.1.256", "127.0.0.1", "8.8.8.8",
                        "172.15.0.1", "172.32.0.1", "https://192.168.1.5", "192.168.1.5:9002", "fd12::50"] {
            #expect(LANAddress(address) == nil)
        }
    }

    @Test func automaticConnectionRejectsPublicRelayAndTCP() {
        let route = LANRoute(override: nil)
        let candidates: [[String: Any]] = [
            ["candidate": "a=candidate:1 1 udp 1 192.168.1.10 9002 typ host", "sdpMid": "1"],
            ["candidate": "a=candidate:2 1 udp 1 203.0.113.10 9002 typ host"],
            ["candidate": "a=candidate:3 1 udp 1 192.168.1.11 9002 typ relay"],
            ["candidate": "a=candidate:4 1 tcp 1 192.168.1.11 9002 typ host"],
            ["candidate": "a=candidate:5 1 udp 1 192.168.1.11 9002 typ host", "sdpMLineIndex": Int.max],
            ["candidate": "a=candidate:6 1 udp 1 192.168.1.11 0 typ host"],
        ]
        let result = route.candidates(from: candidates, details: [:])
        #expect(result.count == 1)
        #expect(result.first?.mid == "1")
        #expect(result.first?.sdp == "candidate:1 1 udp 1 192.168.1.10 9002 typ host")
    }

    @Test func manualAddressPinsBothCandidatesAndVerifiedRoute() throws {
        let ip = try #require(LANAddress("192.168.1.50"))
        let route = LANRoute(override: ip)
        let details: [String: Any] = ["ipV4Address": "203.0.113.10", "ipV4Port": "45555",
                                      "ipAddress": "192.168.1.30", "port": 0]
        let candidates = route.candidates(from: [], details: details).map(\.sdp)
        #expect(candidates.count == 2)
        #expect(candidates.contains { $0.contains("192.168.1.50 45555 typ host") })
        #expect(candidates.contains { $0.contains("192.168.1.50 9002 typ host") })
        #expect(route.allows("192.168.1.50", type: "prflx"))
        #expect(!route.allows("192.168.1.50", type: "relay"))
        #expect(!route.allows("192.168.1.51", type: "host"))
    }

    @Test func filtersCandidatesEmbeddedInSDP() throws {
        let ip = try #require(LANAddress("192.168.1.50"))
        let answer = [
            "v=0",
            "a=ice-ufrag:1234",
            "a=candidate:1 1 UDP 1 192.168.1.50 9002 typ host",
            "a=candidate:2 1 UDP 1 192.168.1.51 9002 typ host",
            "a=candidate:3 1 UDP 1 8.8.8.8 9002 typ srflx",
            "a=end-of-candidates",
            "",
        ].joined(separator: "\r\n")
        #expect(LANRoute(override: ip).filteredAnswer(answer) ==
                "v=0\r\na=ice-ufrag:1234\r\na=candidate:1 1 UDP 1 192.168.1.50 9002 typ host\r\n")
    }

    @Test func manualAddressUsesTheHostPortsAdvertisedByXbox() throws {
        let address = try #require(LANAddress("172.16.24.50"))
        let route = LANRoute(override: address)
        let candidates = route.candidates(from: [
            ["candidate": "a=candidate:1 1 UDP 100 203.0.113.12 46320 typ host"],
            ["candidate": "a=candidate:2 1 UDP 100 203.0.113.12 46321 typ relay"],
        ], details: [:]).map(\.sdp)
        #expect(candidates.count == 2)
        #expect(candidates.contains { $0.contains("172.16.24.50 46320 typ host") })
        #expect(candidates.contains { $0.contains("172.16.24.50 9002 typ host") })
    }

    @Test func networkRatesUseActualSampleIntervalsAndResetOnRouteChange() {
        let first = LinkSample(id: "one", address: "172.16.24.50", type: "host", timestamp: 1,
                               latencyMs: 4.2, bytesReceived: 10, bytesSent: 20)
        let next = LinkSample(id: "one", address: "172.16.24.50", type: "host", timestamp: 1.5,
                              latencyMs: 5, bytesReceived: 50_010, bytesSent: 270)
        let changed = LinkSample(id: "other", address: "172.16.24.50", type: "host", timestamp: 2,
                                 latencyMs: nil, bytesReceived: 55_010, bytesSent: 300)
        #expect(first.activity(since: nil).receivingBitsPerSecond == nil)
        #expect(next.activity(since: first) == LinkActivity(latencyMs: 5, receivingBitsPerSecond: 800_000,
                                                         sendingBitsPerSecond: 4_000))
        #expect(changed.activity(since: next).sendingBitsPerSecond == nil)
        #expect(PingProbe.milliseconds(in: "64 bytes from 172.16.24.50: icmp_seq=0 ttl=128 time=4.213 ms") == 4.213)
    }

    @Test func remoteSessionPathCannotAddressAnotherEndpoint() {
        #expect(SessionAPI.isHomeSessionPath("v5/sessions/home/1a23-B4"))
        for path in ["v5/sessions/cloud/1", "v5/sessions/home/../v6",
                     "v5/sessions/home/reused?filter=public", "v5/sessions/home/", "https://example.com/other"] {
            #expect(!SessionAPI.isHomeSessionPath(path))
        }
    }

    @Test func sessionDiagnosticsOnlyExposeShortProviderCodes() {
        #expect(SessionAPI.diagnosticCode("WaitingForResources") == "WaitingForResources")
        #expect(SessionAPI.diagnosticCode(1234) == "1234")
        #expect(SessionAPI.diagnosticCode("https://example.com/private") == nil)
        #expect(SessionAPI.diagnosticCode(String(repeating: "a", count: 49)) == nil)
        #expect(SessionAPI.ProvisioningError.timedOut.localizedDescription.contains("no quedó lista para transmitir"))
    }
}
