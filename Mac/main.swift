import AppKit
import UniformTypeIdentifiers

let ink = NSColor(srgbRed: 0.043, green: 0.067, blue: 0.098, alpha: 1)
let surfaceColor = NSColor(srgbRed: 0.075, green: 0.106, blue: 0.15, alpha: 1)
let control = NSColor(srgbRed: 0.133, green: 0.188, blue: 0.251, alpha: 1)
let controlBorder = NSColor(srgbRed: 0.165, green: 0.227, blue: 0.302, alpha: 1)
let muted = NSColor(srgbRed: 0.651, green: 0.71, blue: 0.78, alpha: 1)
let mint = NSColor(srgbRed: 0.486, green: 0.922, blue: 0.816, alpha: 1)
let textPrimary = NSColor(srgbRed: 0.95, green: 0.965, blue: 0.98, alpha: 1)
let pending = NSColor(srgbRed: 0.941, green: 0.745, blue: 0.478, alpha: 1)
let idleDot = NSColor(srgbRed: 0.494, green: 0.561, blue: 0.643, alpha: 1)
let staticDot = NSColor(srgbRed: 0.608, green: 0.722, blue: 0.839, alpha: 1)
let lineColor = NSColor(srgbRed: 0.153, green: 0.208, blue: 0.282, alpha: 1)
let railColor = NSColor(srgbRed: 0.051, green: 0.078, blue: 0.114, alpha: 1)
let cardColor = NSColor(srgbRed: 0.094, green: 0.137, blue: 0.184, alpha: 1)
let inspectorColor = NSColor(srgbRed: 0.059, green: 0.09, blue: 0.133, alpha: 1)
let statusColor = NSColor(srgbRed: 0.067, green: 0.102, blue: 0.145, alpha: 1)

class Surface: NSView {
    override var isFlipped: Bool { true }
}

extension NSView {
    @discardableResult
    func label(_ value: String, _ frame: NSRect, _ size: CGFloat = 14,
               _ color: NSColor = .white, _ weight: NSFont.Weight = .medium) -> NSTextField {
        let field = NSTextField(labelWithString: value)
        field.frame = frame
        field.font = .systemFont(ofSize: size, weight: weight)
        field.textColor = color
        field.lineBreakMode = .byTruncatingTail
        addSubview(field)
        return field
    }

    func style(_ color: NSColor, radius: CGFloat = 0) {
        wantsLayer = true
        layer!.backgroundColor = color.cgColor
        layer!.cornerRadius = radius
    }
}

final class Pill: NSButton {
    enum Variant { case solid, ghost }
    var variant: Variant = .solid

    func update(_ active: Bool) {
        let foreground: NSColor
        switch variant {
        case .solid:
            style(active ? mint : control, radius: 9)
            layer?.borderWidth = 1
            layer?.borderColor = (active ? mint : controlBorder).cgColor
            foreground = active ? ink : textPrimary
        case .ghost:
            style(active ? mint : .clear, radius: 9)
            layer?.borderWidth = active ? 0 : 1
            layer?.borderColor = (active ? NSColor.clear : lineColor).cgColor
            foreground = active ? ink : muted
        }
        contentTintColor = foreground
        attributedTitle = NSAttributedString(string: title, attributes: [
            .foregroundColor: foreground,
            .font: NSFont.systemFont(ofSize: 13, weight: .semibold)
        ])
    }
    override func highlight(_ flag: Bool) {
        alphaValue = flag ? 0.7 : 1
    }
}

