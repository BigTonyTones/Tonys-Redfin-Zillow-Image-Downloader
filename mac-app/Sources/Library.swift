import AppKit
import ImageIO
import UniformTypeIdentifiers

/// A problem worth showing to the person as it is written.
struct AppError: LocalizedError {
    let errorDescription: String?
    init(_ text: String) { errorDescription = text }
}

/// The same property_details.json the Windows and Python versions save, so libraries can move between them.
struct PropertyDetails: Codable {
    var address, url, price, beds, baths, sqft, description: String
}

struct PropertyEntry {
    let name: String
    let details: PropertyDetails?
    let images: [String]
}

/// The folder of downloaded properties: one subfolder per address.
struct Library {
    private static let imageExtensions: Set<String> = ["jpg", "jpeg", "png", "webp"]
    private static let detailsFile = "property_details.json"

    let root: URL

    func load() throws -> [PropertyEntry] {
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        return try folders().map { folder in
            let details = (try? Data(contentsOf: folder.appendingPathComponent(Self.detailsFile)))
                .flatMap { try? JSONDecoder().decode(PropertyDetails.self, from: $0) }
            return PropertyEntry(name: folder.lastPathComponent, details: details, images: images(in: folder))
        }
    }

    /// Resolves a property name to its folder, refusing anything that is not directly inside the library.
    func folder(for name: String) throws -> URL {
        guard !name.isEmpty, !name.contains("/"), name != ".", name != ".." else {
            throw AppError("That is not a folder in the library.")
        }
        return root.appendingPathComponent(name, isDirectory: true)
    }

    func save(_ details: PropertyDetails, in folder: URL) throws {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .withoutEscapingSlashes]
        try encoder.encode(details).write(to: folder.appendingPathComponent(Self.detailsFile), options: .atomic)
    }

    func moveToTrash(_ name: String) throws {
        try FileManager.default.trashItem(at: folder(for: name), resultingItemURL: nil)
    }

    func exportCSV(to file: URL) throws -> Int {
        let entries = try load()
        var lines = ["Address / Folder Name,Price,Beds,Baths,Sq Ft,Images Downloaded,Listing URL,Description"]
        for p in entries {
            let d = p.details
            lines.append([p.name, d?.price ?? "—", d?.beds ?? "—", d?.baths ?? "—", d?.sqft ?? "—",
                          String(p.images.count), d?.url ?? "", d?.description ?? ""].map(Self.csvField).joined(separator: ","))
        }
        // The leading mark makes Excel read the file as UTF-8.
        try Data(("\u{FEFF}" + lines.joined(separator: "\r\n") + "\r\n").utf8).write(to: file, options: .atomic)
        return entries.count
    }

    /// Converts every WEBP photo in the library.
    func convertWebp(toPNG: Bool, deleteOriginals: Bool, progress: @escaping @Sendable (Int, Int) -> Void) throws
        -> (converted: Int, skipped: Int, failed: Int) {
        let files = try folders().flatMap { folder in
            images(in: folder).map { folder.appendingPathComponent($0) }.filter { $0.pathExtension.lowercased() == "webp" }
        }
        let lock = NSLock()
        var converted = 0, skipped = 0, failed = 0
        DispatchQueue.concurrentPerform(iterations: files.count) { i in
            let target = files[i].deletingPathExtension().appendingPathExtension(toPNG ? "png" : "jpg")
            let exists = FileManager.default.fileExists(atPath: target.path)
            var worked = false
            if !exists {
                worked = autoreleasepool { Self.convert(files[i], to: target, png: toPNG) }
                if worked && deleteOriginals { try? FileManager.default.removeItem(at: files[i]) }
            }
            lock.lock()
            if exists { skipped += 1 } else if worked { converted += 1 } else { failed += 1 }
            let done = converted + skipped + failed
            lock.unlock()
            progress(done, files.count)
        }
        return (converted, skipped, failed)
    }

    private static func convert(_ source: URL, to target: URL, png: Bool) -> Bool {
        guard let input = CGImageSourceCreateWithURL(source as CFURL, nil),
              let image = CGImageSourceCreateImageAtIndex(input, 0, nil),
              let space = CGColorSpace(name: CGColorSpace.sRGB),
              let canvas = CGContext(data: nil, width: image.width, height: image.height, bitsPerComponent: 8, bytesPerRow: 0, space: space,
                                     bitmapInfo: (png ? CGImageAlphaInfo.premultipliedLast : .noneSkipLast).rawValue) else { return false }
        let area = CGRect(x: 0, y: 0, width: image.width, height: image.height)
        if !png { // JPG has no transparency, so put white behind the photo.
            canvas.setFillColor(CGColor(red: 1, green: 1, blue: 1, alpha: 1))
            canvas.fill(area)
        }
        canvas.draw(image, in: area)

        let data = NSMutableData()
        guard let result = canvas.makeImage(),
              let output = CGImageDestinationCreateWithData(data, (png ? UTType.png : .jpeg).identifier as CFString, 1, nil) else { return false }
        CGImageDestinationAddImage(output, result, [kCGImageDestinationLossyCompressionQuality: 0.92] as CFDictionary)
        guard CGImageDestinationFinalize(output) else { return false }
        return (try? (data as Data).write(to: target, options: .atomic)) != nil
    }

    private func folders() throws -> [URL] {
        try FileManager.default.contentsOfDirectory(at: root, includingPropertiesForKeys: [.isDirectoryKey], options: .skipsHiddenFiles)
            .filter { (try? $0.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) == true }
    }

    private func images(in folder: URL) -> [String] {
        ((try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? [])
            .filter { !$0.hasPrefix(".") && Self.imageExtensions.contains(($0 as NSString).pathExtension.lowercased()) }
            .sorted { $0.localizedStandardCompare($1) == .orderedAscending }
    }

    private static func csvField(_ text: String) -> String {
        // Listing text comes from the web; a leading = + - @ would be run by Excel as a formula.
        let safe = text.first.map { "=+-@".contains($0) } == true ? "'" + text : text
        return "\"" + safe.replacingOccurrences(of: "\"", with: "\"\"") + "\""
    }
}
