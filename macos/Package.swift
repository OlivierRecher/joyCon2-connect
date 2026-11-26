// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "JoyCon2Kit",
    platforms: [.macOS(.v15)],
    products: [
        .library(name: "JoyCon2Kit", targets: ["JoyCon2Kit"]),
    ],
    targets: [
        .target(name: "JoyCon2Kit"),
        .testTarget(name: "JoyCon2KitTests", dependencies: ["JoyCon2Kit"]),
    ]
)
