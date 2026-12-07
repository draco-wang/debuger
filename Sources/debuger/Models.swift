import Foundation

struct AppSettings: Codable, Equatable {
    var autoScroll = true
    var autoStartOnOpen = false
    var killOnExit = true

    enum CodingKeys: String, CodingKey {
        case autoScroll = "AutoScroll"
        case autoStartOnOpen = "AutoStartOnOpen"
        case killOnExit = "KillOnExit"
    }

    init() {}

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        autoScroll = try container.decodeIfPresent(Bool.self, forKey: .autoScroll) ?? true
        autoStartOnOpen = try container.decodeIfPresent(Bool.self, forKey: .autoStartOnOpen) ?? false
        killOnExit = try container.decodeIfPresent(Bool.self, forKey: .killOnExit) ?? true
    }
}

struct ServiceDefinition: Codable, Identifiable, Equatable {
    var id: String = ""
    var title: String = ""
    var notes: String = ""
    var framework: String = "custom"
    var workingDirectory: String = ""
    var command: String = ""
    var arguments: String = ""
    var url: String?
    var autoStart: Bool = true
    var autoInstall: Bool = true
    var installCommand: String = ""
    var ports: [Int] = []

    enum CodingKeys: String, CodingKey {
        case id = "Id"
        case title = "Title"
        case notes = "Notes"
        case framework = "Framework"
        case workingDirectory = "WorkingDirectory"
        case command = "Command"
        case arguments = "Arguments"
        case url = "Url"
        case autoStart = "AutoStart"
        case autoInstall = "AutoInstall"
        case installCommand = "InstallCommand"
        case ports = "Ports"
    }

    init() {}

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        id = try container.decodeIfPresent(String.self, forKey: .id) ?? ""
        title = try container.decodeIfPresent(String.self, forKey: .title) ?? id
        notes = try container.decodeIfPresent(String.self, forKey: .notes) ?? ""
        framework = try container.decodeIfPresent(String.self, forKey: .framework) ?? "custom"
        workingDirectory = try container.decodeIfPresent(String.self, forKey: .workingDirectory) ?? ""
        command = try container.decodeIfPresent(String.self, forKey: .command) ?? ""
        arguments = try container.decodeIfPresent(String.self, forKey: .arguments) ?? ""
        url = try container.decodeIfPresent(String.self, forKey: .url)
        autoStart = try container.decodeIfPresent(Bool.self, forKey: .autoStart) ?? true
        autoInstall = try container.decodeIfPresent(Bool.self, forKey: .autoInstall) ?? true
        installCommand = try container.decodeIfPresent(String.self, forKey: .installCommand) ?? ""
        ports = try container.decodeIfPresent([Int].self, forKey: .ports) ?? []
    }

    var effectiveCommand: String {
        if !command.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return command
        }
        switch framework.lowercased() {
        case "dotnet", "dotnet-console": return "dotnet"
        case "vue", "react", "angular", "next", "nuxt", "svelte", "web": return "npm"
        case "python-fastapi": return "uvicorn"
        case "python-django": return "python3"
        case "go": return "go"
        case "rust": return "cargo"
        case "php": return "php"
        case "java-spring": return "mvn"
        default: return ""
        }
    }

    var effectiveArguments: String {
        if !arguments.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return arguments
        }
        switch framework.lowercased() {
        case "dotnet": return "watch --no-hot-reload"
        case "dotnet-console": return "watch --no-hot-reload"
        case "vue", "react": return "run dev"
        case "angular": return "start"
        case "next", "nuxt", "web": return "run dev"
        case "svelte": return "run dev"
        case "python-fastapi": return "app.main:app --reload"
        case "python-django": return "manage.py runserver"
        case "go": return "run ."
        case "rust": return "run"
        case "php": return "-S localhost:8000 -t public"
        case "java-spring": return "spring-boot:run"
        default: return ""
        }
    }

    var frameworkEnvironment: [String: String] {
        switch framework.lowercased() {
        case "dotnet":
            return ["ASPNETCORE_ENVIRONMENT": "Development"]
        case "dotnet-console":
            return ["DOTNET_ENVIRONMENT": "Development"]
        case "python-fastapi", "python-django":
            return ["PYTHONUNBUFFERED": "1"]
        default:
            return [:]
        }
    }

    func resolvedWorkingDirectory(baseDirectory: URL) -> URL {
        let value = workingDirectory.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !value.isEmpty else { return baseDirectory }
        if value.hasPrefix("/") {
            return URL(fileURLWithPath: value, isDirectory: true)
        }
        return baseDirectory.appendingPathComponent(value, isDirectory: true).standardizedFileURL
    }
}

