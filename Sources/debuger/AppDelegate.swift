import AppKit

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationWillFinishLaunching(_ notification: Notification) {
        LaunchDiagnostics.log("applicationWillFinishLaunching args=\(CommandLine.arguments)")
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        true
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard let model = AppRuntime.shared.model else {
            return .terminateNow
        }
        model.saveConfiguration()
        guard model.runningCount > 0 else {
            return .terminateNow
        }

        if model.killOnExit {
            Task {
                await model.stopAll()
                sender.reply(toApplicationShouldTerminate: true)
            }
            return .terminateLater
        }

        let alert = NSAlert()
        alert.messageText = "仍有 \(model.runningCount) 个进程在运行"
        alert.informativeText = "退出 debuger 后，这些进程会继续在后台运行。"
        alert.addButton(withTitle: "退出")
        alert.addButton(withTitle: "取消")
        return alert.runModal() == .alertFirstButtonReturn ? .terminateNow : .terminateCancel
    }
}
