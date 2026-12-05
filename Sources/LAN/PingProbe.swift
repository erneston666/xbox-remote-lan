import Foundation

enum PingProbe {
    static func measure(_ address: LANAddress) async -> Double? {
        await withCheckedContinuation { continuation in
            let process = Process()
            let output = Pipe()
            process.executableURL = URL(fileURLWithPath: "/sbin/ping")
            process.arguments = ["-n", "-c", "1", "-W", "1000", "-t", "2", address.description]
            process.environment = ["LC_ALL": "C"]
            process.standardOutput = output
            process.standardError = FileHandle.nullDevice
            process.terminationHandler = { result in
                let text = String(decoding: output.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
                continuation.resume(returning: result.terminationStatus == 0 ? milliseconds(in: text) : nil)
            }
            do {
                try process.run()
            } catch {
                continuation.resume(returning: nil)
            }
        }
    }

    static func milliseconds(in output: String) -> Double? {
        for line in output.split(whereSeparator: \.isNewline) {
            guard let start = line.range(of: "time=")?.upperBound,
                  let value = line[start...].split(whereSeparator: \.isWhitespace).first,
                  let milliseconds = Double(value), milliseconds.isFinite, milliseconds >= 0 else { continue }
            return milliseconds
        }
        return nil
    }
}
