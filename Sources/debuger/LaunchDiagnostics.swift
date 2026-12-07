import Foundation

enum LaunchDiagnostics {
    private static let lock = NSLock()

    static func log(_ message: String) {
        lock.lock()
        defer { lock.unlock() }

        let formatter = ISO8601DateFormatter()
        let line = "[\(formatter.string(from: Date()))] \(message)\n"
        let logs = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Logs/debuger", isDirectory: true)
        let file = logs.appendingPathComponent("launch.log")
        do {
            try FileManager.default.createDirectory(at: logs, withIntermediateDirectories: true)
            if FileManager.default.fileExists(atPath: file.path) {
                let handle = try FileHandle(forWritingTo: file)
                try handle.seekToEnd()
                try handle.write(contentsOf: Data(line.utf8))
                try handle.close()
            } else {
                try Data(line.utf8).write(to: file, options: .atomic)
            }
        } catch {
            // 诊断日志失败不应影响应用启动。
        }
    }
}
