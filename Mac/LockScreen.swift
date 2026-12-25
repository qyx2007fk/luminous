import AppKit
import AVFoundation
import CoreMedia
import ImageIO
import UniformTypeIdentifiers
import WebKit

struct LockScreenState: Codable, Equatable {
    var originals = [String: String]()
    var currentFile: String?
    var currentName: String?
}

final class LockScreenManager {
    static let shared = LockScreenManager()

    private let fm = FileManager.default
    private(set) var state: LockScreenState
    private var activeToken = 0
    private var activeCapturer: OffscreenWebCapturer?

    var folder: URL {
        library.appendingPathComponent("LockScreen", isDirectory: true)
    }

    private var stateURL: URL {
        folder.appendingPathComponent("state.json")
    }

    var canRestore: Bool {
        !state.originals.isEmpty
    }

    var currentName: String? {
        guard let file = state.currentFile,
              fm.fileExists(atPath: folder.appendingPathComponent(file).path) else {
            return nil
        }
        return state.currentName
    }

    private init() {
        let dir = library.appendingPathComponent("LockScreen", isDirectory: true)
        let url = dir.appendingPathComponent("state.json")
        if let bytes = try? Data(contentsOf: url),
           let decoded = try? JSONDecoder().decode(LockScreenState.self, from: bytes) {
            state = decoded
        } else {
            state = LockScreenState()
        }
    }

    private func saveState() throws {
        try fm.createDirectory(at: folder, withIntermediateDirectories: true)
        try JSONEncoder().encode(state).write(to: stateURL, options: .atomic)
    }

    private static func screenKey(for screen: NSScreen) -> String {
        if let num = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber {
            return "display-\(num.uint32Value)"
        }
        return "main"
    }

    private func captureOriginalsIfNeeded(for screens: [NSScreen]) {
        let lockPrefix = folder.standardizedFileURL.path
        var changed = false
        for (idx, screen) in screens.enumerated() {
            let key = Self.screenKey(for: screen)
            guard state.originals[key] == nil,
                  let currentURL = NSWorkspace.shared.desktopImageURL(for: screen) else { continue }
            let path = currentURL.standardizedFileURL.path
            guard !path.hasPrefix(lockPrefix) else { continue }
            state.originals[key] = path
            if idx == 0 && state.originals["default"] == nil {
                state.originals["default"] = path
            }
            changed = true
        }
        if changed {
            try? saveState()
        }
    }

    private static func targetPixelSize() -> CGSize {
        let screens = NSScreen.screens
        var best = CGSize(width: 2880, height: 1800)
        var bestArea = 0.0
        for s in screens {
            let scale = max(1.0, s.backingScaleFactor)
            let w = round(s.frame.width * scale)
            let h = round(s.frame.height * scale)
            let area = Double(w * h)
            if area > bestArea {
                bestArea = area
                best = CGSize(width: w, height: h)
            }
        }
        return best
    }

    private static func primaryCaptureScreen() -> NSScreen? {
        NSScreen.screens.max { a, b in
            let areaA = a.frame.width * a.backingScaleFactor * a.frame.height * a.backingScaleFactor
            let areaB = b.frame.width * b.backingScaleFactor * b.frame.height * b.backingScaleFactor
            return areaA < areaB
        } ?? NSScreen.main ?? NSScreen.screens.first
    }

    func applyImageFile(_ sourceURL: URL, displayName: String? = nil) throws -> String {
        guard let cg = loadImage(sourceURL, 5120) else {
            throw NSError(domain: "Luminous.LockScreen", code: 1,
                          userInfo: [NSLocalizedDescriptionKey: "无法读取所选图片文件，请选择 PNG / JPG / HEIC / WebP 图片。"])
        }
        let label = displayName ?? sourceURL.deletingPathExtension().lastPathComponent
        let finalImage = Self.flattenOpaque(cg) ?? cg
        try applyCGImage(finalImage, displayName: label)
        return label
    }

