import AppKit
import AVFoundation
import CoreMedia

final class VideoLayerView: NSView {
    private let player: AVQueuePlayer
    private let looper: AVPlayerLooper
    private let playerLayer: AVPlayerLayer
    private let tintLayer = CALayer()
    private let vigLayer = CALayer()
    private let clockContainer = NSView()
    private let hmLabel = NSTextField(labelWithString: "")
    private let dtLabel = NSTextField(labelWithString: "")
    private var clockTimer: Timer?
    private var paused = false
    private var playbackRate: Float = 1.0
    private var props = [String: String]()
    override var isFlipped: Bool { true }

    init(frame: CGRect, url: URL) {
        let item = AVPlayerItem(url: url)
        self.player = AVQueuePlayer(playerItem: item)
        self.player.isMuted = true
        self.player.automaticallyWaitsToMinimizeStalling = false
        self.looper = AVPlayerLooper(player: self.player, templateItem: item)
        self.playerLayer = AVPlayerLayer(player: self.player)
        super.init(frame: frame)

        wantsLayer = true
        layer?.masksToBounds = true
        layer?.backgroundColor = NSColor.black.cgColor

        playerLayer.videoGravity = .resizeAspectFill
        playerLayer.frame = bounds
        layer?.addSublayer(playerLayer)

        tintLayer.frame = bounds
        tintLayer.opacity = 0
        layer?.addSublayer(tintLayer)

        vigLayer.frame = bounds
        vigLayer.opacity = 0
        vigLayer.contents = Self.makeVignetteImage()
        vigLayer.contentsGravity = .resize
        layer?.addSublayer(vigLayer)

        setupClockOverlay()
        player.playImmediately(atRate: playbackRate)
    }

    required init?(coder: NSCoder) { fatalError() }

    deinit {
        clockTimer?.invalidate()
        player.pause()
        looper.disableLooping()
    }

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    override func layout() {
        super.layout()
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        playerLayer.frame = bounds
        tintLayer.frame = bounds
        vigLayer.frame = bounds
        layoutClock()
        CATransaction.commit()
    }

    private func setupClockOverlay() {
        clockContainer.wantsLayer = true
        clockContainer.isHidden = true
        addSubview(clockContainer)

        hmLabel.alignment = .center
        hmLabel.textColor = NSColor(white: 1.0, alpha: 0.94)
        hmLabel.shadow = Self.textShadow()
        clockContainer.addSubview(hmLabel)

        dtLabel.alignment = .center
        dtLabel.textColor = NSColor(srgbRed: 0.95, green: 0.97, blue: 1.0, alpha: 0.82)
        dtLabel.shadow = Self.textShadow()
        clockContainer.addSubview(dtLabel)
        layoutClock()
    }

    private static func textShadow() -> NSShadow {
        let s = NSShadow()
        s.shadowBlurRadius = 18
        s.shadowOffset = NSSize(width: 0, height: -4)
        s.shadowColor = NSColor(white: 0, alpha: 0.45)
        return s
    }

    private func layoutClock() {
        let w = bounds.width
        let h = bounds.height
        let hmSize = max(36, min(120, w * 0.08))
        let dtSize = max(12, min(19, w * 0.014))
        hmLabel.font = .monospacedDigitSystemFont(ofSize: hmSize, weight: .ultraLight)
        dtLabel.font = .systemFont(ofSize: dtSize, weight: .regular)
        let boxH = hmSize * 1.15 + dtSize * 2.0
        clockContainer.frame = NSRect(x: 0, y: h * 0.15, width: w, height: boxH)
        hmLabel.frame = NSRect(x: 0, y: 0, width: w, height: hmSize * 1.15)
        dtLabel.frame = NSRect(x: 0, y: hmSize * 1.12, width: w, height: dtSize * 1.7)
    }

    private func updateClockText() {
        let now = Date()
        let cal = Calendar.current
        let hh = cal.component(.hour, from: now)
        let mm = cal.component(.minute, from: now)
        let mo = cal.component(.month, from: now)
        let dd = cal.component(.day, from: now)
        let wd = cal.component(.weekday, from: now)
        let days = ["", "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六"]
        hmLabel.stringValue = String(format: "%02d:%02d", hh, mm)
        dtLabel.stringValue = "\(mo) 月 \(dd) 日  ·  \(days[max(1, min(7, wd))])"
    }

