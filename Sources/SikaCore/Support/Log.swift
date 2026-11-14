import Foundation

/// Tiny logger: stdout + ~/Library/Logs/sika/sika.log (rotated at 2 MB).
/// Off while running under the test runner, so fake songs never reach the real log.
public enum Log {
    public static let fileURL: URL = {
        let dir = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Logs/sika", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir.appendingPathComponent("sika.log")
    }()

    private static let queue = DispatchQueue(label: "sika.log")
    private static let stamp: DateFormatter = {
        let f = DateFormatter()
        f.dateFormat = "yyyy-MM-dd HH:mm:ss.SSS"
        return f
    }()

    public static var echoToStdout = true
    /// `false` drops every line. Defaults to off under `swift test` (Swift Testing has no
    /// module initializer to switch it off, unlike the C# tests).
    public static var enabled = !isRunningTests

    static var isRunningTests: Bool {
        let env = ProcessInfo.processInfo.environment
        if env["SIKA_LOG_IN_TESTS"] == "1" { return false }
        if env["XCTestConfigurationFilePath"] != nil || env["XCTestBundlePath"] != nil { return true }
        let name = ProcessInfo.processInfo.processName
        return name == "xctest" || name.hasPrefix("swiftpm-testing-helper")
            || Bundle.main.bundlePath.hasSuffix(".xctest")
    }

    public static func info(_ message: String) {
        guard enabled else { return }
        let line = "[\(stamp.string(from: Date()))] \(message)\n"
        queue.async {
            if echoToStdout { FileHandle.standardOutput.write(Data(line.utf8)) }
            rotateIfNeeded()
            if let h = try? FileHandle(forWritingTo: fileURL) {
                h.seekToEndOfFile(); h.write(Data(line.utf8)); try? h.close()
            } else {
                try? Data(line.utf8).write(to: fileURL)
            }
        }
    }

    private static func rotateIfNeeded() {
        let size = (try? FileManager.default.attributesOfItem(atPath: fileURL.path)[.size] as? Int) ?? 0
        guard size > 2_000_000 else { return }
        let old = fileURL.deletingPathExtension().appendingPathExtension("1.log")
        try? FileManager.default.removeItem(at: old)
        try? FileManager.default.moveItem(at: fileURL, to: old)
    }
}