    func applyScene(_ scene: Scene,
                    liveCanvas: Canvas?,
                    previewCanvas: Canvas?,
                    completion: @escaping (Result<String, Error>) -> Void) {
        activeToken += 1
        let token = activeToken
        activeCapturer?.cancel()
        activeCapturer = nil

        let displayName = scene.name

        // 1. Static photo scene: render full-resolution image with lighting & brightness directly.
        if !scene.isDynamic {
            DispatchQueue.global(qos: .userInitiated).async {
                let raw = scene.picture(size: 5120)
                DispatchQueue.main.async {
                    guard token == self.activeToken else { return }
                    guard let raw else {
                        completion(.failure(CocoaError(.fileReadCorruptFile)))
                        return
                    }
                    let composed = Self.composeSceneImage(base: raw, scene: scene, targetPixels: Self.targetPixelSize()) ?? raw
                    do {
                        try self.applyCGImage(composed, displayName: displayName)
                        completion(.success(displayName))
                    } catch {
                        completion(.failure(error))
                    }
                }
            }
            return
        }

        // 2. Native video scene (MP4/MOV): extract full-resolution frame at current playback time.
        if scene.isNativeVideo {
            let captureTime = liveCanvas?.videoView?.currentPlaybackTime
                ?? previewCanvas?.videoView?.currentPlaybackTime
                ?? CMTime(seconds: 0.5, preferredTimescale: 600)
            let videoURL = library.appendingPathComponent(scene.file)
            DispatchQueue.global(qos: .userInitiated).async {
                let frame = Self.extractFullVideoFrame(from: videoURL, at: captureTime) ?? scene.picture(size: 3840)
                DispatchQueue.main.async {
                    guard token == self.activeToken else { return }
                    guard let frame else {
                        completion(.failure(NSError(domain: "Luminous.LockScreen", code: 2,
                                                    userInfo: [NSLocalizedDescriptionKey: "无法从视频壁纸提取高清锁屏帧。"])))
                        return
                    }
                    let composed = Self.composeSceneImage(base: frame, scene: scene, targetPixels: Self.targetPixelSize(), applyVideoFilters: true) ?? frame
                    do {
                        try self.applyCGImage(composed, displayName: displayName)
                        completion(.success(displayName))
                    } catch {
                        completion(.failure(error))
                    }
                }
            }
            return
        }

        // 3. Web / WebGL / 2.5D Vivified / WebM / Package scene:
        //    Render a clean (no frozen clock/music) native-Retina frame offscreen,
        //    verify it is non-blank, and fall back seamlessly to live/preview WebView or artwork.
        let finishWithImage: (CGImage?) -> Void = { [weak self] captured in
            guard let self, token == self.activeToken else { return }
            self.activeCapturer = nil
            if let captured, Self.isNonBlankImage(captured) {
                let composed = Self.composeSceneImage(base: captured, scene: scene, targetPixels: CGSize(width: captured.width, height: captured.height)) ?? captured
                do {
                    try self.applyCGImage(composed, displayName: displayName)
                    completion(.success(displayName))
                } catch {
                    completion(.failure(error))
                }
                return
            }
            // Fallback 1: snapshot active full-screen desktop or live editor preview WebView.
            let fallbackPage = (liveCanvas?.page?.isReadyForSnapshot == true ? liveCanvas?.page : nil)
                ?? (previewCanvas?.page?.isReadyForSnapshot == true ? previewCanvas?.page : nil)
            if let page = fallbackPage {
                page.captureSnapshot(hideTransientOverlays: true) { [weak self] liveCG in
                    guard let self, token == self.activeToken else { return }
                    let candidate = (liveCG != nil && Self.isNonBlankImage(liveCG!)) ? liveCG : scene.picture(size: 3840)
                    guard let finalCG = candidate else {
                        completion(.failure(NSError(domain: "Luminous.LockScreen", code: 3,
                                                    userInfo: [NSLocalizedDescriptionKey: "未能截取到有效的动态壁纸画面，请等待壁纸加载完成后重试。"])))
                        return
                    }
                    let composed = Self.composeSceneImage(base: finalCG, scene: scene, targetPixels: CGSize(width: finalCG.width, height: finalCG.height)) ?? finalCG
                    do {
                        try self.applyCGImage(composed, displayName: displayName)
                        completion(.success(displayName))
                    } catch {
                        completion(.failure(error))
                    }
                }
            } else if let pic = scene.picture(size: 3840) {
                let composed = Self.composeSceneImage(base: pic, scene: scene, targetPixels: Self.targetPixelSize()) ?? pic
                do {
                    try self.applyCGImage(composed, displayName: displayName)
                    completion(.success(displayName))
                } catch {
                    completion(.failure(error))
                }
            } else {
                completion(.failure(NSError(domain: "Luminous.LockScreen", code: 3,
                                            userInfo: [NSLocalizedDescriptionKey: "未能截取到有效的壁纸画面。"])))
            }
        }

        if let screen = Self.primaryCaptureScreen() {
            let capturer = OffscreenWebCapturer(scene: scene, screen: screen)
            activeCapturer = capturer
            capturer.capture { cg in
                finishWithImage(cg)
            }
        } else {
            finishWithImage(nil)
        }
    }

