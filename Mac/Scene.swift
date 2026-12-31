import AppKit
import ImageIO
import UniformTypeIdentifiers

let assets = Bundle.main.resourceURL!.appendingPathComponent("Assets")
let library: URL = {
    let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
    let legacy = support.appendingPathComponent("LumaWallpaper", isDirectory: true)
    let current = support.appendingPathComponent("LuminousWallpaper", isDirectory: true)
    let files = FileManager.default
    if !files.fileExists(atPath: current.appendingPathComponent("library.json").path),
       files.fileExists(atPath: legacy.appendingPathComponent("library.json").path) {
        return legacy
    }
    return current
}()
let effects = ["流光", "飘雪", "流星", "萤火", "落樱", "细雨", "气泡", "枫叶", "余烬", "棱晶", "闪星", "飞絮"]

func catalog(_ name: String) -> [[Substring]] {
    let url = assets.appendingPathComponent(name + ".csv")
    guard let text = try? String(contentsOf: url, encoding: .utf8) else { return [] }
    return text.split(whereSeparator: \.isNewline).dropFirst().map { $0.split(separator: ",") }
}

let originals: [Scene] = {
    let items = catalog("scenes").compactMap { row -> Scene? in
        guard row.count == 4, let effect = Int(row[2]), let strength = Int(row[3]),
              effects.indices.contains(effect), (0...100).contains(strength) else { return nil }
        return Scene(name: String(row[1]), file: String(row[0]), effect: effect, strength: strength)
    }
    return items.isEmpty ? [Scene(name: "夏夜花火", file: "0.html", effect: 0, strength: 0)] : items
}()

struct Scene: Codable, Equatable {
    var name: String
    var file: String
    var effect: Int
    var speed = 100
    var light = 100
    var strength = 85
    var points: [PointLight]?
    var interaction: Interaction?
    var props: [String: String]?
    var vivify: Bool?
    var pinned: Bool?
    var id: String?

    var controls: Interaction { interaction ?? Interaction() }
    var sceneProps: [String: String] { props ?? [:] }
    var isPinned: Bool { pinned == true }
    var fileExtension: String { (file as NSString).pathExtension.lowercased() }
    var isNativeVideo: Bool { fileExtension == "mp4" || fileExtension == "mov" }
    var isWebVideo: Bool { fileExtension == "webm" }
    var isVideo: Bool { isNativeVideo || isWebVideo }
    var isPackage: Bool { file.hasSuffix("/index.html") }
    var isRawHTML: Bool { file.hasSuffix(".html") }
    var isStaticPhoto: Bool { !isVideo && !isRawHTML }
    var isVivifiedPhoto: Bool { isStaticPhoto && (vivify == true) }
    var isWeb: Bool { isRawHTML || isWebVideo || isVivifiedPhoto }
    var isDynamic: Bool { isWeb || isVideo }

    var isSafeLocalPath: Bool {
        if file == (file as NSString).lastPathComponent { return true }
        if isPackage {
            let parts = file.split(separator: "/")
            return parts.count == 2 && UUID(uuidString: String(parts[0])) != nil && parts[1] == "index.html"
        }
        return false
    }

    var valid: Bool {
        isSafeLocalPath && sources.count <= 4 && sources.allSatisfy { $0.valid }
        && effects.indices.contains(effect) && trails.indices.contains(controls.trail)
        && lights.indices.contains(controls.lamp) && (25...200).contains(speed)
        && [strength, light, controls.size, controls.length, controls.depth, controls.glow, controls.radius]
            .allSatisfy { (0...100).contains($0) }
    }

