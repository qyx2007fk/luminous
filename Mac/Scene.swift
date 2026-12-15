import AppKit
import ImageIO
import UniformTypeIdentifiers

let assets = Bundle.main.resourceURL!.appendingPathComponent("Assets")
let library:URL = {
    let support = FileManager.default.urls(for:.applicationSupportDirectory,in:.userDomainMask)[0]
    let legacy = support.appendingPathComponent("LumaWallpaper",isDirectory:true)
    let current = support.appendingPathComponent("LuminousWallpaper",isDirectory:true)
    let files = FileManager.default
    if !files.fileExists(atPath:current.appendingPathComponent("library.json").path),
       files.fileExists(atPath:legacy.appendingPathComponent("library.json").path) {
        return legacy
    }
    return current
}()
let effects = ["流光", "飘雪", "流星", "萤火", "落樱", "细雨", "气泡", "枫叶", "余烬", "棱晶", "闪星", "飞絮"]
// Both native clients use the same bundled catalogs. Fields contain no quoting.
func catalog(_ name:String) -> [[Substring]] {
    let url = assets.appendingPathComponent(name+".csv")
    guard let text = try? String(contentsOf:url, encoding:.utf8) else { return [] }
    return text.split(whereSeparator: \.isNewline).dropFirst().map { $0.split(separator:",") }
}

let originals:[Scene] = {
    let items = catalog("scenes").compactMap { row -> Scene? in
        guard row.count == 4, let effect = Int(row[2]), let strength = Int(row[3]),
              effects.indices.contains(effect), (0...100).contains(strength) else { return nil }
        return Scene(name:String(row[1]), file:String(row[0]), effect:effect, strength:strength)
    }
    return items.isEmpty ? [Scene(name:"夏夜花火",file:"0.html",effect:0,strength:0)] : items
}()

struct Scene: Codable, Equatable {
    var name: String
    var file: String
    var effect: Int
    var speed = 100
    var light = 100
    var strength = 85
    var points:[PointLight]?
    var interaction: Interaction?
    var controls:Interaction { interaction ?? Interaction() }
    var isWeb:Bool { file.hasSuffix(".html") }
    var valid:Bool {
        sources.count <= 4 && sources.allSatisfy { $0.valid } && effects.indices.contains(effect) && trails.indices.contains(controls.trail)
        && lights.indices.contains(controls.lamp) && (25...200).contains(speed)
        && [strength,light,controls.size,controls.length,controls.depth,controls.glow,controls.radius]
            .allSatisfy { (0...100).contains($0) }
    }

    func picture(size: Int) -> CGImage? {
        guard file == (file as NSString).lastPathComponent else { return nil }
        let builtin = originals.contains { $0.file == file }
        if builtin {
            let name = isWeb ? "t" + (file as NSString).deletingPathExtension + ".jpg"
                             : (size <= 640 ? "t" + file : file)
            return loadImage(assets.appendingPathComponent(name), size)
        }
        if isWeb {
            guard FileManager.default.fileExists(atPath:library.appendingPathComponent(file).path) else { return nil }
            return texture("icon",min(size,512))
        }
        return loadImage(library.appendingPathComponent(file), size)
    }
}

func loadImage(_ url: URL, _ size: Int) -> CGImage? {
    guard let source = CGImageSourceCreateWithURL(url as CFURL, nil) else { return nil }
    let options: [CFString:Any] = [kCGImageSourceCreateThumbnailFromImageAlways:true,
        kCGImageSourceCreateThumbnailWithTransform:true, kCGImageSourceThumbnailMaxPixelSize:size,
        kCGImageSourceShouldCacheImmediately:true]
    return CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary)
}

