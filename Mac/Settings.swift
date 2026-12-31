import AppKit

struct Preferences: Codable, Equatable {
    var fps = 60
    var quality = 2
    var audioReactive = true
    var pauseOnFullscreen = true
    var pauseOnLowPower = true
    var pausePreviewHidden = true
    var restoreOnLaunch = true
    var syncLockScreenOnApply = false
    var launchAtLogin = false

    static let fpsChoices = [30, 60, 120]
    static let fpsLabels = ["30 FPS 省电", "60 FPS 流畅", "120 FPS 高刷"]
    static let qualityLabels = ["省电 0.75×", "均衡 1.0×", "极清 1.5×", "超清 2.0×"]
    static let qualityScales = [0.75, 1.0, 1.5, 2.0]

    init() {}

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        fps = try c.decodeIfPresent(Int.self, forKey: .fps) ?? 60
        quality = try c.decodeIfPresent(Int.self, forKey: .quality) ?? 2
        audioReactive = try c.decodeIfPresent(Bool.self, forKey: .audioReactive) ?? true
        pauseOnFullscreen = try c.decodeIfPresent(Bool.self, forKey: .pauseOnFullscreen) ?? true
        pauseOnLowPower = try c.decodeIfPresent(Bool.self, forKey: .pauseOnLowPower) ?? true
        pausePreviewHidden = try c.decodeIfPresent(Bool.self, forKey: .pausePreviewHidden) ?? true
        restoreOnLaunch = try c.decodeIfPresent(Bool.self, forKey: .restoreOnLaunch) ?? true
        syncLockScreenOnApply = try c.decodeIfPresent(Bool.self, forKey: .syncLockScreenOnApply) ?? false
        launchAtLogin = try c.decodeIfPresent(Bool.self, forKey: .launchAtLogin) ?? false
    }

    var safeFps: Int {
        Self.fpsChoices.contains(fps) ? fps : 60
    }
    var safeQuality: Int {
        min(3, max(0, quality))
    }
    var qualityScale: Double {
        Self.qualityScales[safeQuality]
    }
}

final class SettingsWindow: NSWindow {
    private var prefs: Preferences
    private let onChange: (Preferences) -> Void
    private var fpsButtons = [Pill]()
    private var qualityButtons = [Pill]()
    private var audioBox: NSButton!
    private var fullscreenBox: NSButton!
    private var lowPowerBox: NSButton!
    private var previewBox: NSButton!
    private var restoreBox: NSButton!
    private var syncLockBox: NSButton!
    private var launchBox: NSButton!

    init(initial: Preferences, onChange: @escaping (Preferences) -> Void) {
        self.prefs = initial
        self.onChange = onChange
        super.init(contentRect: NSRect(x: 0, y: 0, width: 540, height: 540),
                   styleMask: [.titled, .closable, .fullSizeContentView],
                   backing: .buffered, defer: false)
        title = "Luminous · 设置"
        titlebarAppearsTransparent = true
        titleVisibility = .hidden
        isMovableByWindowBackground = true
        isReleasedWhenClosed = false
        buildUI()
        syncUI()
    }

    func load(_ next: Preferences) {
        prefs = next
        syncUI()
    }

    private func card(_ frame: NSRect, in parent: NSView) -> Surface {
        let box = Surface(frame: frame)
        box.style(surfaceColor, radius: 12)
        parent.addSubview(box)
        return box
    }

