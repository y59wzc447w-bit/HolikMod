#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
APP_HOME="${HOME}/.local/opt/holiklauncher"
BIN_HOME="${HOME}/.local/bin"
APPS_HOME="${HOME}/.local/share/applications"
ICON_HOME="${HOME}/.local/share/icons/hicolor/scalable/apps"

mkdir -p "$APP_HOME" "$BIN_HOME" "$APPS_HOME" "$ICON_HOME"
cp -a "$SCRIPT_DIR"/. "$APP_HOME"/
cp "$SCRIPT_DIR/holiklauncher.desktop" "$APPS_HOME/holiklauncher.desktop"
cp "$SCRIPT_DIR/holiklauncher.svg" "$ICON_HOME/holiklauncher.svg"

cat > "$BIN_HOME/holiklauncher" <<EOF
#!/usr/bin/env bash
exec "$APP_HOME/HolikLauncher" "\$@"
EOF
chmod +x "$BIN_HOME/holiklauncher" "$APP_HOME/HolikLauncher"

echo "HolikLauncher установлен в $APP_HOME"
echo "Запускай командой: $BIN_HOME/holiklauncher"
echo "Проверь, что $BIN_HOME находится в PATH."