struct Library: Codable {
    var saved = [Scene]()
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
        let stem = (scene.file as NSString).deletingPathExtension
        if UUID(uuidString: stem) != nil { return }
        if let idx = Int(stem), !originals.isEmpty {
            scene.file = originals[abs(idx) % originals.count].file
        }
    }

    static func read() -> Library {
        guard let bytes = try? Data(contentsOf: url),
              var value = try? JSONDecoder().decode(Library.self, from: bytes) else { return Library() }
        for i in value.saved.indices { migrate(&value.saved[i]) }
        if var active = value.active { migrate(&active); value.active = active }
        value.saved.removeAll { !$0.valid }
        if let scene = value.active, !scene.valid { value.active = nil }
        return value
    }

    func write() throws {
        try FileManager.default.createDirectory(at: library, withIntermediateDirectories: true)
        try JSONEncoder().encode(self).write(to: Self.url, options: .atomic)
    }

    mutating func addImage(_ url: URL) throws {
        if ["html","htm"].contains(url.pathExtension.lowercased()) {
            try importHTML(url)
            return
        }
        guard let image = loadImage(url, 3840) else { throw CocoaError(.fileReadCorruptFile) }
        let item = Scene(name: url.deletingPathExtension().lastPathComponent,
                         file: UUID().uuidString+".jpg", effect: 0)
        try FileManager.default.createDirectory(at: library, withIntermediateDirectories: true)
        let copy = library.appendingPathComponent(item.file)
        guard let sink = CGImageDestinationCreateWithURL(copy as CFURL, UTType.jpeg.identifier as CFString, 1, nil)
        else { throw CocoaError(.fileWriteUnknown) }
        CGImageDestinationAddImage(sink,image,[kCGImageDestinationLossyCompressionQuality:0.94] as CFDictionary)
        guard CGImageDestinationFinalize(sink) else { throw CocoaError(.fileWriteUnknown) }
        saved.append(item)
        do { try write() } catch {
            saved.removeLast()
            try? FileManager.default.removeItem(at: copy)
            throw error
        }
    }

    func discardUnused(_ file: String?) {
        guard let file, file.hasSuffix(".jpg") || file.hasSuffix(".html"),
              UUID(uuidString:(file as NSString).deletingPathExtension) != nil,
              active?.file != file, !saved.contains(where: { $0.file == file }) else { return }
        try? FileManager.default.removeItem(at: library.appendingPathComponent(file))
    }
}

// The compositor moves two tiled transparent planes. Each tile references
// the same decoded image, and no display-link or drawing loop runs in the app.
final class Canvas: NSView {
    let base = CALayer(), motion = CALayer(), shade = CALayer()
    let world = CALayer(), camera = CALayer(), clock = CALayer()
    let cursor = CursorLayers()
    let overlay = Surface()
    var page:LocalPage?
    private var current = ""
    private var controls = Interaction()
    private var timer:Timer?
    private var lastPoint:CGPoint?
    private var lastDown = false
    private var wasInside = false
    var editingLights = false { didSet { updateTracking() } }
    private var watching:Bool { !editingLights && (controls.depth > 0 || controls.trail > 0) }
    let illumination = CALayer()
    private(set) var sourceImage:CGImage?
    private var lightMap:LightMap?
    private var sources = [PointLight]()
    private var effect = -1
    private var lastSize = CGSize.zero
    private var isWebScene = false
    private var renderPrefs = Preferences()
    override var isFlipped: Bool { true }

    init(_ frame: NSRect) {
        super.init(frame:frame)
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
        for part in [motion,cursor.sparks,shade] {
            part.frame = bounds
            clock.addSublayer(part)
        }
        base.contentsGravity = .resizeAspectFill
        shade.backgroundColor = NSColor.black.cgColor
    }