    private func buildUI() {
        let root = Surface(frame: NSRect(x: 0, y: 0, width: 540, height: 540))
        root.style(ink)
        contentView = root

        root.label("设置", NSRect(x: 24, y: 34, width: 120, height: 28), 20, .white, .bold)

        // Card 1: Render Performance (FPS & Quality)
        let perf = card(NSRect(x: 22, y: 74, width: 496, height: 154), in: root)
        perf.label("目标帧率", NSRect(x: 18, y: 14, width: 160, height: 20), 14, .white, .semibold)
        for (i, label) in Preferences.fpsLabels.enumerated() {
            let b = Pill(title: label, target: self, action: #selector(pickFps(_:)))
            b.isBordered = false
            b.tag = Preferences.fpsChoices[i]
            b.frame = NSRect(x: 18 + i * 156, y: 40, width: 148, height: 32)
            perf.addSubview(b)
            fpsButtons.append(b)
        }

        perf.label("渲染画质", NSRect(x: 18, y: 80, width: 160, height: 20), 14, .white, .semibold)
        for (i, label) in Preferences.qualityLabels.enumerated() {
            let b = Pill(title: label, target: self, action: #selector(pickQuality(_:)))
            b.isBordered = false
            b.tag = i
            b.frame = NSRect(x: 18 + i * 117, y: 106, width: 109, height: 32)
            perf.addSubview(b)
            qualityButtons.append(b)
        }

        // Card 2: Interactive, Focus, Power & Launch Strategy
        let power = card(NSRect(x: 22, y: 240, width: 496, height: 230), in: root)
        audioBox = makeToggle("启用系统音频律动与正在播放音乐胶囊", y: 14, in: power)
        fullscreenBox = makeToggle("全屏应用或游戏时自动暂停壁纸", y: 44, in: power)
        lowPowerBox = makeToggle("系统低电量模式时自动暂停壁纸", y: 74, in: power)
        previewBox = makeToggle("关闭或遮挡编辑器时暂停预览画面", y: 104, in: power)
        restoreBox = makeToggle("启动时自动恢复上次应用的桌面壁纸", y: 134, in: power)
        syncLockBox = makeToggle("应用桌面壁纸时自动同步锁屏壁纸", y: 164, in: power)
        launchBox = makeToggle("开机登录时在后台自动启动 Luminous", y: 194, in: power)

        // Footer actions
        let reset = Pill(title: "恢复默认", target: self, action: #selector(resetDefaults))
        reset.isBordered = false
        reset.frame = NSRect(x: 22, y: 492, width: 96, height: 34)
        reset.update(false)
        root.addSubview(reset)

        let done = Pill(title: "完成", target: self, action: #selector(closeSheet))
        done.isBordered = false
        done.frame = NSRect(x: 422, y: 492, width: 96, height: 34)
        done.update(true)
        root.addSubview(done)
    }

    private func makeToggle(_ title: String, y: CGFloat, in parent: NSView) -> NSButton {
        let cb = NSButton(checkboxWithTitle: title, target: self, action: #selector(toggleChanged))
        cb.frame = NSRect(x: 18, y: y, width: 460, height: 20)
        cb.font = .systemFont(ofSize: 13, weight: .semibold)
        parent.addSubview(cb)
        return cb
    }

    private func syncUI() {
        for b in fpsButtons { b.update(b.tag == prefs.safeFps) }
        for b in qualityButtons { b.update(b.tag == prefs.safeQuality) }
        audioBox.state = prefs.audioReactive ? .on : .off
        fullscreenBox.state = prefs.pauseOnFullscreen ? .on : .off
        lowPowerBox.state = prefs.pauseOnLowPower ? .on : .off
        previewBox.state = prefs.pausePreviewHidden ? .on : .off
        restoreBox.state = prefs.restoreOnLaunch ? .on : .off
        syncLockBox.state = prefs.syncLockScreenOnApply ? .on : .off
        launchBox.state = prefs.launchAtLogin ? .on : .off
    }

    private func emit() {
        syncUI()
        onChange(prefs)
    }

    @objc private func pickFps(_ sender: NSButton) {
        prefs.fps = sender.tag
        emit()
    }

    @objc private func pickQuality(_ sender: NSButton) {
        prefs.quality = sender.tag
        emit()
    }

    @objc private func toggleChanged() {
        prefs.audioReactive = audioBox.state == .on
        prefs.pauseOnFullscreen = fullscreenBox.state == .on
        prefs.pauseOnLowPower = lowPowerBox.state == .on
        prefs.pausePreviewHidden = previewBox.state == .on
        prefs.restoreOnLaunch = restoreBox.state == .on
        prefs.syncLockScreenOnApply = syncLockBox.state == .on
        prefs.launchAtLogin = launchBox.state == .on
        emit()
    }

    @objc private func resetDefaults() {
        prefs = Preferences()
        emit()
    }

    @objc private func closeSheet() {
        orderOut(nil)
    }
}
