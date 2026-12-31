import CoreAudio
import Foundation

/// Das Nötigste von CoreAudio: Geräte finden und befragen.
enum Devices {
    private static let system = AudioObjectID(kAudioObjectSystemObject)

    private static func address(_ what: AudioObjectPropertySelector, _ scope: AudioObjectPropertyScope) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: what, mScope: scope, mElement: kAudioObjectPropertyElementMain)
    }

    private static func read<T>(_ o: AudioObjectID, _ what: AudioObjectPropertySelector, _ empty: T, _ scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal) -> T? {
        var a = address(what, scope), value = empty, size = UInt32(MemoryLayout<T>.size)
        return withUnsafeMutablePointer(to: &value) { AudioObjectGetPropertyData(o, &a, 0, nil, &size, $0) } == noErr ? value : nil
    }

    private static func string(_ o: AudioObjectID, _ what: AudioObjectPropertySelector) -> String? {
        read(o, what, nil as Unmanaged<CFString>?).flatMap { $0?.takeRetainedValue() as String? }
    }

    static func standard(output: Bool) -> AudioObjectID? {
        read(system, output ? kAudioHardwarePropertyDefaultOutputDevice : kAudioHardwarePropertyDefaultInputDevice, AudioObjectID(0)).flatMap { $0 == 0 ? nil : $0 }
    }

    /// Format, in dem ein Gerät seinen Eingang liefert. Die Werte selbst sind bei CoreAudio immer Float.
    static func rate(_ device: AudioObjectID) -> Double? {
        read(device, kAudioDevicePropertyStreamFormat, AudioStreamBasicDescription(), kAudioObjectPropertyScopeInput).flatMap { $0.mSampleRate > 0 ? $0.mSampleRate : nil }
    }

    static func microphones() -> [(id: AudioObjectID, uid: String, name: String)] {
        var a = address(kAudioHardwarePropertyDevices, kAudioObjectPropertyScopeGlobal), size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(system, &a, 0, nil, &size) == noErr else { return [] }
        var all = [AudioObjectID](repeating: 0, count: Int(size) / MemoryLayout<AudioObjectID>.size)
        guard AudioObjectGetPropertyData(system, &a, 0, nil, &size, &all) == noErr else { return [] }
        return all.compactMap { d in
            guard rate(d) != nil, let uid = string(d, kAudioDevicePropertyDeviceUID), !uid.hasPrefix(SystemSound.prefix), let name = string(d, kAudioObjectPropertyName) else { return nil }
            return (d, uid, name)
        }
    }
}

/// Der Ton des Computers als Gerät, das sich wie ein Mikrofon aufnehmen lässt. macOS fragt beim ersten Mal um Erlaubnis,
/// ohne sie kommt nur Stille. Einen Zusatztreiber oder die Bildschirmaufnahme braucht es dafür nicht.
final class SystemSound {
    static let prefix = "speakling-"
    private var tap = AudioObjectID(0)
    private(set) var device = AudioObjectID(0)

    init?() {
        let d = CATapDescription(stereoGlobalTapButExcludeProcesses: [])
        d.name = "Speakling"
        d.isPrivate = true
        d.muteBehavior = .unmuted
        // Ohne Lautsprecher im Verbund: Bei einem Headset käme sonst dessen Mikrofon mit hinein
        let spec: [String: Any] = [
            kAudioAggregateDeviceNameKey: "Speakling", kAudioAggregateDeviceUIDKey: Self.prefix + UUID().uuidString,
            kAudioAggregateDeviceIsPrivateKey: true, kAudioAggregateDeviceTapAutoStartKey: true,
            kAudioAggregateDeviceTapListKey: [[kAudioSubTapUIDKey: d.uuid.uuidString, kAudioSubTapDriftCompensationKey: true]],
        ]
        var e = AudioHardwareCreateProcessTap(d, &tap)
        if e == noErr { e = AudioHardwareCreateAggregateDevice(spec as CFDictionary, &device) }
        if e != noErr { Log.write("Computerton: Fehler \(e)"); return nil }
    }

    deinit {
        if device != 0 { AudioHardwareDestroyAggregateDevice(device) }
        if tap != 0 { AudioHardwareDestroyProcessTap(tap) }
    }
}
