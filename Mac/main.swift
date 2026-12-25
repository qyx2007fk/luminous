import AppKit
import UniformTypeIdentifiers

let ink = NSColor(srgbRed: 0.06, green: 0.075, blue: 0.105, alpha: 1)
let surfaceColor = NSColor(srgbRed: 0.095, green: 0.11, blue: 0.15, alpha: 1)
let control = NSColor(srgbRed: 0.155, green: 0.18, blue: 0.23, alpha: 1)
let muted = NSColor(srgbRed: 0.65, green: 0.7, blue: 0.78, alpha: 1)
let mint = NSColor(srgbRed: 0.46, green: 0.91, blue: 0.8, alpha: 1)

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
    func update(_ active: Bool) {
        style(active ? mint : control, radius: 8)
        contentTintColor = active ? ink : .white
        attributedTitle = NSAttributedString(string: title, attributes: [
            .foregroundColor: active ? ink : NSColor.white,
            .font: NSFont.systemFont(ofSize: 13, weight: .semibold)
        ])
    }
    override func highlight(_ flag: Bool) {
        alphaValue = flag ? 0.68 : 1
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
    let scroll = NSScrollView(frame: NSRect(x: 19, y: 136, width: 390, height: 508))
    let cards = Surface()
    var cardViews = [Surface]()
    var tiles = [NSButton]()
    var options = [Pill]()
    var tabs = [Pill]()
    var tab = 0 // 0: 场景, 1: 动效, 2: 鼠标, 3: 光照
    let schemaScroll = NSScrollView()
    let schemaHost = Surface()
    var schemaValueLabels = [String: NSTextField]()
    var schemaPills = [String: [Pill]]()
    let pins = LightEditor()
    var labels = [NSTextField]()
    var bars = [NSSlider]()
    var values = [NSTextField]()
    let preview = Canvas(NSRect(x: 443, y: 90, width: 520, height: 292))
    var name: NSTextField!
    var status: NSTextField!
    var pause: Pill!
    var settingsBtn: Pill!
    var settingsWindow: SettingsWindow?
    var remove: Pill!
    var importBtn: Pill!
    var resetBtn: Pill!
    var saveBtn: Pill!
    var lockBtn: Pill!
    var applyBtn: Pill!
    let tray = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
    var trayPause: NSMenuItem!
    var trayLockStatus: NSMenuItem!
    var trayLockDesktop: NSMenuItem!
    var trayLockRestore: NSMenuItem!
    var statusNotice: String?
    var statusNoticeToken = 0

    @discardableResult
    func button(_ text: String, _ frame: NSRect, _ action: Selector, primary: Bool = false) -> Pill {
        let b = Pill(title: text, target: self, action: action)
        b.isBordered = false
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
        root.addSubview(rightPanel)
        let icon = NSImageView(frame: NSRect(x: 95, y: 17, width: 32, height: 32))
        icon.image = NSImage(contentsOf: assets.appendingPathComponent("icon.png"))
        root.addSubview(icon)
        root.label("Luminous", NSRect(x: 136, y: 19, width: 121, height: 30), 22, .white, .bold)
        root.label("流光壁纸", NSRect(x: 256, y: 25, width: 79, height: 23), 14, muted)
        status = root.label("", NSRect(x: 338, y: 24, width: 436, height: 22), 13, mint)
        status.alignment = .right
        settingsBtn = button("设置", NSRect(x: 787, y: 16, width: 72, height: 34), #selector(openSettings))
        pause = button("暂停播放", NSRect(x: 867, y: 16, width: 96, height: 34), #selector(toggle))
        root.label("壁纸库", NSRect(x: 24, y: 85, width: 150, height: 32), 22, .white, .bold)
        importBtn = button("＋ 导入壁纸", NSRect(x: 245, y: 83, width: 145, height: 35), #selector(importImage))
        scroll.drawsBackground = false
        scroll.hasVerticalScroller = true
        scroll.scrollerStyle = .overlay
        scroll.documentView = cards
        root.addSubview(scroll)

        preview.layer!.cornerRadius = 13
        preview.onSchema = { [weak self] schema in
            guard let self else { return }
            self.currentSchema = schema
            self.rebuildSchemaPanel()
        }
        root.addSubview(preview)
        pins.frame = preview.frame
        pins.update = { [weak self] points in
            guard let self else { return }
            self.draft.sources = points
            self.display(nil)
        }
        root.addSubview(pins)
        name = root.label("", NSRect(x: 443, y: 399, width: 170, height: 30), 17, .white, .semibold)
        remove = button("删除", NSRect(x: 608, y: 394, width: 56, height: 32), #selector(deleteCopy))
        for (i, title) in ["场景", "动效", "鼠标", "光照"].enumerated() {
            let b = button(title, NSRect(x: 690 + i * 68, y: 394, width: 62, height: 32), #selector(changeTab(_:)))
            b.tag = i
            tabs.append(b)
        }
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
        resetBtn = button("重置", NSRect(x: 443, y: 596, width: 64, height: 40), #selector(reset))
        saveBtn = button("保存副本", NSRect(x: 623, y: 596, width: 92, height: 40), #selector(saveCopy))
        lockBtn = button("锁屏壁纸 ▾", NSRect(x: 725, y: 596, width: 104, height: 40), #selector(openLockScreenMenu(_:)))
        applyBtn = button("应用到桌面", NSRect(x: 839, y: 596, width: 124, height: 40), #selector(apply), primary: true)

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
        refresh()
    }

    func layoutMetrics() -> (w: CGFloat, h: CGFloat, splitX: CGFloat, rx: CGFloat, rw: CGFloat) {
        let size = editor.contentLayoutRect.size
        let w = max(920, size.width)
        let h = max(640, size.height)
        let splitX = max(416, min(floor(w * 0.42), w - 540))
        let rx = splitX + 27
        let rw = w - splitX - 54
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

    func layoutEditor() {
        guard pause != nil else { return }
        let m = layoutMetrics()
        root.frame = NSRect(x: 0, y: 0, width: m.w, height: m.h)
        rightPanel.frame = NSRect(x: m.splitX, y: 66, width: m.w - m.splitX, height: m.h - 66)
        pause.frame = NSRect(x: m.w - 123, y: 16, width: 96, height: 34)
        settingsBtn.frame = NSRect(x: m.w - 203, y: 16, width: 72, height: 34)
        status.frame = NSRect(x: 338, y: 24, width: max(120, m.w - 556), height: 22)
        importBtn.frame = NSRect(x: m.splitX - 171, y: 83, width: 145, height: 35)
        scroll.frame = NSRect(x: 19, y: 136, width: m.splitX - 26, height: m.h - 150)
        layoutCards()

        let previewH = max(220, m.h - 366)
        preview.frame = NSRect(x: m.rx, y: 90, width: m.rw, height: previewH)
        preview.needsLayout = true
        preview.layoutSubtreeIfNeeded()
        pins.frame = preview.frame

        let rowY = m.h - 264
        let tabW: CGFloat = 62
        let tabGap: CGFloat = 6
        let tabsTotal = CGFloat(tabs.count) * tabW + CGFloat(tabs.count - 1) * tabGap
        let tabsX = m.rx + m.rw - tabsTotal
        name.frame = NSRect(x: m.rx, y: rowY + 5, width: max(80, tabsX - m.rx - 74), height: 30)
        remove.frame = NSRect(x: tabsX - 66, y: rowY, width: 56, height: 32)
        for (i, b) in tabs.enumerated() {
            b.frame = NSRect(x: tabsX + CGFloat(i) * (tabW + tabGap), y: rowY, width: tabW, height: 32)
        }
        schemaScroll.frame = NSRect(x: m.rx, y: m.h - 224, width: m.rw, height: 152)
        resetBtn.frame = NSRect(x: m.rx, y: m.h - 62, width: 64, height: 40)
        saveBtn.frame = NSRect(x: m.rx + m.rw - 340, y: m.h - 62, width: 92, height: 40)
        lockBtn.frame = NSRect(x: m.rx + m.rw - 238, y: m.h - 62, width: 104, height: 40)
        applyBtn.frame = NSRect(x: m.rx + m.rw - 124, y: m.h - 62, width: 124, height: 40)
        tools()
    }

    func buildCards() {
        cards.subviews = []
        cardViews = []
        tiles = []
        for (i, scene) in scenes.enumerated() {
            let card = Surface(frame: NSRect(x: 0, y: 0, width: 176, height: 146))
            card.style(surfaceColor, radius: 11)
            cards.addSubview(card)
            cardViews.append(card)
            let picture = NSView(frame: NSRect(x: 5, y: 5, width: 166, height: 100))
            picture.style(ink, radius: 8)
            picture.layer!.masksToBounds = true
            picture.layer!.contentsGravity = .resizeAspectFill
            picture.layer!.contents = scene.picture(size: 640)
            card.addSubview(picture)
            card.label(scene.name, NSRect(x: 11, y: 114, width: 107, height: 21), 13)
            let badgeText: String
            if scene.isVideo { badgeText = "视频" }
            else if scene.isPackage { badgeText = "场景包" }
            else if scene.isVivifiedPhoto { badgeText = "活体" }
            else if scene.isWeb { badgeText = i < originals.count ? (scene.name.hasPrefix("摸鱼") ? "摸鱼" : "旗舰") : "HTML" }
            else { badgeText = effects[scene.effect] }
            let badge = card.label(badgeText,
                                   NSRect(x: 118, y: 115, width: 50, height: 19), 12,
                                   scene.isDynamic ? mint : muted)
            badge.alignment = .right
            let hit = NSButton(title: "", target: self, action: #selector(pick(_:)))
            hit.frame = card.bounds
            hit.tag = i
            hit.toolTip = scene.name
            hit.isBordered = false
            hit.setAccessibilityLabel(scene.name)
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
        for b in tiles {
            b.superview?.layer?.borderColor = mint.cgColor
            b.superview?.layer?.borderWidth = b.tag == i ? 2 : 0
        }
        cards.scrollToVisible(tiles[i].superview!.frame)
        display(draft.picture(size: 2560))
    }

    func display(_ image: CGImage?) {
        name.stringValue = draft.name
        remove.isHidden = selection < originals.count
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
            let box = Surface(frame: NSRect(x: 0, y: 4, width: w, height: 124))
            box.style(ink, radius: 10)
            schemaHost.addSubview(box)
            box.label("静态照片 → 一键 2.5D 活体画境", NSRect(x: 16, y: 12, width: w - 32, height: 20), 13, mint, .semibold)
            let note = NSTextField(wrappingLabelWithString: "一键为任意静态照片注入 2.5D 立体深度视差、玻璃雨滴、丁达尔体积光、景深时钟与音乐胶囊。")
            note.frame = NSRect(x: 16, y: 36, width: w - 32, height: 34)
            note.font = .systemFont(ofSize: 12)
            note.textColor = muted
            note.isEditable = false
            note.isSelectable = false
            note.drawsBackground = false
            note.isBordered = false
            box.addSubview(note)
            if draft.isStaticPhoto {
                let vivBtn = Pill(title: "✨ 一键开启 2.5D 活体画境", target: self, action: #selector(enableVivify))
                vivBtn.isBordered = false
                vivBtn.frame = NSRect(x: 16, y: 78, width: 210, height: 32)
                vivBtn.update(true)
                box.addSubview(vivBtn)
            }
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
        schemaHost.frame = NSRect(x: 0, y: 0, width: w, height: max(schemaScroll.frame.height, y + 6))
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
            return
        }

        let sub = tab - 1 // 0: 动效, 1: 鼠标, 2: 光照
        let c = draft.controls
        let names = [effects, trails, lights][sub]
        let point = pins.sources.isEmpty ? PointLight() : pins.sources[pins.selected]
        let choice = [draft.effect, c.trail, pins.sources.isEmpty ? -1 : point.tone][sub]
        let columns = sub == 0 ? 6 : 5
        let step = floor((m.rw + 8) / CGFloat(columns))
        let optionsY = m.h - 222
        for (i, b) in options.enumerated() {
            b.isHidden = i >= names.count
            guard !b.isHidden else { continue }
            b.isEnabled = sub != 2 || i != 0 || !pins.sources.isEmpty
            b.title = names[i]
            b.frame = NSRect(x: m.rx + CGFloat(i % columns) * step,
                             y: optionsY + CGFloat(i / columns) * 36,
                             width: step - 8, height: 30)
            b.update(i == choice)
        }
        let captions = [["动效速度", "粒子强度"], ["轨迹大小", "轨迹长度", "视角跟随"], ["光照强度", "光照范围", "画面亮度"]][sub]
        let settings = [[draft.speed, draft.strength], [c.size, c.length, c.depth], [point.power, point.reach, draft.light]][sub]
        let barsBaseY = m.h - 171
        for i in 0...2 {
            let hidden = i >= settings.count
            bars[i].isEnabled = sub != 2 || i == 2 || !pins.sources.isEmpty
            bars[i].isHidden = hidden
            labels[i].isHidden = hidden
            values[i].isHidden = hidden
            guard !hidden else { continue }
            let row = barsBaseY + CGFloat((sub == 0 ? i + 1 : i) * 34)
            labels[i].frame = NSRect(x: m.rx, y: row, width: 84, height: 22)
            bars[i].frame = NSRect(x: m.rx + 87, y: row - 2, width: max(180, m.rw - 158), height: 24)
            values[i].frame = NSRect(x: m.rx + m.rw - 70, y: row, width: 70, height: 22)
            labels[i].stringValue = captions[i]
            bars[i].minValue = sub == 0 && i == 0 ? 25 : (sub == 2 && i == 2 ? 15 : 0)
            bars[i].maxValue = sub == 0 && i == 0 ? 200 : 100
            bars[i].integerValue = settings[i]
            values[i].stringValue = "\(settings[i])%"
        }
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
        let text = input.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        if !text.isEmpty { item.name = String(text.prefix(50)) }
        guard persist({ $0.saved.append(item) }) else { return }
        buildCards()
        select(scenes.count - 1)
    }

    @objc func deleteCopy() {
        guard selection >= originals.count else { return }
        let alert = NSAlert()
        alert.messageText = "从壁纸库删除「\(scenes[selection].name)」？"
        alert.addButton(withTitle: "删除")
        alert.addButton(withTitle: "取消")
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        let file = draft.file
        guard persist({ $0.saved.remove(at: selection - originals.count) }) else { return }
        data.discardUnused(file)
        buildCards()
        select(0)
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
        return active.file == scene.file
            && active.isVivifiedPhoto == scene.isVivifiedPhoto
            && active.sceneProps == scene.sceneProps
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
