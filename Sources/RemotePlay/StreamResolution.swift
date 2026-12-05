enum StreamResolution: String, CaseIterable, Identifiable {
    case maximum
    case p1080
    case p720

    var id: Self { self }

    var label: String {
        switch self {
        case .maximum: "Máxima · 1440p"
        case .p1080: "1080p"
        case .p720: "720p"
        }
    }

    var size: VideoSize {
        switch self {
        case .maximum: VideoSize(width: 2560, height: 1440)
        case .p1080: VideoSize(width: 1920, height: 1080)
        case .p720: VideoSize(width: 1280, height: 720)
        }
    }

    // Xbox supports a higher-bitrate profile at 720p and 1080p.
    var alias: String {
        switch self {
        case .maximum: "1440"
        case .p1080: "1080HQ"
        case .p720: "720HQ"
        }
    }

    var deviceProfile: String {
        switch self {
        case .maximum, .p1080: "tizen"
        case .p720: "android"
        }
    }
}

struct VideoSize: Equatable {
    let width: Int
    let height: Int

    var label: String { "\(width) × \(height)" }
}
