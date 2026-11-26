# Notes de rétro-ingénierie

Ce qui a été établi en analysant des binaires et des captures livrés, plutôt qu'en lisant du code
source. Méthode : celle du skill [REA](https://github.com/morluto/rea) (« Reverse Engineer
Anything ») — partir de l'artefact réellement livré, garder la preuve à côté de chaque
conclusion, et dire ce qui n'est pas établi.

Environnement : macOS 27.3 (26C5047e), Apple Silicon, Xcode 27.2, le 26/11/2026.

## 1. macOS reconnaît nativement des manettes *virtuelles* — mais seulement certains modèles

**Question.** Une manette virtuelle créée par une app (CoreHID `HIDVirtualDevice`) est-elle vue
par le framework GameController (donc par les jeux Mac natifs, Apple Arcade, etc.) ?

**Artefact.** `/System/Library/Extensions/AppleGameControllerPersonality.kext/Contents/Info.plist`,
qui déclare les personnalités IOKit associant un périphérique HID au pilote
`AppleGCHIDUserEventDriver` de GameController.

**Constat.** Certaines personnalités portent la clé `GCIOMatchVirtual = true` :

| Personnalité | VID:PID | `GCIOMatchVirtual` | Catégorie |
|---|---|---|---|
| Xbox Wireless Controller | `045E` : `02E0`, `02FD`, `0B20` | oui | `xbox` |
| Xbox Series X Wireless Controller | `045E` : `0B13`, `0B23`, `0B4F` | oui | `xbox` |
| Xbox Elite V2 | `045E` | oui | `xbox` |
| DualSense / DualSense Edge | `054C` : `0CE6` / `0DF2` | oui | `ps5` |
| DualShock 4 | `054C` : `05C4` | oui | `ps4` |
| Switch Pro Controller (Switch 1) | `057E` : `2009` | oui | `switch` |
| Joy-Con (Switch 1), Xbox 360, Xbox filaire… | — | **non** | — |

Aucune personnalité ne cible les manettes Switch 2 (`057E:2066/2067/2069/2073`) : macOS ne les
prend pas en charge, même branchées en USB.

