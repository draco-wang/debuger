import AppKit
import Combine
import Foundation
import UniformTypeIdentifiers

@MainActor
final class AppModel: ObservableObject {
    @Published private(set) var projects: [ProjectDefinition] = []
    @Published private(set) var runtimes: [ServiceRuntime] = []
    @Published private(set) var projectRunningCounts: [String: Int] = [:]
    @Published var selectedRuntimeID: String?
    @Published var systemLog = ""
    @Published var autoScroll = true
    @Published var autoStartOnOpen = false
    @Published var killOnExit = true

    let configurationURL: URL
    let configurationDirectory: URL

    private let homeDirectory: URL
    private var runtimeCache: [String: ServiceRuntime] = [:]
    private var runtimeStateObservations: [String: AnyCancellable] = [:]
    private var legacyMigrationComplete = false

    init() {
        let fileManager = FileManager.default
        let supportDirectory = fileManager.urls(
            for: .applicationSupportDirectory,
            in: .userDomainMask
        ).first ?? fileManager.homeDirectoryForCurrentUser

        configurationDirectory = supportDirectory
            .appendingPathComponent("debuger", isDirectory: true)
        configurationURL = configurationDirectory.appendingPathComponent("config.json")
        homeDirectory = fileManager.homeDirectoryForCurrentUser
        Self.migrateApplicationSupportConfiguration(
            to: configurationURL,
            from: supportDirectory.appendingPathComponent("LaunchDeck", isDirectory: true)
        )

        var startupError: Error?
        let configuration: LaunchConfiguration
        do {
            configuration = try Self.loadOrCreateConfiguration(at: configurationURL)
        } catch {
            startupError = error
            configuration = LaunchConfiguration()
        }

        autoScroll = configuration.settings.autoScroll
        autoStartOnOpen = configuration.settings.autoStartOnOpen
        killOnExit = configuration.settings.killOnExit
        legacyMigrationComplete = configuration.legacyMigrationComplete
        projects = normalizeProjects(
            configuration.projects,
            relativeTo: configurationDirectory
        )
        activateProjects()

        if let startupError {
            appendSystem("读取配置文件失败：\(startupError.localizedDescription)")
        } else {
            appendSystem("配置文件：\(configurationURL.path)")
            saveConfiguration()
        }

        if autoStartOnOpen {
            Task {
                await Task.yield()
                startAll()
            }
        }
    }

    var selectedRuntime: ServiceRuntime? {
        runtimes.first { $0.id == selectedRuntimeID }
    }

    var runningCount: Int {
        runtimeCache.values.filter {
            $0.state == .running || $0.state == .installing || $0.state == .starting
        }.count
    }

    var totalRuntimeCount: Int {
        runtimes.count
    }

    func runtimes(for projectID: String) -> [ServiceRuntime] {
        runtimes.filter { $0.projectID == projectID }
    }

    func runningCount(for projectID: String) -> Int {
        projectRunningCounts[projectID] ?? 0
    }

    func isProjectRunning(_ projectID: String) -> Bool {
        runningCount(for: projectID) > 0
    }

    func setAutoScroll(_ value: Bool) {
        autoScroll = value
        saveConfiguration()
    }

    func setAutoStartOnOpen(_ value: Bool) {
        autoStartOnOpen = value
        saveConfiguration()
    }

    func setKillOnExit(_ value: Bool) {
        killOnExit = value
        saveConfiguration()
    }

    func replaceProjects(_ newProjects: [ProjectDefinition]) -> Bool {
        let normalized = normalizeProjects(newProjects, relativeTo: homeDirectory)

        if runningCount > 0 {
            let alert = NSAlert()
            alert.messageText = "保存项目配置"
            alert.informativeText = "当前有 \(runningCount) 个进程正在运行。保存配置会先停止全部进程。"
            alert.addButton(withTitle: "保存并停止")
            alert.addButton(withTitle: "取消")
            guard alert.runModal() == .alertFirstButtonReturn else {
                return false
            }
            Task {
                await stopAll()
                applyProjects(normalized)
            }
        } else {
            applyProjects(normalized)
        }
        return true
    }

    func startAll() {
        Task {
            for runtime in runtimes where runtime.definition.autoStart {
                await runtime.start()
            }
        }
    }

    func toggleProject(_ projectID: String) {
        if isProjectRunning(projectID) {
            Task {
                await stopProject(projectID)
            }
        } else {
            startProject(projectID)
        }
    }

    func startProject(_ projectID: String) {
        Task {
            for runtime in runtimes(for: projectID) {
                await runtime.start()
            }
        }
    }

