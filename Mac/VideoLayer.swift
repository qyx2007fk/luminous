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
    private let musicCapsule = NSVisualEffectView()
    private let musicTitle = NSTextField(labelWithString: "")
    private let musicArtist = NSTextField(labelWithString: "")
    private var musicBars = [CALayer]()
    private var currentMedia = MediaTelemetry.empty
    private var clockStyle = 0
    private var clockTimer: Timer?
    private var paused = false
    private var playbackRate: Float = 1.0
    private var props = [String: String]()
    override var isFlipped: Bool { true }
    var currentPlaybackTime: CMTime { player.currentTime() }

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
        setupMusicOverlay()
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
        layoutMusic()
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
        let hmSize: CGFloat
        let weight: NSFont.Weight
        let topFrac: CGFloat
        switch clockStyle {
        case 2:
            hmSize = max(42, min(144, w * 0.095))
            weight = .ultraLight
            topFrac = 0.13
        case 3:
            hmSize = max(56, min(186, w * 0.125))
            weight = .bold
            topFrac = 0.36
        default:
            hmSize = max(36, min(122, w * 0.082))
            weight = .thin
            topFrac = 0.15
        }
        let dtSize = max(12, min(19, w * 0.014))
        hmLabel.font = .monospacedDigitSystemFont(ofSize: hmSize, weight: weight)
        dtLabel.font = .systemFont(ofSize: dtSize, weight: .regular)
        let boxH = hmSize * 1.15 + dtSize * 2.0
        clockContainer.frame = NSRect(x: 0, y: h * topFrac, width: w, height: boxH)
        hmLabel.frame = NSRect(x: 0, y: 0, width: w, height: hmSize * 1.15)
        dtLabel.frame = NSRect(x: 0, y: hmSize * 1.12, width: w, height: dtSize * 1.7)
    }

    private func setupMusicOverlay() {
        musicCapsule.wantsLayer = true
        musicCapsule.material = .hudWindow
        musicCapsule.blendingMode = .withinWindow
        musicCapsule.state = .active
        musicCapsule.layer?.cornerRadius = 24
        musicCapsule.layer?.borderWidth = 1
        musicCapsule.layer?.borderColor = NSColor(white: 1, alpha: 0.18).cgColor
        musicCapsule.isHidden = true
        addSubview(musicCapsule)

        musicTitle.font = .systemFont(ofSize: 13, weight: .semibold)
        musicTitle.textColor = NSColor(white: 1, alpha: 0.95)
        musicTitle.lineBreakMode = .byTruncatingTail
        musicCapsule.addSubview(musicTitle)

        musicArtist.font = .systemFont(ofSize: 11, weight: .regular)
        musicArtist.textColor = NSColor(white: 0.86, alpha: 0.75)
        musicArtist.lineBreakMode = .byTruncatingTail
        musicCapsule.addSubview(musicArtist)

        for _ in 0..<6 {
            let bar = CALayer()
            bar.backgroundColor = mint.cgColor
            bar.cornerRadius = 1.5
            musicCapsule.layer?.addSublayer(bar)
            musicBars.append(bar)
        }
        layoutMusic()
    }

    private func layoutMusic() {
        let w = min(360, max(220, bounds.width * 0.34))
        let h: CGFloat = 48
        musicCapsule.frame = NSRect(x: (bounds.width - w) / 2, y: bounds.height - h - max(28, bounds.height * 0.055), width: w, height: h)
        musicTitle.frame = NSRect(x: 18, y: 7, width: w - 78, height: 18)
        musicArtist.frame = NSRect(x: 18, y: 25, width: w - 78, height: 15)
        for (i, bar) in musicBars.enumerated() {
            bar.frame = CGRect(x: w - 48 + CGFloat(i) * 5.5, y: 28, width: 3, height: 6)
        }
    }

    private func refreshMusicOverlay() {
        let enabled = (props["_music"] ?? "1") != "0"
        let visible = enabled && currentMedia.playing && !currentMedia.title.isEmpty
        musicCapsule.isHidden = !visible
        if visible {
            musicTitle.stringValue = currentMedia.title
            musicArtist.stringValue = currentMedia.artist.isEmpty ? "正在播放" : currentMedia.artist
        }
    }

    func sendMedia(_ info: MediaTelemetry) {
        currentMedia = info
        refreshMusicOverlay()
    }

    func sendAudio(_ frame: AudioTelemetry) {
        guard !musicCapsule.isHidden, frame.active else { return }
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        let w = musicCapsule.bounds.width
        for (i, bar) in musicBars.enumerated() {
            let idx = min(frame.bands.count - 1, i * 4 + 1)
            let h = CGFloat(4.0 + frame.bands[idx] * 16.0)
            bar.frame = CGRect(x: w - 48 + CGFloat(i) * 5.5, y: 33 - h, width: 3, height: h)
        }
        CATransaction.commit()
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
        let rawClock = next["_clock"] ?? "0"
        clockStyle = rawClock == "true" ? 1 : max(0, min(3, Int(rawClock) ?? 0))
        let showClock = clockStyle > 0
        clockContainer.isHidden = !showClock
        layoutClock()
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
        refreshMusicOverlay()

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
