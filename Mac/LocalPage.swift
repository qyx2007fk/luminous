import AppKit
import UniformTypeIdentifiers
import WebKit

extension Library {
    private static func decodeHTMLToUTF8(_ raw: Data) -> Data? {
        if String(data: raw, encoding: .utf8) != nil { return raw }
        if let text = String(data: raw, encoding: .utf16) {
            return text.data(using: .utf8)
        }
        let gbEncoding = CFStringConvertEncodingToNSStringEncoding(CFStringEncoding(CFStringEncodings.GB_18030_2000.rawValue))
        if let text = String(data: raw, encoding: String.Encoding(rawValue: gbEncoding)) {
            return text.data(using: .utf8)
        }
        return nil
    }

    mutating func importHTML(_ source: URL) throws {
        let limit = 64 * 1024 * 1024
        guard let size = try source.resourceValues(forKeys: [.fileSizeKey]).fileSize, size <= limit else {
            throw NSError(domain: "Luminous", code: 1, userInfo: [NSLocalizedDescriptionKey: "单文件 HTML 不能超过 64 MB。"])
        }
        let raw = try Data(contentsOf: source, options: .mappedIfSafe)
        guard !raw.isEmpty, raw.count <= limit,
              let bytes = Self.decodeHTMLToUTF8(raw), bytes.count <= limit else {
            throw NSError(domain: "Luminous", code: 1, userInfo: [NSLocalizedDescriptionKey: "无法读取该 HTML 文件（支持 UTF-8 / UTF-16 / GBK）。"])
        }
        var scene = Scene(name: source.deletingPathExtension().lastPathComponent,
                          file: UUID().uuidString + ".html", effect: 0, strength: 0)
        scene.id = UUID().uuidString
        try FileManager.default.createDirectory(at: library, withIntermediateDirectories: true)
        let destination = library.appendingPathComponent(scene.file)
        try bytes.write(to: destination, options: .atomic)
        saved.append(scene)
        do { try write() } catch {
            saved.removeLast()
            try? FileManager.default.removeItem(at: destination)
            throw error
        }
    }

    mutating func importVideo(_ source: URL) throws {
        let ext = source.pathExtension.lowercased()
        guard ["mp4", "mov", "webm"].contains(ext) else {
            throw NSError(domain: "Luminous", code: 2, userInfo: [NSLocalizedDescriptionKey: "仅支持 MP4 / MOV / WebM 视频格式。"])
        }
        let limit = 512 * 1024 * 1024
        guard let size = try source.resourceValues(forKeys: [.fileSizeKey]).fileSize, size > 0, size <= limit else {
            throw NSError(domain: "Luminous", code: 2, userInfo: [NSLocalizedDescriptionKey: "视频文件不能超过 512 MB。"])
        }
        let id = UUID().uuidString
        let fileName = "\(id).\(ext)"
        try FileManager.default.createDirectory(at: library, withIntermediateDirectories: true)
        let destination = library.appendingPathComponent(fileName)
        try FileManager.default.copyItem(at: source, to: destination)
        if ext == "mp4" || ext == "mov" {
            let thumbURL = library.appendingPathComponent("\(id).thumb.jpg")
            VideoLayerView.extractThumbnail(from: destination, to: thumbURL)
        }
        var scene = Scene(name: source.deletingPathExtension().lastPathComponent,
                          file: fileName, effect: 0, strength: 0)
        scene.id = UUID().uuidString
        saved.append(scene)
        do { try write() } catch {
            saved.removeLast()
            try? FileManager.default.removeItem(at: destination)
            try? FileManager.default.removeItem(at: library.appendingPathComponent("\(id).thumb.jpg"))
            throw error
        }
    }

