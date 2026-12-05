import AppKit
import SwiftUI

struct ContentView: View {
    @EnvironmentObject private var model: AppModel
    @State private var showConfiguration = false

    var body: some View {
        NavigationSplitView {
            sidebar
                .navigationSplitViewColumnWidth(min: 230, ideal: 260, max: 330)
        } detail: {
            detail
        }
        .navigationTitle("debuger")
        .background(Color(nsColor: .windowBackgroundColor))
        .toolbar {
            ToolbarItemGroup(placement: .primaryAction) {
                Button {
                    showConfiguration = true
                } label: {
                    Label("配置管理", systemImage: "slider.horizontal.3")
                }
                .help("管理项目与进程")

                Button {
                    model.importConfigurationPanel()
                } label: {
                    Label("导入配置", systemImage: "square.and.arrow.down")
                }
                .help("导入 JSON 配置")

                Button {
                    model.exportConfigurationPanel()
                } label: {
                    Label("导出配置", systemImage: "square.and.arrow.up")
                }
                .help("导出 JSON 配置")
            }
        }
        .sheet(isPresented: $showConfiguration) {
            ConfigurationView()
                .environmentObject(model)
        }
    }

    private var sidebar: some View {
        List(selection: $model.selectedRuntimeID) {
            Button {
                model.selectedRuntimeID = nil
            } label: {
                HStack(spacing: 10) {
                    Image(systemName: "terminal")
                        .foregroundStyle(.secondary)
                    VStack(alignment: .leading, spacing: 2) {
                        Text("系统 / 工具日志")
                        Text("全局消息")
                            .font(.caption2)
                            .foregroundStyle(.secondary)
                    }
                    Spacer()
                }
                .padding(.vertical, 3)
            }
            .buttonStyle(.plain)
            .listRowBackground(
                model.selectedRuntimeID == nil
                    ? Color.accentColor.opacity(0.16)
                    : Color.clear
            )

            ForEach(model.projects) { project in
                let projectRuntimes = model.runtimes(for: project.id)
                Section {
                    if projectRuntimes.isEmpty {
                        Text("暂无进程")
                            .foregroundStyle(.secondary)
                    } else {
                        ForEach(projectRuntimes) { runtime in
                            ServiceRow(runtime: runtime)
                                .tag(Optional(runtime.id))
                        }
                    }
                } header: {
                    HStack {
                        Text(project.displayName)
                        Spacer()
                        Button {
                            model.toggleProject(project.id)
                        } label: {
                            Label(
                                model.isProjectRunning(project.id)
                                    ? "全部关闭"
                                    : "全部开启",
                                systemImage: model.isProjectRunning(project.id)
                                    ? "stop.fill"
                                    : "play.fill"
                            )
                            .font(.caption2)
                            .labelStyle(.titleAndIcon)
                        }
                        .buttonStyle(.borderless)
                        .controlSize(.mini)
                        .disabled(projectRuntimes.isEmpty)
                        .help(
                            model.isProjectRunning(project.id)
                                ? "全部关闭"
                                : "全部开启"
                        )
                        .accessibilityLabel(
                            model.isProjectRunning(project.id)
                                ? "全部关闭 \(project.displayName)"
                                : "全部开启 \(project.displayName)"
                        )
                    }
                }
            }
        }
        .listStyle(.sidebar)
    }

    private var detail: some View {
        VStack(spacing: 0) {
            if let runtime = model.selectedRuntime {
                ServiceDetailView(runtime: runtime)
            } else {
                SystemLogView {
                    showConfiguration = true
                }
            }
            Divider()
            statusBar
        }
    }

    private var statusBar: some View {
        HStack(spacing: 16) {
            Text("运行 \(model.runningCount) / \(model.totalRuntimeCount) 个进程")
                .font(.caption)
                .foregroundStyle(.secondary)
            Spacer()
            Toggle("自动滚动", isOn: Binding(
                get: { model.autoScroll },
                set: { model.setAutoScroll($0) }
            ))
            Toggle("启动时自动启动", isOn: Binding(
                get: { model.autoStartOnOpen },
                set: { model.setAutoStartOnOpen($0) }
            ))
            Toggle("退出时结束子进程", isOn: Binding(
                get: { model.killOnExit },
                set: { model.setKillOnExit($0) }
            ))
        }
        .toggleStyle(.checkbox)
        .controlSize(.small)
        .padding(.horizontal, 16)
        .frame(height: 40)
        .background(.bar)
    }
}

