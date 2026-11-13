// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "sika-proto",
    platforms: [.macOS(.v14)],
    targets: [
        .executableTarget(name: "sika-proto", path: "Sources/SikaProto")
    ]
)