    func stopProject(_ projectID: String) async {
        for runtime in runtimes(for: projectID) {
            await runtime.stop()
        }
    }

    func stopAll() async {
        for runtime in runtimeCache.values {
            await runtime.stop()
        }
    }

    func saveConfiguration() {
        do {
            try Self.writeConfiguration(currentConfiguration, to: configurationURL)
        } catch {
            appendSystem("保存配置文件失败：\(error.localizedDescription)")
        }
    }

    func importConfigurationPanel() {
        let panel = NSOpenPanel()
        panel.title = "导入 debuger 配置"
        panel.message = "选择一份 JSON 配置文件"
        panel.canChooseDirectories = false
        panel.canChooseFiles = true
        panel.allowsMultipleSelection = false
        panel.allowedContentTypes = [.json]
        guard panel.runModal() == .OK, let url = panel.url else { return }

        do {
            let data = try Data(contentsOf: url)
            var configuration = try Self.decodeConfiguration(
                data,
                relativeTo: url.deletingLastPathComponent()
            )
            configuration.projects = normalizeProjects(
                configuration.projects,
                relativeTo: url.deletingLastPathComponent()
            )

            if runningCount > 0 {
                let alert = NSAlert()
                alert.messageText = "导入配置"
                alert.informativeText = "导入配置会先停止当前 \(runningCount) 个运行中的进程。"
                alert.addButton(withTitle: "导入并停止")
                alert.addButton(withTitle: "取消")
                guard alert.runModal() == .alertFirstButtonReturn else { return }
                Task {
                    await stopAll()
                    applyConfiguration(configuration, source: url)
                }
            } else {
                applyConfiguration(configuration, source: url)
            }
        } catch {
            let alert = NSAlert(error: error)
            alert.messageText = "无法导入配置"
            alert.runModal()
        }
    }

    func exportConfigurationPanel() {
        let panel = NSSavePanel()
        panel.title = "导出 debuger 配置"
        panel.nameFieldStringValue = "debuger-config.json"
        panel.allowedContentTypes = [.json]
        guard panel.runModal() == .OK, let url = panel.url else { return }

        do {
            try Self.writeConfiguration(currentConfiguration, to: url)
            appendSystem("配置已导出：\(url.path)")
        } catch {
            let alert = NSAlert(error: error)
            alert.messageText = "无法导出配置"
            alert.runModal()
        }
    }

    func revealConfigurationFile() {
        saveConfiguration()
        NSWorkspace.shared.activateFileViewerSelecting([configurationURL])
    }

    func appendSystem(_ message: String) {
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm:ss"
        let line = "[\(formatter.string(from: Date()))] \(message)\n"
        systemLog += line
        if systemLog.utf8.count > 300_000 {
            systemLog = String(systemLog.suffix(220_000))
        }
    }

    private var currentConfiguration: LaunchConfiguration {
        LaunchConfiguration(
            format: "debuger",
            version: 6,
            settings: AppSettings(
                autoScroll: autoScroll,
                autoStartOnOpen: autoStartOnOpen,
                killOnExit: killOnExit
            ),
            projects: projects,
            legacyMigrationComplete: legacyMigrationComplete
        )
    }

    private func applyProjects(_ newProjects: [ProjectDefinition]) {
        projects = newProjects
        activateProjects()
        saveConfiguration()
        appendSystem("项目与进程配置已保存。")
    }

    private func applyConfiguration(_ configuration: LaunchConfiguration, source: URL) {
        autoScroll = configuration.settings.autoScroll
        autoStartOnOpen = configuration.settings.autoStartOnOpen
        killOnExit = configuration.settings.killOnExit
        legacyMigrationComplete = true
        projects = configuration.projects
        activateProjects()
        saveConfiguration()
        appendSystem("已导入配置：\(source.path)")
        if autoStartOnOpen {
            startAll()
        }
    }

    private func activateProjects() {
        var active: [ServiceRuntime] = []
        var activeKeys = Set<String>()

        for project in projects {
            for definition in project.services {
                let key = "\(project.id)::\(project.root)::\(definition.id)"
                activeKeys.insert(key)
                let runtime: ServiceRuntime
                if let existing = runtimeCache[key] {
                    existing.update(definition: definition)
                    runtime = existing
                } else {
                    runtime = ServiceRuntime(
                        definition: definition,
                        projectID: project.id,
                        baseDirectory: project.rootURL
                    )
                    runtimeCache[key] = runtime
                }
                if runtimeStateObservations[key] == nil {
                    runtimeStateObservations[key] = runtime.$state
                        .receive(on: RunLoop.main)
                        .sink { [weak self] _ in
                            self?.refreshProjectRunningCounts()
                        }
                }
                active.append(runtime)
            }
        }

        runtimeCache = runtimeCache.filter { activeKeys.contains($0.key) }
        runtimeStateObservations = runtimeStateObservations.filter {
            activeKeys.contains($0.key)
        }
        runtimes = active
        refreshProjectRunningCounts()
        if !active.contains(where: { $0.id == selectedRuntimeID }) {
            selectedRuntimeID = active.first?.id
        }
    }

