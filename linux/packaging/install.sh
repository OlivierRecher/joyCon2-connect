#!/bin/sh
# JoyCon2 Connect — installation pour l'utilisateur courant.
#   ./install.sh               installe (ou met à jour) et démarre le service
#   ./install.sh --uninstall   désinstalle (les réglages restent dans ~/.config/joycon2-connect)
set -eu

HERE=$(cd "$(dirname "$0")" && pwd)
BIN_DIR="$HOME/.local/bin"
UNIT_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user"
RULE=/etc/udev/rules.d/60-joycon2-connect.rules
MODULES=/etc/modules-load.d/joycon2-connect.conf

have_systemd() { command -v systemctl >/dev/null 2>&1 && systemctl --user show-environment >/dev/null 2>&1; }

if [ "${1:-}" = "--uninstall" ]; then
    if have_systemd; then
        systemctl --user disable --now joycon2-connect.service 2>/dev/null || true
    fi
    rm -f "$UNIT_DIR/joycon2-connect.service" "$BIN_DIR/joycon2-connect"
    if have_systemd; then systemctl --user daemon-reload; fi
    if [ -f "$RULE" ] || [ -f "$MODULES" ]; then
        echo "Suppression de la règle udev (sudo)…"
        sudo rm -f "$RULE" "$MODULES"
        sudo udevadm control --reload || true
    fi
    echo "JoyCon2 Connect est désinstallé (réglages conservés dans ~/.config/joycon2-connect)."
    exit 0
fi

echo "Installation de joycon2-connect dans $BIN_DIR"
mkdir -p "$BIN_DIR"
install -m 755 "$HERE/joycon2-connect" "$BIN_DIR/joycon2-connect"

# La manette virtuelle passe par /dev/uinput : il faut y avoir accès sans être root.
if [ ! -w /dev/uinput ]; then
    echo "Accès à /dev/uinput nécessaire pour la manette virtuelle : installation d'une règle udev (sudo)…"
    sudo install -m 644 "$HERE/60-joycon2-connect.rules" "$RULE"
    echo uinput | sudo tee "$MODULES" >/dev/null
    sudo modprobe uinput || true
    sudo udevadm control --reload
    sudo udevadm trigger --name-match=uinput 2>/dev/null || sudo udevadm trigger --subsystem-match=misc
    sleep 1
    if [ ! -w /dev/uinput ]; then
        echo "  /dev/uinput n'est pas encore accessible : déconnectez-vous puis reconnectez-vous."
    fi
fi

if have_systemd; then
    mkdir -p "$UNIT_DIR"
    install -m 644 "$HERE/joycon2-connect.service" "$UNIT_DIR/joycon2-connect.service"
    systemctl --user daemon-reload
    systemctl --user enable joycon2-connect.service >/dev/null
    systemctl --user restart joycon2-connect.service
    echo "Service démarré ; il se lancera à chaque ouverture de session."
else
    echo "systemd (utilisateur) introuvable : lancez « joycon2-connect run » au démarrage de votre session."
fi

case ":$PATH:" in
    *":$BIN_DIR:"*) ;;
    *) echo "Ajoutez $BIN_DIR à votre PATH pour utiliser la commande joycon2-connect." ;;
esac

echo
sleep 1   # le service vient de démarrer
"$BIN_DIR/joycon2-connect" doctor || true
echo
echo "Maintenez le bouton SYNC de la manette jusqu'au défilement des voyants."
echo "État des manettes : joycon2-connect status"
