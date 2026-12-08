import AppKit
import Sparkle

/// In-app updates through Sparkle. The feed (appcast.xml on the latest GitHub release) and the public key
/// are in Info.plist (scripts/build-app.sh); scripts/release-github.sh signs and publishes the feed.
final class AppUpdater: NSObject, SPUStandardUserDriverDelegate {
    private var controller: SPUStandardUpdaterController?
    /// Called with the version of an update Sparkle found in the background but didn't put on screen,
    /// and with nil once the user has seen it. The menu shows it.
    var onPendingUpdate: (String?) -> Void = { _ in }

    /// False for unbundled runs (`swift run`): there is no feed and nothing to replace.
    var isAvailable: Bool { controller != nil }

    var checksAutomatically: Bool {
        get { controller?.updater.automaticallyChecksForUpdates ?? false }
        set { controller?.updater.automaticallyChecksForUpdates = newValue }
    }

    func start() {
        guard Bundle.main.object(forInfoDictionaryKey: "SUFeedURL") != nil else { return }
        controller = SPUStandardUpdaterController(startingUpdater: true, updaterDelegate: nil, userDriverDelegate: self)
    }

    /// Also brings an update that is already waiting to the front.
    func checkForUpdates() {
        NSApp.activate(ignoringOtherApps: true)
        controller?.checkForUpdates(nil)
    }

    // MARK: Gentle reminders (a menu-bar app shouldn't pop a window over what the user is doing)

    var supportsGentleScheduledUpdateReminders: Bool { true }

    /// Sparkle shows the window itself right after launch or when the Mac has been idle; otherwise the menu does.
    func standardUserDriverShouldHandleShowingScheduledUpdate(_ update: SUAppcastItem, andInImmediateFocus immediateFocus: Bool) -> Bool {
        immediateFocus
    }

    func standardUserDriverWillHandleShowingUpdate(_ handleShowingUpdate: Bool, forUpdate update: SUAppcastItem,
                                                   state: SPUUserUpdateState) {
        if !handleShowingUpdate { onPendingUpdate(update.displayVersionString) }
    }

    func standardUserDriverDidReceiveUserAttention(forUpdate update: SUAppcastItem) { onPendingUpdate(nil) }

    func standardUserDriverWillFinishUpdateSession() { onPendingUpdate(nil) }
}
