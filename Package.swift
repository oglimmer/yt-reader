// swift-tools-version:5.10
import PackageDescription

let package = Package(
    name: "YTReader",
    platforms: [.macOS(.v14)],
    targets: [
        .executableTarget(name: "YTReader", path: "Sources/YTReader")
    ]
)
