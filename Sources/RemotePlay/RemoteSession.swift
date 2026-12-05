import AppKit
import Combine
import Foundation
import WebRTC

@MainActor
final class RemoteSession: ObservableObject {
    enum State: Equatable {
        case connecting(String)
        case playing(String)
        case ended(String)
    }

    struct ConsoleDialog: Identifiable {
        let id: String
        let title: String
        let text: String
        let buttons: [String]
    }

    let console: XboxConsole
    @Published private(set) var state: State = .connecting("Abriendo sesión en Xbox…")
    @Published private(set) var video: RTCVideoTrack?
    @Published private(set) var activity = LinkActivity()
    @Published var dialog: ConsoleDialog?

    var probeAddress: String {
        if let address = route.override { return address.description }
        if case .playing(let address) = state { return address }
        return ""
    }

    private let account: XboxAccount
    private let route: LANRoute
    private var audioTrack: RTCAudioTrack?
    private var videoTrack: RTCVideoTrack?
    private var api: SessionAPI?
    private var peer: RemotePeer?
    private var sessionTask: Task<Void, Never>?
    private var keepaliveTask: Task<Void, Never>?
    private var inputTask: Task<Void, Never>?
    private var active = true
    private var hasPlayed = false

    init(console: XboxConsole, account: XboxAccount, address: LANAddress?) {
        self.console = console
        self.account = account
        route = LANRoute(override: address)
    }

    func start() {
        guard active, sessionTask == nil else { return }
        sessionTask = Task { await run() }
    }

    func stop() {
        finish("Sesión cerrada.")
    }

    func reply(to dialog: ConsoleDialog, with button: Int) {
        peer?.answer(dialog.id, button: button)
        self.dialog = nil
    }

    private func run() async {
        do {
            let access = try await account.homeAccess()
            try Task.checkCancellation()
            let device = DeviceInfo.header(osName: "windows", width: 1920, height: 1080)
            let request = SessionAPI(baseURL: access.baseURL, gsToken: access.token, deviceInfo: device)
            // Finish the start request even when the window closes so a created session can be deleted.
            let started = try await Task {
                var api = request
                _ = try await api.play(target: console.id, locale: Locale.preferredLanguages.first ?? "en-US", osName: "windows")
                return api
            }.value
            if !active {
                await started.stop()
                return
            }
            api = started
            try await started.waitForProvisioned(maxPolls: 60, transferToken: account.transferToken)
            try Task.checkCancellation()
            connectionEvent("Xbox session provisioned")
            startKeepalive(started)

            let config = try await started.configuration()
            try Task.checkCancellation()
            let details = config["serverDetails"] as? [String: Any] ?? [:]
            state = .connecting("Buscando una ruta directa por LAN…")
            let peer = try RemotePeer()
            self.peer = peer
            attachHandlers(to: peer)
            let offer = try await peer.offer()
            try Task.checkCancellation()
            let answer = try await started.exchangeSDP(offer: offer)
            try Task.checkCancellation()
            try await peer.applyAnswer(route.filteredAnswer(answer))
            let local = try await peer.localCandidates()
            try Task.checkCancellation()
            let remote = try await started.exchangeICE(local)
            let candidates = route.candidates(from: remote, details: details)
            connectionEvent("ICE exchange: \(local.count - 1) local, \(remote.count) remote, \(candidates.count) direct candidates")
            for candidate in candidates {
                try Task.checkCancellation()
                await peer.add(candidate)
            }
            try Task.checkCancellation()
            try await monitor(peer)
        } catch is CancellationError {
        } catch {
            guard active else { return }
            finish(connectionMessage(for: error))
        }
    }

