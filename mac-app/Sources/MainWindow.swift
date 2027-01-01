import AppKit
import UniformTypeIdentifiers
import WebKit

/// Web pages measure from the top left, so this view does too.
private final class FlippedView: NSView {
    override var isFlipped: Bool { true }
}

/// The window holds two web views: one draws the app's own interface (the files in ui/),
/// the other sits on top of it and shows the real Redfin or Zillow site.
@MainActor
final class MainWindow: NSObject {
    private static let repo = "BigTonyTones/Tonys-Redfin-Zillow-Image-Downloader"
    private static let helpAfter: TimeInterval = 12
    private static let libraryKey = "library"
    private static let version = Bundle.main.infoDictionary!["CFBundleShortVersionString"] as! String

    private let window: NSWindow
    private let ui: WKWebView
    private let browser = WKWebView()
    private let files: UIFiles
    private let listingScript = try! String(contentsOf: UIFiles.bundled("listing.js"), encoding: .utf8)
    private var watching: [NSKeyValueObservation] = []
    private var job: Task<Void, Error>?
    private var lastFullPage: URL?    // the address whose HTML the browser really loaded, not one the site swapped in by script
    private var loadError: Error?

    private var library: Library { files.library }

    override init() {
        let background = NSColor(srgbRed: 0x2b / 255, green: 0x2d / 255, blue: 0x31 / 255, alpha: 1)
        files = UIFiles(library: Library(root: Self.startingLibraryFolder()))
        let config = WKWebViewConfiguration()
        config.setURLSchemeHandler(files, forURLScheme: UIFiles.scheme)
        ui = WKWebView(frame: .zero, configuration: config)
        window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1400, height: 900),
                          styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        super.init()

        window.title = "\(appName) \(Self.version)"
        window.appearance = NSAppearance(named: .darkAqua)
        window.backgroundColor = background
        window.isReleasedWhenClosed = false
        window.contentMinSize = NSSize(width: 1000, height: 640)
        let content = FlippedView(frame: window.contentLayoutRect)
        window.contentView = content
        for view in [ui, browser] {
            view.underPageBackgroundColor = background
            view.navigationDelegate = self
            view.uiDelegate = self
            content.addSubview(view)
        }
        ui.frame = content.bounds
        ui.autoresizingMask = [.width, .height]
        browser.isHidden = true
        browser.allowsBackForwardNavigationGestures = true
        ui.configuration.userContentController.add(self, name: "app") // web pages get no such line into the app

        let changed: @Sendable () -> Void = { [weak self] in Task { @MainActor in self?.sendBrowserState() } }
        watching = [
            browser.observe(\.url) { _, _ in changed() },
            browser.observe(\.canGoBack) { _, _ in changed() },
            browser.observe(\.canGoForward) { _, _ in changed() },
        ]