    func setProps(_ next: [String: String]) {
        props = next
        let showClock = next["_clock"] == "1" || next["_clock"] == "true"
        clockContainer.isHidden = !showClock
        if showClock && !paused {
            updateClockText()
            if clockTimer == nil {
                let t = Timer(timeInterval: 5.0, repeats: true) { [weak self] _ in self?.updateClockText() }
                RunLoop.main.add(t, forMode: .common)
                clockTimer = t
            }
        } else {
            clockTimer?.invalidate()
            clockTimer = nil
        }

        let mood = Int(next["_mood"] ?? "0") ?? 0
        switch mood {
        case 1:
            tintLayer.backgroundColor = NSColor(srgbRed: 1.0, green: 0.72, blue: 0.36, alpha: 0.16).cgColor
            tintLayer.opacity = 1
        case 2:
            tintLayer.backgroundColor = NSColor(srgbRed: 0.08, green: 0.45, blue: 0.56, alpha: 0.18).cgColor
            tintLayer.opacity = 1
        case 3:
            tintLayer.backgroundColor = NSColor(srgbRed: 0.62, green: 0.76, blue: 0.94, alpha: 0.14).cgColor
            tintLayer.opacity = 1
        case 4:
            tintLayer.backgroundColor = NSColor(srgbRed: 0.02, green: 0.04, blue: 0.10, alpha: 0.28).cgColor
            tintLayer.opacity = 1
        default:
            tintLayer.opacity = 0
        }

        let v = Float(max(0, min(100, Int(next["_vignette"] ?? "0") ?? 0))) / 100.0
        vigLayer.opacity = v
    }

    func setSpeed(_ rate: Float) {
        playbackRate = max(0.25, min(2.0, rate))
        if !paused {
            player.rate = playbackRate
        }
    }

    func pause(_ value: Bool) {
        guard value != paused else { return }
        paused = value
        if paused {
            player.pause()
            clockTimer?.invalidate()
            clockTimer = nil
        } else {
            player.playImmediately(atRate: playbackRate)
            setProps(props)
        }
    }

    private static func makeVignetteImage() -> CGImage? {
        let size = 256
        let cs = CGColorSpaceCreateDeviceRGB()
        guard let ctx = CGContext(data: nil, width: size, height: size, bitsPerComponent: 8,
                                  bytesPerRow: size * 4, space: cs,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        let colors = [
            NSColor(white: 0, alpha: 0).cgColor,
            NSColor(white: 0, alpha: 0).cgColor,
            NSColor(srgbRed: 0.015, green: 0.025, blue: 0.055, alpha: 0.80).cgColor
        ] as CFArray
        let locs: [CGFloat] = [0.0, 0.45, 1.0]
        guard let grad = CGGradient(colorsSpace: cs, colors: colors, locations: locs) else { return nil }
        let center = CGPoint(x: size / 2, y: size / 2)
        ctx.drawRadialGradient(grad, startCenter: center, startRadius: 0,
                               endCenter: center, endRadius: CGFloat(size) * 0.72,
                               options: [.drawsAfterEndLocation])
        return ctx.makeImage()
    }

    static func extractThumbnail(from videoURL: URL, to destURL: URL) {
        let asset = AVURLAsset(url: videoURL)
        let gen = AVAssetImageGenerator(asset: asset)
        gen.appliesPreferredTrackTransform = true
        gen.maximumSize = CGSize(width: 1280, height: 1280)
        let time = CMTime(seconds: 0.5, preferredTimescale: 600)
        let cg = (try? gen.copyCGImage(at: time, actualTime: nil))
            ?? (try? gen.copyCGImage(at: .zero, actualTime: nil))
        guard let cg,
              let sink = CGImageDestinationCreateWithURL(destURL as CFURL, "public.jpeg" as CFString, 1, nil) else { return }
        CGImageDestinationAddImage(sink, cg, [kCGImageDestinationLossyCompressionQuality: 0.88] as CFDictionary)
        CGImageDestinationFinalize(sink)
    }
}
