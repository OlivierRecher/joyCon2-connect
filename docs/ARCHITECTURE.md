# Architecture

Deux applications natives, un seul protocole. Chaque plateforme utilise ses API Bluetooth et de
périphériques virtuels propres ; la logique pure (protocole, calibration, correspondance des
boutons, encodeurs) existe en Swift et en C#, et les deux versions sont tenues identiques par des
vecteurs de test communs.

```
protocol/test-vectors/*.json   ← tools/gen_test_vectors.py (référence Python)
        │                                   │
        ▼                                   ▼
macos/Sources/JoyCon2Kit (Swift)    windows/src/JoyCon2.Core (C#)
        │  swift test (25 tests)            │  dotnet test (17 tests)
        ▼                                   ▼
macos/App (SwiftUI, barre des menus)  windows/src/JoyCon2Connect (WPF, zone de notification)
```

## Flux d'une pression de bouton

```
manette ──BLE notify──▶ ControllerLink ──InputReport──▶ ControllerHub ──GamepadState──▶ sorties
                        (file BLE dédiée)               calibration, mise en          ├ manette virtuelle
                                                        correspondance, zone morte    ├ serveur DSU
                                                                                      └ souris
                                       UI ◀── instantané 25 Hz (jamais sur le chemin critique)
```

| Étape | macOS | Windows |
|---|---|---|
| Scan | `CBCentralManager`, doublons autorisés (rafales de réveil courtes) | `BluetoothLEAdvertisementWatcher` actif |
| Lien | `CBPeripheral`, écriture sans réponse, keep-alive 1 Hz | `BluetoothLEDevice` + `GattSession.MaintainConnection` |
| Débit | intervalle choisi par macOS (~15 ms) | `ThroughputOptimized` (Windows 11) |
| Fil | `DispatchQueue` `.userInteractive` unique (BLE + hub) | notifications WinRT sur le pool, hub protégé par un verrou |
| Manette virtuelle | CoreHID `HIDVirtualDevice` Xbox Series BLE, `AsyncStream` « dernier état gagne » | ViGEmBus Xbox 360, `SubmitReport` synchrone |
| Vibrations | rapport de sortie `0x03` → HD rumble | `FeedbackReceived` → HD rumble ; voyants = slot XInput |
| DSU | `Network.framework` UDP | `UdpClient` |
| Souris | `CGEvent` (Accessibilité) | `SendInput` |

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

| macOS | Windows | Rôle |
|---|---|---|
| `BLE/BluetoothManager.swift` | `Services/BleScanner.cs` | Scan et politique de connexion |
| `BLE/ControllerLink.swift` | `Services/ControllerLink.cs` | GATT, poignée de main, commandes, vibrations, keep-alive |
| `Core/ControllerHub.swift` | `Services/ControllerHub.cs` | Joueurs, paires, fenêtre de retour de 2 min, routage |
| `Output/*.swift` | `Services/Outputs.cs` | Manette virtuelle, DSU, souris |
| `UI/*.swift`, `AppModel.swift` | `UI/*`, `App.xaml.cs` | Interface |

## Choix

- **Rapport commun `0x05`** plutôt que les rapports par modèle de la console : un décodeur, IMU au
  format documenté.
- **Correspondance positionnelle** par défaut, comme Steam : la mémoire musculaire suit la
  position, pas la lettre.
- **Fenêtre de retour** : une manette perdue garde son joueur et sa manette virtuelle 2 minutes,
  pour que le jeu ne perde pas la manette lors d'une micro-coupure.
- **Appairage applicatif** (`0x15`) après SYNC : c'est ce qui permet le réveil par un bouton. Il
  remplace la console dans la mémoire de la manette, d'où l'option pour le désactiver.
