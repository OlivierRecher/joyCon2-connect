import Foundation
import JoyCon2Kit
import ServiceManagement
import SwiftUI

@MainActor
final class AppModel: ObservableObject {
    @Published private(set) var players: [PlayerSnapshot] = []
    @Published private(set) var power: BluetoothManager.Power = .unknown
    @Published private(set) var dsuRunning = false
    @Published private(set) var dsuError: String?
    @Published private(set) var virtualPad: VirtualGamepad.Availability = .unknown
    @Published private(set) var log: [String] = []
    @Published var launchAtLogin: Bool = SMAppService.mainApp.status == .enabled {
        didSet { updateLoginItem() }
    }
    @Published var settings: AppSettings {
        didSet {
            guard settings != oldValue else { return }
            settings.save()
            let s = settings
            hub.queue.async { [hub] in hub.settings = s }
        }
    }

    private let bluetooth = BluetoothManager()
    private let dsu = DSUServer()
    private let hub: ControllerHub

    init() {
        settings = AppSettings.load()
        hub = ControllerHub(bluetooth: bluetooth, dsu: dsu)
        let initial = settings
        hub.queue.sync { hub.settings = initial }

        hub.publish = { [weak self] snapshot in
            let availability = VirtualGamepad.availability
            DispatchQueue.main.async {
                self?.players = snapshot
                self?.virtualPad = availability
            }
        }
        let addLog: (String) -> Void = { [weak self] line in
            let stamp = Date().formatted(date: .omitted, time: .standard)
            FileLog.shared.write("\(stamp)  \(line)")
            DispatchQueue.main.async {
                guard let self else { return }
                self.log.append("\(stamp)  \(line)")
                if self.log.count > 200 { self.log.removeFirst(self.log.count - 200) }
            }
        }
        hub.log = addLog
        bluetooth.log = addLog
        bluetooth.onPowerChange = { [weak self] p in DispatchQueue.main.async { self?.power = p } }
        dsu.onStatus = { [weak self] running, error in
            DispatchQueue.main.async { self?.dsuRunning = running; self?.dsuError = error }
        }
        if settings.dsuServer { dsu.start() }
        bluetooth.start()
    }

    // MARK: Actions

    func identify(_ player: Int) { hub.queue.async { [hub] in hub.identify(player: player) } }
    func disconnect(_ member: UUID) { hub.queue.async { [hub] in hub.disconnect(member: member) } }
    func split(_ player: Int) { hub.queue.async { [hub] in hub.split(player: player) } }
    func merge(_ a: Int, _ b: Int) { hub.queue.async { [hub] in hub.merge(a, b) } }
    func toggleMouse(_ member: UUID) { hub.queue.async { [hub] in hub.toggleMouse(member: member) } }

    /// Single Joy-Cons that could be merged with this player's.
    func mergeCandidates(for player: PlayerSnapshot) -> [PlayerSnapshot] {
        guard player.members.count == 1, let model = player.members.first?.model, model.isJoyCon else { return [] }
        return players.filter { $0.id != player.id && $0.members.count == 1
            && $0.members[0].model.isJoyCon && $0.members[0].model != model }
    }

    var statusText: String {
        switch power {
        case .on: return players.isEmpty ? "Recherche de manettes…" : "\(players.count) joueur\(players.count > 1 ? "s" : "") connecté\(players.count > 1 ? "s" : "")"
        case .off: return "Bluetooth désactivé"
        case .unauthorized: return "Autorisez le Bluetooth dans Réglages Système"
        case .unsupported: return "Bluetooth LE non disponible"
        case .unknown: return "Démarrage…"
        }
    }

    private func updateLoginItem() {
        do {
            if launchAtLogin { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
        } catch {
            log.append("Ouverture à la connexion : \(error.localizedDescription)")
        }
    }
}

/// Plain-text log at ~/Library/Logs/JoyCon2Connect.log (unified logging redacts dynamic strings).
final class FileLog: @unchecked Sendable {
    static let shared = FileLog()
    let url = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Logs/JoyCon2Connect.log")
    private let queue = DispatchQueue(label: "joycon2connect.filelog", qos: .utility)
    private var handle: FileHandle?

    private init() {
        queue.async { [self] in
            // Start each session fresh, keeping the previous one for comparison.
            let previous = url.deletingPathExtension().appendingPathExtension("previous.log")
            try? FileManager.default.removeItem(at: previous)
            try? FileManager.default.moveItem(at: url, to: previous)
            FileManager.default.createFile(atPath: url.path, contents: nil)
            handle = try? FileHandle(forWritingTo: url)
        }
    }

    func write(_ line: String) {
        queue.async { [self] in try? handle?.write(contentsOf: Data((line + "\n").utf8)) }
    }
}