    func applyCGImage(_ image: CGImage, displayName: String) throws {
        let screens = NSScreen.screens
        guard !screens.isEmpty else {
            throw NSError(domain: "Luminous.LockScreen", code: 4,
                          userInfo: [NSLocalizedDescriptionKey: "未检测到可用显示器。"])
        }
        captureOriginalsIfNeeded(for: screens)

        try fm.createDirectory(at: folder, withIntermediateDirectories: true)
        // Always write to a brand-new unique filename so macOS WallpaperAgent never skips due to URL caching.
        let fileName = "lock_\(UUID().uuidString).png"
        let destURL = folder.appendingPathComponent(fileName)
        guard let sink = CGImageDestinationCreateWithURL(destURL as CFURL, UTType.png.identifier as CFString, 1, nil) else {
            throw NSError(domain: "Luminous.LockScreen", code: 5,
                          userInfo: [NSLocalizedDescriptionKey: "无法创建锁屏壁纸图像文件。"])
        }
        CGImageDestinationAddImage(sink, image, nil)
        guard CGImageDestinationFinalize(sink) else {
            try? fm.removeItem(at: destURL)
            throw NSError(domain: "Luminous.LockScreen", code: 5,
                          userInfo: [NSLocalizedDescriptionKey: "保存锁屏壁纸图像失败。"])
        }

        let options: [NSWorkspace.DesktopImageOptionKey: Any] = [
            .imageScaling: NSImageScaling.scaleProportionallyUpOrDown.rawValue,
            .allowClipping: true
        ]
        var lastError: Error?
        var appliedCount = 0
        for screen in screens {
            do {
                try NSWorkspace.shared.setDesktopImageURL(destURL, for: screen, options: options)
                appliedCount += 1
            } catch {
                lastError = error
            }
        }
        guard appliedCount > 0 else {
            try? fm.removeItem(at: destURL)
            throw lastError ?? NSError(domain: "Luminous.LockScreen", code: 6,
                                       userInfo: [NSLocalizedDescriptionKey: "系统拒绝更新锁屏壁纸。"])
        }

        state.currentFile = fileName
        state.currentName = displayName
        try saveState()
        cleanupOldLockFiles(keeping: fileName)
    }