    required init?(coder:NSCoder) { fatalError() }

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
            illumination.contentsGravity = isWebScene ? .resize : .resizeAspectFill
            illumination.contents = lightMap?.illuminate(sources)
        }
        updateTracking()
        CATransaction.commit()
    }

    private func rebuildParticles() {
        motion.sublayers = nil
        guard effect >= 0, bounds.width > 1, bounds.height > 1,
              let texture = loadImage(assets.appendingPathComponent("fx\(effect).png"),768) else { return }
        for i in 0...1 {
            let size = ceil(bounds.height * (i == 0 ? 0.74 : 0.51))
            let plane = CALayer()
            plane.frame = bounds
            plane.opacity = i == 0 ? 1 : 0.56
            motion.addSublayer(plane)
            for x in -1...Int(ceil(bounds.width/size)) {
                for y in -1...Int(ceil(bounds.height/size)) {
                    let tile = CALayer()
                    tile.frame = CGRect(x:CGFloat(x)*size,y:CGFloat(y)*size,width:size,height:size)
                    tile.contents = texture
                    plane.addSublayer(tile)
                }
            }
            let dx = [0,0,-1,1,1,0,0,1,0,-1,0,1][effect]
            let dy = [-1,1,1,-1,1,1,-1,1,-1,1,-1,-1][effect]
            let slide = CABasicAnimation(keyPath:"transform.translation")
            slide.fromValue = NSValue(point:.zero)
            slide.toValue = NSValue(point:NSPoint(x:CGFloat(dx)*size,y:CGFloat(dy)*size))
            slide.duration = [14,8,3.2,20,10,1.25,9,8,5,12,16,17][effect] * (i == 0 ? 1 : 1.35)
            slide.repeatCount = .infinity
            slide.timingFunction = CAMediaTimingFunction(name:.linear)
            plane.add(slide,forKey:"drift")
        }
    }

    func render(_ scene: Scene, image: CGImage? = nil) {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        defer { CATransaction.commit() }
        lastSize = bounds.size
        isWebScene = scene.isWeb
        let changed = current != scene.file
        if changed {
            current = scene.file
            lightMap = nil
            page?.removeFromSuperview()
            page = nil
            sourceImage = nil
            base.contents = nil
            animateScene(world,scene.file)
            world.insertSublayer(base,at:0)
            if scene.isWeb {
                let html = LocalPage(frame:bounds, file:scene.file)
                html.setQuality(fps: renderPrefs.safeFps, quality: renderPrefs.qualityScale)
                addSubview(html,positioned:.below,relativeTo:overlay)
                page = html
            }
        }
        if let image, !scene.isWeb {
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
                    lightMap = LightMap(image:sourceImage,viewport:bounds.size)
                }
                illumination.contentsGravity = scene.isWeb ? .resize : .resizeAspectFill
                illumination.contents = lightMap?.illuminate(sources)
            }
        }
        if controls != scene.controls || image != nil || changed {
            controls = scene.controls
            cursor.configure(controls)
            lastPoint = nil
            updateTracking()
        }
        shade.opacity = 1-Float(scene.light)/100
        motion.opacity = Float(scene.strength)/100
        if effect != scene.effect {
            effect = scene.effect
            rebuildParticles()
        }
        setSpeed(Float(scene.speed)/100)
    }

    func applyPreferences(_ prefs: Preferences) {
        renderPrefs = prefs
        page?.setQuality(fps: prefs.safeFps, quality: prefs.qualityScale)
    }

    func setSpeed(_ rate: Float) {
        page?.pause(rate == 0)
        if rate > 0 { page?.setSpeed(Double(rate)) }
        guard rate != clock.speed else { return }
        let now = CACurrentMediaTime()
        let elapsed = clock.convertTime(now,from:nil)
        clock.speed = rate
        clock.timeOffset = elapsed
        clock.beginTime = overlay.layer!.convertTime(now,from:nil)
        updateTracking()
    }

    override func viewDidMoveToWindow() { updateTracking() }
    deinit { timer?.invalidate() }

    func updateTracking() {
        timer?.invalidate()
        timer = nil
        let scale = editingLights ? 1 : 1+CGFloat(controls.depth)*0.0015
        camera.setAffineTransform(CGAffineTransform(scaleX:scale,y:scale))
        camera.position = CGPoint(x:bounds.midX,y:bounds.midY)
        page?.frame = bounds.insetBy(dx:bounds.width*(1-scale)/2,dy:bounds.height*(1-scale)/2)
        lastPoint = nil
        guard window != nil, clock.speed != 0, watching else { return }
        let tick = Timer(timeInterval:1/30,repeats:true) { [weak self] _ in self?.track() }
        tick.tolerance = 0.006
        RunLoop.main.add(tick,forMode:.common)
        timer = tick
    }

    func track() {
        guard watching, let window else { return }
        let p = convert(window.mouseLocationOutsideOfEventStream,from:nil)
        let inside = bounds.contains(p)
        let down = inside && (NSEvent.pressedMouseButtons & 1) != 0
        guard p != lastPoint || down != lastDown || inside != wasInside else { return }
        lastPoint = p
        lastDown = down
        wasInside = inside
        if let page, controls.depth > 0, bounds.width > 1, bounds.height > 1 {
            page.sendPointer(x: inside ? Double(p.x / bounds.width) : 0.5,
                             y: inside ? Double(p.y / bounds.height) : 0.5,
                             active: inside, down: down)
        }
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        cursor.move(inside ? p : nil,height:bounds.height)
        if controls.depth > 0 {
            let amount = inside ? CGFloat(controls.depth)*0.0014 : 0
            let dx = (bounds.midX-p.x)*amount, dy = (bounds.midY-p.y)*amount
            camera.position = CGPoint(x:bounds.midX+dx,y:bounds.midY+dy)
            if let page {
                page.setFrameOrigin(CGPoint(x:bounds.midX-page.frame.width/2+dx,y:bounds.midY-page.frame.height/2+dy))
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
        canvas = Canvas(NSRect(origin:.zero,size:screen.frame.size))
        super.init(contentRect:screen.frame,styleMask:.borderless,backing:.buffered,defer:false)
        setFrame(screen.frame,display:false)
        isReleasedWhenClosed = false
        level = NSWindow.Level(rawValue:Int(CGWindowLevelForKey(.desktopWindow))+1)
        ignoresMouseEvents = true
        hasShadow = false
        collectionBehavior = [.canJoinAllSpaces,.stationary,.ignoresCycle,.fullScreenNone]
        animationBehavior = .none
        contentView = canvas
        canvas.applyPreferences(preferences)
        canvas.render(scene,image:image)
        orderFrontRegardless()
    }
}
