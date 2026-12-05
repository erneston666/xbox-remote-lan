import os

func log(_ category: String, _ message: String) {
    Logger(subsystem: "com.erneston666.XboxRemoteLAN", category: category)
        .debug("\(message, privacy: .private)")
}

/// Connection stages with no account identifiers, IPs or raw protocol data.
func connectionEvent(_ event: String) {
    Logger(subsystem: "com.erneston666.XboxRemoteLAN", category: "Connection")
        .notice("\(event, privacy: .public)")
}
