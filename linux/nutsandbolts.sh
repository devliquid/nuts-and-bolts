#!/bin/sh
# Nuts & Bolts launcher: starts the GUI as root (needed for raw hardware access),
# passing the current graphical session through so the window can open.
HERE="$(cd "$(dirname "$(readlink -f "$0")")" && pwd)"
PY="$(command -v python3)"
if [ -z "$PY" ]; then
    echo "Nuts & Bolts needs Python 3. Install it with your package manager (e.g. sudo apt install python3 python3-tk)." >&2
    exit 1
fi
if ! "$PY" -c "import tkinter" 2>/dev/null; then
    echo "Nuts & Bolts needs Tkinter. Install it with: sudo apt install python3-tk  (Fedora: python3-tkinter, Arch: tk)" >&2
    exit 1
fi
case "$1" in
    --selftest|--gui-smoke|--help|-h) export PYTHONPATH="$HERE"; exec "$PY" -m nutsandbolts "$@" ;;
esac
if [ "$(id -u)" -eq 0 ]; then
    export PYTHONPATH="$HERE"
    exec "$PY" -m nutsandbolts "$@"
fi
# Allow root to draw on this user's X/XWayland display for this session only.
command -v xhost >/dev/null 2>&1 && xhost +SI:localuser:root >/dev/null 2>&1
ENVV="DISPLAY=$DISPLAY XAUTHORITY=${XAUTHORITY:-$HOME/.Xauthority} WAYLAND_DISPLAY=$WAYLAND_DISPLAY XDG_RUNTIME_DIR=$XDG_RUNTIME_DIR PYTHONPATH=$HERE"
if command -v pkexec >/dev/null 2>&1; then
    exec pkexec env $ENVV "$PY" -m nutsandbolts "$@"
fi
exec sudo env $ENVV "$PY" -m nutsandbolts "$@"