    func picture(size: Int) -> CGImage? {
        guard isSafeLocalPath else { return nil }
        let builtin = originals.contains { $0.file == file }
        if builtin {
            let name = isWeb ? "t" + (file as NSString).deletingPathExtension + ".jpg"
                             : (size <= 640 ? "t" + file : file)
            return loadImage(assets.appendingPathComponent(name), size)
        }
        if isVideo {
            let videoURL = library.appendingPathComponent(file)
            guard FileManager.default.fileExists(atPath: videoURL.path) else { return nil }
            let stem = (file as NSString).deletingPathExtension
            let thumb = library.appendingPathComponent("\(stem).thumb.jpg")
            if let cg = loadImage(thumb, size) { return cg }
            return texture("icon", min(size, 512))
        }
        if isPackage {
            let dir = library.appendingPathComponent(String(file.split(separator: "/")[0]), isDirectory: true)
            guard FileManager.default.fileExists(atPath: dir.appendingPathComponent("index.html").path) else { return nil }
            for candidate in ["preview.jpg", "preview.png", "thumb.jpg", "cover.jpg", "preview.webp"] {
                let p = dir.appendingPathComponent(candidate)
                if let cg = loadImage(p, size) { return cg }
            }
            return texture("icon", min(size, 512))
        }
        if isWeb {
            guard FileManager.default.fileExists(atPath: library.appendingPathComponent(file).path) else { return nil }
            return texture("icon", min(size, 512))
        }
        return loadImage(library.appendingPathComponent(file), size)
    }
}

func loadImage(_ url: URL, _ size: Int) -> CGImage? {
    guard let source = CGImageSourceCreateWithURL(url as CFURL, nil) else { return nil }
    let options: [CFString: Any] = [
        kCGImageSourceCreateThumbnailFromImageAlways: true,
        kCGImageSourceCreateThumbnailWithTransform: true,
        kCGImageSourceThumbnailMaxPixelSize: size,
        kCGImageSourceShouldCacheImmediately: true
    ]
    return CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary)
}

struct Library: Codable {
    var saved = [Scene]()
    var pinnedBuiltins: [String]?
    var order: [String]?
    var pinnedOrder: [String]?
    var active: Scene?
    var paused = false
    var preferences: Preferences?
    var config: Preferences {
        get { preferences ?? Preferences() }
        set { preferences = newValue }
    }
    static var url: URL { library.appendingPathComponent("library.json") }

    private static func migrate(_ scene: inout Scene) {
        if originals.contains(where: { $0.file == scene.file }) { return }
        if scene.isPackage {
            let id = String(scene.file.split(separator: "/")[0])
            if UUID(uuidString: id) != nil { return }
        }
        let stem = (scene.file as NSString).deletingPathExtension
        if UUID(uuidString: stem) != nil { return }
        if let idx = Int(stem), !originals.isEmpty {
            scene.file = originals[abs(idx) % originals.count].file
        }
    }

    static func read() -> Library {
        guard let bytes = try? Data(contentsOf: url),
              var value = try? JSONDecoder().decode(Library.self, from: bytes) else { return Library() }
        for i in value.saved.indices {
            migrate(&value.saved[i])
            if value.saved[i].id == nil { value.saved[i].id = UUID().uuidString }
        }
        if var active = value.active { migrate(&active); value.active = active }
        value.saved.removeAll { !$0.valid }
        if let scene = value.active, !scene.valid { value.active = nil }
        return value
    }

    func write() throws {
        try FileManager.default.createDirectory(at: library, withIntermediateDirectories: true)
        try JSONEncoder().encode(self).write(to: Self.url, options: .atomic)
    }

