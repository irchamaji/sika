import AVFoundation

/// Captures what the default microphone hears (music in a café, an office, from a TV) with AVAudioEngine.
///
/// Needs the "Microphone" permission. On first start macOS asks; until it is granted nothing is delivered,
/// so the engine shows its "can't hear" hint. A watchdog re-opens capture when the permission is granted
/// later, when the input device changes (AVAudioEngine stops itself then), or when a device appears.
public final class MicrophoneSource: AudioSource {
    public enum MicError: Error, LocalizedError {
        case noInputDevice
        public var errorDescription: String? { "no microphone found" }
    }

    public let input = AudioInput.microphone
    public var label: String { lock.withLock { deviceName.map { "microphone (\($0))" } ?? "microphone" } }

    private let lock = NSLock()
    private let queue = DispatchQueue(label: "sika.mic", qos: .userInteractive)
    private var engine: AVAudioEngine?
    private var deviceName: String?
    private var handler: ((AVAudioPCMBuffer) -> Void)?
    private var running = false
    private var watchdog: DispatchSourceTimer?
    private var configObserver: NSObjectProtocol?
    private var loggedWaiting = false

    public init() {}

    public func start(handler: @escaping (AVAudioPCMBuffer) -> Void) throws {
        lock.withLock { self.handler = handler; running = true }
        switch AVCaptureDevice.authorizationStatus(for: .audio) {
        case .authorized:
            do { try queue.sync { try open() } } catch {
                lock.withLock { running = false; self.handler = nil }
                throw error
            }
        case .notDetermined:
            Log.info("mic: asking for Microphone permission")
            AVCaptureDevice.requestAccess(for: .audio) { [weak self] granted in
                Log.info("mic: Microphone permission \(granted ? "granted" : "denied")")
                if granted { self?.queue.async { self?.tryOpen() } }
            }
        default:
            Log.info("mic: Microphone permission denied; allow Sika in System Settings → Privacy & Security → Microphone")
        }
        startWatchdog()
    }

    public func stop() {
        lock.withLock { running = false; handler = nil }
        watchdog?.cancel()
        watchdog = nil
        queue.sync { close() }
    }

    // MARK: - Capture (on `queue`)

    private func open() throws {
        close()
        let engine = AVAudioEngine()
        let node = engine.inputNode
        let format = node.outputFormat(forBus: 0)
        guard format.sampleRate > 0, format.channelCount > 0 else { throw MicError.noInputDevice }
        node.installTap(onBus: 0, bufferSize: 4096, format: format) { [weak self] buffer, _ in
            guard let self, let handler = self.lock.withLock({ self.handler }) else { return }
            handler(buffer)
        }
        engine.prepare()
        do {
            try engine.start()
        } catch {
            node.removeTap(onBus: 0)
            throw error
        }
        let name = AVCaptureDevice.default(for: .audio)?.localizedName
        lock.withLock { self.engine = engine; deviceName = name }
        loggedWaiting = false
        configObserver = NotificationCenter.default.addObserver(
            forName: .AVAudioEngineConfigurationChange, object: engine, queue: nil) { [weak self] _ in
            Log.info("mic: input device changed; re-opening")
            self?.queue.asyncAfter(deadline: .now() + 0.5) { self?.tryOpen() }
        }
        Log.info(String(format: "mic: capturing %@ (%.0f Hz, %d ch)", name ?? "default input",
                        format.sampleRate, Int(format.channelCount)))
    }

    private func close() {
        if let configObserver { NotificationCenter.default.removeObserver(configObserver) }
        configObserver = nil
        let old = lock.withLock { () -> AVAudioEngine? in defer { engine = nil }; return engine }
        old?.inputNode.removeTap(onBus: 0)
        old?.stop()
    }

    private func tryOpen() {
        guard lock.withLock({ running }) else { return }
        do {
            try open()
        } catch {
            if !loggedWaiting { Log.info("mic: can't start capture: \(error.localizedDescription); retrying") }
            loggedWaiting = true
        }
    }

    /// Every 3 s: (re)open when capture isn't running but could be (permission granted later, a device
    /// came back, or AVAudioEngine stopped after a configuration change).
    private func startWatchdog() {
        let t = DispatchSource.makeTimerSource(queue: queue)
        t.schedule(deadline: .now() + 3, repeating: 3)
        t.setEventHandler { [weak self] in
            guard let self, self.lock.withLock({ self.running }) else { return }
            guard AVCaptureDevice.authorizationStatus(for: .audio) == .authorized else { return }
            let alive = self.lock.withLock { self.engine?.isRunning ?? false }
            if !alive { self.tryOpen() }
        }
        t.resume()
        watchdog = t
    }
}
