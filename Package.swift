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
    dependencies: [
        // In-app updates for the Mac app (the Windows app uses Velopack).
        .package(url: "https://github.com/sparkle-project/Sparkle", from: "2.7.0"),
    ],
    targets: [
        // Engine: audio capture, Shazam recognition, playback clock, lyrics. No UI.
        .target(name: "SikaCore"),
        // Menu-bar app.
        .executableTarget(name: "Sika",
                          dependencies: ["SikaCore", .product(name: "Sparkle", package: "Sparkle")],
                          // Where build-app.sh puts Sparkle.framework inside Sika.app.
                          linkerSettings: [.unsafeFlags(["-Xlinker", "-rpath", "-Xlinker", "@executable_path/../Frameworks"])]),
        // Debug CLI: recognize a file, look up lyrics, headless listen.
        .executableTarget(name: "sika-cli", dependencies: ["SikaCore"]),
        .testTarget(name: "SikaCoreTests", dependencies: ["SikaCore"]),
    ]
)