    mutating func addMedia(_ url: URL) throws {
        var isDir: ObjCBool = false
        if FileManager.default.fileExists(atPath: url.path, isDirectory: &isDir), isDir.boolValue {
            try importPackage(url)
            return
        }
        let ext = url.pathExtension.lowercased()
        if ext == "zip" {
            try importPackage(url)
            return
        }
        if ["mp4", "mov", "webm"].contains(ext) {
            try importVideo(url)
            return
        }
        if ["html", "htm"].contains(ext) {
            try importHTML(url)
            return
        }
        guard let image = loadImage(url, 3840) else { throw CocoaError(.fileReadCorruptFile) }
        var item = Scene(name: url.deletingPathExtension().lastPathComponent,
                         file: UUID().uuidString + ".jpg", effect: 0)
        item.id = UUID().uuidString
        try FileManager.default.createDirectory(at: library, withIntermediateDirectories: true)
        let copy = library.appendingPathComponent(item.file)
        guard let sink = CGImageDestinationCreateWithURL(copy as CFURL, UTType.jpeg.identifier as CFString, 1, nil)
        else { throw CocoaError(.fileWriteUnknown) }
        CGImageDestinationAddImage(sink, image, [kCGImageDestinationLossyCompressionQuality: 0.94] as CFDictionary)
        guard CGImageDestinationFinalize(sink) else { throw CocoaError(.fileWriteUnknown) }
        saved.append(item)
        do { try write() } catch {
            saved.removeLast()
            try? FileManager.default.removeItem(at: copy)
            throw error
        }
    }

    func discardUnused(_ file: String?) {
        guard let file, active?.file != file, !saved.contains(where: { $0.file == file }) else { return }
        if file.hasSuffix("/index.html") {
            let id = String(file.split(separator: "/")[0])
            guard UUID(uuidString: id) != nil else { return }
            try? FileManager.default.removeItem(at: library.appendingPathComponent(id, isDirectory: true))
            return
        }
        let ext = (file as NSString).pathExtension.lowercased()
        let stem = (file as NSString).deletingPathExtension
        guard ["jpg", "html", "mp4", "mov", "webm"].contains(ext), UUID(uuidString: stem) != nil else { return }
        try? FileManager.default.removeItem(at: library.appendingPathComponent(file))
        if ["mp4", "mov", "webm"].contains(ext) {
            try? FileManager.default.removeItem(at: library.appendingPathComponent("\(stem).thumb.jpg"))
        }
    }
}

final class Canvas: NSView {
    let base = CALayer(), motion = CALayer(), shade = CALayer()
    let world = CALayer(), camera = CALayer(), clock = CALayer()
    let cursor = CursorLayers()
    let overlay = Surface()
    var page: LocalPage?
    var videoView: VideoLayerView?
    var onSchema: ((SceneSchema) -> Void)?
    private var retiringViews = [NSView]()
    private var current = ""
    private var currentVivify = false
    private var controls = Interaction()
    private var timer: Timer?
    private var clickLocalMonitor: Any?
    private var clickGlobalMonitor: Any?
    private var pendingClick = false
    private var lastPoint: CGPoint?
    private var lastDown = false
    private var wasInside = false
    var editingLights = false { didSet { updateTracking() } }
    private var sceneInteractive = false
    private var watching: Bool { !editingLights && (controls.depth > 0 || controls.trail > 0 || sceneInteractive) }
    let illumination = CALayer()
    private(set) var sourceImage: CGImage?
    private var lightMap: LightMap?
    private var sources = [PointLight]()
    private var effect = -1
    private var lastSize = CGSize.zero
    private var isDynamicScene = false
    private var renderPrefs = Preferences()
    private var lastMedia = MediaTelemetry.empty
    override var isFlipped: Bool { true }

    init(_ frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        layer!.masksToBounds = true
        layer!.backgroundColor = NSColor.black.cgColor
        overlay.frame = bounds
        overlay.wantsLayer = true
        addSubview(overlay)
        clock.frame = bounds
        overlay.layer!.addSublayer(clock)
        camera.frame = bounds
        world.frame = bounds
        base.frame = bounds
        clock.addSublayer(camera)
        camera.addSublayer(world)
        world.addSublayer(base)
        illumination.frame = bounds
        camera.addSublayer(illumination)
        for part in [motion, cursor.sparks, shade] {
            part.frame = bounds
            clock.addSublayer(part)
        }
        base.contentsGravity = .resizeAspectFill
        shade.backgroundColor = NSColor.black.cgColor
    }

    required init?(coder: NSCoder) { fatalError() }

