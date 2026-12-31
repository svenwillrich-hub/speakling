import SwiftUI

/// Farben und Bausteine der dunklen Fenster (Anzeige und Mitschrift), dieselben wie auf der Website.
enum Look {
    static let panel = color(0x0C2723), line = color(0x2C5049), ink = color(0xE9F7F2), soft = color(0x9FBFB6)
    static let mint = color(0x8CF0D3), red = color(0xFF6B52), hover = color(0x1D443D)
    static let voices = [0x8CF0D3, 0x9CC4F5, 0xF3B184, 0xCDB2F0, 0xF2A5C6, 0xD3DC85].map(color)

    static func color(_ hex: Int) -> Color { Color(.sRGB, red: Double(hex >> 16) / 255, green: Double(hex >> 8 & 255) / 255, blue: Double(hex & 255) / 255) }

    /// Das Zeichen von Speakling: Sprechblase mit drei Balken. Im Menü einfarbig, beim Aufnehmen mit rotem Punkt.
    static func menuIcon(busy: Bool) -> NSImage {
        let image = NSImage(size: NSSize(width: 18, height: 18), flipped: true) { _ in
            let bubble = NSBezierPath()
            bubble.move(to: NSPoint(x: 9, y: 1.5))
            bubble.appendArc(withCenter: NSPoint(x: 9, y: 9), radius: 7.5, startAngle: -90, endAngle: 90)
            bubble.line(to: NSPoint(x: 3.5, y: 16.5))
            bubble.appendArc(withCenter: NSPoint(x: 3.5, y: 14.5), radius: 2, startAngle: 90, endAngle: 180)
            bubble.line(to: NSPoint(x: 1.5, y: 9))
            bubble.appendArc(withCenter: NSPoint(x: 9, y: 9), radius: 7.5, startAngle: 180, endAngle: 270)
            NSColor.labelColor.setFill()
            bubble.fill()
            NSGraphicsContext.current?.compositingOperation = .destinationOut
            for (x, h) in [(5.6, 3.4), (9, 7.6), (12.4, 3.4)] { NSBezierPath(roundedRect: NSRect(x: x - 0.8, y: 9 - h / 2, width: 1.6, height: h), xRadius: 0.8, yRadius: 0.8).fill() }
            if busy {
                NSBezierPath(ovalIn: NSRect(x: 9.5, y: 9.5, width: 9, height: 9)).fill()
                NSGraphicsContext.current?.compositingOperation = .sourceOver
                NSColor.systemRed.setFill()
                NSBezierPath(ovalIn: NSRect(x: 10.7, y: 10.7, width: 7, height: 7)).fill()
            }
            return true
        }
        image.isTemplate = !busy
        image.accessibilityDescription = busy ? "Speakling nimmt auf" : "Speakling"
        return image
    }
}

/// Fenster, das dem aktiven Programm nie den Fokus nimmt.
class QuietPanel: NSPanel {
    init(_ style: NSWindow.StyleMask, title: String) {
        super.init(contentRect: NSRect(x: 0, y: 0, width: 100, height: 40), styleMask: style.union(.nonactivatingPanel), backing: .buffered, defer: true)
        self.title = title
        isReleasedWhenClosed = false
        hidesOnDeactivate = false
        becomesKeyOnlyIfNeeded = true
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        animationBehavior = .none
        appearance = NSAppearance(named: .darkAqua)
    }
}

/// Nimmt auch den ersten Klick an, obwohl das Fenster nicht aktiv ist, und merkt, wenn die Maus darüber ist.
final class QuietHost<Content: View>: NSHostingView<Content> {
    var onHover: (Bool) -> Void = { _ in }

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        for t in trackingAreas where t.owner === self && t.userInfo?["Speakling"] != nil { removeTrackingArea(t) }
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: self, userInfo: ["Speakling": true]))
    }

    override func mouseEntered(with event: NSEvent) { super.mouseEntered(with: event); if event.trackingArea?.userInfo?["Speakling"] != nil { onHover(true) } }
    override func mouseExited(with event: NSEvent) { super.mouseExited(with: event); if event.trackingArea?.userInfo?["Speakling"] != nil { onHover(false) } }
}
