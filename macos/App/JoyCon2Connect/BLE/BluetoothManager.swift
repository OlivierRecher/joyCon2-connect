import CoreBluetooth
import Foundation
import IOBluetooth
import JoyCon2Kit

/// Scans for Switch 2 controllers and connects automatically to those that are either in
/// pairing mode (SYNC held) or waking toward this Mac. Runs on its own high-priority queue
/// so input never waits behind the UI.
final class BluetoothManager: NSObject, CBCentralManagerDelegate, @unchecked Sendable {
    enum Power: Equatable { case unknown, on, off, unauthorized, unsupported }

    let queue = DispatchQueue(label: "joycon2connect.bluetooth", qos: .userInteractive)
    private var central: CBCentralManager!
    private var connecting: [UUID: (peripheral: CBPeripheral, adv: Switch2Advertisement, started: Date)] = [:]
    private var links: [UUID: ControllerLink] = [:]
    /// Short cool-down per peripheral: rapid reconnects make controllers stop answering.
    private var lastAttempt: [UUID: Date] = [:]

    var onPowerChange: ((Power) -> Void)?
    var shouldConnect: ((Switch2Advertisement, UUID) -> Bool)?
    var prepareLink: ((ControllerLink) -> Void)?
    var onLinkLost: ((ControllerLink, String) -> Void)?
    var log: ((String) -> Void)?

    /// Host Bluetooth address, least significant byte first, for application-level bonding.
    /// Read on demand: on first launch it is unavailable until the Bluetooth permission is granted.
    var hostAddressLE: [UInt8]? {
        if let cachedHostAddress { return cachedHostAddress }
        guard let s = IOBluetoothHostController.default()?.addressAsString(),
              let address = Switch2Command.hostAddressLE(s) else { return nil }
        cachedHostAddress = address
        return address
    }
    private var cachedHostAddress: [UInt8]?

    var hostAddressBE: [UInt8]? { hostAddressLE.map { Array($0.reversed()) } }

    func start() {
        central = CBCentralManager(delegate: self, queue: queue,
                                   options: [CBCentralManagerOptionShowPowerAlertKey: true])
    }

    func disconnect(_ link: ControllerLink) {
        queue.async { [weak self] in
            self?.central.cancelPeripheralConnection(link.peripheral)
        }
    }

    // MARK: CBCentralManagerDelegate

    func centralManagerDidUpdateState(_ central: CBCentralManager) {
        let power: Power
        switch central.state {
        case .poweredOn: power = .on
        case .poweredOff, .resetting: power = .off
        case .unauthorized: power = .unauthorized
        case .unsupported: power = .unsupported
        default: power = .unknown
        }
        onPowerChange?(power)
        if power == .on { scan() }
    }

    private func scan() {
        // Advertisements carry no service UUID, only Nintendo manufacturer data, so scan
        // everything; duplicates are needed to catch the short wake bursts.
        central.scanForPeripherals(withServices: nil,
                                   options: [CBCentralManagerScanOptionAllowDuplicatesKey: true])
    }

    func centralManager(_ central: CBCentralManager, didDiscover peripheral: CBPeripheral,
                        advertisementData: [String: Any], rssi RSSI: NSNumber) {
        guard let manufacturer = advertisementData[CBAdvertisementDataManufacturerDataKey] as? Data,
              let adv = Switch2Advertisement.parse(coreBluetoothManufacturerData: manufacturer) else { return }
        let id = peripheral.identifier
        guard links[id] == nil, connecting[id] == nil else { return }
        if let last = lastAttempt[id], Date().timeIntervalSince(last) < 2 { return }
        guard shouldConnect?(adv, id) ?? false else { return }
        lastAttempt[id] = Date()
        connecting[id] = (peripheral, adv, Date())
        log?("connexion à \(adv.model.displayName) (\(adv.isPairingMode ? "appairage" : "réveil"))")
        central.connect(peripheral, options: nil)
        queue.asyncAfter(deadline: .now() + 8) { [weak self] in
            guard let self, let pending = self.connecting[id] else { return }
            self.connecting[id] = nil
            self.central.cancelPeripheralConnection(pending.peripheral)
            self.log?("délai de connexion dépassé")
        }
    }

    func centralManager(_ central: CBCentralManager, didConnect peripheral: CBPeripheral) {
        guard let pending = connecting.removeValue(forKey: peripheral.identifier) else {
            central.cancelPeripheralConnection(peripheral)
            return
        }
        let link = ControllerLink(peripheral: peripheral, model: pending.adv.model,
                                  pairingMode: pending.adv.isPairingMode, queue: queue)
        links[peripheral.identifier] = link
        link.bondHostLE = hostAddressLE
        link.onFailure = { [weak self] link, reason in
            self?.log?("échec : \(reason)")
            self?.central.cancelPeripheralConnection(link.peripheral)
        }
        prepareLink?(link)
        link.start()
    }

    func centralManager(_ central: CBCentralManager, didFailToConnect peripheral: CBPeripheral, error: Error?) {
        connecting[peripheral.identifier] = nil
        log?("connexion impossible : \(error?.localizedDescription ?? "?")")
    }

    func centralManager(_ central: CBCentralManager, didDisconnectPeripheral peripheral: CBPeripheral, error: Error?) {
        connecting[peripheral.identifier] = nil
        guard let link = links.removeValue(forKey: peripheral.identifier) else { return }
        link.stop()
        onLinkLost?(link, error?.localizedDescription ?? "déconnectée")
    }
}
