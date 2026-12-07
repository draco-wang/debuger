import AppKit
import Combine
import Darwin
import Foundation

enum ServiceRunState: Equatable {
    case stopped
    case installing
    case starting
    case running
    case failed

    var title: String {
        switch self {
        case .stopped: return "已停止"
        case .installing: return "安装依赖中"
        case .starting: return "启动中"
        case .running: return "运行中"
        case .failed: return "启动失败"
        }
    }

    var color: NSColor {
        switch self {
        case .running: return .systemGreen
        case .installing, .starting: return .systemOrange
        case .failed: return .systemRed
        case .stopped: return .secondaryLabelColor
        }
    }
}

@MainActor
final class ServiceRuntime: ObservableObject, Identifiable {
    let id: String
    let projectID: String
    let baseDirectory: URL
    @Published private(set) var definition: ServiceDefinition
    @Published private(set) var state: ServiceRunState = .stopped
    @Published private(set) var pid: Int32?
    @Published private(set) var log = ""

    private var process: Process?
    private var stopping = false
    private var dependenciesEnsured = false

    init(definition: ServiceDefinition, projectID: String, baseDirectory: URL) {
        self.definition = definition
        self.projectID = projectID
        self.baseDirectory = baseDirectory
        self.id = "\(projectID)::\(definition.id)"
    }

    var title: String {
        definition.title.isEmpty ? definition.id : definition.title
    }

    var statusText: String {
        state == .running && pid != nil ? "\(state.title) · PID \(pid!)" : state.title
    }

    var commandLine: String {
        "\(definition.effectiveCommand) \(definition.effectiveArguments)".trimmingCharacters(in: .whitespaces)
    }

    var workingDirectory: URL {
        definition.resolvedWorkingDirectory(baseDirectory: baseDirectory)
    }

    func update(definition: ServiceDefinition) {
        self.definition = definition
        dependenciesEnsured = false
    }

    func start() async {
        guard process == nil, state != .installing, state != .starting else { return }
        stopping = false
        state = .starting
        appendSystem("正在启动：\(commandLine)")

        guard !definition.effectiveCommand.isEmpty else {
            state = .failed
            appendSystem("未配置启动命令。")
            return
        }

        let directory = workingDirectory
        guard FileManager.default.fileExists(atPath: directory.path) else {
            state = .failed
            appendSystem("工作目录不存在：\(directory.path)")
            return
        }

        await cleanupPorts()
        guard await ensureDependencies(in: directory) else {
            state = .failed
            return
        }

        let shellCommand = "cd \(Self.shellQuote(directory.path)) && exec "
            + Self.shellQuote(definition.effectiveCommand)
            + " \(definition.effectiveArguments)"
        let process = Process()
        let stdout = Pipe()
        let stderr = Pipe()

        process.executableURL = URL(fileURLWithPath: "/bin/zsh")
        process.arguments = ["-lc", shellCommand]
        process.currentDirectoryURL = directory
        process.standardOutput = stdout
        process.standardError = stderr

        var environment = ProcessInfo.processInfo.environment
        definition.frameworkEnvironment.forEach { environment[$0.key] = $0.value }
        environment["NO_COLOR"] = "1"
        environment["FORCE_COLOR"] = "0"
        process.environment = environment

        stdout.fileHandleForReading.readabilityHandler = { [weak self] handle in
            let data = handle.availableData
            guard !data.isEmpty, let text = String(data: data, encoding: .utf8) else { return }
            Task { @MainActor in self?.appendOutput(text) }
        }
        stderr.fileHandleForReading.readabilityHandler = { [weak self] handle in
            let data = handle.availableData
            guard !data.isEmpty, let text = String(data: data, encoding: .utf8) else { return }
            Task { @MainActor in self?.appendOutput(text) }
        }
        process.terminationHandler = { [weak self] finished in
            Task { @MainActor in
                self?.handleTermination(exitCode: finished.terminationStatus)
            }
        }

        do {
            try process.run()
            Darwin.setpgid(process.processIdentifier, process.processIdentifier)
            self.process = process
            pid = process.processIdentifier
            state = .running
            appendSystem("进程已启动 PID=\(process.processIdentifier)")
        } catch {
            state = .failed
            appendSystem("启动失败：\(error.localizedDescription)")
        }
    }

    func stop() async {
        guard let process else {
            state = .stopped
            pid = nil
            return
        }

        stopping = true
        appendSystem("正在停止 PID=\(process.processIdentifier)…")
        let processID = process.processIdentifier
        if Darwin.kill(-processID, SIGTERM) != 0 {
            process.terminate()
        }

        let deadline = Date().addingTimeInterval(3)
        while process.isRunning && Date() < deadline {
            try? await Task.sleep(for: .milliseconds(100))
        }
        if process.isRunning {
            Darwin.kill(-processID, SIGKILL)
            process.terminate()
        }

        cleanupPipes()
        self.process = nil
        pid = nil
        state = .stopped
        appendSystem("进程已停止")
    }

    func restart() async {
        await stop()
        await start()
    }