    private func refreshProjectRunningCounts() {
        var counts: [String: Int] = [:]
        for runtime in runtimes {
            if runtime.state == .running
                || runtime.state == .installing
                || runtime.state == .starting {
                counts[runtime.projectID, default: 0] += 1
            }
        }
        projectRunningCounts = counts
    }

    private func normalizeProjects(
        _ values: [ProjectDefinition],
        relativeTo baseDirectory: URL
    ) -> [ProjectDefinition] {
        var result = values
        var usedProjectIDs = Set<String>()

        for projectIndex in result.indices {
            var project = result[projectIndex]
            project.name = project.name.trimmingCharacters(in: .whitespacesAndNewlines)
            var projectID = project.id.trimmingCharacters(in: .whitespacesAndNewlines)
            if projectID.isEmpty {
                projectID = slug(project.name)
            }
            if projectID.isEmpty {
                projectID = "project-\(projectIndex + 1)"
            }
            let projectBase = projectID
            var suffix = 2
            while usedProjectIDs.contains(projectID) {
                projectID = "\(projectBase)-\(suffix)"
                suffix += 1
            }
            project.id = projectID
            usedProjectIDs.insert(projectID)

            let rawRoot = project.root.trimmingCharacters(in: .whitespacesAndNewlines)
            if rawRoot.isEmpty {
                project.root = baseDirectory.standardizedFileURL.path
            } else if rawRoot.hasPrefix("/") {
                project.root = URL(fileURLWithPath: rawRoot).standardizedFileURL.path
            } else {
                project.root = baseDirectory
                    .appendingPathComponent(rawRoot, isDirectory: true)
                    .standardizedFileURL.path
            }

            var services = normalizeServiceIDs(project.services)
            for serviceIndex in services.indices {
                let value = services[serviceIndex].workingDirectory
                    .trimmingCharacters(in: .whitespacesAndNewlines)
                if value.isEmpty {
                    services[serviceIndex].workingDirectory = project.root
                } else if value.hasPrefix("/") {
                    services[serviceIndex].workingDirectory = URL(fileURLWithPath: value)
                        .standardizedFileURL.path
                } else {
                    services[serviceIndex].workingDirectory = project.rootURL
                        .appendingPathComponent(value, isDirectory: true)
                        .standardizedFileURL.path
                }
            }
            project.services = services
            result[projectIndex] = project
        }
        return result
    }

    private func normalizeServiceIDs(_ values: [ServiceDefinition]) -> [ServiceDefinition] {
        var result = values
        var used = Set<String>()
        for index in result.indices {
            var id = result[index].id.trimmingCharacters(in: .whitespacesAndNewlines)
            if id.isEmpty {
                id = slug(result[index].title)
            }
            if id.isEmpty {
                id = "process-\(index + 1)"
            }
            let base = id
            var suffix = 2
            while used.contains(id) {
                id = "\(base)-\(suffix)"
                suffix += 1
            }
            result[index].id = id
            used.insert(id)
        }
        return result
    }

    private func slug(_ value: String) -> String {
        value.lowercased()
            .replacingOccurrences(of: "[^a-z0-9]+", with: "-", options: .regularExpression)
            .trimmingCharacters(in: CharacterSet(charactersIn: "-"))
    }

    private static func loadOrCreateConfiguration(at url: URL) throws -> LaunchConfiguration {
        if FileManager.default.fileExists(atPath: url.path) {
            let data = try Data(contentsOf: url)
            var configuration = try decodeConfiguration(
                data,
                relativeTo: url.deletingLastPathComponent()
            )
            if configuration.projects.isEmpty && !configuration.legacyMigrationComplete {
                configuration = migrateLegacyConfiguration() ?? configuration
                configuration.legacyMigrationComplete = true
                try writeConfiguration(configuration, to: url)
            }
            return configuration
        }

        var configuration = migrateLegacyConfiguration() ?? LaunchConfiguration()
        configuration.legacyMigrationComplete = true
        try writeConfiguration(configuration, to: url)
        return configuration
    }

