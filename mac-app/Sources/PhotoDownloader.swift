import Foundation

struct Photo: Sendable {
    let name: String  // used in the saved file name
    let urls: [URL]   // addresses to try, best first
}

enum PhotoDownloader {
    private static let parallel = 10
    private static let smallestRealPhoto = 1000

    private static let session: URLSession = {
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 20
        config.httpMaximumConnectionsPerHost = parallel
        config.httpAdditionalHeaders = ["User-Agent": "TonysImageDownloader/3.0"]
        return URLSession(configuration: config)
    }()

    /// Saves the photos as 001_name.webp and so on. Returns how many are in the folder afterwards.
    static func save(_ photos: [Photo], in folder: URL, progress: @MainActor (Int) -> Void) async throws -> Int {
        // Photos from an earlier download count as done, even if they were converted since.
        let existing = Set(try FileManager.default.contentsOfDirectory(atPath: folder.path).map {
            ($0 as NSString).deletingPathExtension.replacingOccurrences(of: #"^\d+_"#, with: "", options: .regularExpression).lowercased()
        })
        return try await withThrowingTaskGroup(of: Bool.self) { group in
            var waiting = photos.enumerated().makeIterator()
            func startNext() {
                guard let (i, photo) = waiting.next() else { return }
                group.addTask {
                    if existing.contains(photo.name.lowercased()) { return true }
                    return try await saveOne(photo, number: i + 1, in: folder)
                }
            }
            for _ in 0..<parallel { startNext() }
            var saved = 0, finished = 0
            while let ok = try await group.next() {
                finished += 1
                if ok { saved += 1 }
                await progress(finished)
                startNext()
            }
            return saved
        }
    }

    private static func saveOne(_ photo: Photo, number: Int, in folder: URL) async throws -> Bool {
        for url in photo.urls {
            try Task.checkCancellation()
            guard let (data, response) = try? await session.data(from: url),
                  (response as? HTTPURLResponse)?.statusCode == 200,
                  response.mimeType?.hasPrefix("image/") != false,
                  data.count > smallestRealPhoto else { continue }
            let name = String(format: "%03d_", number) + photo.name + "." + url.pathExtension
            try data.write(to: folder.appendingPathComponent(name), options: .atomic)
            return true
        }
        try Task.checkCancellation()
        return false
    }
}