    func clearLog() {
        log = ""
    }

    func openPage() {
        guard let raw = definition.url,
              let url = URL(string: raw),
              !raw.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return }
        NSWorkspace.shared.open(url)
    }

    private func handleTermination(exitCode: Int32) {
        cleanupPipes()
        process = nil
        pid = nil
        if stopping {
            state = .stopped
        } else if exitCode == 0 {
            state = .stopped
            appendSystem("进程已退出。")
        } else {
            state = .failed
            appendSystem("进程退出，代码 \(exitCode)。")
        }
        stopping = false
    }

    private func cleanupPipes() {
        (process?.standardOutput as? Pipe)?.fileHandleForReading.readabilityHandler = nil
        (process?.standardError as? Pipe)?.fileHandleForReading.readabilityHandler = nil
    }

    private func appendOutput(_ text: String) {
        log += text
        trimLogIfNeeded()
    }

    private func appendSystem(_ message: String) {
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm:ss"
        log += "[\(formatter.string(from: Date()))] \(message)\n"
        trimLogIfNeeded()
    }

    private func trimLogIfNeeded() {
        if log.utf8.count > 300_000 {
            log = String(log.suffix(220_000))
        }
    }

    private func ensureDependencies(in directory: URL) async -> Bool {
        if dependenciesEnsured || !definition.autoInstall {
            return true
        }

        let packageJSON = directory.appendingPathComponent("package.json")
        guard FileManager.default.fileExists(atPath: packageJSON.path) else {
            dependenciesEnsured = true
            return true
        }

        let modules = directory.appendingPathComponent("node_modules")
        if FileManager.default.fileExists(atPath: modules.path) {
            dependenciesEnsured = true
            return true
        }

        let command = definition.installCommand.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
            ? inferredInstallCommand(in: directory)
            : definition.installCommand
        guard !command.isEmpty else {
            appendSystem("缺少 node_modules，且未配置安装命令。")
            return false
        }

        state = .installing
        appendSystem("正在安装依赖：\(command)")
        let exitCode = await runOneOff(command: command, in: directory)
        guard exitCode == 0 else {
            appendSystem("依赖安装失败，退出代码 \(exitCode)。")
            return false
        }
        dependenciesEnsured = true
        state = .starting
        appendSystem("依赖安装完成。")
        return true
    }

    private func inferredInstallCommand(in directory: URL) -> String {
        let manager: String
        if FileManager.default.fileExists(atPath: directory.appendingPathComponent("pnpm-lock.yaml").path) {
            manager = "pnpm"
        } else if FileManager.default.fileExists(atPath: directory.appendingPathComponent("yarn.lock").path) {
            manager = "yarn"
        } else if FileManager.default.fileExists(atPath: directory.appendingPathComponent("bun.lockb").path) {
            manager = "bun"
        } else {
            manager = "npm"
        }
        return "\(manager) install"
    }

    private func runOneOff(command: String, in directory: URL) async -> Int32 {
        await withCheckedContinuation { continuation in
            let process = Process()
            let pipe = Pipe()
            process.executableURL = URL(fileURLWithPath: "/bin/zsh")
            process.arguments = ["-lc", command]
            process.currentDirectoryURL = directory
            process.standardOutput = pipe
            process.standardError = pipe
            pipe.fileHandleForReading.readabilityHandler = { [weak self] handle in
                let data = handle.availableData
                guard !data.isEmpty, let text = String(data: data, encoding: .utf8) else { return }
                Task { @MainActor in self?.appendOutput(text) }
            }
            process.terminationHandler = { finished in
                pipe.fileHandleForReading.readabilityHandler = nil
                continuation.resume(returning: finished.terminationStatus)
            }
            do {
                try process.run()
            } catch {
                pipe.fileHandleForReading.readabilityHandler = nil
                continuation.resume(returning: 1)
            }
        }
    }

    private func cleanupPorts() async {
        let currentPID = pid
        for port in definition.ports where port > 0 {
            let pids = listeningPIDs(port: port)
            for candidate in pids where candidate > 0 && candidate != currentPID {
                appendSystem("清理端口 \(port) 上的进程 \(candidate)")
                Darwin.kill(candidate, SIGTERM)
            }
        }
    }

    private func listeningPIDs(port: Int) -> [Int32] {
        let process = Process()
        let pipe = Pipe()
        process.executableURL = URL(fileURLWithPath: "/usr/sbin/lsof")
        process.arguments = ["-nP", "-tiTCP:\(port)", "-sTCP:LISTEN"]
        process.standardOutput = pipe
        process.standardError = FileHandle.nullDevice
        do {
            try process.run()
            process.waitUntilExit()
            let data = pipe.fileHandleForReading.readDataToEndOfFile()
            return String(data: data, encoding: .utf8)?
                .split(whereSeparator: \.isNewline)
                .compactMap { Int32($0.trimmingCharacters(in: .whitespaces)) } ?? []
        } catch {
            return []
        }
    }

    private static func shellQuote(_ value: String) -> String {
        "'" + value.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }
}