**Conclusion.** Une manette virtuelle qui se présente comme une **Xbox Series en Bluetooth LE**
(`045E:0B13`, transport `BluetoothLowEnergy`) avec le descripteur HID exact de la vraie manette
est prise en charge par le pilote GameController natif. C'est le choix retenu : c'est aussi le
format que SDL (donc Steam et la plupart des émulateurs) sait lire pour une Xbox BLE. Le
descripteur (283 octets) vient de
[xpadneo `docs/descriptors/xbxs.md`](https://github.com/atar-axis/xpadneo/blob/master/docs/descriptors/xbxs.md).

Pistes non retenues :
- Switch Pro (`057E:2009`) : correspondance virtuelle acceptée aussi, mais le pilote attend le
  protocole Switch 1 complet (handshake, sous-commandes, lectures SPI) ; bien plus de surface.
- DualSense : apporterait le gyroscope à GameController, mais impose de répondre aux rapports
  *feature* de calibration. Candidat pour une version ultérieure.
- `AppleSyntheticGameController.kext` expose un user-client `AppleGCResource` (manettes
  synthétiques d'Apple). Non documenté ; pas exploré.

`GCHIDLib.plugin` (le plug-in chargé pour ces périphériques) n'est qu'une fabrique
`IOHIDDeviceClass` (un seul symbole exporté, `_GCHIDLibFactory`) : l'analyse des rapports vit dans
les frameworks du cache partagé dyld (GameControllerIO/Foundation), non extraits ici. REA
(`rea inspect-artifact`) sur ce binaire ne donne que l'inventaire universel (3 tranches Mach-O)
faute de moteur natif (Hopper/Ghidra) installé.

## 2. Créer une manette virtuelle exige un compte Apple Developer payant

Sondes (`HIDVirtualDevice` minimal, puis `IOHIDUserDeviceCreateWithProperties`) :

| Signature | Résultat |
|---|---|
| Aucune / ad hoc sans droit | `HIDVirtualDevice(properties:)` renvoie `nil` ; `IOHIDUserDevice` aussi |
| Ad hoc + `com.apple.developer.hid.virtual.device` | tué au lancement par AMFI (code 137) : droit restreint |
| Équipe « Personal Team » + Xcode | refus : *Personal development teams […] do not support the HID Virtual Device capability* |

Il faut donc signer l'app avec une équipe du programme Apple Developer (99 $/an) et un profil
de provisionnement qui porte ce droit (Developer ID pour la distribution). Sans cela l'app reste
utile : serveur DSU (émulateurs, mouvement), mode souris, et elle le signale clairement.

## 3. Trafic réel Joy-Con 2 ↔ console

`tools/att_extract.py` relit les captures déchiffrées de ndeadly sans Wireshark. Exemples
retenus comme vecteurs de test (`protocol/test-vectors/memory.json`) :

- Réponse de lecture `0x013000` d'un Joy-Con 2 (R) : n° de série `HCW11001476398`,
  PID `0x2066`, couleur d'accent `ff 8c 5f` (corail).
- Calibration usine du stick à `0x0130A8` : centre (2068, 2089), amplitudes (1187, 1179) /
  (1179, 1209) — cohérent avec les mesures publiées par joycon2android (centre ≈ 2014–2157,
  course ≈ 1180–1250).
- La console écrit `85 00` sur le descripteur `679d5510-…` (« Set Report Rate ? ») avant d'activer
  les notifications, et envoie ses commandes sur la caractéristique « vibration + commande »
  (`0x0016`) précédées de 17 octets nuls. Nous utilisons le canal de commandes commun
  (`649d4ac9-…`, poignée `0x0014`), éprouvé sur macOS, Windows et Android.

## 4. Premiers essais sur matériel (macOS, 26/11/2026)

Une paire de Joy-Con 2 (séries `HBW71025179774` / `HCW71025153712`), macOS 27.3, Apple Silicon.
Journal : `~/Library/Logs/JoyCon2Connect.log`.

| Point | Résultat |
|---|---|
| Connexion après SYNC, association G + D | OK, ~1 s jusqu'à « prête » |
| Réveil par un simple bouton après appairage `0x15` | OK pour les deux Joy-Con |
| Lecture mémoire avec transport `0x01` sur le canal commun | **Répond** (switch2mac avait raison ; `0x00` reste en repli) |
| Calibration d'usine des sticks | Lue : centres (2002, 2135) et (2167, 2029) |
| Débit | **30–33 rapports/s** (intervalle de 30 ms), avec un comme avec deux Joy-Con |

Tentatives pour réduire l'intervalle, sans effet mesurable (retirées du code) :

- Les sélecteurs de CoreBluetooth, énumérés par le runtime Objective-C, contiennent des
  méthodes privées `-[CBCentralManager setDesiredConnectionLatency:forPeripheral:]` et
  `-[CBPeripheral setHighPriorityStream:duration:]`. Appelées avec la latence basse (0), elles
  ne changent rien et `-[CBCentralManager handleConnectionParametersUpdated:]` (intercepté pour
  journaliser) n'est jamais appelé : bluetoothd ignore la demande venant d'une app ordinaire, ou
  la manette ne renégocie pas.
- Écrire `85 00` sur le descripteur `679d5510-…` (« Set Report Rate ? », ce que fait la console)
  est accepté mais ne change pas la cadence : la manette envoie un rapport par événement de
  connexion.

## 5. Points encore ouverts

- Signe exact du lacet (yaw) pour le Joy-Con gauche et la Pro : repris de joycon2android
  (vérifié sur Joy-Con droit uniquement).
- Pourquoi switch2mac obtient ~15 ms sur sa machine et nous 30 ms ici (version de macOS ?
  puce Bluetooth ?).