    mutating func importPackage(_ source: URL) throws {
        let fm = FileManager.default
        var isDir: ObjCBool = false
        let exists = fm.fileExists(atPath: source.path, isDirectory: &isDir)
        guard exists else { throw CocoaError(.fileNoSuchFile) }

        let stage = fm.temporaryDirectory.appendingPathComponent("LuminousPkg_\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: stage, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: stage) }

        let contentRoot: URL
        if isDir.boolValue {
            contentRoot = source
        } else {
            let proc = Process()
            proc.executableURL = URL(fileURLWithPath: "/usr/bin/unzip")
            proc.arguments = ["-qq", "-o", source.path, "-d", stage.path]
            try proc.run()
            proc.waitUntilExit()
            guard proc.terminationStatus == 0 else {
                throw NSError(domain: "Luminous", code: 3, userInfo: [NSLocalizedDescriptionKey: "无法解压该 ZIP 场景包。"])
            }
            contentRoot = Self.locatePackageRoot(in: stage) ?? stage
        }

        let indexURL = contentRoot.appendingPathComponent("index.html")
        guard fm.fileExists(atPath: indexURL.path) else {
            throw NSError(domain: "Luminous", code: 3, userInfo: [NSLocalizedDescriptionKey: "Web 场景包根目录必须包含 index.html。"])
        }

        // Validate total size <= 256 MB and reject symlinks pointing outside.
        var totalSize = 0
        let maxTotal = 256 * 1024 * 1024
        let rootPath = contentRoot.standardizedFileURL.path
        if let enumerator = fm.enumerator(at: contentRoot, includingPropertiesForKeys: [.fileSizeKey, .isSymbolicLinkKey, .isRegularFileKey]) {
            for case let fileURL as URL in enumerator {
                let vals = try fileURL.resourceValues(forKeys: [.fileSizeKey, .isSymbolicLinkKey, .isRegularFileKey])
                if vals.isSymbolicLink == true {
                    let resolved = fileURL.resolvingSymlinksInPath().standardizedFileURL.path
                    guard resolved.hasPrefix(rootPath + "/") || resolved == rootPath else {
                        throw NSError(domain: "Luminous", code: 3, userInfo: [NSLocalizedDescriptionKey: "场景包包含不安全的外部符号链接。"])
                    }
                }
                if vals.isRegularFile == true {
                    totalSize += vals.fileSize ?? 0
                    if totalSize > maxTotal {
                        throw NSError(domain: "Luminous", code: 3, userInfo: [NSLocalizedDescriptionKey: "Web 场景包总大小不能超过 256 MB。"])
                    }
                }
            }
        }

        let id = UUID().uuidString
        try fm.createDirectory(at: library, withIntermediateDirectories: true)
        let destDir = library.appendingPathComponent(id, isDirectory: true)
        try fm.copyItem(at: contentRoot, to: destDir)

        var scene = Scene(name: source.deletingPathExtension().lastPathComponent,
                          file: "\(id)/index.html", effect: 0, strength: 0)
        scene.id = UUID().uuidString
        saved.append(scene)
        do { try write() } catch {
            saved.removeLast()
            try? fm.removeItem(at: destDir)
            throw error
        }
    }

    private static func locatePackageRoot(in dir: URL) -> URL? {
        let fm = FileManager.default
        if fm.fileExists(atPath: dir.appendingPathComponent("index.html").path) { return dir }
        guard let children = try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: [.isDirectoryKey], options: [.skipsHiddenFiles]) else {
            return nil
        }
        let dirs = children.filter {
            $0.lastPathComponent != "__MACOSX" && (try? $0.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true
        }
        if dirs.count == 1 && fm.fileExists(atPath: dirs[0].appendingPathComponent("index.html").path) {
            return dirs[0]
        }
        return nil
    }
}

private final class WeakScriptProxy: NSObject, WKScriptMessageHandler {
    weak var target: LocalPage?
    init(_ target: LocalPage) { self.target = target }
    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        target?.handleScriptMessage(message.body)
    }
}

private final class OfflineSchemeHandler: NSObject, WKURLSchemeHandler {
    private let sceneRoot: URL
    private let allowedSingleFile: String?

    init(sceneRoot: URL, allowedSingleFile: String?) {
        self.sceneRoot = sceneRoot.standardizedFileURL
        self.allowedSingleFile = allowedSingleFile
    }

