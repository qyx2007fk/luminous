import Accelerate
import AppKit
import AudioToolbox
import CoreAudio
import Darwin

struct AudioTelemetry {
    var level: Float = 0
    var bass: Float = 0
    var mid: Float = 0
    var high: Float = 0
    var beat: Float = 0
    var active: Bool = false
    var bands: [Float] = Array(repeating: 0, count: 32)

    static let silent = AudioTelemetry()

    func jsCallString() -> String {
        var bandStr = "["
        for i in 0..<bands.count {
            if i > 0 { bandStr.append(",") }
            bandStr.append(String(format: "%.3f", bands[i]))
        }
        bandStr.append("]")
        return String(format: "luminousAudio(%.3f,%.3f,%.3f,%.3f,%.3f,%@,%@)",
                      level, bass, mid, high, beat, active ? "true" : "false", bandStr)
    }
}

struct MediaTelemetry: Equatable {
    var title: String = ""
    var artist: String = ""
    var album: String = ""
    var playing: Bool = false
    var accent: String = "#75e8cc"

    static let empty = MediaTelemetry()

    func jsonString() -> String {
        let dict: [String: Any] = [
            "title": title,
            "artist": artist,
            "album": album,
            "playing": playing,
            "accent": accent
        ]
        guard let data = try? JSONSerialization.data(withJSONObject: dict, options: []),
              let str = String(data: data, encoding: .utf8) else { return "{}" }
        return str
    }
}

// 512-point Hann-windowed vDSP FFT -> 32 log-spaced bands + adaptive beat detector
private final class SpectrumAnalyzer {
    private let fftSize = 512
    private let log2n: vDSP_Length = 9
    private let fftSetup: FFTSetup
    private var window: [Float]
    private var ring: [Float]
    private var ringPos = 0
    private var smoothBands = [Float](repeating: 0, count: 32)
    private var bassAvg: Float = 0.04
    private var beatDecay: Float = 0
    private var quietFrames = 0
    private var wasActive = false
    private let bandEdges: [(Int, Int)]

    init() {
        fftSetup = vDSP_create_fftsetup(log2n, FFTRadix(kFFTRadix2))!
        window = [Float](repeating: 0, count: fftSize)
        vDSP_hann_window(&window, vDSP_Length(fftSize), Int32(vDSP_HANN_NORM))
        ring = [Float](repeating: 0, count: fftSize)

        // 32 log-spaced frequency bins across 1..240 (approx 86Hz..20kHz at 44.1/48kHz)
        var edges = [(Int, Int)]()
        for i in 0..<32 {
            let t0 = Double(i) / 32.0
            let t1 = Double(i + 1) / 32.0
            let b0 = max(1, Int(floor(pow(240.0, t0))))
            let b1 = max(b0 + 1, min(255, Int(ceil(pow(240.0, t1)))))
            edges.append((b0, b1))
        }
        bandEdges = edges
    }

    deinit {
        vDSP_destroy_fftsetup(fftSetup)
    }

    func pushMonoSamples(_ samples: UnsafePointer<Float>, count: Int) {
        let n = min(count, fftSize)
        let offset = count - n
        for i in 0..<n {
            ring[ringPos] = samples[offset + i]
            ringPos = (ringPos + 1) & (fftSize - 1)
        }
    }

    func pushInterleavedFloat(_ ptr: UnsafePointer<Float>, frames: Int, channels: Int) {
        let ch = max(1, channels)
        let step = max(1, frames / fftSize)
        var idx = 0
        while idx < frames {
            var sum: Float = 0
            let base = idx * ch
            for c in 0..<ch { sum += ptr[base + c] }
            ring[ringPos] = sum / Float(ch)
            ringPos = (ringPos + 1) & (fftSize - 1)
            idx += step
        }
    }

