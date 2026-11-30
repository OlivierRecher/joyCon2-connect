# JoyCon2 Connect

Utilisez vos **Joy-Con 2**, votre **Manette Pro 2** et la **manette GameCube NSO** de la Nintendo
Switch 2 sur **Mac**, **PC Windows** et **Linux**, en Bluetooth, sans configuration : maintenez SYNC une fois,
jouez. Ensuite, un simple appui sur un bouton reconnecte la manette.

> Projet indépendant, non affilié à Nintendo, Microsoft ou Apple.

## Ce que ça fait

- **Connexion automatique** : l'app détecte les manettes en mode appairage (bouton SYNC) et celles
  qui se réveillent vers votre ordinateur. Pas de passage par les réglages Bluetooth du système.
- **Joy-Con par paire ou seuls** : un Joy-Con gauche + un droit deviennent une seule manette
  (comme sur la console) ; un Joy-Con seul se joue à l'horizontale. Séparer / associer en un clic.
- **Vue par les jeux comme une manette Xbox** : XInput (Xbox 360) sur Windows via ViGEmBus ;
  manette Xbox Series Bluetooth sur macOS, reconnue nativement par le framework GameController,
  SDL et Steam ; manette Xbox 360 `uinput` sur Linux (identité du pilote `xpad` : SDL, Steam,
  Proton/Wine).
- **Vibrations** renvoyées des jeux vers les moteurs HD des manettes.
- **Gyroscope pour les émulateurs** : serveur DSU (cemuhook) sur `127.0.0.1:26760` — Dolphin,
  Cemu, Ryujinx/Eden, Citra, PCSX2, Yuzu…
- **Mode souris** du Joy-Con 2 (capteur optique), clics et défilement.
- **Voyants joueur**, batterie, débit en Hz, test des boutons en direct, identification
  (vibration + voyants), lancement au démarrage, icône discrète (barre des menus / zone de
  notification). Sous Linux : service en arrière-plan et commande `joycon2-connect`.
- **Faible latence** : le chemin rapport BLE → manette virtuelle tourne sur un fil dédié, sans
  file d'attente (l'état le plus récent gagne) ; l'interface lit l'état à part, 25 fois par seconde.

## Installation

### Windows 10/11