    func webView(_ webView: WKWebView, start urlSchemeTask: WKURLSchemeTask) {
        guard let url = urlSchemeTask.request.url else {
            urlSchemeTask.didFailWithError(CocoaError(.fileNoSuchFile))
            return
        }
        let target: URL
        if url.scheme == "luminous-host" {
            let name = url.lastPathComponent
            guard name == "frame.html" || name == "video.html" || name == "photo.html" else {
                urlSchemeTask.didFailWithError(CocoaError(.fileReadNoPermission))
                return
            }
            target = assets.appendingPathComponent(name)
        } else if url.scheme == "luminous-scene" {
            let rawRel = url.path.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            let rel = rawRel.isEmpty ? (allowedSingleFile ?? "index.html") : rawRel
            if let only = allowedSingleFile, rel != only {
                urlSchemeTask.didFailWithError(CocoaError(.fileReadNoPermission))
                return
            }
            let candidate = sceneRoot.appendingPathComponent(rel).standardizedFileURL
            let prefix = sceneRoot.path.hasSuffix("/") ? sceneRoot.path : sceneRoot.path + "/"
            guard candidate.path.hasPrefix(prefix) else {
                urlSchemeTask.didFailWithError(CocoaError(.fileReadNoPermission))
                return
            }
            target = candidate
        } else {
            urlSchemeTask.didFailWithError(CocoaError(.fileReadNoPermission))
            return
        }

        guard let data = try? Data(contentsOf: target, options: .mappedIfSafe) else {
            urlSchemeTask.didFailWithError(CocoaError(.fileNoSuchFile))
            return
        }

        let mime = Self.mimeType(for: target.pathExtension.lowercased())
        var headers: [String: String] = [
            "Content-Type": mime,
            "Accept-Ranges": "bytes",
            "Cache-Control": "no-store",
            "Access-Control-Allow-Origin": "*"
        ]

        // Handle HTTP Range header for seamless <video> streaming
        if let rangeHeader = urlSchemeTask.request.value(forHTTPHeaderField: "Range"),
           rangeHeader.hasPrefix("bytes="), !data.isEmpty {
            let spec = rangeHeader.dropFirst(6).split(separator: ",", maxSplits: 1).first ?? ""
            let parts = spec.split(separator: "-", omittingEmptySubsequences: false)
            let total = data.count
            let start = parts.first.flatMap { Int($0) } ?? 0
            let requestedEnd = (parts.count > 1 && !parts[1].isEmpty) ? (Int(parts[1]) ?? (total - 1)) : (total - 1)
            let clampedStart = max(0, min(total - 1, start))
            let clampedEnd = max(clampedStart, min(total - 1, requestedEnd))
            let slice = data.subdata(in: clampedStart..<(clampedEnd + 1))
            headers["Content-Length"] = "\(slice.count)"
            headers["Content-Range"] = "bytes \(clampedStart)-\(clampedEnd)/\(total)"
            if let response = HTTPURLResponse(url: url, statusCode: 206, httpVersion: "HTTP/1.1", headerFields: headers) {
                urlSchemeTask.didReceive(response)
                urlSchemeTask.didReceive(slice)
                urlSchemeTask.didFinish()
                return
            }
        }

        headers["Content-Length"] = "\(data.count)"
        if let response = HTTPURLResponse(url: url, statusCode: 200, httpVersion: "HTTP/1.1", headerFields: headers) {
            urlSchemeTask.didReceive(response)
            urlSchemeTask.didReceive(data)
            urlSchemeTask.didFinish()
        } else {
            urlSchemeTask.didFailWithError(CocoaError(.fileReadUnknown))
        }
    }

    func webView(_ webView: WKWebView, stop urlSchemeTask: WKURLSchemeTask) {}

    private static func mimeType(for ext: String) -> String {
        switch ext {
        case "html", "htm": return "text/html; charset=utf-8"
        case "js", "mjs": return "application/javascript; charset=utf-8"
        case "css": return "text/css; charset=utf-8"
        case "json": return "application/json; charset=utf-8"
        case "svg": return "image/svg+xml"
        case "png": return "image/png"
        case "jpg", "jpeg": return "image/jpeg"
        case "webp": return "image/webp"
        case "gif": return "image/gif"
        case "woff2": return "font/woff2"
        case "woff": return "font/woff"
        case "ttf": return "font/ttf"
        case "mp4": return "video/mp4"
        case "webm": return "video/webm"
        case "mov": return "video/quicktime"
        case "wasm": return "application/wasm"
        case "glsl", "vert", "frag", "txt": return "text/plain; charset=utf-8"
        default: return "application/octet-stream"
        }
    }
}

// Offline zero-copy WKWebView container supporting single HTML, multi-file web packages, WebM video, and 2.5D vivified photos.
final class LocalPage: NSView, WKNavigationDelegate {
    enum Mode { case scene, video, photo }
    private var browser: WKWebView?
    private let file: String
    private let mode: Mode
    private let still = NSView()
    private var paused = false
    private var ready = false
    private var speed: Double = 1
    private var fps: Int = 60
    private var quality: Double = 1.5
    private var props = [String: String]()
    private var lastMedia = MediaTelemetry.empty
    private var generation = 0
    private let immediateShow: Bool
    var onSchema: ((SceneSchema) -> Void)?
    var onReady: (() -> Void)?
    var isReadyForSnapshot: Bool { ready && browser != nil }

