import Foundation

struct Listing {
    let details: PropertyDetails
    let photos: [Photo]

    /// Reads what ui/listing.js found on the page.
    init?(_ found: Any?) {
        guard let found = found as? [String: Any], let list = found["photos"] as? [[String: Any]] else { return nil }
        func text(_ key: String) -> String { found[key] as? String ?? "" }
        details = PropertyDetails(address: text("address"), url: text("url"), price: text("price"), beds: text("beds"),
                                  baths: text("baths"), sqft: text("sqft"), description: text("description"))
        photos = list.compactMap { photo in
            guard let name = photo["name"] as? String, let urls = photo["urls"] as? [String] else { return nil }
            return Photo(name: name, urls: urls.compactMap(URL.init(string:)))
        }
    }

    static func isSupportedSite(_ url: URL?) -> Bool {
        guard let url, ["http", "https"].contains(url.scheme?.lowercased()) else { return false }
        return isOn("redfin.com", url) || isOn("zillow.com", url)
    }

    /// The site's own id for the home, or nil when the address is not a single listing.
    static func id(of url: URL?) -> String? {
        guard let url, isSupportedSite(url) else { return nil }
        let pattern = isOn("redfin.com", url)
            ? #"/(?:home|apartment)/(\d+)"#
            : #"(?:/homedetails/.*?|/)(\d+)_zpid|/(?:b|apartments)/(.+?)/?$"#
        let path = url.path
        guard let match = try! NSRegularExpression(pattern: pattern).firstMatch(in: path, range: NSRange(path.startIndex..., in: path)) else { return nil }
        for i in 1..<match.numberOfRanges {
            if let range = Range(match.range(at: i), in: path) { return String(path[range]) }
        }
        return nil
    }

    private static func isOn(_ domain: String, _ url: URL) -> Bool {
        let host = url.host?.lowercased() ?? ""
        return host == domain || host.hasSuffix("." + domain)
    }
}
