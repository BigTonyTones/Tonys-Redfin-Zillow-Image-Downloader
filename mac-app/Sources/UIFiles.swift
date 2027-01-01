import UniformTypeIdentifiers
import WebKit

/// Serves the app's own interface at tid://ui/ and the saved photos at tid://photos/<property>/<photo>.
@MainActor
final class UIFiles: NSObject, WKURLSchemeHandler {
    static let scheme = "tid"
    var library: Library
    private var active: Set<ObjectIdentifier> = []

    init(library: Library) { self.library = library }

    static func bundled(_ name: String) -> URL { Bundle.main.resourceURL!.appendingPathComponent("ui/" + name) }

    private func file(for url: URL) -> URL? {
        let parts = url.pathComponents.dropFirst()
        guard !parts.contains(where: { $0.contains("/") || $0 == ".." }) else { return nil }
        switch (url.host, parts.count) {
        case ("ui", 1): return Self.bundled(parts.first!)
        case ("photos", 2): return try? library.folder(for: parts.first!).appendingPathComponent(parts.last!)
        default: return nil
        }
    }

    func webView(_ webView: WKWebView, start task: WKURLSchemeTask) {
        let id = ObjectIdentifier(task)
        active.insert(id)
        let url = task.request.url!
        let file = file(for: url)
        Task {
            let data = await Task.detached { file.flatMap { try? Data(contentsOf: $0) } }.value
            // Answering a request that was called off crashes the app.
            guard active.remove(id) != nil else { return }
            guard let data, let file else { return task.didFailWithError(URLError(.fileDoesNotExist)) }
            let type = UTType(filenameExtension: file.pathExtension)?.preferredMIMEType ?? "application/octet-stream"
            task.didReceive(URLResponse(url: url, mimeType: type, expectedContentLength: data.count,
                                        textEncodingName: type.hasPrefix("text/") ? "utf-8" : nil))
            task.didReceive(data)
            task.didFinish()
        }
    }

    func webView(_ webView: WKWebView, stop task: WKURLSchemeTask) { active.remove(ObjectIdentifier(task)) }
}