    func restoreOriginal() throws {
        activeToken += 1
        activeCapturer?.cancel()
        activeCapturer = nil

        guard !state.originals.isEmpty else {
            throw NSError(domain: "Luminous.LockScreen", code: 7,
                          userInfo: [NSLocalizedDescriptionKey: "当前没有可还原的系统原始锁屏记录。"])
        }
        let screens = NSScreen.screens
        guard !screens.isEmpty else {
            throw NSError(domain: "Luminous.LockScreen", code: 4,
                          userInfo: [NSLocalizedDescriptionKey: "未检测到可用显示器。"])
        }

        var restored = 0
        var lastError: Error?
        for screen in screens {
            let key = Self.screenKey(for: screen)
            guard let path = state.originals[key] ?? state.originals["default"],
                  fm.fileExists(atPath: path) else { continue }
            let url = URL(fileURLWithPath: path)
            let isSystemAsset = path.hasPrefix("/System/Library/") || path.hasPrefix("/Library/")
            let options: [NSWorkspace.DesktopImageOptionKey: Any] = isSystemAsset ? [:] : [
                .imageScaling: NSImageScaling.scaleProportionallyUpOrDown.rawValue,
                .allowClipping: true
            ]
            do {
                try NSWorkspace.shared.setDesktopImageURL(url, for: screen, options: options)
                restored += 1
            } catch {
                lastError = error
            }
        }
        guard restored > 0 else {
            throw lastError ?? NSError(domain: "Luminous.LockScreen", code: 8,
                                       userInfo: [NSLocalizedDescriptionKey: "原始系统壁纸文件已不存在，请在「系统设置 → 墙纸」中重新选择。"])
        }

        state.originals = [:]
        state.currentFile = nil
        state.currentName = nil
        try saveState()
        cleanupOldLockFiles(keeping: nil)
    }