final class App: NSObject, NSApplicationDelegate, NSWindowDelegate {
    var data = Library.read()
    var scenes: [Scene] { originals + data.saved }
    var selection = 0
    var draft = originals[0]
    var currentSchema = SceneSchema.universalDefault
    var desktops = [Desktop]()
    var mountedFrames = [NSRect]()
    var sleeping = false
    var locked = false
    var fullscreenBusy = false
    var fullscreenMonitor: FullscreenMonitor?
    var audioEngine: AudioEngine?
    var mediaEngine: MediaEngine?
    var lastMedia = MediaTelemetry.empty
    var activeImage: CGImage?
    let editor = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 990, height: 658),
                          styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
                          backing: .buffered, defer: false)
    let root = Surface(frame: NSRect(x: 0, y: 0, width: 990, height: 658))
    let rightPanel = Surface(frame: NSRect(x: 416, y: 66, width: 574, height: 592))
    let inspector = Surface()
    let tabsRail = Surface()
    let statusBar = Surface()
    let statusDot = Surface()
    let titleDot = Surface()
    let applyDot = Surface()
    let scroll = NSScrollView(frame: NSRect(x: 15, y: 144, width: 394, height: 498))
    let cards = Surface()
    var cardViews = [Surface]()
    var tiles = [NSButton]()
    var checkMarks = [Surface]()
    var options = [Pill]()
    var tabs = [Pill]()
    var tab = 0 // 0: 场景, 1: 动效, 2: 鼠标, 3: 光照
    let schemaScroll = NSScrollView()
    let schemaHost = Surface()
    var schemaValueLabels = [String: NSTextField]()
    var schemaPills = [String: [Pill]]()
    var schemaNaturalHeight: CGFloat = 150
    let pins = LightEditor()
    var labels = [NSTextField]()
    var bars = [NSSlider]()
    var values = [NSTextField]()
    let preview = Canvas(NSRect(x: 443, y: 90, width: 520, height: 292))
    var name: NSTextField!
    var titleMeta: NSTextField!
    var panelTitle: NSTextField!
    var libraryMeta: NSTextField!
    var applyState: NSTextField!
    var status: NSTextField!
    var pause: Pill!
    var settingsBtn: Pill!
    var settingsWindow: SettingsWindow?
    var importBtn: Pill!
    var resetBtn: Pill!
    var saveBtn: Pill!
    var lockBtn: Pill!
    var applyBtn: Pill!
    var fullscreenBtn: Pill!
    var exitFullscreenBtn: Pill!
    var previewFullscreen = false
    var fullscreenHiddenViews = [NSView]()
    var fullscreenKeyMonitor: Any?
    let tray = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
    var trayPause: NSMenuItem!
    var trayLockStatus: NSMenuItem!
    var trayLockDesktop: NSMenuItem!
    var trayLockRestore: NSMenuItem!
    var statusNotice: String?
    var statusNoticeToken = 0

    @discardableResult
    func button(_ text: String, _ frame: NSRect, _ action: Selector, primary: Bool = false,
                variant: Pill.Variant = .solid) -> Pill {
        let b = Pill(title: text, target: self, action: action)
        b.isBordered = false
        b.variant = variant
        b.frame = frame
        b.update(primary)
        root.addSubview(b)
        return b
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.appearance = NSAppearance(named: .darkAqua)
        let backgroundLaunch = CommandLine.arguments.contains("--background")

        let main = NSMenu()
        let appMenu = NSMenu()
        main.addItem(withTitle: "Luminous", action: nil, keyEquivalent: "").submenu = appMenu
        appMenu.addItem(withTitle: "偏好设置…", action: #selector(openSettings), keyEquivalent: ",").target = self
        appMenu.addItem(.separator())
        appMenu.addItem(withTitle: "关闭编辑器", action: #selector(hideEditor), keyEquivalent: "w").target = self
        appMenu.addItem(withTitle: "退出 Luminous", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        let edit = NSMenu()
        main.addItem(withTitle: "编辑", action: nil, keyEquivalent: "").submenu = edit
        for (key, title, action) in [("a", "全选", "selectAll:"), ("c", "复制", "copy:"), ("v", "粘贴", "paste:"), ("x", "剪切", "cut:")] {
            edit.addItem(withTitle: title, action: Selector(action), keyEquivalent: key)
        }
        NSApp.mainMenu = main
        tray.button?.image = NSImage(systemSymbolName: "mountain.2.fill", accessibilityDescription: "Luminous")
            ?? NSImage(systemSymbolName: "photo", accessibilityDescription: "Luminous")
        let menu = NSMenu()
        menu.addItem(withTitle: "打开 Luminous", action: #selector(showEditor), keyEquivalent: "").target = self
        menu.addItem(withTitle: "设置…", action: #selector(openSettings), keyEquivalent: "").target = self
        trayPause = menu.addItem(withTitle: "暂停播放", action: #selector(toggle), keyEquivalent: "")
        trayPause.target = self
        menu.addItem(withTitle: "恢复系统桌面", action: #selector(stop), keyEquivalent: "").target = self
        menu.addItem(.separator())
        let lockSubmenu = NSMenu()
        lockSubmenu.autoenablesItems = false
        trayLockStatus = lockSubmenu.addItem(withTitle: "当前锁屏：系统默认", action: nil, keyEquivalent: "")
        trayLockStatus.isEnabled = false
        lockSubmenu.addItem(.separator())
        trayLockDesktop = lockSubmenu.addItem(withTitle: "将当前桌面设为锁屏", action: #selector(setActiveDesktopAsLockScreen), keyEquivalent: "")
        trayLockDesktop.target = self
        let trayLockPick = lockSubmenu.addItem(withTitle: "从本地选图设为锁屏…", action: #selector(pickImageForLockScreen), keyEquivalent: "")
        trayLockPick.target = self
        lockSubmenu.addItem(.separator())
        trayLockRestore = lockSubmenu.addItem(withTitle: "还原原系统锁屏", action: #selector(restoreOriginalLockScreen), keyEquivalent: "")
        trayLockRestore.target = self
        let lockRoot = menu.addItem(withTitle: "锁屏壁纸", action: nil, keyEquivalent: "")
        lockRoot.submenu = lockSubmenu
        menu.addItem(.separator())
        menu.addItem(withTitle: "退出 Luminous", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        tray.menu = menu

        editor.title = "Luminous · 流光壁纸"
        editor.titlebarAppearsTransparent = true
        editor.titleVisibility = .hidden
        editor.isMovableByWindowBackground = true
        editor.isReleasedWhenClosed = false
        editor.minSize = NSSize(width: 920, height: 640)
        editor.collectionBehavior.insert(.fullScreenPrimary)
        editor.delegate = self
        editor.contentView = root
        editor.center()
        root.style(ink)
        rightPanel.style(surfaceColor)
        rightPanel.layer!.borderColor = lineColor.cgColor
        rightPanel.layer!.borderWidth = 1
        root.addSubview(rightPanel)
        let icon = NSImageView(frame: NSRect(x: 95, y: 17, width: 34, height: 34))
        icon.image = NSImage(contentsOf: assets.appendingPathComponent("icon.png"))
        root.addSubview(icon)
        root.label("Luminous", NSRect(x: 138, y: 16, width: 112, height: 28), 21, textPrimary, .bold)
        let brandDivider = Surface(frame: NSRect(x: 249, y: 22, width: 1, height: 14))
        brandDivider.style(lineColor)
        root.addSubview(brandDivider)
        root.label("流光壁纸", NSRect(x: 261, y: 20, width: 72, height: 21), 12.5, muted)
        root.label("LIGHT & MOTION", NSRect(x: 139, y: 40, width: 130, height: 12), 9.5,
                   NSColor(srgbRed: 0.38, green: 0.463, blue: 0.553, alpha: 1))
        statusBar.style(statusColor, radius: 17)
        statusBar.layer!.borderColor = lineColor.cgColor
        statusBar.layer!.borderWidth = 1
        root.addSubview(statusBar)
        statusDot.style(mint, radius: 3.5)
        root.addSubview(statusDot)
        status = root.label("", NSRect(x: 475, y: 23, width: 258, height: 22), 12.5,
                            NSColor(srgbRed: 0.8, green: 0.847, blue: 0.898, alpha: 1))
        status.alignment = .left
        settingsBtn = button("设置", NSRect(x: 787, y: 16, width: 72, height: 34), #selector(openSettings))
        pause = button("暂停播放", NSRect(x: 867, y: 16, width: 96, height: 34), #selector(toggle))
        root.label("壁纸库", NSRect(x: 24, y: 82, width: 150, height: 34), 24, textPrimary, .semibold)
        libraryMeta = root.label("", NSRect(x: 25, y: 114, width: 190, height: 17), 11.5, muted)
        importBtn = button("＋ 导入壁纸", NSRect(x: 245, y: 83, width: 132, height: 34), #selector(importImage))
        importBtn.style(NSColor(srgbRed: 0.09, green: 0.165, blue: 0.169, alpha: 1), radius: 9)
        importBtn.layer!.borderWidth = 1
        importBtn.layer!.borderColor = NSColor(srgbRed: 0.231, green: 0.443, blue: 0.427, alpha: 1).cgColor
        importBtn.attributedTitle = NSAttributedString(string: "＋ 导入壁纸", attributes: [
            .foregroundColor: NSColor(srgbRed: 0.612, green: 0.941, blue: 0.871, alpha: 1),
            .font: NSFont.systemFont(ofSize: 13, weight: .semibold)
        ])
        scroll.drawsBackground = false
        scroll.hasVerticalScroller = true
        scroll.scrollerStyle = .overlay
        scroll.documentView = cards
        root.addSubview(scroll)

        preview.layer!.cornerRadius = 16
        preview.layer!.borderWidth = 1
        preview.layer!.borderColor = controlBorder.cgColor
        preview.onSchema = { [weak self] schema in
            guard let self else { return }
            self.currentSchema = schema
            self.rebuildSchemaPanel()
            if self.tab == 0 {
                self.updateInspectorCopy()
                self.fitWorkspaceLayout(self.layoutMetrics())
            }
        }
        root.addSubview(preview)
        pins.frame = preview.frame
        pins.update = { [weak self] points in
            guard let self else { return }
            self.draft.sources = points
            self.display(nil)
        }
        root.addSubview(pins)
        name = root.label("", NSRect(x: 443, y: 332, width: 180, height: 26), 18, textPrimary, .semibold)
        titleMeta = root.label("", NSRect(x: 443, y: 358, width: 180, height: 16), 11.5, muted)
        titleDot.style(mint, radius: 3)
        root.addSubview(titleDot)
        tabsRail.style(railColor, radius: 11)
        tabsRail.layer!.borderColor = lineColor.cgColor
        tabsRail.layer!.borderWidth = 1
        root.addSubview(tabsRail)
        for (i, title) in ["场景", "动效", "鼠标", "光照"].enumerated() {
            let b = button(title, NSRect(x: 690 + i * 68, y: 336, width: 62, height: 32),
                           #selector(changeTab(_:)), variant: .ghost)
            b.tag = i
            tabs.append(b)
        }
        inspector.style(inspectorColor, radius: 14)
        inspector.layer!.borderColor = lineColor.cgColor
        inspector.layer!.borderWidth = 1
        root.addSubview(inspector)
        panelTitle = root.label("场景选项", NSRect(x: 443, y: 382, width: 60, height: 20), 13, textPrimary, .semibold)
        schemaScroll.drawsBackground = false
        schemaScroll.hasVerticalScroller = true
        schemaScroll.scrollerStyle = .overlay
        schemaScroll.documentView = schemaHost
        root.addSubview(schemaScroll)

        for i in 0..<effects.count {
            let b = button("", .zero, #selector(changeEffect(_:)))
            b.tag = i
            options.append(b)
        }
        for i in 0..<3 {
            let y = 490 + i * 34
            labels.append(root.label("", NSRect(x: 443, y: y, width: 84, height: 22), 13, muted))
            let bar = NSSlider(value: 100, minValue: 0, maxValue: 100, target: self, action: #selector(adjust))
            bar.frame = NSRect(x: 530, y: y - 2, width: 362, height: 24)
            bar.trackFillColor = mint
            bar.isContinuous = true
            root.addSubview(bar)
            bars.append(bar)
            let value = root.label("", NSRect(x: 893, y: y, width: 70, height: 22), 13)
            value.alignment = .right
            values.append(value)
        }
        resetBtn = button("重置", NSRect(x: 443, y: 596, width: 58, height: 38), #selector(reset))
        applyDot.style(pending, radius: 3)
        root.addSubview(applyDot)
        applyState = root.label("未应用", NSRect(x: 525, y: 605, width: 44, height: 18), 11.5, pending, .regular)
        saveBtn = button("保存副本", NSRect(x: 623, y: 596, width: 88, height: 38), #selector(saveCopy))
        lockBtn = button("锁屏壁纸 ▾", NSRect(x: 719, y: 596, width: 102, height: 38), #selector(openLockScreenMenu(_:)))
        applyBtn = button("应用到桌面", NSRect(x: 829, y: 596, width: 122, height: 38), #selector(apply), primary: true)
        fullscreenBtn = button("全屏预览", .zero, #selector(enterFullscreenPreview))
        fullscreenBtn.style(NSColor(srgbRed: 0.043, green: 0.067, blue: 0.098, alpha: 0.76), radius: 9)
        fullscreenBtn.layer!.borderWidth = 1
        fullscreenBtn.layer!.borderColor = NSColor(srgbRed: 0.353, green: 0.451, blue: 0.545, alpha: 1).cgColor
        fullscreenBtn.attributedTitle = NSAttributedString(string: "全屏预览", attributes: [
            .foregroundColor: textPrimary,
            .font: NSFont.systemFont(ofSize: 12, weight: .semibold)
        ])
        fullscreenBtn.toolTip = "在窗口内全屏预览当前壁纸（F11）"
        exitFullscreenBtn = button("退出全屏预览  Esc", .zero, #selector(exitFullscreenPreview), primary: true)
        exitFullscreenBtn.isHidden = true

        // Sync launchAtLogin flag with actual LaunchAgent file state
        if data.config.launchAtLogin != LaunchAgent.isEnabled {
            data.config.launchAtLogin = LaunchAgent.isEnabled
        }

        buildCards()
        layoutEditor()
        preview.applyPreferences(data.config)
        if let current = data.active {
            selection = scenes.firstIndex(where: { $0.file == current.file && $0.name == current.name }) ?? 0
        }
        select(selection)
        var restoredDesktop = false
        if data.config.restoreOnLaunch, let current = data.active, let image = current.picture(size: 3840) {
            draft = current
            activeImage = image
            display(image)
            mount()
            restoredDesktop = true
        }
        if !backgroundLaunch || !restoredDesktop {
            showEditor()
        }

        fullscreenMonitor = FullscreenMonitor { [weak self] active in
            guard let self else { return }
            self.fullscreenBusy = active
            self.refresh()
        }
        audioEngine = AudioEngine { [weak self] frame in
            guard let self else { return }
            self.preview.sendAudio(frame)
            self.desktops.forEach { $0.canvas.sendAudio(frame) }
        }
        mediaEngine = MediaEngine { [weak self] info in
            guard let self else { return }
            self.lastMedia = info
            self.preview.sendMedia(info)
            self.desktops.forEach { $0.canvas.sendMedia(info) }
        }

        let center = NotificationCenter.default
        center.addObserver(self, selector: #selector(screenParametersChanged), name: NSApplication.didChangeScreenParametersNotification, object: nil)
        center.addObserver(self, selector: #selector(refresh), name: .NSProcessInfoPowerStateDidChange, object: nil)
        let workspace = NSWorkspace.shared.notificationCenter
        workspace.addObserver(self, selector: #selector(sleepScreen), name: NSWorkspace.screensDidSleepNotification, object: nil)
        workspace.addObserver(self, selector: #selector(wakeScreen), name: NSWorkspace.screensDidWakeNotification, object: nil)
        workspace.addObserver(self, selector: #selector(lockScreen), name: NSWorkspace.sessionDidResignActiveNotification, object: nil)
        workspace.addObserver(self, selector: #selector(unlockScreen), name: NSWorkspace.sessionDidBecomeActiveNotification, object: nil)
        let distributed = DistributedNotificationCenter.default()
        distributed.addObserver(self, selector: #selector(lockScreen), name: .init("com.apple.screenIsLocked"), object: nil)
        distributed.addObserver(self, selector: #selector(unlockScreen), name: .init("com.apple.screenIsUnlocked"), object: nil)
        fullscreenKeyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard let self, self.editor.isKeyWindow else { return event }
            if event.keyCode == 53 && self.previewFullscreen {
                self.exitFullscreenPreview()
                return nil
            }
            if event.keyCode == 103 && !event.isARepeat {
                if self.previewFullscreen {
                    self.exitFullscreenPreview()
                } else {
                    self.enterFullscreenPreview()
                }
                return nil
            }
            return event
        }
        refresh()
    }

    func applicationWillTerminate(_ notification: Notification) {
        if let monitor = fullscreenKeyMonitor {
            NSEvent.removeMonitor(monitor)
            fullscreenKeyMonitor = nil
        }
    }

    func layoutMetrics() -> (w: CGFloat, h: CGFloat, splitX: CGFloat, rx: CGFloat, rw: CGFloat) {
        let size = editor.contentLayoutRect.size
        let w = max(920, size.width)
        let h = max(640, size.height)
        // Match the Windows sidebar: width is quantized to whole card columns
        // (176px card + 14px gutter) so larger windows add cards rather than
        // leaving a partial empty column beside the library.
        let target = floor(w * 0.42)
        let columns = max(2, Int((target - 30) / 190))
        let splitX = 30 + CGFloat(columns) * 190
        let rx = splitX + 24
        let rw = w - splitX - 48
        return (w, h, splitX, rx, rw)
    }

    func layoutCards() {
        let scrollW = max(382, scroll.frame.width)
        let cols = max(2, Int((scrollW - 6) / 190))
        let rows = (cardViews.count + cols - 1) / cols
        cards.frame = NSRect(x: 0, y: 0, width: scrollW, height: max(scroll.frame.height, CGFloat(rows * 160 + 8)))
        for (i, card) in cardViews.enumerated() {
            let x = 5 + (i % cols) * 190
            let y = 2 + (i / cols) * 160
            card.frame = NSRect(x: x, y: y, width: 176, height: 146)
        }
    }

    func fitWorkspaceLayout(_ m: (w: CGFloat, h: CGFloat, splitX: CGFloat, rx: CGFloat, rw: CGFloat)) {
        if previewFullscreen {
            layoutFullscreenPreview()
            return
        }
        // Baseline proportions stay untouched on default/minimum windows.
        // Extra height first makes the inspector fit its menu exactly, then
        // returns to the preview so no empty strip is left below the panel.
        let previewMin = min(300, max(200, m.h - 420))
        let available = m.h - 224
        let desired = tab == 0 ? schemaNaturalHeight + 44 : 196
        var inspectorH = desired + previewMin <= available ? desired : available - previewMin
        inspectorH = max(120, min(inspectorH, available - 120))
        let previewH = max(120, available - inspectorH)
        preview.frame = NSRect(x: m.rx, y: 82, width: m.rw, height: previewH)
        preview.needsLayout = true
        preview.layoutSubtreeIfNeeded()
        pins.frame = preview.frame

        let titleTop = 82 + previewH + 12
        let tabW: CGFloat = 62
        let tabGap: CGFloat = 6
        let tabsTotal = CGFloat(tabs.count) * tabW + CGFloat(tabs.count - 1) * tabGap
        let railW = tabsTotal + 6
        let tabsX = m.rx + m.rw - railW
        tabsRail.frame = NSRect(x: tabsX, y: titleTop + 2, width: railW, height: 38)
        let nameWidth = max(80, tabsX - m.rx - 14)
        name.frame = NSRect(x: m.rx, y: titleTop - 1, width: nameWidth, height: 26)
        titleMeta.frame = NSRect(x: m.rx + 12, y: titleTop + 24,
                                 width: max(60, nameWidth - 12), height: 16)
        titleDot.frame = NSRect(x: m.rx, y: titleTop + 29, width: 6, height: 6)
        for (i, b) in tabs.enumerated() {
            b.frame = NSRect(x: tabsX + 3 + CGFloat(i) * (tabW + tabGap), y: titleTop + 5,
                             width: tabW, height: 32)
        }
        let inspectorTop = titleTop + 54
        inspector.frame = NSRect(x: m.rx, y: inspectorTop, width: m.rw, height: inspectorH)
        panelTitle.frame = NSRect(x: m.rx + 16, y: inspectorTop + 9, width: 60, height: 19)
        schemaScroll.frame = NSRect(x: m.rx + 14, y: inspectorTop + 32, width: m.rw - 28,
                                    height: max(1, inspectorH - 44))
        if tab == 0 {
            schemaHost.frame = NSRect(x: 0, y: 0, width: schemaScroll.frame.width,
                                      height: max(schemaScroll.frame.height, schemaNaturalHeight))
        }
        fullscreenBtn.frame = NSRect(x: preview.frame.maxX - 96, y: preview.frame.minY + 12,
                                     width: 84, height: 30)
    }

    func layoutFullscreenPreview() {
        preview.frame = root.bounds
        preview.needsLayout = true
        preview.layoutSubtreeIfNeeded()
        exitFullscreenBtn.frame = NSRect(x: root.bounds.width - 176, y: 18, width: 154, height: 36)
    }

    @objc func enterFullscreenPreview() {
        guard !previewFullscreen else { return }
        previewFullscreen = true
        fullscreenHiddenViews = root.subviews.filter {
            $0 !== preview && $0 !== exitFullscreenBtn && !$0.isHidden
        }
        for view in root.subviews where view !== preview && view !== exitFullscreenBtn {
            view.isHidden = true
        }
        exitFullscreenBtn.isHidden = false
        root.addSubview(exitFullscreenBtn, positioned: .above, relativeTo: nil)
        preview.layer!.cornerRadius = 0
        preview.layer!.borderWidth = 0
        preview.editingLights = false
        layoutFullscreenPreview()
        editor.makeFirstResponder(exitFullscreenBtn)
        refresh()
    }

    @objc func exitFullscreenPreview() {
        guard previewFullscreen else { return }
        previewFullscreen = false
        for view in fullscreenHiddenViews { view.isHidden = false }
        fullscreenHiddenViews = []
        exitFullscreenBtn.isHidden = true
        preview.layer!.cornerRadius = 16
        preview.layer!.borderWidth = 1
        preview.layer!.borderColor = controlBorder.cgColor
        preview.editingLights = tab == 3
        layoutEditor()
        editor.makeFirstResponder(fullscreenBtn)
    }

    func layoutEditor() {
        guard pause != nil else { return }
        let m = layoutMetrics()
        root.frame = NSRect(x: 0, y: 0, width: m.w, height: m.h)
        if previewFullscreen {
            layoutFullscreenPreview()
            return
        }
        rightPanel.frame = NSRect(x: m.splitX, y: 66, width: m.w - m.splitX, height: m.h - 66)
        pause.frame = NSRect(x: m.w - 123, y: 16, width: 96, height: 34)
        settingsBtn.frame = NSRect(x: m.w - 203, y: 16, width: 72, height: 34)
        let statusW: CGFloat = 300
        let statusX = m.w - 203 - 12 - statusW
        statusBar.frame = NSRect(x: statusX, y: 16, width: statusW, height: 34)
        statusDot.frame = NSRect(x: statusX + 14, y: 29, width: 7, height: 7)
        status.frame = NSRect(x: statusX + 29, y: 23, width: statusW - 42, height: 22)
        importBtn.frame = NSRect(x: m.splitX - 152, y: 83, width: 132, height: 34)
        libraryMeta.frame = NSRect(x: 25, y: 114, width: 190, height: 17)
        scroll.frame = NSRect(x: 15, y: 143, width: m.splitX - 22, height: m.h - 161)
        layoutCards()

        fitWorkspaceLayout(m)
        let footerY = m.h - 62
        resetBtn.frame = NSRect(x: m.rx, y: footerY, width: 58, height: 38)
        applyDot.frame = NSRect(x: m.rx + 70, y: footerY + 16, width: 6, height: 6)
        applyState.frame = NSRect(x: m.rx + 82, y: footerY + 10, width: 44, height: 18)
        saveBtn.frame = NSRect(x: m.rx + m.rw - 328, y: footerY, width: 88, height: 38)
        lockBtn.frame = NSRect(x: m.rx + m.rw - 232, y: footerY, width: 102, height: 38)
        applyBtn.frame = NSRect(x: m.rx + m.rw - 122, y: footerY, width: 122, height: 38)
        tools()
    }

    func sceneKey(_ scene: Scene) -> String {
        if let id = scene.id { return "s:" + id }
        return "b:" + scene.file
    }

    func isPinned(_ scene: Scene, in library: Library) -> Bool {
        if scene.id == nil { return (library.pinnedBuiltins ?? []).contains(scene.file) }
        return scene.isPinned
    }

    func normalizedOrder(_ library: inout Library) -> [String] {
        var map = [String: Scene]()
        for scene in originals { map[sceneKey(scene)] = scene }
        for index in library.saved.indices {
            if library.saved[index].id == nil { library.saved[index].id = UUID().uuidString }
            let scene = library.saved[index]
            map[sceneKey(scene)] = scene
        }
        var keys = [String]()
        var seen = Set<String>()
        for key in library.order ?? [] where map[key] != nil {
            if seen.insert(key).inserted { keys.append(key) }
        }
        let pinnedFiles = library.pinnedBuiltins ?? []
        var builtinSeen = Set<String>()
        var fallback = [Scene]()
        fallback.append(contentsOf: library.saved.filter { $0.isPinned })
        for file in pinnedFiles where !builtinSeen.contains(file) {
            if let scene = originals.first(where: { $0.file == file }) {
                builtinSeen.insert(file)
                fallback.append(scene)
            }
        }
        let pinnedSet = Set(pinnedFiles)
        fallback.append(contentsOf: originals.filter { !pinnedSet.contains($0.file) })
        fallback.append(contentsOf: library.saved.filter { !$0.isPinned })
        for scene in fallback {
            let key = sceneKey(scene)
            if seen.insert(key).inserted { keys.append(key) }
        }
        let pinnedKeys = keys.filter { key in
            guard let scene = map[key] else { return false }
            return isPinned(scene, in: library)
        }
        let unpinnedKeys = keys.filter { key in
            guard let scene = map[key] else { return false }
            return !isPinned(scene, in: library)
        }
        if library.pinnedOrder == nil {
            // Legacy data had a single display order. Seed the pin order from
            // it and restore each pinned key to the closest remembered base
            // slot so unpinning falls back to its original position.
            var rebuilt = unpinnedKeys
            for key in pinnedKeys {
                guard let scene = map[key] else { continue }
                if scene.id != nil {
                    rebuilt.append(key)
                    continue
                }
                let originalIndex = originals.firstIndex(where: { $0.file == scene.file }) ?? Int.max
                var insertAt = rebuilt.count
                for (index, otherKey) in rebuilt.enumerated() {
                    guard let other = map[otherKey], !isPinned(other, in: library) else { continue }
                    if other.id != nil { insertAt = index; break }
                    let otherIndex = originals.firstIndex(where: { $0.file == other.file }) ?? Int.max
                    if otherIndex > originalIndex { insertAt = index; break }
                }
                rebuilt.insert(key, at: insertAt)
            }
            library.order = rebuilt
            library.pinnedOrder = pinnedKeys
        } else {
            var pinOrder = [String]()
            var pinSeen = Set<String>()
            for key in library.pinnedOrder ?? [] {
                guard let scene = map[key], isPinned(scene, in: library), pinSeen.insert(key).inserted else { continue }
                pinOrder.append(key)
            }
            for key in pinnedKeys where pinSeen.insert(key).inserted {
                pinOrder.append(key)
            }
            var order = [String]()
            var orderSeen = Set<String>()
            for key in library.order ?? [] where map[key] != nil {
                if orderSeen.insert(key).inserted { order.append(key) }
            }
            for key in keys where orderSeen.insert(key).inserted {
                order.append(key)
            }
            library.pinnedOrder = pinOrder
            library.order = order
        }
        var display = [String]()
        var displayed = Set<String>()
        for key in library.pinnedOrder ?? [] {
            guard let scene = map[key], isPinned(scene, in: library), displayed.insert(key).inserted else { continue }
            display.append(key)
        }
        for key in library.order ?? [] {
            guard let scene = map[key], !isPinned(scene, in: library), displayed.insert(key).inserted else { continue }
            display.append(key)
        }
        return display
    }

    func sceneForKey(_ key: String) -> Scene? {
        if key.hasPrefix("s:") {
            let id = String(key.dropFirst(2))
            return data.saved.first(where: { $0.id == id })
        }
        if key.hasPrefix("b:") {
            let file = String(key.dropFirst(2))
            return originals.first(where: { $0.file == file })
        }
        return nil
    }

    func canReorder(_ dragged: Scene, onto target: Scene) -> Bool {
        return sceneKey(dragged) != sceneKey(target)
            && isPinned(dragged, in: data) == isPinned(target, in: data)
    }

    func reorderScene(draggedKey key: String, target: Scene, after: Bool) {
        guard let dragged = sceneForKey(key), canReorder(dragged, onto: target) else { return }
        let targetKey = sceneKey(target)
        var next = data
        _ = normalizedOrder(&next)
        let pinned = isPinned(dragged, in: next)
        var keys = pinned ? (next.pinnedOrder ?? []) : (next.order ?? [])
        guard let sourceIndex = keys.firstIndex(of: key) else { return }
        keys.remove(at: sourceIndex)
        guard let targetIndex = keys.firstIndex(of: targetKey) else { return }
        keys.insert(key, at: after ? targetIndex + 1 : targetIndex)
        if pinned { next.pinnedOrder = keys } else { next.order = keys }
        do {
            try next.write()
            data = next
        } catch {
            report(error)
            return
        }
        buildCards()
        applySelectionVisual()
    }

    func buildCards() {
        cards.subviews = []
        cardViews = []
        tiles = []
        checkMarks = []
        libraryMeta.stringValue = "\(scenes.count) 款壁纸  ·  我的 \(data.saved.count)"
        let orderedKeys = normalizedOrder(&data)
        var sceneMap = [String: Scene]()
        for scene in originals { sceneMap[sceneKey(scene)] = scene }
        for scene in data.saved { sceneMap[sceneKey(scene)] = scene }
        var entries: [(scene: Scene, canonical: Int, savedIndex: Int?, isBuiltin: Bool, pinned: Bool)] = []
        for key in orderedKeys {
            guard let scene = sceneMap[key] else { continue }
            if let id = scene.id, let savedIndex = data.saved.firstIndex(where: { $0.id == id }) {
                entries.append((scene, originals.count + savedIndex, savedIndex, false, isPinned(scene, in: data)))
            } else if let originalIndex = originals.firstIndex(where: { $0.file == scene.file }) {
                entries.append((scene, originalIndex, nil, true, isPinned(scene, in: data)))
            }
        }
        for entry in entries {
            let scene = entry.scene
            let card = Surface(frame: NSRect(x: 0, y: 0, width: 176, height: 146))
            card.style(cardColor, radius: 13)
            card.layer!.borderWidth = 0
            card.layer!.borderColor = NSColor.clear.cgColor
            cards.addSubview(card)
            cardViews.append(card)
            let picture = NSView(frame: NSRect(x: 5, y: 5, width: 166, height: 100))
            picture.style(ink, radius: 9)
            picture.layer!.masksToBounds = true
            picture.layer!.contentsGravity = .resizeAspectFill
            picture.layer!.contents = scene.picture(size: 640)
            card.addSubview(picture)
            card.label(scene.name, NSRect(x: 11, y: 113, width: 107, height: 21), 12.5, textPrimary, .semibold)
            let badgeText: String
            if scene.isVideo { badgeText = "视频" }
            else if scene.isPackage { badgeText = "场景包" }
            else if scene.isVivifiedPhoto { badgeText = "活体" }
            else if scene.isWeb { badgeText = entry.isBuiltin ? (scene.name.hasPrefix("摸鱼") ? "摸鱼" : "旗舰") : "HTML" }
            else { badgeText = effects[scene.effect] }
            let badge = card.label(badgeText,
                                   NSRect(x: 118, y: 114, width: 50, height: 19), 12,
                                   scene.isDynamic ? mint : muted)
            badge.alignment = .right
            let mark = Surface(frame: NSRect(x: 148, y: 7, width: 20, height: 20))
            mark.style(mint, radius: 10)
            let tick = mark.label("✓", NSRect(x: 0, y: 2, width: 20, height: 16), 11, ink, .bold)
            tick.alignment = .center
            mark.isHidden = true
            card.addSubview(mark)
            checkMarks.append(mark)
            if entry.pinned {
                let pinBadge = Surface(frame: NSRect(x: 9, y: 9, width: 38, height: 20))
                pinBadge.style(NSColor(srgbRed: 0.047, green: 0.141, blue: 0.145, alpha: 0.9), radius: 10)
                pinBadge.layer!.borderWidth = 1
                pinBadge.layer!.borderColor = NSColor(srgbRed: 0.361, green: 0.769, blue: 0.702, alpha: 0.65).cgColor
                let pinLabel = pinBadge.label("置顶", NSRect(x: 0, y: 2, width: 38, height: 15),
                                             10.5, mint, .semibold)
                pinLabel.alignment = .center
                card.addSubview(pinBadge)
            }
            let dropLine = Surface(frame: NSRect(x: 6, y: 1, width: 164, height: 3))
            dropLine.style(mint, radius: 1.5)
            dropLine.isHidden = true
            card.addSubview(dropLine)
            let hit = CardButton(frame: card.bounds)
            hit.target = self
            hit.action = #selector(pick(_:))
            hit.frame = card.bounds
            hit.tag = entry.canonical
            hit.toolTip = scene.name
            hit.isBordered = false
            hit.setAccessibilityLabel(scene.name)
            let menu = NSMenu()
            menu.autoenablesItems = false
            if let savedIndex = entry.savedIndex {
                let pin = NSMenuItem(title: scene.isPinned ? "取消置顶" : "置顶",
                                     action: #selector(togglePinFromMenu(_:)), keyEquivalent: "")
                pin.tag = savedIndex
                pin.target = self
                menu.addItem(pin)
                let rename = NSMenuItem(title: "重命名…",
                                        action: #selector(renameFromMenu(_:)), keyEquivalent: "")
                rename.tag = savedIndex
                rename.target = self
                menu.addItem(rename)
                menu.addItem(.separator())
                let delete = NSMenuItem(title: "删除壁纸",
                                        action: #selector(deleteFromMenu(_:)), keyEquivalent: "")
                delete.tag = savedIndex
                delete.target = self
                menu.addItem(delete)
            } else {
                let pin = NSMenuItem(title: entry.pinned ? "取消置顶" : "置顶",
                                     action: #selector(togglePinFromMenu(_:)), keyEquivalent: "")
                pin.tag = -(entry.canonical + 1)
                pin.target = self
                menu.addItem(pin)
                let rename = NSMenuItem(title: "重命名…", action: nil, keyEquivalent: "")
                rename.isEnabled = false
                menu.addItem(rename)
                menu.addItem(.separator())
                let delete = NSMenuItem(title: "删除壁纸", action: nil, keyEquivalent: "")
                delete.isEnabled = false
                menu.addItem(delete)
            }
            hit.menu = menu
            let dragSceneKey = sceneKey(scene)
            hit.dragKey = { dragSceneKey }
            hit.canAcceptDrop = { [weak self] pasteboard in
                guard let self, let key = pasteboard.string(forType: .luminousWallpaper),
                      let dragged = self.sceneForKey(key) else { return false }
                return self.canReorder(dragged, onto: scene)
            }
            hit.performDrop = { [weak self] pasteboard, after in
                guard let self, let key = pasteboard.string(forType: .luminousWallpaper),
                      let dragged = self.sceneForKey(key), self.canReorder(dragged, onto: scene) else { return false }
                DispatchQueue.main.async { self.reorderScene(draggedKey: key, target: scene, after: after) }
                return true
            }
            hit.dropIndicator = { [weak dropLine, weak card] after in
                guard let dropLine, let card else { return }
                if let after {
                    let y = after ? card.bounds.height - 4 : 1
                    dropLine.frame = NSRect(x: 6, y: y, width: card.bounds.width - 12, height: 3)
                    dropLine.isHidden = false
                } else {
                    dropLine.isHidden = true
                }
            }
            card.addSubview(hit)
            tiles.append(hit)
        }
        layoutCards()
    }

    @objc func pick(_ sender: NSButton) { select(sender.tag) }
    @objc func reset() { select(selection) }

    func select(_ i: Int) {
        selection = i
        pins.selected = 0
        draft = scenes[i]
        tab = draft.isDynamic ? 0 : 1
        preview.editingLights = false
        currentSchema = draft.isDynamic ? .universalDefault : SceneSchema(interactive: false, controls: [])
        applySelectionVisual()
        display(draft.picture(size: 2560))
    }

    func applySelectionVisual() {
        guard selection >= 0 && selection < scenes.count else { return }
        var target: NSView?
        for (index, b) in tiles.enumerated() {
            let active = b.tag == selection
            b.superview?.layer?.borderColor = (active ? mint : NSColor.clear).cgColor
            b.superview?.layer?.borderWidth = active ? 2 : 0
            if index < checkMarks.count { checkMarks[index].isHidden = !active }
            if active { target = b.superview }
        }
        if let target { cards.scrollToVisible(target.frame) }
    }

    func display(_ image: CGImage?) {
        name.stringValue = draft.name
        let kind = selection < originals.count ? "内置精选" : "我的壁纸"
        let nature: String
        if draft.isVideo { nature = "视频" }
        else if draft.isPackage { nature = "场景包" }
        else if draft.isVivifiedPhoto { nature = "2.5D 活体" }
        else if draft.isDynamic { nature = "动态" }
        else { nature = "静态" }
        titleMeta.stringValue = "\(kind)  ·  \(nature)"
        titleDot.layer?.backgroundColor = (draft.isDynamic ? mint : staticDot).cgColor
        preview.render(draft, image: image)
        tools()
        refresh()
    }

    @objc func changeTab(_ sender: NSButton) {
        tab = sender.tag
        preview.editingLights = tab == 3
        tools()
    }

    func rebuildSchemaPanel() {
        schemaHost.subviews = []
        schemaValueLabels = [:]
        schemaPills = [:]
        let w = max(300, schemaScroll.frame.width)

        if currentSchema.controls.isEmpty {
            schemaHost.frame = NSRect(x: 0, y: 0, width: w, height: max(schemaScroll.frame.height, 136))
            let vivified = draft.isVivifiedPhoto
            let staticPhoto = draft.isStaticPhoto && !vivified
            let boxHeight: CGFloat = (vivified || staticPhoto) ? 124 : 96
            let box = Surface(frame: NSRect(x: 0, y: 2, width: w, height: boxHeight))
            box.style(cardColor, radius: 12)
            box.layer!.borderColor = lineColor.cgColor
            box.layer!.borderWidth = 1
            schemaHost.addSubview(box)
            let title: String
            let body: String
            if vivified {
                title = "2.5D 活体画境已开启"
                body = "专属场景选项载入后可继续细调；也可以先切回静态图片模式。"
            } else if staticPhoto {
                title = "让这张照片动起来"
                body = "加入 2.5D 景深视差、玻璃雨滴、丁达尔光束与景深时钟，让静态画面拥有呼吸感。"
            } else {
                title = "此壁纸没有专属场景选项"
                body = "可以继续在「动效」「鼠标」和「光照」中调整画面气质。"
            }
            box.label(title, NSRect(x: 14, y: 11, width: w - 28, height: 20), 13,
                      (vivified || staticPhoto) ? mint : textPrimary, .semibold)
            let note = NSTextField(wrappingLabelWithString: body)
            note.frame = NSRect(x: 14, y: 35, width: w - 28, height: 38)
            note.font = .systemFont(ofSize: 12)
            note.textColor = muted
            note.isEditable = false
            note.isSelectable = false
            note.drawsBackground = false
            note.isBordered = false
            box.addSubview(note)
            if staticPhoto {
                let vivBtn = Pill(title: "开启 2.5D 活体画境", target: self, action: #selector(enableVivify))
                vivBtn.isBordered = false
                vivBtn.frame = NSRect(x: 14, y: 80, width: 176, height: 30)
                vivBtn.update(true)
                box.addSubview(vivBtn)
            } else if vivified {
                let backBtn = Pill(title: "切回静态图片模式", target: self, action: #selector(disableVivify))
                backBtn.isBordered = false
                backBtn.frame = NSRect(x: 14, y: 80, width: 148, height: 28)
                backBtn.update(false)
                box.addSubview(backBtn)
            }
            schemaNaturalHeight = boxHeight + 6
            return
        }

        var y: CGFloat = 4
        let props = draft.sceneProps
        for ctrl in currentSchema.controls {
            let val = props[ctrl.id] ?? ctrl.defaultValue
            switch ctrl.type {
            case "toggle":
                schemaHost.label(ctrl.label, NSRect(x: 0, y: y + 6, width: 120, height: 22), 13, muted)
                let on = val == "1" || val == "true"
                let btn = Pill(title: on ? "已开启" : "已关闭", target: self, action: #selector(schemaToggleClicked(_:)))
                btn.isBordered = false
                btn.identifier = NSUserInterfaceItemIdentifier(ctrl.id)
                btn.frame = NSRect(x: 92, y: y + 2, width: 88, height: 28)
                btn.update(on)
                schemaHost.addSubview(btn)
                y += 38

            case "select":
                let opts = ctrl.options ?? []
                schemaHost.label(ctrl.label, NSRect(x: 0, y: y + 6, width: 84, height: 22), 13, muted)
                let activeIdx = Int(val) ?? 0
                let areaW = max(200, w - 92)
                let count = max(1, opts.count)
                let gap: CGFloat = 6
                let pillW = floor((areaW - CGFloat(count - 1) * gap) / CGFloat(count))
                var rowPills = [Pill]()
                for (idx, opt) in opts.enumerated() {
                    let p = Pill(title: opt, target: self, action: #selector(schemaSelectClicked(_:)))
                    p.isBordered = false
                    p.identifier = NSUserInterfaceItemIdentifier(ctrl.id)
                    p.tag = idx
                    p.frame = NSRect(x: 92 + CGFloat(idx) * (pillW + gap), y: y + 2, width: pillW, height: 28)
                    p.update(idx == activeIdx)
                    schemaHost.addSubview(p)
                    rowPills.append(p)
                }
                schemaPills[ctrl.id] = rowPills
                y += 38

            case "slider":
                let minV = Double(ctrl.min ?? 0)
                let maxV = Double(ctrl.max ?? 100)
                let curV = Double(val) ?? Double(ctrl.defaultValue) ?? minV
                schemaHost.label(ctrl.label, NSRect(x: 0, y: y + 5, width: 84, height: 22), 13, muted)
                let slider = NSSlider(value: curV, minValue: minV, maxValue: maxV, target: self, action: #selector(schemaSliderChanged(_:)))
                slider.identifier = NSUserInterfaceItemIdentifier(ctrl.id)
                slider.frame = NSRect(x: 92, y: y + 3, width: max(140, w - 166), height: 24)
                slider.trackFillColor = mint
                slider.isContinuous = true
                schemaHost.addSubview(slider)
                let valField = schemaHost.label("\(Int(round(curV)))%", NSRect(x: w - 68, y: y + 5, width: 64, height: 22), 13)
                valField.alignment = .right
                valField.textColor = textPrimary
                schemaValueLabels[ctrl.id] = valField
                y += 36

            default:
                break
            }
        }
        if draft.isVivifiedPhoto {
            let backBtn = Pill(title: "切回静态图片模式", target: self, action: #selector(disableVivify))
            backBtn.isBordered = false
            backBtn.frame = NSRect(x: 0, y: y + 4, width: 150, height: 28)
            backBtn.update(false)
            schemaHost.addSubview(backBtn)
            y += 38
        }
        schemaNaturalHeight = y + 6
        schemaHost.frame = NSRect(x: 0, y: 0, width: w,
                                  height: max(schemaScroll.frame.height, schemaNaturalHeight))
    }

    @objc func enableVivify() {
        draft.vivify = true
        tab = 0
        display(nil)
    }

    @objc func disableVivify() {
        draft.vivify = false
        currentSchema = SceneSchema(interactive: false, controls: [])
        display(draft.picture(size: 2560))
    }

    private func setDraftProp(_ key: String, _ value: String) {
        var next = draft.sceneProps
        next[key] = value
        draft.props = next
        preview.setSceneProps(next)
        syncApplyState()
    }

    func syncApplyState() {
        guard applyState != nil else { return }
        let applied = !desktops.isEmpty && isMatchingActive(draft)
        let color = applied ? mint : pending
        applyDot.layer?.backgroundColor = color.cgColor
        applyState.stringValue = applied ? "已应用" : "未应用"
        applyState.textColor = color
    }

    func updateInspectorCopy() {
        guard panelTitle != nil else { return }
        panelTitle.stringValue = tab == 0 ? "场景选项" : tab == 1 ? "氛围动效"
            : tab == 2 ? "鼠标交互" : "光照氛围"
    }

    @objc func schemaToggleClicked(_ sender: Pill) {
        guard let key = sender.identifier?.rawValue else { return }
        let cur = draft.sceneProps[key] ?? "0"
        let nextOn = !(cur == "1" || cur == "true")
        sender.title = nextOn ? "已开启" : "已关闭"
        sender.update(nextOn)
        setDraftProp(key, nextOn ? "1" : "0")
    }

    @objc func schemaSelectClicked(_ sender: Pill) {
        guard let key = sender.identifier?.rawValue else { return }
        if let row = schemaPills[key] {
            for p in row { p.update(p.tag == sender.tag) }
        }
        setDraftProp(key, "\(sender.tag)")
    }

    @objc func schemaSliderChanged(_ sender: NSSlider) {
        guard let key = sender.identifier?.rawValue else { return }
        let v = sender.integerValue
        schemaValueLabels[key]?.stringValue = "\(v)%"
        setDraftProp(key, "\(v)")
    }

    func tools() {
        let m = layoutMetrics()
        updateInspectorCopy()
        for t in tabs { t.update(t.tag == tab) }
        pins.isHidden = tab != 3
        pins.show(draft, image: preview.sourceImage)

        let isSchemaTab = tab == 0
        schemaScroll.isHidden = !isSchemaTab
        if isSchemaTab {
            for b in options { b.isHidden = true }
            for i in 0...2 {
                bars[i].isHidden = true
                labels[i].isHidden = true
                values[i].isHidden = true
            }
            rebuildSchemaPanel()
            fitWorkspaceLayout(m)
            syncApplyState()
            return
        }

        fitWorkspaceLayout(m)
        let sub = tab - 1 // 0: 动效, 1: 鼠标, 2: 光照
        let c = draft.controls
        let names = [effects, trails, lights][sub]
        let point = pins.sources.isEmpty ? PointLight() : pins.sources[pins.selected]
        let choice = [draft.effect, c.trail, pins.sources.isEmpty ? -1 : point.tone][sub]
        let columns = sub == 0 ? 6 : 5
        let contentX = m.rx + 14
        let contentW = m.rw - 28
        let contentTop = inspector.frame.minY + 32
        let step = floor((contentW + 8) / CGFloat(columns))
        let optionsY = contentTop
        for (i, b) in options.enumerated() {
            b.isHidden = i >= names.count
            guard !b.isHidden else { continue }
            b.isEnabled = sub != 2 || i != 0 || !pins.sources.isEmpty
            b.title = names[i]
            b.frame = NSRect(x: contentX + CGFloat(i % columns) * step,
                             y: optionsY + CGFloat(i / columns) * 34,
                             width: step - 8, height: 30)
            b.update(i == choice)
        }
        let captions = [["动效速度", "粒子强度"], ["轨迹大小", "轨迹长度", "视角跟随"], ["光照强度", "光照范围", "画面亮度"]][sub]
        let settings = [[draft.speed, draft.strength], [c.size, c.length, c.depth], [point.power, point.reach, draft.light]][sub]
        let optionRows = sub == 0 ? 2 : 1
        let barsBaseY = contentTop + CGFloat(optionRows) * 34 + 4
        for i in 0...2 {
            let hidden = i >= settings.count
            bars[i].isEnabled = sub != 2 || i == 2 || !pins.sources.isEmpty
            bars[i].isHidden = hidden
            labels[i].isHidden = hidden
            values[i].isHidden = hidden
            guard !hidden else { continue }
            let row = barsBaseY + CGFloat(i * 32)
            labels[i].frame = NSRect(x: contentX, y: row, width: 84, height: 22)
            bars[i].frame = NSRect(x: contentX + 84, y: row - 1, width: max(160, contentW - 152), height: 24)
            values[i].frame = NSRect(x: contentX + contentW - 60, y: row, width: 60, height: 22)
            labels[i].stringValue = captions[i]
            bars[i].minValue = sub == 0 && i == 0 ? 25 : (sub == 2 && i == 2 ? 15 : 0)
            bars[i].maxValue = sub == 0 && i == 0 ? 200 : 100
            bars[i].integerValue = settings[i]
            values[i].stringValue = "\(settings[i])%"
        }
        syncApplyState()
    }

    @objc func adjust() {
        guard tab > 0 else { return }
        let sub = tab - 1
        var c = draft.controls
        let v = bars.map { $0.integerValue }
        switch sub {
        case 0: draft.speed = v[0]; draft.strength = v[1]
        case 1: c.size = v[0]; c.length = v[1]; c.depth = v[2]
        default:
            if !draft.sources.isEmpty {
                draft.sources[pins.selected].power = v[0]
                draft.sources[pins.selected].reach = v[1]
                pins.sources = draft.sources
            }
            draft.light = v[2]
        }
        draft.interaction = c
        for i in 0...2 { values[i].stringValue = "\(v[i])%" }
        preview.render(draft)
        refresh()
    }

    @objc func changeEffect(_ sender: NSButton) {
        guard tab > 0 else { return }
        let sub = tab - 1
        var c = draft.controls
        switch sub {
        case 0: draft.effect = sender.tag
        case 1: c.trail = sender.tag
        default:
            if sender.tag == 0 {
                guard !draft.sources.isEmpty else { return }
                draft.sources.remove(at: pins.selected)
            } else if draft.sources.isEmpty {
                draft.sources = [PointLight(tone: sender.tag)]
            } else {
                draft.sources[pins.selected].tone = sender.tag
            }
        }
        draft.interaction = c
        display(nil)
    }

    func report(_ error: Error) {
        NSApp.activate(ignoringOtherApps: true)
        NSAlert(error: error).runModal()
    }

    @objc func importImage() {
        let dialog = NSOpenPanel()
        var types: [UTType] = [.png, .jpeg, .html, .mpeg4Movie, .quickTimeMovie, .zip]
        if let webm = UTType(filenameExtension: "webm") { types.append(webm) }
        dialog.allowedContentTypes = types
        dialog.canChooseDirectories = true
        dialog.message = "支持 4K 视频（MP4 / MOV / WebM）、单文件 HTML、多文件 Web 场景包（ZIP 或含 index.html 的文件夹）及高清图片。"
        guard dialog.runModal() == .OK, let url = dialog.url else { return }
        do {
            try data.addMedia(url)
            preview.editingLights = false
            buildCards()
            select(scenes.count - 1)
        } catch { report(error) }
    }

    func persist(_ change: (inout Library) -> Void) -> Bool {
        var next = data
        change(&next)
        do {
            try next.write()
            data = next
            return true
        } catch { report(error); return false }
    }

    @objc func saveCopy() {
        let prompt = NSAlert()
        prompt.messageText = "保存到壁纸库"
        let input = NSTextField(string: draft.name + " 副本")
        input.frame = NSRect(x: 0, y: 0, width: 270, height: 25)
        prompt.accessoryView = input
        prompt.window.initialFirstResponder = input
        prompt.addButton(withTitle: "保存")
        prompt.addButton(withTitle: "取消")
        guard prompt.runModal() == .alertFirstButtonReturn else { return }
        var item = draft
        item.pinned = false
        item.id = UUID().uuidString
        let text = input.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        if !text.isEmpty { item.name = String(text.prefix(50)) }
        guard persist({ $0.saved.append(item) }) else { return }
        buildCards()
        select(scenes.count - 1)
    }

    @objc func togglePinFromMenu(_ sender: NSMenuItem) {
        let tag = sender.tag
        var next = data
        var key = ""
        var pin = false
        if tag >= 0 {
            guard tag < next.saved.count else { return }
            var scene = next.saved[tag]
            pin = !scene.isPinned
            scene.pinned = pin
            next.saved[tag] = scene
            key = sceneKey(scene)
        } else {
            let originalIndex = -tag - 1
            guard originals.indices.contains(originalIndex) else { return }
            let file = originals[originalIndex].file
            key = sceneKey(originals[originalIndex])
            var pinned = next.pinnedBuiltins ?? []
            if let index = pinned.firstIndex(of: file) {
                pinned.remove(at: index)
                pin = false
            } else {
                pinned.insert(file, at: 0)
                pin = true
            }
            next.pinnedBuiltins = pinned
        }
        _ = normalizedOrder(&next)
        var pinOrder = next.pinnedOrder ?? []
        pinOrder.removeAll { $0 == key }
        if pin { pinOrder.insert(key, at: 0) }
        next.pinnedOrder = pinOrder
        do {
            try next.write()
            data = next
        } catch {
            report(error)
            return
        }
        if tag >= 0, selection == originals.count + tag { draft.pinned = pin }
        buildCards()
        applySelectionVisual()
    }

    @objc func renameFromMenu(_ sender: NSMenuItem) {
        let savedIndex = sender.tag
        guard savedIndex >= 0, savedIndex < data.saved.count else { return }
        let scene = data.saved[savedIndex]
        let prompt = NSAlert()
        prompt.messageText = "重命名壁纸"
        prompt.informativeText = "输入新的壁纸名称。"
        let input = NSTextField(string: scene.name)
        input.frame = NSRect(x: 0, y: 0, width: 270, height: 25)
        prompt.accessoryView = input
        prompt.window.initialFirstResponder = input
        prompt.addButton(withTitle: "保存")
        prompt.addButton(withTitle: "取消")
        guard prompt.runModal() == .alertFirstButtonReturn else { return }
        let text = input.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return }
        let newName = String(text.prefix(50))
        guard newName != scene.name else { return }
        var nextSaved = data.saved
        nextSaved[savedIndex].name = newName
        let wasSelected = selection == originals.count + savedIndex
        guard persist({ $0.saved = nextSaved }) else { return }
        if wasSelected {
            draft.name = newName
            name.stringValue = newName
        }
        buildCards()
        applySelectionVisual()
    }

    @objc func deleteFromMenu(_ sender: NSMenuItem) {
        let savedIndex = sender.tag
        guard savedIndex >= 0, savedIndex < data.saved.count else { return }
        let scene = data.saved[savedIndex]
        let alert = NSAlert()
        alert.messageText = "删除这张壁纸？"
        alert.informativeText = "从壁纸库移除「\(scene.name)」。"
        alert.addButton(withTitle: "删除")
        alert.addButton(withTitle: "取消")
        if #available(macOS 11.0, *) { alert.buttons[0].hasDestructiveAction = true }
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        let previous = scenes.indices.contains(selection) ? scenes[selection] : nil
        let file = scene.file
        var next = data
        next.saved.remove(at: savedIndex)
        if let id = scene.id {
            next.order?.removeAll { $0 == "s:" + id }
            next.pinnedOrder?.removeAll { $0 == "s:" + id }
        }
        do {
            try next.write()
            data = next
        } catch {
            report(error)
            return
        }
        data.discardUnused(file)
        buildCards()
        if let previous, let nextIndex = scenes.firstIndex(where: {
            $0.file == previous.file && $0.name == previous.name
        }) {
            select(nextIndex)
        } else {
            select(0)
        }
    }

    @objc func apply() {
        applyCore(syncLock: data.config.syncLockScreenOnApply)
    }

    private func applyCore(syncLock: Bool) {
        guard let image = draft.picture(size: 3840) else { report(CocoaError(.fileReadCorruptFile)); return }
        let old = data.active?.file
        guard persist({ $0.active = draft; $0.paused = false }) else { return }
        activeImage = image
        mount()
        data.discardUnused(old)
        if syncLock {
            applySceneToLockScreen(draft, matchLiveDesktop: true, matchPreview: true, silent: true, prefix: "桌面与锁屏已同步")
        }
    }

    private func flashStatus(_ text: String, duration: TimeInterval = 3.5) {
        statusNoticeToken += 1
        let token = statusNoticeToken
        statusNotice = text
        refresh()
        if duration > 0 {
            DispatchQueue.main.asyncAfter(deadline: .now() + duration) { [weak self] in
                guard let self, self.statusNoticeToken == token else { return }
                self.statusNotice = nil
                self.refresh()
            }
        }
    }

    private func isMatchingActive(_ scene: Scene) -> Bool {
        guard let active = data.active else { return false }
        // Names are library labels, not playback settings. Ignore them so a
        // renamed copy with identical settings still counts as applied.
        var left = active
        var right = scene
        left.name = ""
        right.name = ""
        return left == right
    }

    private func applySceneToLockScreen(_ scene: Scene,
                                        matchLiveDesktop: Bool,
                                        matchPreview: Bool,
                                        silent: Bool,
                                        prefix: String = "已更新锁屏") {
        flashStatus(silent ? "正在同步高清锁屏壁纸…" : "正在生成高清锁屏壁纸…", duration: 0)
        let liveCanvas = matchLiveDesktop ? desktops.first?.canvas : nil
        let previewCanvas = matchPreview ? preview : nil
        LockScreenManager.shared.applyScene(scene, liveCanvas: liveCanvas, previewCanvas: previewCanvas) { [weak self] result in
            guard let self else { return }
            switch result {
            case .success(let title):
                self.flashStatus("\(prefix)  ·  \(title)")
            case .failure(let error):
                self.statusNotice = nil
                self.refresh()
                if !silent {
                    self.report(error)
                }
            }
        }
    }

    @objc func openLockScreenMenu(_ sender: NSButton) {
        let menu = NSMenu()
        menu.autoenablesItems = false
        let currentLabel = LockScreenManager.shared.currentName.map { "当前锁屏：\($0)" } ?? "当前锁屏：系统默认"
        let info = menu.addItem(withTitle: currentLabel, action: nil, keyEquivalent: "")
        info.isEnabled = false
        menu.addItem(.separator())
        let setDraft = menu.addItem(withTitle: "将当前壁纸设为锁屏", action: #selector(setDraftAsLockScreen), keyEquivalent: "")
        setDraft.target = self
        let pickImg = menu.addItem(withTitle: "从本地选图设为锁屏…", action: #selector(pickImageForLockScreen), keyEquivalent: "")
        pickImg.target = self
        menu.addItem(.separator())
        let applyBoth = menu.addItem(withTitle: "同时应用到桌面与锁屏", action: #selector(applyToDesktopAndLockScreen), keyEquivalent: "")
        applyBoth.target = self
        menu.addItem(.separator())
        let restore = menu.addItem(withTitle: "还原原系统锁屏", action: #selector(restoreOriginalLockScreen), keyEquivalent: "")
        restore.target = self
        restore.isEnabled = LockScreenManager.shared.canRestore
        menu.popUp(positioning: nil, at: NSPoint(x: 0, y: sender.bounds.height + 4), in: sender)
    }

    @objc func setDraftAsLockScreen() {
        applySceneToLockScreen(draft, matchLiveDesktop: isMatchingActive(draft), matchPreview: true, silent: false)
    }

    @objc func setActiveDesktopAsLockScreen() {
        guard let active = data.active else { return }
        applySceneToLockScreen(active, matchLiveDesktop: true, matchPreview: draft == active, silent: false)
    }

    @objc func applyToDesktopAndLockScreen() {
        applyCore(syncLock: false)
        guard data.active == draft else { return }
        applySceneToLockScreen(draft, matchLiveDesktop: true, matchPreview: true, silent: false, prefix: "桌面与锁屏已更新")
    }

    @objc func pickImageForLockScreen() {
        NSApp.activate(ignoringOtherApps: true)
        let dialog = NSOpenPanel()
        var types: [UTType] = [.png, .jpeg, .heic, .tiff]
        if let webp = UTType(filenameExtension: "webp") { types.append(webp) }
        dialog.allowedContentTypes = types
        dialog.canChooseDirectories = false
        dialog.message = "选择任意高清图片作为 macOS 锁屏壁纸（不影响 Luminous 动态桌面）。"
        guard dialog.runModal() == .OK, let url = dialog.url else { return }
        do {
            let label = try LockScreenManager.shared.applyImageFile(url)
            flashStatus("已更新锁屏  ·  \(label)")
        } catch {
            report(error)
        }
    }

    @objc func restoreOriginalLockScreen() {
        do {
            try LockScreenManager.shared.restoreOriginal()
            flashStatus("已还原原系统锁屏")
        } catch {
            report(error)
        }
    }

    @objc func screenParametersChanged() {
        let currentFrames = NSScreen.screens.map { $0.frame }
        guard currentFrames != mountedFrames else { return }
        mount()
    }

    @objc func openSettings() {
        if settingsWindow == nil {
            settingsWindow = SettingsWindow(initial: data.config) { [weak self] updated in
                guard let self else { return }
                let autostartChanged = updated.launchAtLogin != self.data.config.launchAtLogin
                guard self.persist({ $0.config = updated }) else { return }
                if autostartChanged {
                    LaunchAgent.setEnabled(updated.launchAtLogin)
                }
                self.preview.applyPreferences(updated)
                self.desktops.forEach { $0.canvas.applyPreferences(updated) }
                self.refresh()
            }
        }
        settingsWindow?.load(data.config)
        settingsWindow?.center()
        settingsWindow?.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    @objc func mount() {
        let previous = desktops
        desktops = []
        mountedFrames = []
        if let scene = data.active, let image = activeImage {
            let screens = NSScreen.screens
            mountedFrames = screens.map { $0.frame }
            let cfg = data.config
            desktops = screens.map { screen in
                let win = Desktop(screen: screen, scene: scene, image: image, preferences: cfg)
                win.canvas.sendMedia(lastMedia)
                if !previous.isEmpty {
                    win.alphaValue = 0
                    NSAnimationContext.runAnimationGroup({ ctx in
                        ctx.duration = 0.35
                        win.animator().alphaValue = 1
                    }, completionHandler: {
                        win.alphaValue = 1
                    })
                }
                return win
            }
        }
        if !previous.isEmpty && !desktops.isEmpty {
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.42) {
                previous.forEach { $0.canvas.setSpeed(0); $0.orderOut(nil); $0.close() }
            }
        } else {
            previous.forEach { $0.canvas.setSpeed(0); $0.orderOut(nil); $0.close() }
        }
        refresh()
    }

    @objc func toggle() {
        guard data.active != nil, persist({ $0.paused.toggle() }) else { return }
        refresh()
    }

    @objc func stop() {
        let file = data.active?.file
        guard persist({ $0.active = nil; $0.paused = false }) else { return }
        activeImage = nil
        mount()
        data.discardUnused(file)
    }

    @objc func sleepScreen() { sleeping = true; refresh() }
    @objc func wakeScreen() { sleeping = false; refresh() }
    @objc func lockScreen() { locked = true; refresh() }
    @objc func unlockScreen() { locked = false; refresh() }

    @objc func refresh() {
        guard status != nil else { return }
        let cfg = data.config
        let lowPower = cfg.pauseOnLowPower && ProcessInfo.processInfo.isLowPowerModeEnabled
        let focusPause = cfg.pauseOnFullscreen && fullscreenBusy
        let suspended = sleeping || locked || lowPower || focusPause
        let editorOccluded = !editor.isVisible || editor.isMiniaturized || (!editor.isKeyWindow && !editor.occlusionState.contains(.visible))
        let previewPaused = sleeping || locked || lowPower || (cfg.pausePreviewHidden && editorOccluded)
        preview.setSpeed(previewPaused ? 0 : Float(draft.speed) / 100)
        let active = !desktops.isEmpty
        trayPause.title = data.paused ? "继续播放" : "暂停播放"
        trayLockStatus?.title = LockScreenManager.shared.currentName.map { "当前锁屏：\($0)" } ?? "当前锁屏：系统默认"
        trayLockDesktop?.isEnabled = data.active != nil
        trayLockRestore?.isEnabled = LockScreenManager.shared.canRestore
        pause.title = trayPause.title
        pause.update(false)
        pause.isEnabled = active
        pause.alphaValue = active ? 1 : 0.45
        if let scene = data.active {
            let state = data.paused ? "已暂停" : focusPause ? "专注暂停" : (sleeping || locked || lowPower) ? "节能暂停" : "桌面"
            status.stringValue = statusNotice ?? (active ? "\(state)  ·  \(scene.name)" : "无法载入壁纸，请重新选择")
            let rate = suspended || data.paused ? 0 : Float(scene.speed) / 100
            desktops.forEach { $0.canvas.setSpeed(rate) }
        } else {
            status.stringValue = statusNotice ?? "当前使用系统壁纸"
        }
        let dotColor: NSColor
        if data.active == nil || !active {
            dotColor = idleDot
        } else if data.paused || suspended {
            dotColor = pending
        } else {
            dotColor = mint
        }
        statusDot.layer?.backgroundColor = dotColor.cgColor
        syncApplyState()

        let desktopRunning = active && !(suspended || data.paused) && (data.active?.isDynamic == true)
        let previewRunning = !previewPaused && draft.isDynamic
        let wantTelemetry = cfg.audioReactive && (desktopRunning || previewRunning)
        audioEngine?.setActive(wantTelemetry)
        mediaEngine?.setActive(wantTelemetry)
    }

    @objc func showEditor() {
        editor.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        refresh()
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.15) { [weak self] in
            self?.refresh()
        }
    }
    @objc func hideEditor() { editor.orderOut(nil); refresh() }
    func windowShouldClose(_ sender: NSWindow) -> Bool { hideEditor(); return false }
    func windowDidResize(_ notification: Notification) { layoutEditor() }
    func windowDidChangeOcclusionState(_ notification: Notification) { refresh() }
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        showEditor()
        return true
    }
}

let app = NSApplication.shared
let delegate = App()
app.delegate = delegate
app.setActivationPolicy(.regular)
app.run()
