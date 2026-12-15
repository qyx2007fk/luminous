import AppKit

struct Preferences: Codable, Equatable {
    var fps = 60
    var quality = 2
    var pauseOnLowPower = true
    var pausePreviewHidden = true
    var restoreOnLaunch = true

    static let fpsChoices = [30, 60, 120]
    static let fpsLabels = ["30 FPS 省电", "60 FPS 流畅", "120 FPS 高刷"]
    static let qualityLabels = ["省电 0.75×", "均衡 1.0×", "极清 1.5×", "超清 2.0×"]
    static let qualityScales = [0.75, 1.0, 1.5, 2.0]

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
    private var lowPowerBox: NSButton!
    private var previewBox: NSButton!
    private var restoreBox: NSButton!

    init(initial: Preferences, onChange: @escaping (Preferences) -> Void) {
        self.prefs = initial
        self.onChange = onChange
        super.init(contentRect: NSRect(x: 0, y: 0, width: 540, height: 590),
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

    private func wrapNote(_ text: String, _ frame: NSRect, in parent: NSView) {
        let field = NSTextField(wrappingLabelWithString: text)
        field.frame = frame
        field.font = .systemFont(ofSize: 12, weight: .regular)
        field.textColor = muted
        field.isEditable = false
        field.isSelectable = false
        field.drawsBackground = false
        field.isBordered = false
        parent.addSubview(field)
    }

    private func buildUI() {
        let root = Surface(frame: NSRect(x: 0, y: 0, width: 540, height: 590))
        root.style(ink)
        contentView = root

        root.label("设置", NSRect(x: 24, y: 34, width: 120, height: 28), 20, .white, .bold)
        let ver = (Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String) ?? "2.8"
        let subtitle = root.label("Luminous 流光壁纸 v\(ver)", NSRect(x: 300, y: 39, width: 216, height: 20), 12, muted)
        subtitle.alignment = .right

        // Card 1: Render Performance (FPS & Quality)
        let perf = card(NSRect(x: 22, y: 74, width: 496, height: 214), in: root)
        perf.label("目标帧率", NSRect(x: 18, y: 14, width: 160, height: 20), 14, .white, .semibold)
        for (i, label) in Preferences.fpsLabels.enumerated() {
            let b = Pill(title: label, target: self, action: #selector(pickFps(_:)))
            b.isBordered = false
            b.tag = Preferences.fpsChoices[i]
            b.frame = NSRect(x: 18 + i * 156, y: 40, width: 148, height: 32)
            perf.addSubview(b)
            fpsButtons.append(b)
        }
        wrapNote("控制动态壁纸的渲染帧率上限。60 FPS 兼顾丝滑与功耗；笔记本离电或核显办公推荐 30 FPS；高刷屏幕可选 120 FPS。",
                 NSRect(x: 18, y: 78, width: 460, height: 34), in: perf)

        perf.label("渲染画质", NSRect(x: 18, y: 118, width: 160, height: 20), 14, .white, .semibold)
        for (i, label) in Preferences.qualityLabels.enumerated() {
            let b = Pill(title: label, target: self, action: #selector(pickQuality(_:)))
            b.isBordered = false
            b.tag = i
            b.frame = NSRect(x: 18 + i * 117, y: 144, width: 109, height: 32)
            perf.addSubview(b)
            qualityButtons.append(b)
        }
        wrapNote("调整实时着色器与画布像素倍率。省电/均衡适合多屏或核显降低 GPU 占用；极清/超清在 Retina 与 4K 屏呈现最锐利细节。",
                 NSRect(x: 18, y: 182, width: 460, height: 34), in: perf)

        // Card 2: Power & Playback Strategy
        let power = card(NSRect(x: 22, y: 300, width: 496, height: 144), in: root)
        lowPowerBox = makeToggle("系统低电量模式时自动暂停壁纸",
                                 "开启低电量/省电模式时自动挂起渲染以延长续航；取消勾选则始终保持播放。",
                                 y: 14, in: power)
        previewBox = makeToggle("关闭或遮挡编辑器时暂停预览画面",
                                "编辑器退入后台或隐藏时停止编辑区预览渲染，避免与桌面壁纸双重消耗显卡。",
                                y: 58, in: power)
        restoreBox = makeToggle("启动时自动恢复上次应用的桌面壁纸",
                                "重新打开 Luminous 时自动接管桌面播放；取消勾选后仅打开主界面。",
                                y: 102, in: power)

        // Card 3: Guide & About
        let guide = card(NSRect(x: 22, y: 456, width: 496, height: 74), in: root)
        guide.label("使用提示与说明", NSRect(x: 18, y: 10, width: 200, height: 18), 13, mint, .semibold)
        wrapNote("• 所有设置即时生效并自动保存。推荐搭配：插电「60 FPS + 极清」，离电「30 FPS + 省电」。\n• 完全本地离线运行，内置壁纸默认关闭鼠标跟随；支持导入最大 8 MB 自包含 HTML 动效与图片。",
                 NSRect(x: 18, y: 32, width: 460, height: 36), in: guide)

        // Footer actions
        let reset = Pill(title: "恢复默认", target: self, action: #selector(resetDefaults))
        reset.isBordered = false
        reset.frame = NSRect(x: 22, y: 542, width: 96, height: 34)
        reset.update(false)
        root.addSubview(reset)

        let done = Pill(title: "完成", target: self, action: #selector(closeSheet))
        done.isBordered = false
        done.frame = NSRect(x: 422, y: 542, width: 96, height: 34)
        done.update(true)
        root.addSubview(done)
    }

    private func makeToggle(_ title: String, _ desc: String, y: CGFloat, in parent: NSView) -> NSButton {
        let cb = NSButton(checkboxWithTitle: title, target: self, action: #selector(toggleChanged))
        cb.frame = NSRect(x: 18, y: y, width: 460, height: 20)
        cb.font = .systemFont(ofSize: 13, weight: .semibold)
        parent.addSubview(cb)
        wrapNote(desc, NSRect(x: 38, y: y + 20, width: 440, height: 18), in: parent)
        return cb
    }

    private func syncUI() {
        for b in fpsButtons { b.update(b.tag == prefs.safeFps) }
        for b in qualityButtons { b.update(b.tag == prefs.safeQuality) }
        lowPowerBox.state = prefs.pauseOnLowPower ? .on : .off
        previewBox.state = prefs.pausePreviewHidden ? .on : .off
        restoreBox.state = prefs.restoreOnLaunch ? .on : .off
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
        prefs.pauseOnLowPower = lowPowerBox.state == .on
        prefs.pausePreviewHidden = previewBox.state == .on
        prefs.restoreOnLaunch = restoreBox.state == .on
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