    private func attachHandlers(to peer: RemotePeer) {
        peer.onVideo = { [weak self] track in
            Task { @MainActor in
                guard let self, self.active else { return }
                self.videoTrack = track
                if case .playing = self.state { self.video = track }
            }
        }
        peer.onAudio = { [weak self] track in
            track.isEnabled = false
            Task { @MainActor in
                guard let self, self.active else { return }
                self.audioTrack = track
                if case .playing = self.state { track.isEnabled = true }
            }
        }
        peer.onICEFailure = { [weak self] in
            Task { @MainActor in
                guard let self, self.active else { return }
                self.finish(self.hasPlayed
                    ? "Se interrumpió el enlace de juego con la Xbox. Puedes volver a conectar."
                    : "Xbox abrió la sesión, pero falló el enlace de juego. Comprueba la IP local y las funciones remotas.")
            }
        }
        peer.onServerClose = { [weak self] in
            Task { @MainActor in
                connectionEvent("Console sent session disconnect")
                self?.finish("La Xbox cerró la sesión de juego. Vuelve a conectar desde la lista de consolas.")
            }
        }
        peer.onDialog = { [weak self] id, title, text, buttons in
            Task { @MainActor in
                guard let self, self.active else { return }
                self.dialog = ConsoleDialog(id: id, title: title, text: text, buttons: buttons)
            }
        }
    }

    private func monitor(_ peer: RemotePeer) async throws {
        let clock = ContinuousClock()
        var lastRoute = clock.now
        var previous: LinkSample?
        while active {
            let endpoint = await peer.selectedRemote()
            try Task.checkCancellation()
            if let endpoint, route.allows(endpoint.address, type: endpoint.type) {
                lastRoute = clock.now
                hasPlayed = true
                activity = endpoint.activity(since: previous)
                previous = endpoint
                let next = State.playing(endpoint.address)
                if state != next {
                    connectionEvent("Direct WebRTC link verified")
                    state = next
                    video = videoTrack
                    audioTrack?.isEnabled = true
                    startController(peer)
                }
            } else {
                previous = nil
                if case .playing = state {
                    state = .connecting("Volviendo a comprobar la ruta LAN…")
                    activity = LinkActivity()
                    video = nil
                    audioTrack?.isEnabled = false
                }
                if clock.now - lastRoute > .seconds(hasPlayed ? 10 : 25) {
                    throw endpoint == nil ? ConnectionError.noRoute : ConnectionError.nonLocal
                }
            }
            try await Task.sleep(for: .milliseconds(500))
        }
    }

    private func startController(_ peer: RemotePeer) {
        guard inputTask == nil else { return }
        inputTask = Task { [weak self] in
            while !Task.isCancelled {
                guard let self, active else { return }
                if case .playing = state {
                    peer.send(dialog == nil && NSApplication.shared.isActive ? ControllerInput.read() : GamepadFrame())
                }
                do { try await Task.sleep(for: .milliseconds(16)) }
                catch { return }
            }
        }
    }

    private func startKeepalive(_ api: SessionAPI) {
        keepaliveTask = Task {
            while !Task.isCancelled {
                do {
                    try await api.keepalive()
                } catch {
                    if Task.isCancelled { return }
                    log("Xbox", "Falló el mantenimiento de la sesión: \(error.localizedDescription)")
                }
                do { try await Task.sleep(for: .seconds(30)) }
                catch { return }
            }
        }
    }

    private func finish(_ reason: String) {
        guard active else { return }
        active = false
        sessionTask?.cancel()
        keepaliveTask?.cancel()
        inputTask?.cancel()
        sessionTask = nil
        keepaliveTask = nil
        inputTask = nil
        audioTrack?.isEnabled = false
        audioTrack = nil
        videoTrack = nil
        video = nil
        activity = LinkActivity()
        dialog = nil
        peer?.close()
        peer = nil
        if let api { Task { await api.stop() } }
        api = nil
        connectionEvent("Session closed")
        state = .ended(reason)
    }

    private func connectionMessage(for error: Error) -> String {
        if let error = error as? URLError {
            switch error.code {
            case .notConnectedToInternet, .networkConnectionLost, .cannotFindHost, .dnsLookupFailed, .timedOut:
                return "No se pudo contactar con Xbox para abrir la sesión. Comprueba Internet y vuelve a conectar."
            default: break
            }
        }
        return error.localizedDescription
    }

    private enum ConnectionError: LocalizedError {
        case noRoute
        case nonLocal

        var errorDescription: String? {
            switch self {
            case .noRoute:
                "Xbox abrió la sesión, pero no se encontró una ruta directa. Comprueba la IP, la red local y las funciones remotas."
            case .nonLocal:
                "La conexión de Xbox no coincide con la ruta LAN solicitada. Revisa la IP y vuelve a conectar."
            }
        }
    }
}
