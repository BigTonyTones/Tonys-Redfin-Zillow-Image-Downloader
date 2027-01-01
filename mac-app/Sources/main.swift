import AppKit

final class AppDelegate: NSObject, NSApplicationDelegate {
    private var window: MainWindow?

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.mainMenu = Self.menu()
        window = MainWindow()
        NSApp.activate(ignoringOtherApps: true)
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }

    /// Without an Edit menu, Command-C and Command-V do nothing in the window.
    private static func menu() -> NSMenu {
        let main = NSMenu()
        func add(_ title: String, _ items: [(String, Selector, String)]) {
            let menu = NSMenu(title: title)
            for (name, action, key) in items {
                if name.isEmpty { menu.addItem(.separator()) } else { menu.addItem(withTitle: name, action: action, keyEquivalent: key) }
            }
            let item = NSMenuItem()
            item.submenu = menu
            main.addItem(item)
        }
        let none = Selector(("none"))
        add(appName, [
            ("About \(appName)", #selector(NSApplication.orderFrontStandardAboutPanel(_:)), ""), ("", none, ""),
            ("Hide \(appName)", #selector(NSApplication.hide(_:)), "h"), ("", none, ""),
            ("Quit \(appName)", #selector(NSApplication.terminate(_:)), "q"),
        ])
        add("Edit", [
            ("Undo", Selector(("undo:")), "z"), ("Redo", Selector(("redo:")), "Z"), ("", none, ""),
            ("Cut", #selector(NSText.cut(_:)), "x"), ("Copy", #selector(NSText.copy(_:)), "c"),
            ("Paste", #selector(NSText.paste(_:)), "v"), ("Select All", #selector(NSText.selectAll(_:)), "a"),
        ])
        add("Window", [
            ("Minimize", #selector(NSWindow.performMiniaturize(_:)), "m"), ("Zoom", #selector(NSWindow.performZoom(_:)), ""),
            ("Enter Full Screen", #selector(NSWindow.toggleFullScreen(_:)), "f"), ("", none, ""),
            ("Close", #selector(NSWindow.performClose(_:)), "w"),
        ])
        main.items.last?.submenu?.item(withTitle: "Enter Full Screen")?.keyEquivalentModifierMask = [.command, .control]
        return main
    }
}

let appName = "Tonys Image Downloader"
let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.regular)
app.run()
