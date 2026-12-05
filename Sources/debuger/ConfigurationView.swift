import AppKit
import SwiftUI

struct ConfigurationView: View {
    @EnvironmentObject private var model: AppModel
    @Environment(\.dismiss) private var dismiss

    @State private var projects: [ProjectDefinition] = []
    @State private var selectedProjectID: String?
    @State private var selectedServiceID: String?

    private let frameworks = [
        ("custom", "自定义"),
        ("dotnet", ".NET"),
        ("dotnet-console", ".NET 控制台"),
        ("vue", "Vue"),
        ("react", "React"),
        ("angular", "Angular"),
        ("next", "Next.js"),
        ("nuxt", "Nuxt"),
        ("svelte", "Svelte"),
        ("web", "Node / Web"),
        ("python-fastapi", "FastAPI"),
        ("python-django", "Django"),
        ("go", "Go"),
        ("rust", "Rust"),
        ("php", "PHP"),
        ("java-spring", "Spring Boot")
    ]

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Text("项目与进程")
                    .font(.title3.weight(.semibold))
                Spacer()
                Button {
                    addProject()
                } label: {
                    Label("添加项目", systemImage: "plus")
                }
                Button {
                    deleteProject()
                } label: {
                    Label("删除项目", systemImage: "minus")
                }
                .disabled(selectedProjectID == nil)
            }
            .padding(16)

            Divider()

            HSplitView {
                List(selection: $selectedProjectID) {
                    ForEach(projects) { project in
                        VStack(alignment: .leading, spacing: 2) {
                            Text(project.displayName)
                            Text("\(project.services.count) 条进程")
                                .font(.caption2)
                                .foregroundStyle(.secondary)
                        }
                        .tag(Optional(project.id))
                    }
                }
                .frame(minWidth: 220, idealWidth: 260)

                projectEditor
                    .frame(minWidth: 620, maxWidth: .infinity, maxHeight: .infinity)
            }

            Divider()

            HStack {
                Spacer()
                Button("取消") {
                    dismiss()
                }
                .keyboardShortcut(.cancelAction)
                Button("保存") {
                    if model.replaceProjects(projects) {
                        dismiss()
                    }
                }
                .keyboardShortcut(.defaultAction)
            }
            .padding(16)
        }
        .frame(width: 1000, height: 700)
        .onAppear {
            projects = model.projects
            selectedProjectID = projects.first?.id
            selectedServiceID = projects.first?.services.first?.id
        }
        .onChange(of: selectedProjectID) {
            selectedServiceID = selectedProject?.services.first?.id
        }
    }

    @ViewBuilder
    private var projectEditor: some View {
        if let projectIndex = selectedProjectIndex {
            VStack(spacing: 0) {
                Form {
                    Section("项目") {
                        TextField("名称", text: $projects[projectIndex].name)
                        HStack {
                            TextField("根目录", text: $projects[projectIndex].root)
                            Button("浏览…") {
                                chooseDirectory(
                                    initial: projects[projectIndex].root,
                                    title: "选择项目根目录"
                                ) {
                                    projects[projectIndex].root = $0.path
                                }
                            }
                        }
                    }
                }
                .formStyle(.grouped)
                .frame(height: 140)

                Divider()

                HStack {
                    Text("进程")
                        .font(.headline)
                    Spacer()
                    Button {
                        addService(to: projectIndex)
                    } label: {
                        Label("添加进程", systemImage: "plus")
                    }
                    Button {
                        deleteService(from: projectIndex)
                    } label: {
                        Label("删除进程", systemImage: "minus")
                    }
                    .disabled(selectedServiceID == nil)
                }
                .padding(.horizontal, 16)
                .padding(.vertical, 10)

                HSplitView {
                    List(selection: $selectedServiceID) {
                        ForEach(projects[projectIndex].services) { service in
                            VStack(alignment: .leading, spacing: 2) {
                                Text(service.title.isEmpty ? "未命名进程" : service.title)
                                Text(service.framework)
                                    .font(.caption2)
                                    .foregroundStyle(.secondary)
                            }
                            .tag(Optional(service.id))
                        }
                    }
                    .frame(minWidth: 200, idealWidth: 230)

                    serviceEditor(projectIndex: projectIndex)
                        .frame(minWidth: 380, maxWidth: .infinity, maxHeight: .infinity)
                }
            }
        } else {
            ContentUnavailableView("选择一个项目", systemImage: "square.stack.3d.up")
        }
    }

    @ViewBuilder
    private func serviceEditor(projectIndex: Int) -> some View {
        if let serviceIndex = selectedServiceIndex(in: projectIndex) {
            Form {
                Section("基本") {
                    TextField("标题", text: $projects[projectIndex].services[serviceIndex].title)
                    TextField("备注", text: $projects[projectIndex].services[serviceIndex].notes)
                    Picker("框架", selection: $projects[projectIndex].services[serviceIndex].framework) {
                        ForEach(frameworks, id: \.0) { framework in
                            Text(framework.1).tag(framework.0)
                        }
                    }
                }
                Section("启动") {
                    HStack {
                        TextField(
                            "工作目录",
                            text: $projects[projectIndex].services[serviceIndex].workingDirectory
                        )
                        Button("浏览…") {
                            chooseDirectory(
                                initial: projects[projectIndex].services[serviceIndex].workingDirectory,
                                title: "选择进程工作目录"
                            ) {
                                projects[projectIndex].services[serviceIndex].workingDirectory = $0.path
                            }
                        }
                    }
                    TextField("命令", text: $projects[projectIndex].services[serviceIndex].command)
                    TextField("参数", text: $projects[projectIndex].services[serviceIndex].arguments)
                    TextField("URL", text: Binding(
                        get: {
                            projects[projectIndex].services[serviceIndex].url ?? ""
                        },
                        set: {
                            projects[projectIndex].services[serviceIndex].url =
                                $0.isEmpty ? nil : $0
                        }
                    ))
                    TextField(
                        "安装命令",
                        text: $projects[projectIndex].services[serviceIndex].installCommand
                    )
                    TextField("端口（逗号分隔）", text: Binding(
                        get: {
                            projects[projectIndex].services[serviceIndex].ports
                                .map(String.init)
                                .joined(separator: ",")
                        },
                        set: {
                            projects[projectIndex].services[serviceIndex].ports =
                                $0.split(separator: ",")
                                .compactMap { Int($0.trimmingCharacters(in: .whitespaces)) }
                        }
                    ))
                    Toggle(
                        "包含在全部启动中",
                        isOn: $projects[projectIndex].services[serviceIndex].autoStart
                    )
                    Toggle(
                        "启动前安装依赖",
                        isOn: $projects[projectIndex].services[serviceIndex].autoInstall
                    )
                }
            }
            .formStyle(.grouped)
        } else {
            ContentUnavailableView("选择一个进程", systemImage: "terminal")
        }
    }

    private var selectedProject: ProjectDefinition? {
        guard let selectedProjectID else { return nil }
        return projects.first { $0.id == selectedProjectID }
    }

    private var selectedProjectIndex: Int? {
        guard let selectedProjectID else { return nil }
        return projects.firstIndex { $0.id == selectedProjectID }
    }

    private func selectedServiceIndex(in projectIndex: Int) -> Int? {
        guard let selectedServiceID else { return nil }
        return projects[projectIndex].services.firstIndex { $0.id == selectedServiceID }
    }

    private func addProject() {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        var project = ProjectDefinition()
        project.id = nextProjectID()
        project.name = "新项目"
        project.root = home
        projects.append(project)
        selectedProjectID = project.id
        selectedServiceID = nil
    }

    private func deleteProject() {
        guard let selectedProjectIndex else { return }
        projects.remove(at: selectedProjectIndex)
        selectedProjectID = projects.first?.id
        selectedServiceID = projects.first?.services.first?.id
    }

    private func addService(to projectIndex: Int) {
        var service = ServiceDefinition()
        service.id = nextServiceID(in: projectIndex)
        service.title = "新进程"
        service.workingDirectory = projects[projectIndex].root
        projects[projectIndex].services.append(service)
        selectedServiceID = service.id
    }

    private func deleteService(from projectIndex: Int) {
        guard let serviceIndex = selectedServiceIndex(in: projectIndex) else { return }
        projects[projectIndex].services.remove(at: serviceIndex)
        selectedServiceID = projects[projectIndex].services.first?.id
    }

    private func nextProjectID() -> String {
        var index = projects.count + 1
        var candidate = "project-\(index)"
        let used = Set(projects.map(\.id))
        while used.contains(candidate) {
            index += 1
            candidate = "project-\(index)"
        }
        return candidate
    }

    private func nextServiceID(in projectIndex: Int) -> String {
        var index = projects[projectIndex].services.count + 1
        var candidate = "process-\(index)"
        let used = Set(projects[projectIndex].services.map(\.id))
        while used.contains(candidate) {
            index += 1
            candidate = "process-\(index)"
        }
        return candidate
    }

    private func chooseDirectory(
        initial: String,
        title: String,
        completion: @escaping (URL) -> Void
    ) {
        let panel = NSOpenPanel()
        panel.title = title
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = false
        if !initial.isEmpty {
            panel.directoryURL = URL(fileURLWithPath: initial, isDirectory: true)
        }
        guard panel.runModal() == .OK, let url = panel.url else { return }
        completion(url.standardizedFileURL)
    }
}
