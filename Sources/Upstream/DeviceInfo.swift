import Foundation

/// Builds the `X-MS-Device-Info` header (from Greenlight player/src/server/index.ts `getDeviceInfo`).
enum DeviceInfo {
    // The Remote Play session uses one client profile. Resolution requests go over the control channel.
    static let remotePlayOS = "windows"

    static let remotePlayHeader: String = {
        let info: [String: Any] = [
            "appInfo": ["env": ["clientAppId": "www.xbox.com", "clientAppType": "browser",
                                "clientAppVersion": "21.1.98", "clientSdkVersion": "8.5.3",
                                "httpEnvironment": "prod", "sdkInstallId": ""]],
            "dev": [
                "hw": ["make": "Microsoft", "model": "unknown", "sdktype": "web"],
                "os": ["name": remotePlayOS, "ver": "22631.2715", "platform": "desktop"],
                "displayInfo": ["dimensions": ["widthInPixels": 1920, "heightInPixels": 1080],
                                "pixelDensity": ["dpiX": 2, "dpiY": 2]],
                "browser": ["browserName": "chrome", "browserVersion": "119.0"],
            ],
        ]
        return String(data: HTTP.jsonBody(info), encoding: .utf8)!
    }()
}