        if let screen = NSScreen.main { window.setFrame(screen.visibleFrame, display: false) }
        window.setFrameAutosaveName("Main")
        window.makeKeyAndOrderFront(nil)
        ui.load(URLRequest(url: URL(string: "\(UIFiles.scheme)://ui/index.html")!))
    }

    // ---- Messages between the interface and this class ----

    private func send(_ type: String, _ values: [String: Any] = [:]) {
        let message = values.merging(["type": type]) { a, _ in a }
        ui.callAsyncJavaScript("window.receive?.(message)", arguments: ["message": message], in: nil, in: .page)
    }

    private func status(_ state: String, _ text: String, done: Int = 0, total: Int = 0) {
        send("status", ["state": state, "text": text, "done": done, "total": total])
    }

    private func toast(_ kind: String, _ text: String) { send("toast", ["kind": kind, "text": text]) }

    private func handle(_ m: [String: Any]) async throws {
        func str(_ key: String) -> String { m[key] as? String ?? "" }

        switch str("type") {
        case "ready":
            send("init", ["version": Self.version, "photoHost": "\(UIFiles.scheme)://photos/"])
            try sendLibrary()
            try await checkForUpdates(quiet: true)
        case "refresh": try sendLibrary()
        case "browserBounds": placeBrowser(m)
        case "browse": try browse(str("url"))
        case "back": browser.goBack()
        case "forward": browser.goForward()
        case "reload": browser.reload()
        case "download": try await download(str("url"))
        case "downloadCurrent": try await download(browser.url?.absoluteString ?? "")
        case "stop": job?.cancel()
        case "openFolder": NSWorkspace.shared.open(try library.folder(for: str("name")))
        case "delete":
            try library.moveToTrash(str("name"))
            try sendLibrary()
            toast("ok", "Moved \(str("name")) to the Trash.")
        case "changeLibrary": try changeLibrary()
        case "exportCsv": try exportCSV()
        case "convert": try await convert(toPNG: str("format") == "png", deleteOriginals: m["deleteOriginals"] as? Bool ?? false)
        case "checkUpdates": try await checkForUpdates(quiet: false)
        case "openReleases": openWeb("/releases/latest")
        case "openGitHub": openWeb("")
        default: break
        }
    }

    private func openWeb(_ page: String) { NSWorkspace.shared.open(URL(string: "https://github.com/\(Self.repo)\(page)")!) }

    // ---- The embedded listing browser ----

    private func placeBrowser(_ m: [String: Any]) {
        let visible = m["visible"] as? Bool ?? false
        if visible {
            func points(_ key: String) -> Double { (m[key] as? NSNumber)?.doubleValue ?? 0 }
            browser.frame = NSRect(x: points("x"), y: points("y"), width: points("width"), height: points("height"))
        }
        browser.isHidden = !visible
    }

    private static func webAddress(_ text: String) -> URL? {
        let text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let url = URL(string: text.contains("://") ? text : "https://" + text), url.host != nil,
              ["http", "https"].contains(url.scheme?.lowercased()) else { return nil }
        return url
    }

    private func browse(_ address: String) throws {
        guard let url = Self.webAddress(address) else { throw AppError("That is not a web address.") }
        browser.load(URLRequest(url: url))
    }

    private func sendBrowserState() {
        send("browser", [
            "url": browser.url?.absoluteString ?? "",
            "canGoBack": browser.canGoBack, "canGoForward": browser.canGoForward,
            "isListing": Listing.id(of: browser.url) != nil,
        ])
    }

    // ---- Downloading ----

    private func download(_ address: String) async throws {
        guard let url = Self.webAddress(address), Listing.isSupportedSite(url) else { throw AppError("Paste a Redfin or Zillow link.") }
        guard let id = Listing.id(of: url) else {
            throw AppError("Open a single home first. That link is not one listing's page.")
        }
        try await runJob { [self] in
            send("showBrowser")
            if Listing.id(of: lastFullPage) != id || lastFullPage?.host != url.host || Listing.id(of: browser.url) != id {
                // Also taken when the site swapped listings by script: a fresh load gives a page holding only this home.
                lastFullPage = nil
                loadError = nil
                browser.load(URLRequest(url: url))
            }
            status("busy", "Opening the listing…")
            try await save(try await waitForListing(id))
        }
    }

    /// Waits until the browser shows the listing with its photos. If the site asks the person to prove
    /// they are human, this keeps waiting while they do that themselves in the browser.
    private func waitForListing(_ id: String) async throws -> Listing {
        let started = Date()
        var lastCount = 0
        while true {
            try await Task.sleep(nanoseconds: 1_000_000_000)
            if let loadError { throw loadError }
            if lastFullPage != nil, Listing.id(of: browser.url) == id {
                let found = try? await browser.callAsyncJavaScript(listingScript, arguments: [:], in: nil, contentWorld: .defaultClient)
                try Task.checkCancellation()
                if let listing = Listing(found) {
                    // Two equal counts in a row mean the page has finished filling in.
                    if !listing.photos.isEmpty && listing.photos.count == lastCount { return listing }
                    lastCount = listing.photos.count
                }
            }
            if Date().timeIntervalSince(started) > Self.helpAfter {
                status("attention", "Waiting for the listing. If the site is asking you to confirm you're human, " +
                                    "do that in the browser and the download will carry on by itself.")
            }
        }
    }

    private func save(_ listing: Listing) async throws {
        let name = listing.details.address, total = listing.photos.count
        guard !name.isEmpty else { throw AppError("The page does not show an address, so nothing was saved.") }
        let folder = try library.folder(for: name)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        try library.save(listing.details, in: folder)
        defer { try? sendLibrary(select: name) }

        let saved = try await PhotoDownloader.save(listing.photos, in: folder) { done in
            status("busy", "Downloading photo \(done) of \(total)", done: done, total: total)
        }
        guard saved > 0 else { throw AppError("The photos could not be downloaded. Check your connection and try again.") }
        let missed = total - saved
        status("done", missed == 0 ? "Saved \(saved) photos" : "Saved \(saved) of \(total) photos")
        if missed == 0 { toast("ok", "Saved \(saved) photos of \(name).") }
        else { toast("error", "\(missed) photos of \(name) did not download. Download it again to retry them.") }
        try sendLibrary(select: name)
        send("showProperty", ["name": name])
    }

    /// Runs one download or conversion at a time, with Stop wired up.
    private func runJob(_ work: @escaping @MainActor () async throws -> Void) async throws {
        guard job == nil else { throw AppError("Something is already running. Stop it first.") }
        let task = Task { try await work() }
        job = task
        defer { job = nil }
        do {
            try await task.value
        } catch {
            if task.isCancelled { return status("idle", "Stopped") }
            status("idle", "Ready")
            throw error
        }
    }

    // ---- Library ----

    private func sendLibrary(select: String? = nil) throws {
        let properties: [[String: Any]] = try library.load().map { p in
            let details: Any = p.details.map { d in
                ["address": d.address, "url": d.url, "price": d.price, "beds": d.beds,
                 "baths": d.baths, "sqft": d.sqft, "description": d.description]
            } ?? NSNull()
            return ["name": p.name, "details": details, "images": p.images]
        }
        send("library", ["root": library.root.path, "properties": properties, "select": select ?? NSNull()])
    }

    /// The folder chosen last time, or House_Images in Pictures.
    private static func startingLibraryFolder() -> URL {
        if let saved = UserDefaults.standard.string(forKey: libraryKey), FileManager.default.fileExists(atPath: saved) {
            return URL(fileURLWithPath: saved, isDirectory: true)
        }
        return FileManager.default.urls(for: .picturesDirectory, in: .userDomainMask)[0].appendingPathComponent("House_Images", isDirectory: true)
    }

    private func changeLibrary() throws {
        guard job == nil else { throw AppError("Wait for the current job to finish first.") }
        let panel = NSOpenPanel()
        panel.message = "Choose where house photos are kept"
        panel.prompt = "Choose"
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.directoryURL = library.root
        guard panel.runModal() == .OK, let folder = panel.url else { return }
        files.library = Library(root: folder)
        UserDefaults.standard.set(folder.path, forKey: Self.libraryKey)
        try sendLibrary()
    }

    private func exportCSV() throws {
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.commaSeparatedText]
        panel.nameFieldStringValue = "House_Properties_Export.csv"
        guard panel.runModal() == .OK, let file = panel.url else { return }
        toast("ok", "Exported \(try library.exportCSV(to: file)) properties to \(file.path).")
    }

    private func convert(toPNG: Bool, deleteOriginals: Bool) async throws {
        try await runJob { [self] in
            status("busy", "Converting photos…")
            let library = library
            let progress: @Sendable (Int, Int) -> Void = { [weak self] done, total in
                DispatchQueue.main.async { self?.status("busy", "Converting photo \(done) of \(total)", done: done, total: total) }
            }
            let (converted, skipped, failed) = try await Task.detached {
                try library.convertWebp(toPNG: toPNG, deleteOriginals: deleteOriginals, progress: progress)
            }.value
            try sendLibrary()
            status("done", "Converted \(converted) photos")
            var text = converted + skipped + failed == 0 ? "There are no WEBP photos to convert." : "Converted \(converted) photos."
            if skipped > 0 { text += " Skipped \(skipped) that were already converted." }
            if failed > 0 { text += " \(failed) could not be read and were left alone." }
            toast(failed > 0 ? "error" : "ok", text)
        }
    }

    // ---- Updates ----

    private func checkForUpdates(quiet: Bool) async throws {
        var request = URLRequest(url: URL(string: "https://api.github.com/repos/\(Self.repo)/releases/latest")!, timeoutInterval: 10)
        request.setValue("TonysImageDownloader/\(Self.version)", forHTTPHeaderField: "User-Agent")
        guard let (data, _) = try? await URLSession.shared.data(for: request),
              let release = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let tag = release["tag_name"] as? String else {
            if quiet { return }
            throw AppError("Could not reach GitHub to check for updates.")
        }
        let latest = tag.trimmingCharacters(in: CharacterSet(charactersIn: "vV"))
        if Self.isNewer(latest, than: Self.version) { send("update", ["version": latest]) }
        else if !quiet { toast("ok", "You have the latest version (\(Self.version)).") }
    }

    /// Compares number by number, so 3.0.0 and 3.0 count as the same version.
    private static func isNewer(_ a: String, than b: String) -> Bool {
        let (x, y) = (a.split(separator: ".").map { Int($0) ?? 0 }, b.split(separator: ".").map { Int($0) ?? 0 })
        for i in 0..<max(x.count, y.count) {
            let (m, n) = (i < x.count ? x[i] : 0, i < y.count ? y[i] : 0)
            if m != n { return m > n }
        }
        return false
    }
}

