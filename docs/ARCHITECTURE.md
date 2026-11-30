# Architecture

Trois applications natives, un seul protocole. Chaque plateforme utilise ses API Bluetooth et de
périphériques virtuels propres ; la logique pure (protocole, calibration, correspondance des
boutons, encodeurs) existe en Swift et en C#, et les deux versions sont tenues identiques par des
vecteurs de test communs. Windows et Linux partagent le noyau C# (`JoyCon2.Core`).

```
protocol/test-vectors/*.json   ← tools/gen_test_vectors.py (référence Python)
        │                                   │
        ▼                                   ▼
macos/Sources/JoyCon2Kit (Swift)    windows/src/JoyCon2.Core (C#)
        │  swift test (25 tests)            │  dotnet test (17 tests)
        ▼                                   ▼
macos/App (SwiftUI, barre des menus)  windows/src/JoyCon2Connect (WPF, zone de notification)
                                    linux/src/JoyCon2Connect.Linux (service systemd + commande)
```

## Flux d'une pression de bouton

```
manette ──BLE notify──▶ ControllerLink ──InputReport──▶ ControllerHub ──GamepadState──▶ sorties
                        (file BLE dédiée)               calibration, mise en          ├ manette virtuelle
                                                        correspondance, zone morte    ├ serveur DSU
                                                                                      └ souris
                                       UI ◀── instantané 25 Hz (jamais sur le chemin critique)
```

| Étape | macOS | Windows | Linux |
|---|---|---|---|
| Scan | `CBCentralManager`, doublons autorisés (rafales de réveil courtes) | `BluetoothLEAdvertisementWatcher` actif | BlueZ (D-Bus) `StartDiscovery`, filtre LE + `DuplicateData`, relancé après veille / coupure |
| Lien | `CBPeripheral`, écriture sans réponse, keep-alive 1 Hz | `BluetoothLEDevice` + `GattSession.MaintainConnection` | `Device1.Connect` sans appairage, sockets `AcquireNotify` / `AcquireWrite`, keep-alive 1 Hz |
| Débit | intervalle choisi par macOS (~15 ms) | `ThroughputOptimized` (Windows 11) | intervalle du noyau, puis celui que demande la manette |
| Fil | `DispatchQueue` `.userInteractive` unique (BLE + hub) | notifications WinRT sur le pool, hub protégé par un verrou | un fil de lecture par socket de notification, hub protégé par un verrou |
| Manette virtuelle | CoreHID `HIDVirtualDevice` Xbox Series BLE, `AsyncStream` « dernier état gagne » | ViGEmBus Xbox 360, `SubmitReport` synchrone | `uinput` Xbox 360 (`045E:028E`, comme `xpad`), une écriture par état |
| Vibrations | rapport de sortie `0x03` → HD rumble | `FeedbackReceived` → HD rumble ; voyants = slot XInput | effets `FF_RUMBLE` `uinput` → HD rumble ; voyants = numéro de joueur |
| DSU | `Network.framework` UDP | `UdpClient` | `UdpClient` |
| Souris | `CGEvent` (Accessibilité) | `SendInput` | souris `uinput` (X11 et Wayland) |
| Veille | — | — | verrou `logind` « delay » : déconnexion propre avant la veille, scan relancé au réveil |

## Fichiers

### Noyau (identique dans les deux langages)

| Swift | C# | Rôle |
|---|---|---|
| `Advertisement.swift` | `Protocol.cs` | Lecture des données fabricant (modèle, appairage, hôte mémorisé) |
| `Commands.swift` | `Protocol.cs` | Trames de commandes, réponses, lectures mémoire |
| `DeviceInfo.swift` | `Protocol.cs` | Bloc d'usine (série, couleurs) |
| `InputReport.swift` | `Input.cs` | Rapport `0x05`, jauge de batterie |
| `StickCalibration.swift` | `Input.cs` | Calibration usine/adaptative, zone morte radiale |
| `ControllerMapper.swift` | `Mapping.cs` | Switch → manette positionnelle (Pro, paire, Joy-Con horizontal) |
| `Rumble.swift` | `Outputs.cs` | Paquets HD rumble |
| `XboxBLE.swift` | — | Descripteur et rapports Xbox Series BLE (macOS) |
| — | `Mapping.cs` (`XInputReport`) | Rapport Xbox 360 (Windows) |
| `DSU.swift`, `Motion.swift` | `Outputs.cs` | Protocole cemuhook, IMU, biais gyroscope, souris optique |

### Applications

| macOS | Windows | Linux | Rôle |
|---|---|---|---|
| `BLE/BluetoothManager.swift` | `Services/BleScanner.cs` | `Bluetooth/BleScanner.cs`, `Bluetooth/BlueZ.cs` | Scan et politique de connexion |
| `BLE/ControllerLink.swift` | `Services/ControllerLink.cs` | `Bluetooth/ControllerLink.cs`, `Bluetooth/GattChannel.cs` | GATT, poignée de main, commandes, vibrations, keep-alive |
| `Core/ControllerHub.swift` | `Services/ControllerHub.cs` | `Services/ControllerHub.cs` | Joueurs, paires, fenêtre de retour de 2 min, routage |
| `Output/*.swift` | `Services/Outputs.cs` | `Output/*.cs`, `Native/UInput.cs` | Manette virtuelle, DSU, souris |
| — | — | `Services/SleepMonitor.cs` | Mise en veille / réveil (`logind`) |
| `UI/*.swift`, `AppModel.swift` | `UI/*`, `App.xaml.cs` | `Program.cs`, `Daemon.cs`, `Control/*.cs` | Interface (Linux : commande + socket de contrôle) |

## Choix

- **Rapport commun `0x05`** plutôt que les rapports par modèle de la console : un décodeur, IMU au
  format documenté.
- **Correspondance positionnelle** par défaut, comme Steam : la mémoire musculaire suit la
  position, pas la lettre.
- **Fenêtre de retour** : une manette perdue garde son joueur et sa manette virtuelle 2 minutes,
  pour que le jeu ne perde pas la manette lors d'une micro-coupure. Sous Linux, elle repart du
  réveil après une mise en veille.
- **Lien muet = lien mort** (Linux) : une manette Switch 2 envoie des rapports en continu ; 3 s
  sans rapport et le lien est fermé, même si BlueZ le croit encore ouvert (cas typique au réveil),
  pour qu'un appui sur un bouton puisse la reconnecter.
- **Appairage applicatif** (`0x15`) après SYNC : c'est ce qui permet le réveil par un bouton. Il
  remplace la console dans la mémoire de la manette, d'où l'option pour le désactiver.