    // Returns nil when continuously silent so callers send 0 JS evaluations.
    func computeFrame() -> AudioTelemetry? {
        var ordered = [Float](repeating: 0, count: fftSize)
        let firstPart = fftSize - ringPos
        for i in 0..<firstPart { ordered[i] = ring[ringPos + i] }
        for i in 0..<ringPos { ordered[firstPart + i] = ring[i] }

        var rms: Float = 0
        vDSP_rmsqv(ordered, 1, &rms, vDSP_Length(fftSize))
        if rms < 0.0008 {
            quietFrames += 1
            if quietFrames > 18 {
                if wasActive {
                    wasActive = false
                    smoothBands = [Float](repeating: 0, count: 32)
                    beatDecay = 0
                    return .silent
                }
                return nil
            }
        } else {
            quietFrames = 0
            wasActive = true
        }

        vDSP_vmul(ordered, 1, window, 1, &ordered, 1, vDSP_Length(fftSize))

        let half = fftSize / 2
        var real = [Float](repeating: 0, count: half)
        var imag = [Float](repeating: 0, count: half)
        var mags = [Float](repeating: 0, count: half)

        real.withUnsafeMutableBufferPointer { rBuf in
            imag.withUnsafeMutableBufferPointer { iBuf in
                var split = DSPSplitComplex(realp: rBuf.baseAddress!, imagp: iBuf.baseAddress!)
                ordered.withUnsafeBytes { rawBytes in
                    let complexPtr = rawBytes.bindMemory(to: DSPComplex.self)
                    vDSP_ctoz(complexPtr.baseAddress!, 2, &split, 1, vDSP_Length(half))
                }
                vDSP_fft_zrip(fftSetup, &split, 1, log2n, FFTDirection(FFT_FORWARD))
                vDSP_zvmags(&split, 1, &mags, 1, vDSP_Length(half))
            }
        }

        var scale = Float(1.0 / Double(fftSize))
        vDSP_vsmul(mags, 1, &scale, &mags, 1, vDSP_Length(half))

        var outBands = [Float](repeating: 0, count: 32)
        for i in 0..<32 {
            let (b0, b1) = bandEdges[i]
            var peak: Float = 0
            for b in b0..<b1 {
                if mags[b] > peak { peak = mags[b] }
            }
            let db = log10f(1.0 + sqrtf(peak) * 18.0) / 1.35
            let clamped = min(1.0, max(0.0, db))
            let prev = smoothBands[i]
            let next = clamped > prev ? (prev * 0.42 + clamped * 0.58) : (prev * 0.78 + clamped * 0.22)
            smoothBands[i] = next
            outBands[i] = next
        }

        let bass = (outBands[0] + outBands[1] + outBands[2] + outBands[3] + outBands[4]) / 5.0
        let mid = (outBands[8] + outBands[10] + outBands[12] + outBands[14] + outBands[16]) / 5.0
        let high = (outBands[20] + outBands[23] + outBands[26] + outBands[29]) / 4.0
        let level = min(1.0, rms * 4.5)

        bassAvg = bassAvg * 0.94 + bass * 0.06
        if bass > max(0.16, bassAvg * 1.32) {
            beatDecay = min(1.0, max(beatDecay, (bass - bassAvg) * 3.2))
        } else {
            beatDecay *= 0.84
        }

        return AudioTelemetry(level: level, bass: bass, mid: mid, high: high,
                              beat: beatDecay, active: wasActive, bands: outBands)
    }
}

final class AudioEngine {
    private let onFrame: (AudioTelemetry) -> Void
    private var enabled = false
    private var dispatchTimer: Timer?
    private let analyzer = SpectrumAnalyzer()
    private let lock = NSLock()

    // CoreAudio Process Tap handles (macOS 14.2+)
    private var tapID: AudioObjectID = kAudioObjectUnknown
    private var aggDeviceID: AudioObjectID = kAudioObjectUnknown
    private var ioProcID: AudioDeviceIOProcID?
    private var running = false

    init(onFrame: @escaping (AudioTelemetry) -> Void) {
        self.onFrame = onFrame
    }

    deinit {
        stopCapture()
    }

    func setActive(_ shouldRun: Bool) {
        guard shouldRun != enabled else { return }
        enabled = shouldRun
        if enabled {
            startCapture()
        } else {
            stopCapture()
            onFrame(.silent)
        }
    }

