import AppKit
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

    mutating func importHTML(_ source:URL) throws {
        guard let size = try source.resourceValues(forKeys:[.fileSizeKey]).fileSize, size <= 8*1024*1024 else {
            throw NSError(domain:"Luminous",code:1,userInfo:[NSLocalizedDescriptionKey:"HTML 文件不能超过 8 MB。"])
        }
        let raw = try Data(contentsOf:source,options:.mappedIfSafe)
        guard !raw.isEmpty, raw.count <= 8*1024*1024,
              let bytes = Self.decodeHTMLToUTF8(raw), bytes.count <= 8*1024*1024 else {
            throw NSError(domain:"Luminous",code:1,userInfo:[NSLocalizedDescriptionKey:"请选择 8 MB 以内的单文件 HTML（支持 UTF-8 / UTF-16 / GBK）。"])
        }
        let scene = Scene(name:source.deletingPathExtension().lastPathComponent,
                          file:UUID().uuidString+".html",effect:0,strength:0)
        try FileManager.default.createDirectory(at:library,withIntermediateDirectories:true)
        let destination = library.appendingPathComponent(scene.file)
        try bytes.write(to:destination,options:.atomic)
        saved.append(scene)
        do { try write() } catch {
            saved.removeLast()
            try? FileManager.default.removeItem(at:destination)
            throw error
        }
    }
}

// Imported documents run in a unique-origin sandbox, with no native bridge.
// No file URL or access to the source folder is handed to WebKit.
final class LocalPage: NSView, WKNavigationDelegate {
    private var browser:WKWebView?
    private let file:String
    private let still = NSView()
    private var paused = false
    private var ready = false
    private var speed:Double = 1
    private var fps:Int = 60
    private var quality:Double = 1.5
    private var generation = 0

    init(frame:CGRect,file:String) {
        self.file = file
        super.init(frame:frame)
        wantsLayer = true
        still.frame = bounds
        still.autoresizingMask = [.width,.height]
        still.wantsLayer = true
        still.layer?.masksToBounds = true
        still.layer?.contentsGravity = .resizeAspectFill
        // Show the crisp aspect-fill poster frame immediately so switching/mounting never scales or flashes.
        if originals.contains(where: { $0.file == file }) {
            let thumb = "t" + (file as NSString).deletingPathExtension + ".jpg"
            if let cg = loadImage(assets.appendingPathComponent(thumb), 1280) {
                still.layer?.contents = cg
            }
        }
        addSubview(still)
        start()
    }

    required init?(coder:NSCoder) { fatalError() }
    deinit {
        browser?.stopLoading()
        browser?.navigationDelegate = nil
    }
    override func hitTest(_ point:NSPoint) -> NSView? { nil }

    private func loadHTMLData() -> Data? {
        guard file == (file as NSString).lastPathComponent else { return nil }
        if originals.contains(where: { $0.file == file }) {
            return try? Data(contentsOf: assets.appendingPathComponent(file))
        }
        return try? Data(contentsOf: library.appendingPathComponent(file))
    }

    func sendPointer(x:Double, y:Double, active:Bool, down:Bool) {
        guard ready, !paused, let web = browser else { return }
        let js = String(format: "luminousPointer(%.4f,%.4f,%d,%d)", x, y, active ? 1 : 0, down ? 1 : 0)
        web.evaluateJavaScript(js, completionHandler: nil)
    }

    func setSpeed(_ rate:Double) {
        speed = rate
        pushConfig()
    }

    func setQuality(fps:Int, quality:Double) {
        self.fps = fps
        self.quality = quality
        pushConfig()
    }

    private func pushConfig() {
        guard ready, let web = browser else { return }
        let js = String(format: "luminousConfig(%.3f,%d,%.2f)", speed, fps, quality)
        web.evaluateJavaScript(js, completionHandler: nil)
    }

    private func applyPauseToWeb() {
        guard ready, let web = browser else { return }
        web.evaluateJavaScript("luminousPause(\(paused ? "true" : "false"))", completionHandler: nil)
    }

    private func start() {
        let version = generation
        ready = false
        let rules = #"[{"trigger":{"url-filter":"^[a-z]+:\/\/"},"action":{"type":"block"}}]"#
        WKContentRuleListStore.default().compileContentRuleList(forIdentifier:"LuminousLocal",encodedContentRuleList:rules) {
            [weak self] filter, _ in
            guard let self, version == self.generation, self.browser == nil, let filter,
                  let frame = try? String(contentsOf:assets.appendingPathComponent("frame.html"),encoding:.utf8)
            else { return }
            let config = WKWebViewConfiguration()
            config.websiteDataStore = .nonPersistent()
            config.mediaTypesRequiringUserActionForPlayback = .audio
            config.userContentController.add(filter)
            let web = WKWebView(frame:self.bounds,configuration:config)
            // Prevent WebKit's opaque white flash before the first frame paints.
            web.setValue(false, forKey: "drawsBackground")
            web.alphaValue = 0
            web.navigationDelegate = self
            web.autoresizingMask = [.width,.height]
            self.browser = web
            self.addSubview(web)
            web.loadHTMLString(frame,baseURL:nil)
        }
    }

    func webView(_ webView:WKWebView, decidePolicyFor action:WKNavigationAction,
                 decisionHandler:@escaping (WKNavigationActionPolicy)->Void) {
        let url = action.request.url?.absoluteString ?? ""
        let ok = ["about:blank","about:srcdoc"].contains(url) || url.hasPrefix("blob:")
        decisionHandler(ok ? .allow : .cancel)
    }

    func webView(_ webView:WKWebView,didFinish navigation:WKNavigation!) {
        guard webView == browser, let data = loadHTMLData() else { return }
        webView.evaluateJavaScript("wallpaper('\(data.base64EncodedString())')") { [weak self, weak webView] _, _ in
            guard let self, let webView, self.browser == webView else { return }
            self.ready = true
            self.setSpeed(self.speed)
            self.applyPauseToWeb()
            // Wait briefly for the iframe's first rendered frame before smoothly crossfading in.
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.14) { [weak self, weak webView] in
                guard let self, let webView, self.browser == webView else { return }
                NSAnimationContext.runAnimationGroup { ctx in
                    ctx.duration = 0.22
                    webView.animator().alphaValue = 1
                }
            }
        }
    }

    func pause(_ value:Bool) {
        guard value != paused else { return }
        paused = value
        // Pause animation non-destructively inside the page so resuming never destroys/recreates
        // WKWebView or flashes black.
        if browser == nil && !paused {
            start()
            return
        }
        applyPauseToWeb()
    }
}
