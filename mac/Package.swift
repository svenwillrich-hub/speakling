// swift-tools-version: 6.0
import PackageDescription

// Baut mit den Command Line Tools, Xcode ist nicht nötig. Aufruf: build.sh
let package = Package(
    name: "Speakling",
    platforms: [.macOS("14.2")], // ab hier lässt sich der Ton des Computers ohne Zusatztreiber aufnehmen
    targets: [
        .target(name: "Core", path: "Sources/Core"), // reine Logik, getestet
        .executableTarget(name: "Speakling", dependencies: ["Core"], path: "Sources/App"),
        .executableTarget(name: "Tests", dependencies: ["Core"], path: "Tests"),
    ]
)
