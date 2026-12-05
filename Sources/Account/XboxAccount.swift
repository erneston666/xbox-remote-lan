import Foundation

@MainActor
final class XboxAccount {
    private static let key = "microsoft.oauth"
    private var userToken: MicrosoftAuth.UserToken?
    private var homeToken: XboxAuth.StreamToken?
    private var profileToken: XboxAuth.XSTSToken?

    var isLinked: Bool { userToken != nil }

    func restore() async throws {
        let key = Self.key
        // macOS may ask the user to approve access after the app is rebuilt.
        let token = await Task.detached(priority: .userInitiated) {
            Keychain.getCodable(MicrosoftAuth.UserToken.self, key)
        }.value
        try Task.checkCancellation()
        userToken = token
    }

    func beginSignIn() async throws -> MicrosoftAuth.DeviceCode {
        try await MicrosoftAuth.startDeviceCode()
    }

    func link(_ code: MicrosoftAuth.DeviceCode) async throws {
        let token = try await MicrosoftAuth.pollDeviceCode(code)
        try Task.checkCancellation()
        try save(token)
    }

    func unlink() throws {
        try Keychain.delete(Self.key)
        userToken = nil
        homeToken = nil
        profileToken = nil
    }

    func homeAccess() async throws -> (baseURL: String, token: String) {
        let home: XboxAuth.StreamToken
        if let cached = homeToken, cached.isFresh {
            home = cached
        } else {
            let user = try await XboxAuth.userAuthenticate(msaAccessToken: freshUser().access_token)
            let gssv = try await XboxAuth.xstsAuthorize(userToken: user.Token, relyingParty: "http://gssv.xboxlive.com/")
            home = try await XboxAuth.streamToken(gssvToken: gssv.Token, offering: "xhome")
            try Task.checkCancellation()
            homeToken = home
        }

        guard let baseURL = home.defaultRegion?.baseUri,
              let url = URL(string: baseURL), url.scheme == "https",
              let host = url.host, host.hasSuffix(".xboxlive.com"),
              url.user == nil, url.password == nil, url.port == nil,
              url.query == nil, url.fragment == nil, url.path.isEmpty || url.path == "/" else {
            throw URLError(.cannotParseResponse)
        }
        return ("https://" + host, home.gsToken)
    }

    func consoles() async throws -> [XboxConsole] {
        let access = try await homeAccess()
        let consoles = try await ConsoleAPI.homeServers(baseURL: access.baseURL, gsToken: access.token)
        if !consoles.isEmpty { return consoles }

        let profile: XboxAuth.XSTSToken
        if let cached = profileToken, cached.isFresh {
            profile = cached
        } else {
            let user = try await XboxAuth.userAuthenticate(msaAccessToken: freshUser().access_token)
            profile = try await XboxAuth.xstsAuthorize(userToken: user.Token, relyingParty: "http://xboxlive.com")
            try Task.checkCancellation()
            profileToken = profile
        }
        return try await ConsoleAPI.smartglass(web: profile)
    }

    func transferToken() async throws -> String {
        let token = try await freshUser()
        return try await MicrosoftAuth.transferToken(refreshToken: token.refresh_token)
    }

    private func freshUser() async throws -> MicrosoftAuth.UserToken {
        guard let current = userToken else { throw AccountError.signInRequired }
        guard !current.isFresh else { return current }
        do {
            let token = try await MicrosoftAuth.refresh(current)
            try Task.checkCancellation()
            try save(token)
            return token
        } catch let error as MicrosoftAuth.OAuthError where error.error == "invalid_grant" {
            try Task.checkCancellation()
            try unlink()
            throw AccountError.signInRequired
        }
    }

    private func save(_ token: MicrosoftAuth.UserToken) throws {
        try Keychain.setCodable(token, for: Self.key)
        userToken = token
    }

    enum AccountError: LocalizedError {
        case signInRequired

        var errorDescription: String? { "Vuelve a iniciar sesión con tu cuenta de Xbox." }
    }
}
