# Protocole BLE des manettes Switch 2

Référence de ce que JoyCon2 Connect envoie et reçoit. Les applications (macOS en Swift,
Windows et Linux en C#) implémentent exactement ce document ; `tools/gen_test_vectors.py` en est
l'implémentation de référence et produit les vecteurs de test partagés
(`protocol/test-vectors/*.json`).

Sources, par ordre de confiance :

1. Captures BLE déchiffrées console ↔ Joy-Con 2 de
   [ndeadly/switch2_controller_research](https://github.com/ndeadly/switch2_controller_research)
   (`captures/nrf52840/*.pcapng`), relues avec `tools/att_extract.py`.
2. La documentation de ce même dépôt (`bluetooth_interface.md`, `hid_reports.md`, `commands.md`,
   `memory_layout.md`).
3. Le pilote SDL `src/joystick/hidapi/SDL_hidapi_switch2.c` (encodage HD rumble).
4. Les implémentations qui fonctionnent sur matériel réel :
   [Peterksharma/switch2mac](https://github.com/Peterksharma/switch2mac) (macOS),
   [JoeGeC/joycon2android](https://github.com/JoeGeC/joycon2android) (Android),
   [TheFrano/joycon2cpp](https://github.com/TheFrano/joycon2cpp) (Windows).

## Identification

| Champ | Valeur |
|---|---|
| Company ID (données fabricant BLE) | `0x0553` |
| Vendor ID | `0x057E` |
| Joy-Con 2 (R) | `0x2066` |
| Joy-Con 2 (L) | `0x2067` |
| Pro Controller 2 | `0x2069` |
| Manette GameCube NSO | `0x2073` |

Données fabricant (après les 2 octets du company ID) :

| Offset | Taille | Sens |
|---|---|---|
| 0 | 3 | `01 00 03` |
| 3 | 2 LE | Vendor ID |
| 5 | 2 LE | Product ID |
| 9 | 1 | `0x81` = annonce « réveil console », `0x00` sinon |
| 10 | 6 | Adresse de l'hôte mémorisé, octets inversés. **Tout à zéro = mode appairage (bouton SYNC)** |

Une manette déjà appairée à cet ordinateur annonce l'adresse de son Bluetooth quand on appuie
sur n'importe quel bouton : c'est ce qui permet la reconnexion sans SYNC.

## Connexion

- **Jamais d'appairage SMP** : la manette coupe le lien. Il ne faut pas non plus l'appairer depuis
  les réglages Bluetooth du système. On se connecte en GATT non chiffré.
- Toutes les écritures se font en *Write Without Response*.

### Caractéristiques GATT utilisées

| Rôle | UUID |
|---|---|
| Rapport d'entrée commun (notify) | `ab7de9be-89fe-49ad-828f-118f09df7fd2` |
| Écriture de commandes | `649d4ac9-8eb7-4e6c-af44-1ea54fe5f005` |
| Réponses aux commandes (notify) | `c765a961-d9d8-4d36-a20a-5315b111836a` |
| Vibration Joy-Con (L) | `289326cb-a471-485d-a8f4-240c14f18241` |
| Vibration Joy-Con (R) | `fa19b0fb-cd1f-46a7-84a1-bbb09e00c149` |
| Vibration Pro | `cc483f51-9258-427d-a939-630c31f72b05` |
| Vibration GameCube | `3f8fb670-ab25-45bf-b540-38c72834d064` |

On utilise le **rapport commun `0x05`** (même format pour les 4 modèles) plutôt que les
rapports spécifiques `0x07`–`0x0A` utilisés par la console : un seul décodeur, IMU au format
connu, pas de bloc mouvement compressé.

### Séquence d'initialisation

1. S'abonner aux réponses de commandes (doit précéder toute commande).
2. Lire le bloc d'information `0x013000` (numéro de série, PID, couleurs).
3. Lire la calibration des sticks (utilisateur `0x1FC040`, sinon usine `0x0130A8` / `0x0130E8`).
4. LED joueur, puis vibration « connexion » (échantillon `0x03`).
5. Masque de fonctions puis activation (`0x0C/0x02` puis `0x0C/0x04`) :
   `0x37` pour un Joy-Con (boutons, sticks, IMU, souris optique, courant batterie),
   `0x2F` pour la Pro, `0x27` pour la GameCube. `0xFF` provoque des ZL/ZR fantômes sur Joy-Con.
6. Si la manette était en mode appairage : appairage applicatif (`0x15`, ci-dessous).
7. S'abonner au rapport d'entrée.

Les lectures mémoire sont best-effort : si une lecture ne répond pas avec le transport `0x01`,
on réessaie avec `0x00`, puis on retombe sur la calibration adaptative.

### Maintien du lien

- **macOS** coupe la connexion ~15 s après la dernière écriture de l'hôte, même si les rapports
  continuent d'arriver. On réécrit la LED joueur chaque seconde quand rien d'autre n'a été écrit
  (découverte de switch2mac). Les deux apps le font, c'est inoffensif.
- **Windows** applique par défaut un intervalle de connexion de 60 ms (≈ 16 rapports/s). On
  demande `BluetoothLEPreferredConnectionParameters.ThroughputOptimized` (Windows 11).
- **macOS** choisit lui-même l'intervalle : **30 ms, soit ~33 rapports/s**, mesuré sur Joy-Con 2
  (macOS 27.3, Apple Silicon, 26/11/2026), avec un ou deux Joy-Con. switch2mac rapporte ~66/s sur
  sa machine. Ni l'API privée de latence ni le descripteur de cadence n'y changent rien
  (voir REVERSE-ENGINEERING.md §4).
- **Linux** (BlueZ) ouvre la connexion avec l'intervalle par défaut du noyau (30 à 50 ms), réglable
  dans `/etc/bluetooth/main.conf` (`[LE]` `MinConnectionInterval` / `MaxConnectionInterval`, en
  unités de 1,25 ms) ; le noyau accepte ensuite les paramètres que la manette demande. Les rapports
  arrivent par le socket d'`AcquireNotify` (pas de message D-Bus par rapport). Pas encore mesuré
  sur une manette Switch 2 : l'app journalise le débit 3 s après chaque connexion.

## Commandes

En-tête de 8 octets puis données :

```
[0] id  [1] 0x91  [2] transport (0x01 BLE)  [3] sous-commande  [4] 0x00  [5] longueur  [6] 0x00 [7] 0x00
```

La réponse arrive sur la caractéristique de réponses : `[0]` = id, `[1]` = `0x01`, `[3]` = sous-commande,
données à partir de l'octet 8.

| Commande | Données | Usage |
|---|---|---|
| `02/04` | `len 7E 00 00 addr(u32 LE)` | Lecture mémoire (max `0x4F` octets). Réponse : `len 00 00 00 addr data…` |
| `09/07` | `mask 00×7` | LED joueur (bits 0–3), P1 `0x01` P2 `0x03` P3 `0x07` P4 `0x0F` |
| `0A/02` | `sample 00 00 00` | Échantillon de vibration interne (`0x03` = connexion) |
| `0C/02`, `0C/04` | `flags 00 00 00` | Masque / activation des fonctions |
| `15/01` | `00 02 mac mac` | Appairage : adresse hôte (octets inversés) |
| `15/04` | `00 + clé 16 o` | Appairage : clé A1 |
| `15/02` | `00 + défi 16 o` | Appairage : défi A2 |
| `15/03` | `00` | Appairage : validation |

L'appairage applicatif remplace l'entrée de la console Switch 2 dans la manette : il faudra
refaire SYNC sur la console (ou remettre les Joy-Con sur ses rails). L'option est désactivable.

## Rapport d'entrée `0x05`

63 octets (64 pour la GameCube), little-endian.

| Offset | Taille | Champ |
|---|---|---|
| `0x00` | 4 | Compteur |
| `0x04` | 4 | Boutons (ci-dessous) |
| `0x0A` | 3 | Stick gauche, 2 × 12 bits : `x = v & 0xFFF`, `y = v >> 12` (haut = valeurs hautes) |
| `0x0D` | 3 | Stick droit |
| `0x10` | 8 | Souris optique : X, Y (compteurs u16 qui bouclent), qualité surface, distance |
| `0x19` | 6 | Magnétomètre (3 × i16) |
| `0x1F` | 2 | Tension batterie (mV) |
| `0x21` | 1 | État de charge |
| `0x22` | 2 | Courant batterie (i16) |
| `0x2A` | 4 | Horodatage IMU (µs) |
| `0x2E` | 2 | Température (°C ≈ 25 + raw/127) |
| `0x30` | 6 | Accéléromètre X/Y/Z, 4096 LSB = 1 g |
| `0x36` | 6 | Gyroscope X/Y/Z, 2000/32768 °/s par LSB |
| `0x3C` | 2 | Gâchettes analogiques (GameCube) |

Un Joy-Con n'a qu'un stick : le gauche le rapporte dans le champ `0x0A`, le droit dans le champ
`0x0D`, mais **les deux** stockent sa calibration dans l'emplacement « stick 1 » (`0x0130A8`).

### Boutons (u32 LE à `0x04`)

```
0x00000001 Y         0x00000100 −          0x00010000 ↓        0x01000000 GR
0x00000002 X         0x00000200 +          0x00020000 ↑        0x02000000 GL
0x00000004 B         0x00000400 Stick D    0x00040000 →
0x00000008 A         0x00000800 Stick G    0x00080000 ←
0x00000010 SR (R)    0x00001000 HOME       0x00100000 SR (L)
0x00000020 SL (R)    0x00002000 Capture    0x00200000 SL (L)
0x00000040 R         0x00004000 C (chat)   0x00400000 L
0x00000080 ZR                              0x00800000 ZL
```

### Calibration des sticks

9 octets : centre, amplitude au-dessus, amplitude en dessous (3 paires de 12 bits, même
empaquetage que les sticks). `FF FF FF` = vide. Exemple réel (Joy-Con 2 R) :
`14 98 82 a3 b4 49 9b 94 4b` → centre (2068, 2089), au-dessus (1187, 1179), en dessous (1179, 1209).

Normalisation par axe : `(raw − centre) / amplitude` du côté concerné, borné à ±1. Puis zone morte
radiale (8 % par défaut) et « bord » de 10 % pour que la butée physique atteigne bien 1.0. Sans
calibration lisible, le centre est appris sur la première fenêtre immobile et les amplitudes
s'élargissent avec les valeurs observées.

## Vibration HD

Paquet écrit sur la caractéristique de vibration du modèle :

```
00 | groupe(16)            (Joy-Con)
00 | groupe(16) groupe(16) (Pro : moteur gauche puis droit)
groupe = (0x50 | séquence & 0x0F) + 3 × sous-trame(5)
```

Sous-trame, 40 bits LE (SDL `EncodeHDRumble`) : bits 0–9 fréquence haute, 10–19 amplitude haute,
20–29 fréquence basse, 30–39 amplitude basse. Fréquences SDL : haute `0x187`, basse `0x112`.
Amplitude du jeu (0–1) × 29000 sur 16 bits (plafond SDL ≈ 44 %, « ce n'est pas un appareil de
massage »), dont seuls les 10 bits de poids fort sont transmis. La séquence doit avancer à chaque
paquet (sinon la manette ignore le paquet). Renvoi toutes les ~12–15 ms tant que ça vibre, puis un
paquet à amplitude nulle.

## Sorties

| Sortie | macOS | Windows | Linux |
|---|---|---|---|
| Manette virtuelle | CoreHID `HIDVirtualDevice` imitant une manette Xbox Series en BLE (`045E:0B13`) | ViGEmBus, manette Xbox 360 (XInput) | `uinput`, manette Xbox 360 (`045E:028E`, USB, version `0x0114` : identité et codes du pilote `xpad`) |
| Mouvement | Serveur DSU (cemuhook) UDP 26760 | idem | idem |
| Souris | Capteur optique du Joy-Con 2 → `CGEvent` | → `SendInput` | → souris `uinput` |

Pourquoi une Xbox Series sur macOS : voir [REVERSE-ENGINEERING.md](REVERSE-ENGINEERING.md).

### Rapport Xbox BLE (`045E:0B13`, rapport `0x01`, 16 octets)

| Octets | Champ |
|---|---|
| 0–7 | LX, LY, RX, RY u16, centre 32768, Y vers le bas |
| 8–9, 10–11 | LT, RT sur 10 bits |
| 12 | Croix directionnelle (hat) : 0 = relâché, 1 = N … 8 = NO |
| 13 | A `01` B `02` X `08` Y `10` LB `40` RB `80` |
| 14 | View `04` Menu `08` Xbox `10` LS `20` RS `40` |
| 15 | Partage `01` |

Vibration : rapport de sortie `0x03` = `[actifs, LT, RT, fort, faible, durée, délai, répétitions]`,
magnitudes 0–100, bits « actifs » : `01` moteur faible, `02` moteur fort.

### Manette Xbox 360 `uinput` (Linux)

Mêmes codes que le pilote `xpad` du noyau pour une vraie manette Xbox 360, donc reconnue par la
base de correspondances de SDL (`030000005e0400008e02000014010000`), Steam et Proton/Wine.

| evdev | Xbox |
|---|---|
| `BTN_A` `0x130`, `BTN_B` `0x131` | A, B |
| `BTN_X` `0x133`, `BTN_Y` `0x134` | X, Y (codes `xpad`, pas `BTN_WEST`/`BTN_NORTH`) |
| `BTN_TL`, `BTN_TR` | LB, RB |
| `BTN_SELECT`, `BTN_START`, `BTN_MODE` | View, Menu, Xbox |
| `BTN_THUMBL`, `BTN_THUMBR` | LS, RS |
| `ABS_X`/`ABS_Y`, `ABS_RX`/`ABS_RY` | sticks, ±32767, Y vers le bas |
| `ABS_Z`, `ABS_RZ` | LT, RT, 0–255 |
| `ABS_HAT0X`, `ABS_HAT0Y` | croix, −1 / 0 / 1 |

Vibration : effets `FF_RUMBLE` (jusqu'à 16) ; magnitude forte → moteur basse fréquence, faible →
haute fréquence, maximum des effets en cours, renvoyé chaque seconde tant qu'un effet joue.

### Correspondance des boutons (positionnelle)

Les sorties sont positionnelles, comme Steam : le bouton du bas d'une manette Nintendo (B) devient
le bouton du bas d'une Xbox (A).

| Switch | Pad | Xbox | DSU |
|---|---|---|---|
| B | sud | A | B (Cross) |
| A | est | B | A (Circle) |
| Y | ouest | X | Y (Square) |
| X | nord | Y | X (Triangle) |
| L / R | LB / RB | LB / RB | L1 / R1 |
| ZL / ZR | gâchettes | LT / RT | L2 / R2 |
| − / + | back / start | View / Menu | Share / Options |
| HOME | guide | Xbox | Home |
| Capture | partage | Partage | Pavé tactile |

Joy-Con seul, tenu à l'horizontale : le Joy-Con gauche tourne d'un quart de tour anti-horaire
(↑ devient le bouton ouest, → nord, ↓ est, ← sud ; stick `x = −y_brut`, `y = x_brut`), le droit d'un
quart de tour horaire (X devient est, A sud, B ouest, Y nord ; `x = y_brut`, `y = −x_brut`).
SL/SR deviennent LB/RB.

### Mouvement (DSU)

Conversion vérifiée avec Dolphin par joycon2android :

```
accel (g)    : x = −ax/4096,  y = −az/4096,  z = ay/4096
gyro (°/s)   : tangage = gx·k,  lacet = −gz·k,  roulis = gy·k     (k = 2000/32768)
```

Le biais du gyroscope est réappris dès que la manette reste immobile ~2 s.