    override func layout() {
        super.layout()
        guard bounds.width > 1, bounds.height > 1, bounds.size != lastSize else { return }
        lastSize = bounds.size
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        overlay.frame = bounds
        clock.frame = bounds
        camera.frame = bounds
        world.frame = bounds
        base.frame = bounds
        illumination.frame = bounds
        motion.frame = bounds
        cursor.sparks.frame = bounds
        shade.frame = bounds
        if !current.isEmpty {
            animateScene(world, current)
            world.insertSublayer(base, at: 0)
        }
        if effect >= 0 {
            rebuildParticles()
        }
        if !sources.isEmpty {
            lightMap = LightMap(image: sourceImage, viewport: bounds.size)
            illumination.contentsGravity = isDynamicScene ? .resize : .resizeAspectFill
            illumination.contents = lightMap?.illuminate(sources)
        }
        updateTracking()
        CATransaction.commit()
    }

    private func rebuildParticles() {
        motion.sublayers = nil
        guard effect >= 0, bounds.width > 1, bounds.height > 1,
              let texture = loadImage(assets.appendingPathComponent("fx\(effect).png"), 768) else { return }
        for i in 0...1 {
            let size = ceil(bounds.height * (i == 0 ? 0.74 : 0.51))
            let plane = CALayer()
            plane.frame = bounds
            plane.opacity = i == 0 ? 1 : 0.56
            motion.addSublayer(plane)
            for x in -1...Int(ceil(bounds.width / size)) {
                for y in -1...Int(ceil(bounds.height / size)) {
                    let tile = CALayer()
                    tile.frame = CGRect(x: CGFloat(x) * size, y: CGFloat(y) * size, width: size, height: size)
                    tile.contents = texture
                    plane.addSublayer(tile)
                }
            }
            let dx = [0, 0, -1, 1, 1, 0, 0, 1, 0, -1, 0, 1][effect]
            let dy = [-1, 1, 1, -1, 1, 1, -1, 1, -1, 1, -1, -1][effect]
            let slide = CABasicAnimation(keyPath: "transform.translation")
            slide.fromValue = NSValue(point: .zero)
            slide.toValue = NSValue(point: NSPoint(x: CGFloat(dx) * size, y: CGFloat(dy) * size))
            slide.duration = [14, 8, 3.2, 20, 10, 1.25, 9, 8, 5, 12, 16, 17][effect] * (i == 0 ? 1 : 1.35)
            slide.repeatCount = .infinity
            slide.timingFunction = CAMediaTimingFunction(name: .linear)
            plane.add(slide, forKey: "drift")
        }
    }