    init(frame: CGRect, file: String, mode: Mode = .scene, immediateShow: Bool = false) {
        self.file = file
        self.mode = mode
        self.immediateShow = immediateShow
        super.init(frame: frame)
        wantsLayer = true
        still.frame = bounds
        still.autoresizingMask = [.width, .height]
        still.wantsLayer = true
        still.layer?.masksToBounds = true
        still.layer?.contentsGravity = .resizeAspectFill
        if !immediateShow {
            if originals.contains(where: { $0.file == file }) {
                let thumb = "t" + (file as NSString).deletingPathExtension + ".jpg"
                if let cg = loadImage(assets.appendingPathComponent(thumb), 1280) {
                    still.layer?.contents = cg
                }
            } else if mode == .photo {
                if let cg = loadImage(library.appendingPathComponent(file), 1280) {
                    still.layer?.contents = cg
                }
            }
            addSubview(still)
        }
        start()
    }

    required init?(coder: NSCoder) { fatalError() }

    deinit {
        browser?.stopLoading()
        browser?.navigationDelegate = nil
        browser?.configuration.userContentController.removeScriptMessageHandler(forName: "luminous")
    }

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    private func resolveSceneLocation() -> (root: URL, singleFile: String?, entryRel: String)? {
        if originals.contains(where: { $0.file == file }) {
            return (assets, file, file)
        }
        if file.hasSuffix("/index.html") {
            let parts = file.split(separator: "/")
            guard parts.count == 2, UUID(uuidString: String(parts[0])) != nil else { return nil }
            let dir = library.appendingPathComponent(String(parts[0]), isDirectory: true)
            return (dir, nil, "index.html")
        }
        guard file == (file as NSString).lastPathComponent else { return nil }
        return (library, file, file)
    }

    func handleScriptMessage(_ body: Any) {
        if let schema = SceneSchema.parse(from: body) {
            DispatchQueue.main.async { [weak self] in
                self?.onSchema?(schema)
            }
        }
    }

    func sendPointer(x: Double, y: Double, active: Bool, down: Bool) {
        guard ready, !paused, let web = browser else { return }
        let js = String(format: "luminousPointer(%.4f,%.4f,%d,%d)", x, y, active ? 1 : 0, down ? 1 : 0)
        web.evaluateJavaScript(js, completionHandler: nil)
    }

    func sendAudio(_ frame: AudioTelemetry) {
        guard ready, !paused, let web = browser else { return }
        web.evaluateJavaScript(frame.jsCallString(), completionHandler: nil)
    }

    func sendMedia(_ info: MediaTelemetry) {
        lastMedia = info
        guard ready, let web = browser else { return }
        web.evaluateJavaScript("luminousMedia(\(info.jsonString()))", completionHandler: nil)
    }

    func setSpeed(_ rate: Double) {
        speed = rate
        pushConfig()
    }

    func setQuality(fps: Int, quality: Double) {
        self.fps = fps
        self.quality = quality
        pushConfig()
    }

    func setProps(_ next: [String: String]) {
        props = next
        pushProps()
    }

    private func pushConfig() {
        guard ready, let web = browser else { return }
        let js = String(format: "luminousConfig(%.3f,%d,%.2f)", speed, fps, quality)
        web.evaluateJavaScript(js, completionHandler: nil)
    }

    private func pushProps() {
        guard ready, let web = browser else { return }
        guard let data = try? JSONSerialization.data(withJSONObject: props, options: []),
              let json = String(data: data, encoding: .utf8) else { return }
        web.evaluateJavaScript("luminousProps(\(json))", completionHandler: nil)
    }

    private func applyPauseToWeb() {
        guard ready, let web = browser else { return }
        web.evaluateJavaScript("luminousPause(\(paused ? "true" : "false"))", completionHandler: nil)
    }

