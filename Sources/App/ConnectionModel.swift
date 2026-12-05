import AppKit
import Combine
import Foundation

@MainActor
final class ConnectionModel: ObservableObject {
    @Published private(set) var linked = false
    @Published private(set) var consoles: [XboxConsole] = []
    @Published var selection: String? {
        didSet {
            guard oldValue != selection else { return }
            defaults.set(selection, forKey: "lastConsole")
            address = selection.flatMap { addresses[$0] } ?? ""
        }
    }
    @Published var address = ""
    @Published var resolution = StreamResolution.maximum
    @Published private(set) var working = false
    @Published private(set) var signInCode: MicrosoftAuth.DeviceCode?
    @Published private(set) var status: String?
    @Published private(set) var session: RemoteSession?

    private let account: XboxAccount
    private let defaults: UserDefaults
    private var work: Task<Void, Never>?
    private var addresses: [String: String]
    private var restored = false

    init(defaults: UserDefaults = .standard) {
        self.defaults = defaults
        account = XboxAccount()
        addresses = defaults.dictionary(forKey: "manualAddresses") as? [String: String] ?? [:]
    }

    var selectedConsole: XboxConsole? { consoles.first { $0.id == selection } }

    func restore() {
        guard !restored else { return }
        restored = true
        begin {
            try await self.account.restore()
            self.linked = self.account.isLinked
            if self.linked {
                self.restoreConsoles()
                try await self.loadConsoles()
            }
        }
    }

    func signIn() {
        begin {
            let code = try await self.account.beginSignIn()
            try Task.checkCancellation()
            self.signInCode = code
            try await self.account.link(code)
            self.linked = true
            self.signInCode = nil
            try await self.loadConsoles()
        }
    }

    func refresh() {
        begin { try await self.loadConsoles() }
    }

    func cancelSignIn() {
        work?.cancel()
    }

    func signOut() {
        guard !working else { return }
        do {
            try account.unlink()
            clearLinkedConsoles()
            linked = false
            status = nil
        } catch {
            status = error.localizedDescription
        }
    }

    func connect() {
        connect(runSpeedTest: false)
    }

    func runSpeedTest() {
        connect(runSpeedTest: true)
    }

    private func connect(runSpeedTest: Bool) {
        guard let console = selectedConsole, session == nil, !working else { return }
        let value = address.trimmingCharacters(in: .whitespacesAndNewlines)
        let manual = LANAddress(value)
        guard value.isEmpty || manual != nil else {
            status = "Escribe una dirección IPv4 privada, por ejemplo 192.168.1.50."
            return
        }
        status = nil
        addresses[console.id] = manual?.description
        defaults.set(addresses, forKey: "manualAddresses")
        let session = RemoteSession(console: console, account: account, address: manual, resolution: resolution)
        resolution = .maximum
        if runSpeedTest { session.startSpeedTest() }
        self.session = session
        session.start()
    }

    func returnToConsoles() {
        session?.stop()
        session = nil
        if !account.isLinked {
            linked = false
            clearLinkedConsoles()
        }
    }

    private func begin(_ operation: @escaping @MainActor () async throws -> Void) {
        guard work == nil else { return }
        working = true
        status = nil
        work = Task {
            defer {
                working = false
                signInCode = nil
                work = nil
            }
            do {
                try await operation()
            } catch {
                guard !Task.isCancelled else { return }
                linked = account.isLinked
                if !linked { clearLinkedConsoles() }
                if let error = error as? URLError,
                   [.notConnectedToInternet, .networkConnectionLost, .cannotFindHost, .dnsLookupFailed, .timedOut].contains(error.code) {
                    status = "No se pudo contactar con Xbox. Comprueba la conexión a Internet y vuelve a intentarlo."
                } else {
                    status = error.localizedDescription
                }
            }
        }
    }

    private func loadConsoles() async throws {
        let updated = try await account.consoles()
        try Task.checkCancellation()
        consoles = updated
        defaults.set(try JSONEncoder().encode(updated), forKey: "linkedConsoles")
        if !updated.contains(where: { $0.id == selection }) {
            selection = updated.first?.id
        }
    }

    private func restoreConsoles() {
        consoles = defaults.data(forKey: "linkedConsoles").flatMap {
            try? JSONDecoder().decode([XboxConsole].self, from: $0)
        } ?? []
        let previous = defaults.string(forKey: "lastConsole")
        selection = consoles.first(where: { $0.id == previous })?.id ?? consoles.first?.id
    }

    private func clearLinkedConsoles() {
        consoles = []
        selection = nil
        addresses = [:]
        defaults.removeObject(forKey: "linkedConsoles")
        defaults.removeObject(forKey: "manualAddresses")
    }
}