    private func retireOldDynamicView(_ oldView: NSView?) {
        guard let oldView else { return }
        retiringViews.append(oldView)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.36) { [weak self, weak oldView] in
            guard let oldView else { return }
            oldView.removeFromSuperview()
            self?.retiringViews.removeAll { $0 === oldView }
        }
    }

    func render(_ scene: Scene, image: CGImage? = nil) {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        defer { CATransaction.commit() }
        lastSize = bounds.size
        isDynamicScene = scene.isDynamic
        let changed = current != scene.file || currentVivify != scene.isVivifiedPhoto
        if changed {
            current = scene.file
            currentVivify = scene.isVivifiedPhoto
            sceneInteractive = false
            lightMap = nil
            let oldPage = page
            let oldVideo = videoView
            page = nil
            videoView = nil
            sourceImage = nil
            base.contents = nil
            animateScene(world, scene.file)
            world.insertSublayer(base, at: 0)

            if scene.isNativeVideo {
                let videoURL = library.appendingPathComponent(scene.file)
                let vv = VideoLayerView(frame: bounds, url: videoURL)
                vv.autoresizingMask = [.width, .height]
                vv.alphaValue = 0
                vv.setProps(scene.sceneProps)
                vv.sendMedia(lastMedia)
                addSubview(vv, positioned: .below, relativeTo: overlay)
                videoView = vv
                NSAnimationContext.runAnimationGroup { ctx in
                    ctx.duration = 0.32
                    vv.animator().alphaValue = 1
                }
                retireOldDynamicView(oldPage)
                retireOldDynamicView(oldVideo)
                onSchema?(.universalDefault)
            } else if scene.isWeb {
                let pageMode: LocalPage.Mode = scene.isWebVideo ? .video : (scene.isVivifiedPhoto ? .photo : .scene)
                let html = LocalPage(frame: bounds, file: scene.file, mode: pageMode)
                html.setQuality(fps: renderPrefs.safeFps, quality: renderPrefs.qualityScale)
                html.setProps(scene.sceneProps)
                html.sendMedia(lastMedia)
                html.onSchema = { [weak self] schema in
                    guard let self else { return }
                    self.sceneInteractive = schema.interactive
                    self.updateTracking()
                    self.onSchema?(schema)
                }
                addSubview(html, positioned: .below, relativeTo: overlay)
                page = html
                retireOldDynamicView(oldPage)
                retireOldDynamicView(oldVideo)
            } else {
                oldPage?.removeFromSuperview()
                oldVideo?.removeFromSuperview()
                onSchema?(SceneSchema(interactive: false, controls: []))
            }
        } else {
            page?.setProps(scene.sceneProps)
            videoView?.setProps(scene.sceneProps)
        }

        if let image, !scene.isDynamic {
            sourceImage = image
            base.contents = image
        }
        if sources != scene.sources || image != nil || changed {
            sources = scene.sources
            if sources.isEmpty {
                illumination.contents = nil
                lightMap = nil
            } else {
                if image != nil || lightMap == nil {
                    lightMap = LightMap(image: sourceImage, viewport: bounds.size)
                }
                illumination.contentsGravity = scene.isDynamic ? .resize : .resizeAspectFill
                illumination.contents = lightMap?.illuminate(sources)
            }
        }
        if controls != scene.controls || image != nil || changed {
            controls = scene.controls
            cursor.configure(controls)
            lastPoint = nil
            updateTracking()
        }
        shade.opacity = 1 - Float(scene.light) / 100
        motion.opacity = Float(scene.strength) / 100
        if effect != scene.effect {
            effect = scene.effect
            rebuildParticles()
        }
        setSpeed(Float(scene.speed) / 100)
    }

    func setSceneProps(_ props: [String: String]) {
        page?.setProps(props)
        videoView?.setProps(props)
    }

    func sendAudio(_ frame: AudioTelemetry) {
        page?.sendAudio(frame)
        videoView?.sendAudio(frame)
    }

    func sendMedia(_ info: MediaTelemetry) {
        lastMedia = info
        page?.sendMedia(info)
        videoView?.sendMedia(info)
    }

    func applyPreferences(_ prefs: Preferences) {
        renderPrefs = prefs
        page?.setQuality(fps: prefs.safeFps, quality: prefs.qualityScale)
    }

    func setSpeed(_ rate: Float) {
        page?.pause(rate == 0)
        videoView?.pause(rate == 0)
        if rate > 0 {
            page?.setSpeed(Double(rate))
            videoView?.setSpeed(rate)
        }
        guard rate != clock.speed else { return }
        let now = CACurrentMediaTime()
        let elapsed = clock.convertTime(now, from: nil)
        clock.speed = rate
        clock.timeOffset = elapsed
        clock.beginTime = overlay.layer!.convertTime(now, from: nil)
        updateTracking()
    }

    override func viewDidMoveToWindow() { updateTracking() }
    deinit {
        timer?.invalidate()
        removeClickMonitors()
    }

    private func removeClickMonitors() {
        if let m = clickLocalMonitor { NSEvent.removeMonitor(m); clickLocalMonitor = nil }
        if let m = clickGlobalMonitor { NSEvent.removeMonitor(m); clickGlobalMonitor = nil }
    }

    func updateTracking() {
        timer?.invalidate()
        timer = nil
        removeClickMonitors()
        let scale = editingLights ? 1 : 1 + CGFloat(controls.depth) * 0.0015
        camera.setAffineTransform(CGAffineTransform(scaleX: scale, y: scale))
        camera.position = CGPoint(x: bounds.midX, y: bounds.midY)
        let dynamicFrame = bounds.insetBy(dx: bounds.width * (1 - scale) / 2, dy: bounds.height * (1 - scale) / 2)
        page?.frame = dynamicFrame
        videoView?.frame = dynamicFrame
        lastPoint = nil
        pendingClick = false
        guard window != nil, clock.speed != 0, watching else { return }
        if sceneInteractive {
            clickLocalMonitor = NSEvent.addLocalMonitorForEvents(matching: .leftMouseDown) { [weak self] ev in
                self?.pendingClick = true
                return ev
            }
            clickGlobalMonitor = NSEvent.addGlobalMonitorForEvents(matching: .leftMouseDown) { [weak self] _ in
                self?.pendingClick = true
            }
        }
        let interval: TimeInterval = sceneInteractive ? (1.0 / 60.0) : (1.0 / 30.0)
        let tick = Timer(timeInterval: interval, repeats: true) { [weak self] _ in self?.track() }
        tick.tolerance = sceneInteractive ? 0.003 : 0.006
        RunLoop.main.add(tick, forMode: .common)
        timer = tick
    }

    func track() {
        guard watching, let window else { return }
        let p = convert(window.mouseLocationOutsideOfEventStream, from: nil)
        let inside = bounds.contains(p)
        let pressedNow = (NSEvent.pressedMouseButtons & 1) != 0
        let tapEdge = pendingClick && !lastDown
        pendingClick = false
        let down = inside && (pressedNow || tapEdge)
        guard p != lastPoint || down != lastDown || inside != wasInside else { return }
        lastPoint = p
        lastDown = down
        wasInside = inside
        if let page, (controls.depth > 0 || sceneInteractive), bounds.width > 1, bounds.height > 1 {
            page.sendPointer(x: inside ? Double(p.x / bounds.width) : 0.5,
                             y: inside ? Double(p.y / bounds.height) : 0.5,
                             active: inside, down: down)
        }
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        cursor.move(inside ? p : nil, height: bounds.height)
        if controls.depth > 0 {
            let amount = inside ? CGFloat(controls.depth) * 0.0014 : 0
            let dx = (bounds.midX - p.x) * amount, dy = (bounds.midY - p.y) * amount
            camera.position = CGPoint(x: bounds.midX + dx, y: bounds.midY + dy)
            if let page {
                page.setFrameOrigin(CGPoint(x: bounds.midX - page.frame.width / 2 + dx, y: bounds.midY - page.frame.height / 2 + dy))
            }
            if let videoView {
                videoView.setFrameOrigin(CGPoint(x: bounds.midX - videoView.frame.width / 2 + dx, y: bounds.midY - videoView.frame.height / 2 + dy))
            }
        }
        CATransaction.commit()
    }
}

final class Desktop: NSWindow {
    let canvas: Canvas
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }

    init(screen: NSScreen, scene: Scene, image: CGImage, preferences: Preferences) {
        canvas = Canvas(NSRect(origin: .zero, size: screen.frame.size))
        super.init(contentRect: screen.frame, styleMask: .borderless, backing: .buffered, defer: false)
        setFrame(screen.frame, display: true)
        isReleasedWhenClosed = false
        canHide = false
        isOpaque = true
        backgroundColor = .black
        // Sit directly beneath Finder's desktop icons and above all system wallpaper/video layers.
        level = NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.desktopIconWindow)) - 1)
        ignoresMouseEvents = true
        hasShadow = false
        collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle, .fullScreenNone]
        animationBehavior = .none
        contentView = canvas
        canvas.applyPreferences(preferences)
        canvas.render(scene, image: image)
        orderFrontRegardless()
    }
}