extension MainWindow: WKScriptMessageHandler {
    func userContentController(_ controller: WKUserContentController, didReceive message: WKScriptMessage) {
        guard message.webView === ui, let body = message.body as? [String: Any] else { return }
        Task {
            do { try await handle(body) } catch { toast("error", error.localizedDescription) }
        }
    }
}

extension MainWindow: WKNavigationDelegate, WKUIDelegate {
    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction, decisionHandler: @escaping @MainActor (WKNavigationActionPolicy) -> Void) {
        let scheme = action.request.url?.scheme?.lowercased() ?? ""
        let inMainFrame = action.targetFrame?.isMainFrame ?? true
        let allowed = webView === ui ? scheme == UIFiles.scheme : !inMainFrame || ["http", "https", "about"].contains(scheme)
        decisionHandler(allowed ? .allow : .cancel)
    }

    /// Links that want a new window open in the same browser instead.
    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration, for action: WKNavigationAction,
                 windowFeatures: WKWindowFeatures) -> WKWebView? {
        if webView === browser, let url = action.request.url, let address = Self.webAddress(url.absoluteString) {
            browser.load(URLRequest(url: address))
        }
        return nil
    }

    func webView(_ webView: WKWebView, didCommit navigation: WKNavigation!) {
        guard webView === browser else { return }
        lastFullPage = browser.url
        loadError = nil
        sendBrowserState()
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        let error = error as NSError
        // These two mean the load was replaced by another one or turned away above, not that it went wrong.
        guard webView === browser, error.code != NSURLErrorCancelled, error.code != 102 else { return }
        if job != nil { loadError = error } else { toast("error", error.localizedDescription) }
    }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) { webView.reload() }
}
