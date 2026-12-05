import Foundation
import Security

/// Generic-password storage adapted from iGreenLight.
enum Keychain {
    private static let service = "com.erneston666.XboxRemoteLAN.tokens"

    private static func query(_ account: String) -> [String: Any] {
        [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
        ]
    }

    static func setCodable<T: Encodable>(_ value: T, for account: String) throws {
        let data = try JSONEncoder().encode(value)
        let lookup = query(account)
        let attributes = [kSecValueData as String: data]
        let status = SecItemUpdate(lookup as CFDictionary, attributes as CFDictionary)
        if status == errSecItemNotFound {
            try check(SecItemAdd(lookup.merging(attributes) { _, value in value } as CFDictionary, nil))
        } else {
            try check(status)
        }
    }

    static func getCodable<T: Decodable>(_ type: T.Type, _ account: String) -> T? {
        var lookup = query(account)
        lookup[kSecReturnData as String] = true
        lookup[kSecMatchLimit as String] = kSecMatchLimitOne
        var result: CFTypeRef?
        guard SecItemCopyMatching(lookup as CFDictionary, &result) == errSecSuccess,
              let data = result as? Data else { return nil }
        return try? JSONDecoder().decode(type, from: data)
    }

    static func delete(_ account: String) throws {
        let status = SecItemDelete(query(account) as CFDictionary)
        if status != errSecItemNotFound { try check(status) }
    }

    private static func check(_ status: OSStatus) throws {
        guard status == errSecSuccess else {
            throw NSError(domain: NSOSStatusErrorDomain, code: Int(status), userInfo: [
                NSLocalizedDescriptionKey: "No se pudo guardar o actualizar la sesión en el Llavero de macOS."
            ])
        }
    }
}
