import AppKit
import AVFoundation

/// Was macOS einzeln erlauben muss.
@MainActor enum Access {
    /// Bedienungshilfen: Kürzel hören und Text einsetzen.
    static var keyboard: Bool { AXIsProcessTrusted() }
    static var microphone: Bool { AVCaptureDevice.authorizationStatus(for: .audio) == .authorized }

    /// Die Zwischenablage lesen, um sie nach dem Einsetzen wiederherzustellen. Fragt macOS erst nach, ginge mitten im Diktat ein Dialog auf.
    static var clipboard: Bool {
        if #available(macOS 15.4, *) { return NSPasteboard.general.accessBehavior == .alwaysAllow }
        return true
    }

    /// Fragt beim ersten Mal nach, danach kommt die Antwort sofort.
    nonisolated static func askMicrophone() async -> Bool { await AVCaptureDevice.requestAccess(for: .audio) }

    static func allowKeyboard() {
        AXIsProcessTrustedWithOptions(["AXTrustedCheckOptionPrompt": true] as CFDictionary) // trägt Speakling in die Liste ein
        open("Privacy_Accessibility")
    }

    static func allowMicrophone() async { if await !askMicrophone() { open("Privacy_Microphone") } }

    static func allowClipboard() {
        _ = NSPasteboard.general.string(forType: .string) // erst nach einem Versuch steht Speakling in der Liste
        open("Privacy_Pasteboard")
    }

    private static func open(_ pane: String) {
        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?\(pane)")!)
    }
}
