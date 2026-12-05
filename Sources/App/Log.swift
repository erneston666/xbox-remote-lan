import os

func log(_ category: String, _ message: String) {
    Logger(subsystem: "com.erneston666.XboxRemoteLAN", category: category)
        .debug("\(message, privacy: .private)")
}