    private func startCapture() {
        guard !running else { return }
        if #available(macOS 14.2, *) {
            startProcessTap()
        }
    }

    @available(macOS 14.2, *)
    private func startProcessTap() {
        let tapDesc = CATapDescription(stereoGlobalTapButExcludeProcesses: [])
        tapDesc.name = "Luminous Audio Tap"
        tapDesc.isPrivate = true
        tapDesc.muteBehavior = .unmuted

        var createdTap: AudioObjectID = kAudioObjectUnknown
        let status = AudioHardwareCreateProcessTap(tapDesc, &createdTap)
        guard status == noErr, createdTap != kAudioObjectUnknown else {
            return
        }
        tapID = createdTap

        let aggUID = "com.luminous.audiotap.\(UUID().uuidString)"
        let aggDesc: [String: Any] = [
            kAudioAggregateDeviceNameKey: "LuminousTapAggregate",
            kAudioAggregateDeviceUIDKey: aggUID,
            kAudioAggregateDeviceIsPrivateKey: true,
            kAudioAggregateDeviceIsStackedKey: false,
            kAudioAggregateDeviceTapAutoStartKey: true,
            kAudioAggregateDeviceTapListKey: [
                [
                    kAudioSubTapUIDKey: tapDesc.uuid.uuidString,
                    kAudioSubTapDriftCompensationKey: true
                ]
            ]
        ]

        var createdAgg: AudioObjectID = kAudioObjectUnknown
        let aggStatus = AudioHardwareCreateAggregateDevice(aggDesc as CFDictionary, &createdAgg)
        guard aggStatus == noErr, createdAgg != kAudioObjectUnknown else {
            AudioHardwareDestroyProcessTap(createdTap)
            tapID = kAudioObjectUnknown
            return
        }
        aggDeviceID = createdAgg

        let queue = DispatchQueue(label: "com.luminous.audio.io", qos: .userInteractive)
        var procID: AudioDeviceIOProcID?
        let ioStatus = AudioDeviceCreateIOProcIDWithBlock(&procID, createdAgg, queue) { [weak self] _, inInputData, _, _, _ in
            guard let self else { return }
            let bufList = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: inInputData))
            guard let first = bufList.first, let mData = first.mData else { return }
            let floatCount = Int(first.mDataByteSize) / MemoryLayout<Float>.size
            let channels = max(1, Int(first.mNumberChannels))
            let frames = floatCount / channels
            guard frames > 0 else { return }
            let ptr = mData.assumingMemoryBound(to: Float.self)
            self.lock.lock()
            self.analyzer.pushInterleavedFloat(ptr, frames: frames, channels: channels)
            self.lock.unlock()
        }
        guard ioStatus == noErr, let procID else {
            stopCapture()
            return
        }
        ioProcID = procID

        guard AudioDeviceStart(createdAgg, procID) == noErr else {
            stopCapture()
            return
        }

        running = true
        let t = Timer(timeInterval: 1.0 / 30.0, repeats: true) { [weak self] _ in
            guard let self, self.running else { return }
            self.lock.lock()
            let frame = self.analyzer.computeFrame()
            self.lock.unlock()
            if let frame {
                self.onFrame(frame)
            }
        }
        t.tolerance = 0.008
        RunLoop.main.add(t, forMode: .common)
        dispatchTimer = t
    }

    private func stopCapture() {
        running = false
        dispatchTimer?.invalidate()
        dispatchTimer = nil
        if let procID = ioProcID, aggDeviceID != kAudioObjectUnknown {
            AudioDeviceStop(aggDeviceID, procID)
            AudioDeviceDestroyIOProcID(aggDeviceID, procID)
        }
        ioProcID = nil
        if aggDeviceID != kAudioObjectUnknown {
            AudioHardwareDestroyAggregateDevice(aggDeviceID)
            aggDeviceID = kAudioObjectUnknown
        }
        if #available(macOS 14.2, *), tapID != kAudioObjectUnknown {
            AudioHardwareDestroyProcessTap(tapID)
            tapID = kAudioObjectUnknown
        }
    }
}

final class MediaEngine {
    private typealias GetNowPlayingInfoFn = @convention(c) (DispatchQueue, @escaping (CFDictionary?) -> Void) -> Void
    private typealias GetIsPlayingFn = @convention(c) (DispatchQueue, @escaping (Bool) -> Void) -> Void

    private let onMedia: (MediaTelemetry) -> Void
    private var timer: Timer?
    private var enabled = false
    private var lastSent = MediaTelemetry.empty
    private let queue = DispatchQueue(label: "com.luminous.media", qos: .utility)
    private var mrGetInfo: GetNowPlayingInfoFn?
    private var mrGetPlaying: GetIsPlayingFn?

