import Foundation

@MainActor
final class AppRuntime {
    static let shared = AppRuntime()

    weak var model: AppModel?

    private init() {}

    func attach(model: AppModel) {
        self.model = model
        LaunchDiagnostics.log("AppRuntime attached")
    }
}