    private func cleanupOldLockFiles(keeping activeFile: String?) {
        guard let items = try? fm.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil) else { return }
        for url in items {
            let name = url.lastPathComponent
            guard name.hasPrefix("lock_") && name.hasSuffix(".png") else { continue }
            if name != activeFile {
                try? fm.removeItem(at: url)
            }
        }
    }

    private static func extractFullVideoFrame(from videoURL: URL, at time: CMTime) -> CGImage? {
        guard FileManager.default.fileExists(atPath: videoURL.path) else { return nil }
        let asset = AVURLAsset(url: videoURL)
        let gen = AVAssetImageGenerator(asset: asset)
        gen.appliesPreferredTrackTransform = true
        gen.maximumSize = CGSize(width: 5120, height: 5120)
        gen.requestedTimeToleranceBefore = CMTime(seconds: 0.25, preferredTimescale: 600)
        gen.requestedTimeToleranceAfter = CMTime(seconds: 0.25, preferredTimescale: 600)
        let safeTime = (time.isValid && !time.isIndefinite && time.seconds >= 0) ? time : CMTime(seconds: 0.5, preferredTimescale: 600)
        if let cg = try? gen.copyCGImage(at: safeTime, actualTime: nil) { return cg }
        if let cg = try? gen.copyCGImage(at: CMTime(seconds: 0.5, preferredTimescale: 600), actualTime: nil) { return cg }
        return try? gen.copyCGImage(at: .zero, actualTime: nil)
    }

    private static func flattenOpaque(_ image: CGImage) -> CGImage? {
        let w = image.width
        let h = image.height
        guard w > 0, h > 0 else { return nil }
        let cs = image.colorSpace ?? CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        guard let ctx = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8,
                                  bytesPerRow: 0, space: cs,
                                  bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
        ctx.interpolationQuality = .high
        ctx.setFillColor(CGColor(red: 0, green: 0, blue: 0, alpha: 1))
        ctx.fill(CGRect(x: 0, y: 0, width: w, height: h))
        ctx.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        return ctx.makeImage()
    }

    private static func composeSceneImage(base: CGImage,
                                          scene: Scene,
                                          targetPixels: CGSize,
                                          applyVideoFilters: Bool = false) -> CGImage? {
        let needsLight = !scene.sources.isEmpty
        let needsShade = scene.light < 100
        let needsVideoMood = applyVideoFilters && ((Int(scene.sceneProps["_mood"] ?? "0") ?? 0) > 0)
        let needsVideoVig = applyVideoFilters && ((Int(scene.sceneProps["_vignette"] ?? "0") ?? 0) > 0)

        let outW: Int
        let outH: Int
        if scene.isDynamic {
            outW = max(1, base.width)
            outH = max(1, base.height)
        } else {
            outW = max(1, min(5120, Int(round(max(CGFloat(base.width), targetPixels.width)))))
            outH = max(1, min(5120, Int(round(CGFloat(outW) * (targetPixels.height / max(1, targetPixels.width))))))
        }

        if !needsLight && !needsShade && !needsVideoMood && !needsVideoVig && base.width == outW && base.height == outH {
            return flattenOpaque(base) ?? base
        }

        let cs = CGColorSpace(name: CGColorSpace.sRGB) ?? CGColorSpaceCreateDeviceRGB()
        guard let ctx = CGContext(data: nil, width: outW, height: outH, bitsPerComponent: 8,
                                  bytesPerRow: 0, space: cs,
                                  bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
        ctx.interpolationQuality = .high
        let canvasRect = CGRect(x: 0, y: 0, width: outW, height: outH)
        ctx.setFillColor(CGColor(red: 0, green: 0, blue: 0, alpha: 1))
        ctx.fill(canvasRect)

        // Aspect-fill base image into output canvas.
        let srcAspect = CGFloat(base.width) / max(1, CGFloat(base.height))
        let dstAspect = CGFloat(outW) / max(1, CGFloat(outH))
        var drawRect = canvasRect
        if srcAspect > dstAspect {
            let scaledW = CGFloat(outH) * srcAspect
            drawRect = CGRect(x: (CGFloat(outW) - scaledW) * 0.5, y: 0, width: scaledW, height: CGFloat(outH))
        } else if srcAspect < dstAspect {
            let scaledH = CGFloat(outW) / srcAspect
            drawRect = CGRect(x: 0, y: (CGFloat(outH) - scaledH) * 0.5, width: CGFloat(outW), height: scaledH)
        }
        ctx.draw(base, in: drawRect)

        // Optional video mood tint & vignette (matching VideoLayerView).
        if needsVideoMood {
            let mood = Int(scene.sceneProps["_mood"] ?? "0") ?? 0
            let tint: NSColor?
            switch mood {
            case 1: tint = NSColor(srgbRed: 1.0, green: 0.72, blue: 0.36, alpha: 0.16)
            case 2: tint = NSColor(srgbRed: 0.08, green: 0.45, blue: 0.56, alpha: 0.18)
            case 3: tint = NSColor(srgbRed: 0.62, green: 0.76, blue: 0.94, alpha: 0.14)
            case 4: tint = NSColor(srgbRed: 0.02, green: 0.04, blue: 0.10, alpha: 0.28)
            default: tint = nil
            }
            if let tint {
                ctx.setFillColor(tint.cgColor)
                ctx.fill(canvasRect)
            }
        }

        if needsVideoVig {
            let v = CGFloat(max(0, min(100, Int(scene.sceneProps["_vignette"] ?? "0") ?? 0))) / 100.0
            let colors = [
                NSColor(white: 0, alpha: 0).cgColor,
                NSColor(white: 0, alpha: 0).cgColor,
                NSColor(srgbRed: 0.015, green: 0.025, blue: 0.055, alpha: 0.80 * v).cgColor
            ] as CFArray
            if let grad = CGGradient(colorsSpace: cs, colors: colors, locations: [0.0, 0.45, 1.0]) {
                let center = CGPoint(x: CGFloat(outW) * 0.5, y: CGFloat(outH) * 0.5)
                let radius = max(CGFloat(outW), CGFloat(outH)) * 0.72
                ctx.drawRadialGradient(grad, startCenter: center, startRadius: 0,
                                       endCenter: center, endRadius: radius,
                                       options: [.drawsAfterEndLocation])
            }
        }

        // Optional custom point-light illumination.
        if needsLight {
            let lm = LightMap(image: scene.isDynamic ? nil : base, viewport: CGSize(width: outW, height: outH))
            if let glow = lm.illuminate(scene.sources) {
                ctx.draw(glow, in: canvasRect)
            }
        }

        // Optional brightness dimming shade.
        if needsShade {
            let alpha = max(0, min(0.85, 1.0 - CGFloat(scene.light) / 100.0))
            ctx.setFillColor(CGColor(red: 0, green: 0, blue: 0, alpha: alpha))
            ctx.fill(canvasRect)
        }

        return ctx.makeImage()
    }

    static func isNonBlankImage(_ image: CGImage) -> Bool {
        let w = 16, h = 16
        var pixels = [UInt8](repeating: 0, count: w * h * 4)
        let cs = CGColorSpaceCreateDeviceRGB()
        guard let ctx = CGContext(data: &pixels, width: w, height: h, bitsPerComponent: 8,
                                  bytesPerRow: w * 4, space: cs,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return false }
        ctx.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        var lit = 0
        for i in stride(from: 0, to: pixels.count, by: 4) {
            let r = pixels[i], g = pixels[i + 1], b = pixels[i + 2], a = pixels[i + 3]
            if a > 20 && max(r, max(g, b)) > 12 {
                lit += 1
            }
        }
        return lit >= 6
    }
}

