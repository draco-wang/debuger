import SwiftUI

@main
@MainActor
struct DebugerApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @StateObject private var model: AppModel

    init() {
        let model = AppModel()
        _model = StateObject(wrappedValue: model)
        AppRuntime.shared.attach(model: model)
    }

    var body: some Scene {
        Window("debuger", id: "main") {
            ContentView()
                .environmentObject(model)
                .frame(minWidth: 1040, minHeight: 640)
        }
        .defaultSize(width: 1280, height: 820)
        .windowResizability(.contentMinSize)
        .commands {
            CommandGroup(replacing: .newItem) {
                Button("导入配置…") {
                    model.importConfigurationPanel()
                }
                .keyboardShortcut("i", modifiers: [.command, .shift])

                Button("导出配置…") {
                    model.exportConfigurationPanel()
                }
                .keyboardShortcut("e", modifiers: [.command, .shift])

                Divider()

                Button("在访达中显示配置文件") {
                    model.revealConfigurationFile()
                }
            }
        }
    }
}