private struct ServiceRow: View {
    @ObservedObject var runtime: ServiceRuntime

    var body: some View {
        HStack(spacing: 10) {
            Circle()
                .fill(Color(nsColor: runtime.state.color))
                .frame(width: 8, height: 8)
            VStack(alignment: .leading, spacing: 2) {
                Text(runtime.title)
                    .lineLimit(1)
                Text(runtime.statusText)
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            Spacer()
        }
        .padding(.vertical, 3)
    }
}

private struct ServiceDetailView: View {
    @EnvironmentObject private var model: AppModel
    @ObservedObject var runtime: ServiceRuntime

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(alignment: .top) {
                VStack(alignment: .leading, spacing: 4) {
                    HStack(spacing: 8) {
                        Text(runtime.title)
                            .font(.title2.weight(.semibold))
                        Text(runtime.state.title)
                            .font(.caption)
                            .foregroundStyle(Color(nsColor: runtime.state.color))
                    }
                    Text(runtime.definition.notes.isEmpty ? runtime.workingDirectory.path : runtime.definition.notes)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .textSelection(.enabled)
                }
                Spacer()
                HStack {
                    Button {
                        Task { await runtime.start() }
                    } label: {
                        Label("启动", systemImage: "play.fill")
                    }
                    .disabled(runtime.state == .running || runtime.state == .installing || runtime.state == .starting)

                    Button {
                        Task { await runtime.stop() }
                    } label: {
                        Label("停止", systemImage: "stop.fill")
                    }
                    .disabled(runtime.state == .stopped)

                    Button {
                        Task { await runtime.restart() }
                    } label: {
                        Label("重启", systemImage: "arrow.clockwise")
                    }

                    Button {
                        runtime.openPage()
                    } label: {
                        Label("打开页面", systemImage: "safari")
                    }
                    .disabled((runtime.definition.url ?? "").isEmpty)
                }
                .controlSize(.small)
            }

            HStack {
                Text(runtime.commandLine)
                    .font(.system(.caption, design: .monospaced))
                    .textSelection(.enabled)
                    .lineLimit(1)
                Spacer()
                Text(runtime.workingDirectory.path)
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .textSelection(.enabled)
                Button("复制日志") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(runtime.log, forType: .string)
                }
                Button("清空") {
                    runtime.clearLog()
                }
            }

            LogTextView(text: runtime.log, autoScroll: model.autoScroll)
        }
        .padding(16)
    }
}

private struct SystemLogView: View {
    @EnvironmentObject private var model: AppModel
    let onManageServices: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("系统 / 工具日志")
                    .font(.title2.weight(.semibold))
                Spacer()
                Button {
                    model.startAll()
                } label: {
                    Label("全部启动", systemImage: "play.fill")
                }
                .disabled(model.runtimes.isEmpty)
                Button {
                    Task { await model.stopAll() }
                } label: {
                    Label("全部停止", systemImage: "stop.fill")
                }
                .disabled(model.runningCount == 0)
            }

            if model.runtimes.isEmpty {
                ContentUnavailableView {
                    Label("暂无进程", systemImage: "terminal")
                } actions: {
                    Button("添加进程") {
                        onManageServices()
                    }
                    .buttonStyle(.borderedProminent)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                LogTextView(text: model.systemLog, autoScroll: model.autoScroll)
            }
        }
        .padding(16)
    }
}

private struct LogTextView: View {
    let text: String
    let autoScroll: Bool

    var body: some View {
        ScrollViewReader { proxy in
            ScrollView {
                Text(text.isEmpty ? "暂无日志" : text)
                    .font(.system(size: 12, design: .monospaced))
                    .foregroundStyle(text.isEmpty ? .secondary : .primary)
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(10)
                Color.clear
                    .frame(height: 1)
                    .id("log-bottom")
            }
            .background(Color(nsColor: .textBackgroundColor))
            .clipShape(RoundedRectangle(cornerRadius: 8))
            .overlay {
                RoundedRectangle(cornerRadius: 8)
                    .stroke(Color(nsColor: .separatorColor), lineWidth: 1)
            }
            .onChange(of: text) {
                guard autoScroll else { return }
                withAnimation(.linear(duration: 0.1)) {
                    proxy.scrollTo("log-bottom", anchor: .bottom)
                }
            }
        }
    }
}