    private static func migrateLegacyConfiguration() -> LaunchConfiguration? {
        let legacyDirectory = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent(".config/LaunchDeck", isDirectory: true)
        guard let files = try? FileManager.default.contentsOfDirectory(
            at: legacyDirectory,
            includingPropertiesForKeys: nil
        ) else {
            return nil
        }

        let projectFiles = files
            .filter {
                $0.pathExtension.lowercased() == "json"
                    && $0.lastPathComponent != "appsettings.json"
            }
            .sorted { $0.lastPathComponent < $1.lastPathComponent }

        var projects: [ProjectDefinition] = []
        let decoder = JSONDecoder()
        for file in projectFiles {
            guard let data = try? Data(contentsOf: file),
                  let project = try? decoder.decode(ProjectDefinition.self, from: data),
                  !project.name.isEmpty || !project.root.isEmpty else {
                continue
            }
            projects.append(project)
        }
        guard !projects.isEmpty else {
            return nil
        }

        var configuration = LaunchConfiguration()
        configuration.projects = projects
        let settingsURL = legacyDirectory.appendingPathComponent("appsettings.json")
        if let data = try? Data(contentsOf: settingsURL),
           let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
            let payload = root["debuger"] as? [String: Any]
                ?? root["LaunchDeck"] as? [String: Any]
                ?? root
            if let settingsData = try? JSONSerialization.data(withJSONObject: payload),
               let settings = try? decoder.decode(AppSettings.self, from: settingsData) {
                configuration.settings = settings
            }
        }
        return configuration
    }

    private static func decodeConfiguration(
        _ data: Data,
        relativeTo baseDirectory: URL
    ) throws -> LaunchConfiguration {
        let decoded = try JSONSerialization.jsonObject(with: data)
        guard let root = decoded as? [String: Any] else {
            throw ConfigurationError.invalidFile
        }
        let payload = root["debuger"] as? [String: Any]
            ?? root["LaunchDeck"] as? [String: Any]
            ?? root

        if payload["Projects"] != nil {
            let payloadData = try JSONSerialization.data(withJSONObject: payload)
            return try JSONDecoder().decode(LaunchConfiguration.self, from: payloadData)
        }

        var configuration = LaunchConfiguration()
        if let settings = payload["Settings"] as? [String: Any] {
            let settingsData = try JSONSerialization.data(withJSONObject: settings)
            configuration.settings = try JSONDecoder().decode(
                AppSettings.self,
                from: settingsData
            )
        }

        if let services = payload["Services"] as? [[String: Any]] {
            let servicesData = try JSONSerialization.data(withJSONObject: services)
            let decodedServices = try JSONDecoder().decode(
                [ServiceDefinition].self,
                from: servicesData
            )
            configuration.projects = [
                ProjectDefinition(
                    id: "default",
                    name: "默认项目",
                    root: baseDirectory.path,
                    services: decodedServices
                )
            ]
            return configuration
        }

        let rawProjects = payload["Workspaces"] as? [[String: Any]]
        guard let rawProjects else {
            throw ConfigurationError.invalidFile
        }
        let projectsData = try JSONSerialization.data(withJSONObject: rawProjects)
        configuration.projects = try JSONDecoder().decode(
            [ProjectDefinition].self,
            from: projectsData
        )
        return configuration
    }

    private static func writeConfiguration(
        _ configuration: LaunchConfiguration,
        to url: URL
    ) throws {
        try FileManager.default.createDirectory(
            at: url.deletingLastPathComponent(),
            withIntermediateDirectories: true
        )
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .withoutEscapingSlashes, .sortedKeys]
        let data = try encoder.encode(configuration)
        try data.write(to: url, options: .atomic)
    }

    private static func migrateApplicationSupportConfiguration(
        to url: URL,
        from legacyDirectory: URL
    ) {
        let fileManager = FileManager.default
        let legacyURL = legacyDirectory.appendingPathComponent("config.json")
        guard !fileManager.fileExists(atPath: url.path),
              fileManager.fileExists(atPath: legacyURL.path) else {
            return
        }
        do {
            try fileManager.createDirectory(
                at: url.deletingLastPathComponent(),
                withIntermediateDirectories: true
            )
            try fileManager.copyItem(at: legacyURL, to: url)
        } catch {
            return
        }
    }
}

private enum ConfigurationError: LocalizedError {
    case invalidFile

    var errorDescription: String? {
        switch self {
        case .invalidFile:
            return "配置文件格式无效。"
        }
    }
}

private extension AppSettings {
    init(autoScroll: Bool, autoStartOnOpen: Bool, killOnExit: Bool) {
        self.init()
        self.autoScroll = autoScroll
        self.autoStartOnOpen = autoStartOnOpen
        self.killOnExit = killOnExit
    }
}