    private func start() {
        let version = generation
        ready = false
        guard let loc = resolveSceneLocation() else { return }
        // Block all external network/file schemes using WebKit-valid rules (no regex disjunctions).
        let rules = #"[{"trigger":{"url-filter":"^https?://"},"action":{"type":"block"}},{"trigger":{"url-filter":"^wss?://"},"action":{"type":"block"}},{"trigger":{"url-filter":"^ftp://"},"action":{"type":"block"}},{"trigger":{"url-filter":"^file://"},"action":{"type":"block"}}]"#
        WKContentRuleListStore.default().compileContentRuleList(forIdentifier: "LuminousOfflineV4", encodedContentRuleList: rules) {
            [weak self] filter, _ in
            guard let self, version == self.generation, self.browser == nil else { return }
            let config = WKWebViewConfiguration()
            config.websiteDataStore = .nonPersistent()
            config.mediaTypesRequiringUserActionForPlayback = .audio
            if let filter {
                config.userContentController.add(filter)
            }
            config.userContentController.add(WeakScriptProxy(self), name: "luminous")
            let handler = OfflineSchemeHandler(sceneRoot: loc.root, allowedSingleFile: loc.singleFile)
            config.setURLSchemeHandler(handler, forURLScheme: "luminous-host")
            config.setURLSchemeHandler(handler, forURLScheme: "luminous-scene")

            let web = WKWebView(frame: self.bounds, configuration: config)
            web.setValue(false, forKey: "drawsBackground")
            web.alphaValue = self.immediateShow ? 1 : 0
            web.navigationDelegate = self
            web.autoresizingMask = [.width, .height]
            self.browser = web
            self.addSubview(web)

            let hostPage: String
            switch self.mode {
            case .video: hostPage = "luminous-host://app/video.html"
            case .photo: hostPage = "luminous-host://app/photo.html"
            case .scene: hostPage = "luminous-host://app/frame.html"
            }
            if let hostURL = URL(string: hostPage) {
                web.load(URLRequest(url: hostURL))
            }
        }
    }

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction,
                 decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        let url = action.request.url?.absoluteString ?? ""
        let ok = ["about:blank", "about:srcdoc"].contains(url)
            || url.hasPrefix("blob:")
            || url.hasPrefix("luminous-host://")
            || url.hasPrefix("luminous-scene://")
        decisionHandler(ok ? .allow : .cancel)
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        guard webView == browser, let loc = resolveSceneLocation() else { return }
        let encoded = loc.entryRel.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed) ?? loc.entryRel
        let sceneURL = "luminous-scene://scene/\(encoded)"
        let call: String
        switch mode {
        case .video: call = "loadVideoUrl('\(sceneURL)')"
        case .photo: call = "loadPhotoUrl('\(sceneURL)')"
        case .scene: call = "loadSceneUrl('\(sceneURL)')"
        }
        webView.evaluateJavaScript(call) { [weak self, weak webView] _, _ in
            guard let self, let webView, self.browser == webView else { return }
            self.ready = true
            self.pushConfig()
            self.pushProps()
            if !self.lastMedia.title.isEmpty {
                webView.evaluateJavaScript("luminousMedia(\(self.lastMedia.jsonString()))", completionHandler: nil)
            }
            self.applyPauseToWeb()
            self.onReady?()
            if !self.immediateShow {
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.14) { [weak self, weak webView] in
                    guard let self, let webView, self.browser == webView, !self.paused else { return }
                    NSAnimationContext.runAnimationGroup { ctx in
                        ctx.duration = 0.28
                        webView.animator().alphaValue = 1
                    }
                }
            }
        }
    }

    func pause(_ value: Bool) {
        guard value != paused else { return }
        paused = value
        if browser == nil && !paused {
            start()
            return
        }
        applyPauseToWeb()
        if !paused, ready, let web = browser, web.alphaValue < 0.99 {
            NSAnimationContext.runAnimationGroup { ctx in
                ctx.duration = 0.24
                web.animator().alphaValue = 1
            }
        }
    }

    func captureSnapshot(hideTransientOverlays: Bool = true, completion: @escaping (CGImage?) -> Void) {
        guard ready, let web = browser else {
            completion(nil)
            return
        }
        let performSnap: () -> Void = {
            let cfg = WKSnapshotConfiguration()
            cfg.afterScreenUpdates = true
            web.takeSnapshot(with: cfg) { image, _ in
                if hideTransientOverlays {
                    web.evaluateJavaScript("""
                        (function(){
                          ['clock','music'].forEach(function(id){
                            var el=document.getElementById(id);
                            if(el && el.dataset.lumSnapVis !== undefined){
                              el.style.visibility = el.dataset.lumSnapVis;
                              delete el.dataset.lumSnapVis;
                            }
                          });
                        })();
                    """, completionHandler: nil)
                }
                guard let image else { completion(nil); return }
                if let bestRep = image.representations
                    .compactMap({ $0 as? NSBitmapImageRep })
                    .max(by: { ($0.pixelsWide * $0.pixelsHigh) < ($1.pixelsWide * $1.pixelsHigh) }),
                   let cg = bestRep.cgImage {
                    completion(cg)
                    return
                }
                var rect = NSRect(origin: .zero, size: image.size)
                completion(image.cgImage(forProposedRect: &rect, context: nil, hints: nil))
            }
        }

        if hideTransientOverlays {
            web.evaluateJavaScript("""
                (function(){
                  ['clock','music'].forEach(function(id){
                    var el=document.getElementById(id);
                    if(el){
                      el.dataset.lumSnapVis = el.style.visibility || '';
                      el.style.visibility = 'hidden';
                    }
                  });
                })();
            """) { _, _ in
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.04) {
                    performSnap()
                }
            }
        } else {
            performSnap()
        }
    }
}
