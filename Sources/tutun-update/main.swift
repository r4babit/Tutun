import AppKit

// Keep the installation window alive while the original app bundle is being replaced.
guard CommandLine.arguments.count == 9 else { exit(2) }
let arguments = Array(CommandLine.arguments.dropFirst())
let app = NSApplication.shared
app.setActivationPolicy(.accessory)
let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 380, height: 94),
                      styleMask: [.titled], backing: .buffered, defer: false)
window.title = "Tutun"
let label = NSTextField(labelWithString: arguments[6])
label.frame = NSRect(x: 20, y: 50, width: 340, height: 22)
let bar = NSProgressIndicator(frame: NSRect(x: 20, y: 22, width: 340, height: 14))
bar.style = .bar
bar.isIndeterminate = false
bar.minValue = 0
bar.maxValue = 4
window.contentView?.addSubview(label)
window.contentView?.addSubview(bar)
window.center()
window.makeKeyAndOrderFront(nil)
app.activate(ignoringOtherApps: true)
let process = Process()
process.executableURL = URL(fileURLWithPath: "/bin/bash")
process.arguments = Array(arguments.prefix(6))
process.terminationHandler = { process in
    Task { @MainActor in
        if process.terminationStatus != 0 {
            let alert = NSAlert()
            alert.messageText = arguments[7]
            alert.runModal()
        }
        NSApp.terminate(nil)
    }
}
do { try process.run() } catch { exit(1) }
let stageURL = URL(fileURLWithPath: arguments[4]).appendingPathComponent("install-stage")
let timer = Timer.scheduledTimer(withTimeInterval: 0.15, repeats: true) { _ in
    if let text = try? String(contentsOf: stageURL, encoding: .utf8), let value = Double(text.trimmingCharacters(in: .whitespacesAndNewlines)) {
        Task { @MainActor in bar.doubleValue = value }
    }
}
app.run()
