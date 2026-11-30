# JoyCon2 Connect pour Linux

Service en arrière-plan (systemd utilisateur) + commande `joycon2-connect`. Même protocole et
même noyau C# que l'app Windows (`windows/src/JoyCon2.Core`), avec les API Linux :

| Besoin | Linux |
|---|---|
| Bluetooth LE | BlueZ par D-Bus ([Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus)) |
| Rapports d'entrée | socket `GattCharacteristic1.AcquireNotify`, lu sur un fil dédié (repli : `StartNotify`) |
| Commandes, vibrations | socket `AcquireWrite`, écriture sans réponse (repli : `WriteValue` type `command`) |
| Manette virtuelle | `/dev/uinput`, Xbox 360 `045E:028E` (identité `xpad`), vibrations `FF_RUMBLE` |
| Souris | `/dev/uinput`, créée au premier usage du mode souris |
| Gyroscope | serveur DSU `127.0.0.1:26760` |
| Veille | `org.freedesktop.login1` : `PrepareForSleep` + verrou « delay » |
| Notifications | `org.freedesktop.Notifications` (session), facultatif |
| Contrôle | socket Unix `$XDG_RUNTIME_DIR/joycon2-connect-<uid>.sock` (utilisateur seul) |

## Robustesse (veille, coupures)

Le service ne suppose jamais que BlueZ garde son état :

- **Avant la veille** : déconnexion propre de chaque manette (elle s'endort aussitôt), puis le
  verrou `logind` est libéré. Les joueurs et leurs manettes virtuelles restent : un jeu ouvert ne
  perd pas sa manette.
- **Au réveil**, ou quand l'adaptateur est éteint/rallumé, retiré/rebranché, ou `bluetoothd`
  redémarré : la recherche est relancée (à 0,5 s, 2 s et 5 s, puis toutes les 5 s
  tant qu'elle ne tourne pas). Un appui sur un bouton reconnecte la manette au même joueur pendant
  2 minutes.
- **Lien fantôme** : une manette Switch 2 envoie des rapports en continu. 3 s sans rapport et le
  lien est fermé même si BlueZ le croit ouvert, pour que la manette puisse se reconnecter.
- **Bus système perdu** : le service s'arrête en erreur et systemd le relance (`Restart=on-failure`).

## Fichiers

| Fichier | Rôle |
|---|---|
| `src/JoyCon2Connect.Linux/Bluetooth/BlueZ.cs` | Client D-Bus BlueZ minimal (appels, propriétés, signaux) |
| `src/JoyCon2Connect.Linux/Bluetooth/BleScanner.cs` | Recherche LE permanente, annonces Nintendo, relances |
| `src/JoyCon2Connect.Linux/Bluetooth/ControllerLink.cs` | Connexion, poignée de main, commandes, vibrations, keep-alive |
| `src/JoyCon2Connect.Linux/Bluetooth/GattChannel.cs` | Sockets `AcquireNotify` / `AcquireWrite` et repli D-Bus |
| `src/JoyCon2Connect.Linux/Services/ControllerHub.cs` | Joueurs, paires, routage (même politique que Windows) |
| `src/JoyCon2Connect.Linux/Services/SleepMonitor.cs` | Mise en veille / réveil |
| `src/JoyCon2Connect.Linux/Output/` | Manette `uinput`, souris `uinput`, serveur DSU |
| `src/JoyCon2Connect.Linux/Native/` | `libc` et structures / `ioctl` `uinput` (tailles vérifiées par les tests) |
| `src/JoyCon2Connect.Linux/Control/` | Commande, socket de contrôle, `doctor`, texte de `status` |
| `packaging/` | `install.sh`, service systemd utilisateur, règle udev `uinput` |
| `scripts/package.sh` | Archive autonome `JoyCon2Connect-Linux-<arch>.tar.gz` |

## Compiler et tester

```sh
cd linux
dotnet test JoyCon2Connect.Linux.slnx        # noyau + Linux ; le test uinput s'exécute si /dev/uinput est accessible
./scripts/package.sh linux-x64               # ou linux-arm64
dotnet run --project src/JoyCon2Connect.Linux -- run   # service au premier plan
```

`JOYCON2_CONNECT_DEBUG=1` journalise chaque annonce Bluetooth reçue (fabricant, données, et pour
Nintendo le modèle et l'hôte mémorisé) : la première chose à regarder quand une manette n'est pas vue.

## Ce qui est vérifié, ce qui ne l'est pas encore

Vérifié sur Fedora 44 (noyau 7.3, BlueZ 5.88, KDE Plasma Wayland), x86-64 :

- recherche BlueZ, lecture des données fabricant et annonces répétées sur des appareils réels ;
- manette virtuelle vue par SDL 3 comme « Xbox 360 Controller » (correspondance de sa base), boutons,
  sticks, gâchettes, croix et vibrations aller-retour (`SDL_RumbleGamepad` → effet `FF_RUMBLE`) ;
- commande, socket de contrôle, instance unique, `doctor`, binaire publié (trimmed, autonome).

**Pas encore vérifié avec une manette Switch 2 réelle** : connexion GATT, poignée de main, débit
obtenu, réveil par un bouton après la veille. Les chemins suivent l'app Windows ligne à ligne,
mais il faut un essai sur matériel ; le journal (`joycon2-connect log`) donne tout ce qu'il faut
pour un rapport.

Les manettes Switch 1 (Joy-Con, Pro Controller) ne sont pas concernées : le pilote du noyau
`hid-nintendo` les gère déjà, en Bluetooth classique.