struct ProjectDefinition: Codable, Identifiable, Equatable {
    var id: String = ""
    var name: String = ""
    var root: String = ""
    var services: [ServiceDefinition] = []

    enum CodingKeys: String, CodingKey {
        case id = "Id"
        case name = "Name"
        case root = "Root"
        case workspaceRoot = "WorkspaceRoot"
        case services = "Services"
    }

    init() {}

    init(id: String, name: String, root: String, services: [ServiceDefinition]) {
        self.id = id
        self.name = name
        self.root = root
        self.services = services
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        id = try container.decodeIfPresent(String.self, forKey: .id) ?? ""
        name = try container.decodeIfPresent(String.self, forKey: .name) ?? ""
        root = try container.decodeIfPresent(String.self, forKey: .root)
            ?? container.decodeIfPresent(String.self, forKey: .workspaceRoot)
            ?? ""
        services = try container.decodeIfPresent([ServiceDefinition].self, forKey: .services) ?? []
    }

    func encode(to encoder: Encoder) throws {
        var container = encoder.container(keyedBy: CodingKeys.self)
        try container.encode(id, forKey: .id)
        try container.encode(name, forKey: .name)
        try container.encode(root, forKey: .root)
        try container.encode(services, forKey: .services)
    }

    var displayName: String {
        let value = name.trimmingCharacters(in: .whitespacesAndNewlines)
        if !value.isEmpty {
            return value
        }
        let last = rootURL.lastPathComponent
        return last.isEmpty ? "未命名项目" : last
    }

    var rootURL: URL {
        let value = root.trimmingCharacters(in: .whitespacesAndNewlines)
        if value.isEmpty {
            return FileManager.default.homeDirectoryForCurrentUser
        }
        return URL(fileURLWithPath: value, isDirectory: true).standardizedFileURL
    }
}

struct LaunchConfiguration: Codable {
    var format = "debuger"
    var version = 6
    var settings = AppSettings()
    var projects: [ProjectDefinition] = []
    var legacyMigrationComplete = false

    enum CodingKeys: String, CodingKey {
        case format = "Format"
        case version = "Version"
        case settings = "Settings"
        case projects = "Projects"
        case legacyMigrationComplete = "LegacyMigrationComplete"
    }

    init() {}

    init(
        format: String,
        version: Int,
        settings: AppSettings,
        projects: [ProjectDefinition],
        legacyMigrationComplete: Bool
    ) {
        self.format = format
        self.version = version
        self.settings = settings
        self.projects = projects
        self.legacyMigrationComplete = legacyMigrationComplete
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        format = try container.decodeIfPresent(String.self, forKey: .format) ?? "debuger"
        version = try container.decodeIfPresent(Int.self, forKey: .version) ?? 6
        settings = try container.decodeIfPresent(AppSettings.self, forKey: .settings) ?? AppSettings()
        projects = try container.decodeIfPresent([ProjectDefinition].self, forKey: .projects) ?? []
        legacyMigrationComplete = try container.decodeIfPresent(
            Bool.self,
            forKey: .legacyMigrationComplete
        ) ?? false
    }
}