    init(onMedia: @escaping (MediaTelemetry) -> Void) {
        self.onMedia = onMedia
        if let handle = dlopen("/System/Library/PrivateFrameworks/MediaRemote.framework/MediaRemote", RTLD_LAZY) {
            if let sym = dlsym(handle, "MRMediaRemoteGetNowPlayingInfo") {
                mrGetInfo = unsafeBitCast(sym, to: GetNowPlayingInfoFn.self)
            }
            if let sym = dlsym(handle, "MRMediaRemoteGetNowPlayingApplicationIsPlaying") {
                mrGetPlaying = unsafeBitCast(sym, to: GetIsPlayingFn.self)
            }
        }
    }

    deinit {
        timer?.invalidate()
    }

    func setActive(_ shouldRun: Bool) {
        guard shouldRun != enabled else { return }
        enabled = shouldRun
        timer?.invalidate()
        timer = nil
        if !enabled {
            emit(.empty)
            return
        }
        let t = Timer(timeInterval: 2.0, repeats: true) { [weak self] _ in self?.poll() }
        t.tolerance = 0.4
        RunLoop.main.add(t, forMode: .common)
        timer = t
        poll()
    }

    private func emit(_ next: MediaTelemetry) {
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            if next != self.lastSent {
                self.lastSent = next
                self.onMedia(next)
            }
        }
    }

    private func poll() {
        guard enabled else { return }
        if let getInfo = mrGetInfo, let getPlaying = mrGetPlaying {
            getPlaying(queue) { [weak self] isPlaying in
                guard let self else { return }
                getInfo(self.queue) { [weak self] rawDict in
                    guard let self else { return }
                    if let dict = rawDict as? [String: Any],
                       let title = dict["kMRMediaRemoteNowPlayingInfoTitle"] as? String,
                       !title.isEmpty {
                        let artist = (dict["kMRMediaRemoteNowPlayingInfoArtist"] as? String) ?? ""
                        let album = (dict["kMRMediaRemoteNowPlayingInfoAlbum"] as? String) ?? ""
                        let rate = (dict["kMRMediaRemoteNowPlayingInfoPlaybackRate"] as? Double) ?? (isPlaying ? 1.0 : 0.0)
                        self.emit(MediaTelemetry(title: title, artist: artist, album: album,
                                                 playing: isPlaying || rate > 0.01, accent: "#75e8cc"))
                        return
                    }
                    self.pollRunningPlayers()
                }
            }
        } else {
            queue.async { [weak self] in self?.pollRunningPlayers() }
        }
    }

    // Lightweight fallback for macOS 15.4+ where MediaRemote may be restricted; only queries already-running apps.
    private func pollRunningPlayers() {
        let running = Set(NSWorkspace.shared.runningApplications.compactMap { $0.bundleIdentifier })
        if running.contains("com.spotify.client"),
           let info = runTrackScript("""
           tell application "Spotify"
             if player state is playing then
               return (name of current track) & "|||" & (artist of current track) & "|||" & (album of current track)
             end if
           end tell
           return ""
           """) {
            emit(info)
            return
        }
        if running.contains("com.apple.Music"),
           let info = runTrackScript("""
           tell application "Music"
             if player state is playing then
               return (name of current track) & "|||" & (artist of current track) & "|||" & (album of current track)
             end if
           end tell
           return ""
           """) {
            emit(info)
            return
        }
        emit(.empty)
    }

    private func runTrackScript(_ source: String) -> MediaTelemetry? {
        var err: NSDictionary?
        guard let script = NSAppleScript(source: source),
              let result = script.executeAndReturnError(&err).stringValue,
              !result.isEmpty else { return nil }
        let parts = result.components(separatedBy: "|||")
        let title = parts.first?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        guard !title.isEmpty else { return nil }
        let artist = parts.count > 1 ? parts[1].trimmingCharacters(in: .whitespacesAndNewlines) : ""
        let album = parts.count > 2 ? parts[2].trimmingCharacters(in: .whitespacesAndNewlines) : ""
        return MediaTelemetry(title: title, artist: artist, album: album, playing: true, accent: "#75e8cc")
    }
}
