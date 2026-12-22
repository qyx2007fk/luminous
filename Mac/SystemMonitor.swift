import AppKit
import CoreGraphics

struct SchemaControl: Codable, Equatable {
    var id: String
    var label: String
    var type: String // "toggle", "slider", "select"
    var defaultValue: String
    var min: Int?
    var max: Int?
    var options: [String]?

    enum CodingKeys: String, CodingKey {
        case id, label, type, min, max, options
        case defaultValue = "default"
    }
}

struct SceneSchema: Equatable {
    var interactive: Bool = false
    var controls: [SchemaControl] = []

    static let universalDefault = SceneSchema(interactive: false, controls: [
        SchemaControl(id: "_clock", label: "桌面时钟", type: "select", defaultValue: "0", min: nil, max: nil, options: ["关闭", "极简", "纤细", "大字"]),
        SchemaControl(id: "_music", label: "音乐胶囊", type: "toggle", defaultValue: "1", min: nil, max: nil, options: nil),
        SchemaControl(id: "_mood", label: "电影调色", type: "select", defaultValue: "0", min: nil, max: nil, options: ["原色", "暖金", "青橙", "冷雾", "暗夜"]),
        SchemaControl(id: "_vignette", label: "暗角聚焦", type: "slider", defaultValue: "0", min: 0, max: 100, options: nil)
    ])

    static func parse(from raw: Any) -> SceneSchema? {
        guard let dict = raw as? [String: Any],
              (dict["type"] as? String) == "schema" else { return nil }
        let interactive = (dict["interactive"] as? Bool) ?? false
        var list = [SchemaControl]()
        if let arr = dict["controls"] as? [[String: Any]] {
            for item in arr.prefix(8) {
                guard let id = item["id"] as? String,
                      let label = item["label"] as? String,
                      let type = item["type"] as? String else { continue }
                let defVal: String
                if let s = item["default"] as? String { defVal = s }
                else if let n = item["default"] as? NSNumber { defVal = n.stringValue }
                else { defVal = "0" }
                let minV = (item["min"] as? NSNumber)?.intValue
                let maxV = (item["max"] as? NSNumber)?.intValue
                let opts = item["options"] as? [String]
                list.append(SchemaControl(id: id, label: label, type: type,
                                          defaultValue: defVal, min: minV, max: maxV, options: opts))
            }
        }
        return SceneSchema(interactive: interactive, controls: list)
    }
}

final class FullscreenMonitor {
    private var timer: Timer?
    private(set) var isFullscreenActive = false
    private let onChange: (Bool) -> Void

    init(onChange: @escaping (Bool) -> Void) {
        self.onChange = onChange
        let ws = NSWorkspace.shared.notificationCenter
        ws.addObserver(self, selector: #selector(checkNow), name: NSWorkspace.didActivateApplicationNotification, object: nil)
        ws.addObserver(self, selector: #selector(checkNow), name: NSWorkspace.activeSpaceDidChangeNotification, object: nil)
        let t = Timer(timeInterval: 2.0, repeats: true) { [weak self] _ in self?.checkNow() }
        t.tolerance = 0.4
        RunLoop.main.add(t, forMode: .common)
        timer = t
        checkNow()
    }

    deinit {
        timer?.invalidate()
        NSWorkspace.shared.notificationCenter.removeObserver(self)
    }

    @objc func checkNow() {
        let detected = detectFullscreen()
        if detected != isFullscreenActive {
            isFullscreenActive = detected
            onChange(detected)
        }
    }

    private func detectFullscreen() -> Bool {
        let screens = NSScreen.screens
        guard !screens.isEmpty else { return false }
        // Only treat a real frontmost regular app (never Dock/WindowServer/Finder/Luminous) as fullscreen.
        guard let front = NSWorkspace.shared.frontmostApplication,
              front.activationPolicy == .regular else { return false }
        let myPid = ProcessInfo.processInfo.processIdentifier
        if front.processIdentifier == myPid { return false }
        if front.bundleIdentifier == "com.apple.finder" { return false }

        let frontPid = front.processIdentifier
        guard let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] else {
            return false
        }
        for info in list {
            guard let pid = info[kCGWindowOwnerPID as String] as? Int32, pid == frontPid else { continue }
            // Only normal app windows (layer == 0); ignore Dock/overlay layers (e.g. layer 20).
            guard let layer = info[kCGWindowLayer as String] as? Int, layer == 0 else { continue }
            if let alpha = info[kCGWindowAlpha as String] as? Double, alpha < 0.85 { continue }
            guard let boundsDict = info[kCGWindowBounds as String] as? [String: Any],
                  let w = boundsDict["Width"] as? Double,
                  let h = boundsDict["Height"] as? Double else { continue }
            for screen in screens {
                let sw = Double(screen.frame.width)
                let sh = Double(screen.frame.height)
                // True macOS fullscreen covers the full display including the menu bar height.
                if w >= sw - 2 && h >= sh - 2 {
                    return true
                }
            }
        }
        return false
    }
}

enum LaunchAgent {
    private static let label = "com.luminous.wallpaper"
    private static var plistURL: URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/LaunchAgents/\(label).plist")
    }

    static var isEnabled: Bool {
        FileManager.default.fileExists(atPath: plistURL.path)
    }

    static func setEnabled(_ enabled: Bool) {
        let fm = FileManager.default
        if !enabled {
            try? fm.removeItem(at: plistURL)
            return
        }
        guard let execPath = Bundle.main.executablePath else { return }
        let dir = plistURL.deletingLastPathComponent()
        try? fm.createDirectory(at: dir, withIntermediateDirectories: true)
        let dict: [String: Any] = [
            "Label": label,
            "ProgramArguments": [execPath, "--background"],
            "RunAtLoad": true,
            "KeepAlive": false
        ]
        if let data = try? PropertyListSerialization.data(fromPropertyList: dict, format: .xml, options: 0) {
            try? data.write(to: plistURL, options: .atomic)
        }
    }
}
