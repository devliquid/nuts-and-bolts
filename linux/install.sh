#!/bin/sh
# Installs Nuts & Bolts to /opt/nutsandbolts with a menu entry and the 'nutsandbolts' command.
# Usage: sudo ./install.sh        Remove: sudo ./install.sh --uninstall
set -e
DEST=/opt/nutsandbolts
if [ "$(id -u)" -ne 0 ]; then
    echo "Please run with sudo: sudo ./install.sh" >&2
    exit 1
fi
if [ "$1" = "--uninstall" ]; then
    rm -rf "$DEST" /usr/local/bin/nutsandbolts /usr/share/applications/nutsandbolts.desktop
    echo "Nuts & Bolts removed."
    exit 0
fi
HERE="$(cd "$(dirname "$0")" && pwd)"
mkdir -p "$DEST"
cp -r "$HERE/nutsandbolts" "$DEST/"
install -m 755 "$HERE/nutsandbolts.sh" "$DEST/nutsandbolts.sh"
ln -sf "$DEST/nutsandbolts.sh" /usr/local/bin/nutsandbolts
sed "s#@DEST@#$DEST#g" "$HERE/nutsandbolts.desktop" > /usr/share/applications/nutsandbolts.desktop
echo "Installed. Launch 'Nuts & Bolts' from your app menu, or run: nutsandbolts"
echo
echo "Recommended tools (if not already installed):"
echo "  Debian/Ubuntu: sudo apt install python3-tk smartmontools nvme-cli hdparm dmidecode"
echo "  Fedora:        sudo dnf install python3-tkinter smartmontools nvme-cli hdparm dmidecode"
echo "  Arch:          sudo pacman -S tk smartmontools nvme-cli hdparm dmidecode"