// Renders a clean full-Retina frame of any Web / WebGL / 2.5D / Package scene without
// disturbing the live desktop wallpaper or burning a frozen clock/music overlay onto Lock Screen.
private final class OffscreenWebCapturer {
    private let scene: Scene
    private let screen: NSScreen
    private var window: NSWindow?
    private var page: LocalPage?
    private var finished = false
    private var completion: ((CGImage?) -> Void)?

    init(scene: Scene, screen: NSScreen) {
        self.scene = scene
        self.screen = screen
    }

    func capture(completion: @escaping (CGImage?) -> Void) {
        self.completion = completion
        let size = screen.frame.size
        let win = NSWindow(contentRect: screen.frame, styleMask: .borderless, backing: .buffered, defer: false)
        win.isReleasedWhenClosed = false
        win.isOpaque = false
        win.backgroundColor = .clear
        // Sub-threshold opacity keeps WindowServer/WebKit compositing active with zero visible flash.
        win.alphaValue = 0.004
        win.ignoresMouseEvents = true
        win.hasShadow = false
        win.collectionBehavior = [.transient, .ignoresCycle, .stationary]
        win.level = .normal

        let pageMode: LocalPage.Mode = scene.isWebVideo ? .video : (scene.isVivifiedPhoto ? .photo : .scene)
        let lp = LocalPage(frame: NSRect(origin: .zero, size: size), file: scene.file, mode: pageMode, immediateShow: true)
        let scale = max(2.0, Double(screen.backingScaleFactor))
        lp.setQuality(fps: 60, quality: scale)
        lp.setSpeed(max(0.25, Double(scene.speed) / 100.0))

        // Strip transient clock & music overlays so macOS Lock Screen stays clean.
        var cleanProps = scene.sceneProps
        cleanProps["_clock"] = "0"
        cleanProps["_music"] = "0"
        lp.setProps(cleanProps)

        lp.onReady = { [weak self] in
            // Allow WebGL shaders (RK4 LUT bake, 2.8K artwork decode, 2.5D canvas) to settle & render crisp frames.
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.90) {
                self?.takeSnapshotNow()
            }
        }

        win.contentView = lp
        win.orderFrontRegardless()
        window = win
        page = lp

        // Hard safety timeout so capture never hangs even on malformed custom HTML.
        DispatchQueue.main.asyncAfter(deadline: .now() + 4.0) { [weak self] in
            self?.finish(nil)
        }
    }

    private func takeSnapshotNow() {
        guard !finished, let page else { return }
        page.captureSnapshot(hideTransientOverlays: true) { [weak self] cg in
            self?.finish(cg)
        }
    }

    func cancel() {
        finish(nil)
    }

    private func finish(_ image: CGImage?) {
        guard !finished else { return }
        finished = true
        let cb = completion
        completion = nil
        page?.pause(true)
        page?.removeFromSuperview()
        page = nil
        window?.orderOut(nil)
        window?.close()
        window = nil
        cb?(image)
    }
}
