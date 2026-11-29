import XCTest
import TutunCore
@testable import TutunApp

final class ConnectionTests: XCTestCase {
    func testConnectAndRecoveryWithFirewallActive() {
        var s = DaemonStatus()
        XCTAssertEqual(ConnectionAction(s, requested: false), .connect)
        s.blocking = true
        for state: TunnelState in [.stopped, .failed, .running] {
            s.state = state
            XCTAssertEqual(ConnectionAction(s, requested: true), .connecting)
        }
        s.state = .starting
        XCTAssertEqual(ConnectionAction(s, requested: false), .connecting)
        s.state = .reconnecting
        XCTAssertEqual(ConnectionAction(s, requested: false), .reconnecting)
        s.state = .failed
        XCTAssertEqual(ConnectionAction(s, requested: false), .retry)
        s.state = .running
        s.healthy = true
        XCTAssertEqual(ConnectionAction(s, requested: false), .disconnect)
    }

    @MainActor func testProbeCleanupReturnsWithUnresponsiveChild() async throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: false)
        let child = try Tester.spawn("/bin/sleep", ["30"], env: [:])
        XCTAssertEqual(kill(child.processIdentifier, SIGSTOP), 0)
        let h = Tester.Harness(ports: [:], processes: [child], dir: dir)
        let start = ProcessInfo.processInfo.systemUptime
        h.stop()
        h.stop()
        XCTAssertLessThan(ProcessInfo.processInfo.systemUptime - start, 0.5)
        for _ in 0..<100 where child.isRunning { try await Task.sleep(nanoseconds: 20_000_000) }
        XCTAssertFalse(child.isRunning)
        XCTAssertFalse(FileManager.default.fileExists(atPath: dir.path))
    }
}
