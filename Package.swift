// swift-tools-version:5.10
import PackageDescription

let package = Package(
    name: "sika",
    platforms: [.macOS(.v14)],
    products: [
        .library(name: "SikaCore", targets: ["SikaCore"]),
        .executable(name: "Sika", targets: ["Sika"]),
        .executable(name: "sika-cli", targets: ["sika-cli"]),
    ],
    targets: [
        // Engine: audio capture, Shazam recognition, playback clock, lyrics. No UI.
        .target(name: "SikaCore"),
        // Menu-bar app.
        .executableTarget(name: "Sika", dependencies: ["SikaCore"]),
        // Debug CLI: recognize a file, look up lyrics, headless listen.
        .executableTarget(name: "sika-cli", dependencies: ["SikaCore"]),
        .testTarget(name: "SikaCoreTests", dependencies: ["SikaCore"]),
    ]
)