1. Installez le pilote **[ViGEmBus](https://github.com/nefarius/ViGEmBus/releases/latest)**
   (une seule fois ; l'app propose le lien si besoin).
2. Téléchargez `JoyCon2Connect-Windows-x64.zip` dans les
   [Releases](https://github.com/OlivierRecher/joyCon2-connect/releases), décompressez, lancez
   `JoyCon2Connect.exe` (aucune installation, .NET inclus).
3. Maintenez le bouton **SYNC** de la manette jusqu'à ce que ses voyants défilent.

**Windows 11 recommandé** : Windows 10 impose un intervalle Bluetooth de 60 ms
(~16 mises à jour/s) ; sous Windows 11 l'app demande une connexion rapide.

### macOS 15 ou plus récent

1. Téléchargez `JoyCon2Connect-macOS.zip`, glissez **JoyCon2 Connect** dans Applications.
2. Premier lancement d'une version non notarisée : clic droit › Ouvrir (ou
   `xattr -dr com.apple.quarantine "/Applications/JoyCon2 Connect.app"`).
3. Autorisez le Bluetooth, puis maintenez **SYNC** sur la manette.

### Linux (x64, arm64)

1. Téléchargez `JoyCon2Connect-Linux-x64.tar.gz` (ou `-arm64`) dans les
   [Releases](https://github.com/OlivierRecher/joyCon2-connect/releases), puis :
   ```sh
   tar xzf JoyCon2Connect-Linux-x64.tar.gz && ./joycon2-connect/install.sh
   ```
   Le script copie `joycon2-connect` dans `~/.local/bin`, installe un service systemd utilisateur
   (lancé à chaque ouverture de session) et, si `/dev/uinput` n'est pas accessible, une règle udev
   (il demande alors `sudo`). Binaire autonome : rien à installer côté .NET.
2. Maintenez **SYNC** sur la manette.

Il faut BlueZ 5.50 ou plus récent (toute distribution depuis 2019). Pas d'icône : l'app est un
service, piloté par la commande `joycon2-connect` (voir [Utilisation](#utilisation)).
`joycon2-connect doctor` vérifie Bluetooth, `uinput` et DSU, et donne la correction de chaque
problème. Désinstallation : `./joycon2-connect/install.sh --uninstall`.

**Veille sous Linux** : avant la mise en veille, l'app déconnecte proprement les manettes (elles
s'endorment aussitôt) ; au réveil elle relance la recherche Bluetooth, et un appui sur un bouton
reconnecte la manette au même joueur, sur la même manette virtuelle, pendant 2 minutes. Aucune
déconnexion/reconnexion manuelle.

**Important — manette virtuelle sur Mac.** Créer une manette système exige le droit Apple
`com.apple.developer.hid.virtual.device`, réservé aux apps signées par un compte Apple Developer
**payant**. Une version signée ainsi fonctionne avec tous les jeux. Une version non signée
(compilée soi-même avec un compte gratuit) garde tout le reste — émulateurs via DSU, mode souris —
et l'indique clairement. Détails : [docs/REVERSE-ENGINEERING.md](docs/REVERSE-ENGINEERING.md#2-créer-une-manette-virtuelle-exige-un-compte-apple-developer-payant).

## Utilisation

| Je veux… | Je fais… |
|---|---|
| Connecter une nouvelle manette | Maintenir **SYNC** (petit bouton sur la tranche) jusqu'au défilement des voyants |
| La reconnecter plus tard | Appuyer sur n'importe quel bouton |
| Deux Joy-Con séparés | Bouton **Séparer** sur la carte du joueur (chacun devient une manette horizontale) |
| Savoir quelle manette est laquelle | **Identifier** : elle vibre et ses voyants clignotent |
| Le gyroscope dans Dolphin/Cemu/Ryujinx | Ajouter le serveur DSU `127.0.0.1`, port `26760` dans l'émulateur |
| Utiliser un Joy-Con 2 comme souris | **Souris** sur la ligne du Joy-Con, puis le poser sur sa tranche |

Sous Linux, les mêmes actions passent par la commande `joycon2-connect` :

| Je veux… | Je tape… |
|---|---|
| Voir les manettes, la batterie, le débit | `joycon2-connect status` |
| Identifier le joueur 1 | `joycon2-connect identify 1` |
| Séparer la paire du joueur 1 / réassocier | `joycon2-connect split 1` / `joycon2-connect merge 1 2` |
| Mode souris du Joy-Con gauche du joueur 1 | `joycon2-connect mouse 1g` |
| Déconnecter une manette | `joycon2-connect disconnect 2` (ou `1d`, ou `all`) |
| Changer un réglage | `joycon2-connect settings`, puis par ex. `joycon2-connect set nintendo-layout oui` |
| Lire le journal | `joycon2-connect log` ou `journalctl --user -u joycon2-connect` |

La disposition est **positionnelle** par défaut (le bouton du bas, B, envoie A — comme Steam).
L'option « Disposition Nintendo » fait envoyer A au bouton A.

### Bon à savoir

- **N'appairez pas** la manette dans les réglages Bluetooth du système : elle refuse l'appairage
  standard et le système la bloquerait.
- « Mémoriser les manettes » (activé par défaut) enregistre votre ordinateur dans la manette pour
  la reconnexion en un bouton. La manette oublie alors la console : refaites SYNC sur la Switch 2
  (ou remettez les Joy-Con sur ses rails) pour l'y réassocier.
- Steam : si un jeu voit deux manettes, désactivez la « prise en charge des manettes Xbox » de
  Steam Input pour ce jeu, ou désactivez la manette virtuelle de l'app.

## Dépannage

| Symptôme | Piste |
|---|---|
| La manette n'apparaît pas | Maintenez SYNC plus longtemps ; retirez-la des réglages Bluetooth du système si elle y figure ; rapprochez-la |
| Se reconnecte mal après un passage sur la console | Normal : la console a repris la manette. Refaites SYNC |
| Mac : les jeux ne voient rien | Version non signée → voir l'encadré « manette virtuelle sur Mac » ; DSU reste disponible |
| Windows : « ViGEmBus manquant » | Installez ViGEmBus puis cliquez sur **Réessayer** |
| Latence sous Windows 10 | Limite du système (60 ms) ; passez à Windows 11 |
| Débit sur Mac (~33/s) | macOS impose ici un intervalle Bluetooth de 30 ms ; l'app ne peut pas le réduire (voir docs/REVERSE-ENGINEERING.md) |
| Stick décentré | Ne touchez pas le stick à la connexion ; sans calibration d'usine lisible, le centre est appris pendant la première demi-seconde immobile |
| Linux : « manette virtuelle indisponible » | `joycon2-connect doctor` : il manque l'accès à `/dev/uinput` (règle udev, ou module `uinput` non chargé) |
| Linux : la manette n'apparaît pas | `joycon2-connect doctor` (une manette appairée dans les réglages Bluetooth doit en être retirée) ; `JOYCON2_CONNECT_DEBUG=1 joycon2-connect run` journalise chaque annonce Bluetooth reçue |
| Linux : manette Switch 1 (Joy-Con, Pro Controller) | Gérée par le pilote du noyau `hid-nintendo`, pas par cette app |

Le **Journal** (réglages) détaille chaque étape de connexion ; sur Mac il est aussi écrit dans
`~/Library/Logs/JoyCon2Connect.log`, sous Linux dans le journal systemd
(`journalctl --user -u joycon2-connect`).

## Compiler

```sh
# Vecteurs de test partagés (référence Python)
python3 tools/gen_test_vectors.py

# macOS — tests + app (Xcode 16+, xcodegen)
cd macos && swift test && ./scripts/build-app.sh
TEAM_ID=ABCDE12345 ./scripts/build-app.sh   # équipe payante : active la manette virtuelle

# Windows — tests + exe (compile aussi depuis macOS/Linux)
cd windows && dotnet test tests/JoyCon2.Core.Tests
dotnet publish src/JoyCon2Connect -c Release -r win-x64 --self-contained -p:PublishSingleFile=true

# Linux — tests (noyau C# + Linux) + archive autonome (linux-x64 ou linux-arm64)
cd linux && dotnet test JoyCon2Connect.Linux.slnx && ./scripts/package.sh linux-x64
```

La CI (GitHub Actions) vérifie les vecteurs, lance les suites de tests, construit l'app Mac, l'exe
Windows et les archives Linux, et publie une release pour chaque tag `v*`.

## Documentation

- [docs/PROTOCOL.md](docs/PROTOCOL.md) — protocole BLE des manettes Switch 2, tel qu'implémenté.
- [docs/REVERSE-ENGINEERING.md](docs/REVERSE-ENGINEERING.md) — ce qui a été établi par analyse de
  binaires et de captures (pilotes GameController de macOS, droits Apple, trafic réel).
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — organisation du code et chemin de latence.
- [linux/README.md](linux/README.md) — détails de l'app Linux (BlueZ, uinput, veille, limites).

## Remerciements

Recherche protocolaire : [ndeadly/switch2_controller_research](https://github.com/ndeadly/switch2_controller_research)
(documentation et captures), [libsdl-org/SDL](https://github.com/libsdl-org/SDL) (vibrations HD),
[Peterksharma/switch2mac](https://github.com/Peterksharma/switch2mac) (keep-alive macOS, appairage),
[JoeGeC/joycon2android](https://github.com/JoeGeC/joycon2android) (mouvement DSU vérifié, batterie),
[TheFrano/joycon2cpp](https://github.com/TheFrano/joycon2cpp) (Windows),
[atar-axis/xpadneo](https://github.com/atar-axis/xpadneo) (descripteur HID Xbox BLE),
[ViGEm](https://github.com/nefarius/ViGEmBus). Méthode de rétro-ingénierie : [REA](https://github.com/morluto/rea).

## Licence

[MIT](LICENSE) © 2026 Olivier Recher.
