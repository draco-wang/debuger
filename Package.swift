// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "debuger",
    platforms: [
        .macOS(.v14)
    ],
    products: [
        .executable(name: "debuger", targets: ["debuger"])
    ],
    targets: [
        .executableTarget(
            name: "debuger",
            path: "Sources/debuger"
        )
    ],
    swiftLanguageVersions: [.v5]
)
