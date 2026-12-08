#!/usr/bin/env bash
# WatchTorrent installer for Linux (x64 and arm64).
#
#   bash install.sh                  install, or update in place, for the current user (no root)
#   sudo bash install.sh --system    install, or update, for every user under /opt
#   bash install.sh --update         download and install the newest GitHub release
#   bash install.sh --uninstall      remove the app; settings and downloads are kept
#
# Running a newer package's install.sh over an existing install is an update: the app folder is
# replaced as a whole, and settings (~/.config/WatchTorrent) and data (~/.local/share/WatchTorrent)
# are never touched. The installed copy of this script lives in the app folder, so
# "~/.local/opt/watchtorrent/install.sh --update" and "--uninstall" keep working after the zip is gone.
set -euo pipefail

REPO="salimovone/watchtorrent"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
MODE=install
SCOPE=user
ASSUME_YES=0

usage() { sed -n '2,13p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; }

for arg in "$@"; do
  case "$arg" in
    --system) SCOPE=system ;;
    --user) SCOPE=user ;;
    --update) MODE=update ;;
    --uninstall) MODE=uninstall ;;
    -y|--yes) ASSUME_YES=1 ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown option: $arg" >&2; usage >&2; exit 2 ;;
  esac
done

say() { printf '\033[1;34m==>\033[0m %s\n' "$*"; }
warn() { printf '\033[1;33mwarning:\033[0m %s\n' "$*" >&2; }
die() { printf '\033[1;31merror:\033[0m %s\n' "$*" >&2; exit 1; }
confirm() {
  [[ "$ASSUME_YES" -eq 1 ]] && return 0
  [[ -t 0 ]] || return 1
  local reply
  read -r -p "$1 [Y/n] " reply
  [[ -z "$reply" || "$reply" =~ ^[Yy] ]]
}

case "$(uname -m)" in
  x86_64|amd64) ARCH=x64 ;;
  aarch64|arm64) ARCH=arm64 ;;
  *) die "Unsupported CPU architecture: $(uname -m). WatchTorrent ships for x86_64 and aarch64." ;;
esac

if [[ "$SCOPE" == system ]]; then
  [[ "$EUID" -eq 0 ]] || die "--system needs root: run  sudo bash $0 --system"
  APP_DIR=/opt/watchtorrent
  BIN_DIR=/usr/local/bin
  SHARE_DIR=/usr/share
else
  [[ "$EUID" -ne 0 ]] || die "Run without sudo for a per-user install, or add --system to install for every user."
  APP_DIR="$HOME/.local/opt/watchtorrent"
  BIN_DIR="$HOME/.local/bin"
  SHARE_DIR="${XDG_DATA_HOME:-$HOME/.local/share}"
fi
LAUNCHER="$BIN_DIR/watchtorrent"
DESKTOP_FILE="$SHARE_DIR/applications/watchtorrent.desktop"

refresh_desktop_caches() {
  command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database -q "$SHARE_DIR/applications" 2>/dev/null || true
  # KDE Plasma reads its own menu cache; refresh it so the entry shows up without logging out.
  if [[ "$SCOPE" == user ]]; then
    for tool in kbuildsycoca6 kbuildsycoca5; do
      if command -v "$tool" >/dev/null 2>&1; then "$tool" >/dev/null 2>&1 || true; break; fi
    done
  fi
}

app_running() { pgrep -f -- "$APP_DIR/WatchTorrent" >/dev/null 2>&1; }

installed_version() { [[ -f "$APP_DIR/VERSION" ]] && awk '{print $1}' "$APP_DIR/VERSION" || true; }

# ---------------------------------------------------------------------------------------------
uninstall() {
  if app_running; then die "WatchTorrent is running. Close it and run the uninstaller again."; fi
  [[ -e "$APP_DIR" || -e "$LAUNCHER" || -e "$DESKTOP_FILE" ]] || { say "WatchTorrent is not installed ($SCOPE)."; return; }
  rm -rf -- "$APP_DIR"
  rm -f -- "$LAUNCHER" "$DESKTOP_FILE"
  refresh_desktop_caches
  say "WatchTorrent removed."
  echo "    Settings, the library and downloads were kept. To delete them too:"
  echo "    rm -rf ~/.config/WatchTorrent ~/.local/share/WatchTorrent ~/.cache/WatchTorrent"
}

# ---------------------------------------------------------------------------------------------
distro_hint() {
  # Prints the package-manager command that installs the given logical dependency.
  local dep="$1" id="" like=""
  if [[ -r /etc/os-release ]]; then
    id="$(. /etc/os-release; echo "${ID:-}")"
    like="$(. /etc/os-release; echo "${ID_LIKE:-}")"
  fi
  local family="$id $like"
  case "$family" in
    *arch*|*cachyos*|*manjaro*|*endeavouros*)
      case "$dep" in vlc) echo "sudo pacman -S --needed vlc" ;; webkit) echo "sudo pacman -S --needed webkit2gtk-4.1" ;; esac ;;
    *debian*|*ubuntu*)
      case "$dep" in vlc) echo "sudo apt install vlc libvlc5" ;; webkit) echo "sudo apt install libwebkit2gtk-4.1-0" ;; esac ;;
    *fedora*|*rhel*|*centos*)
      case "$dep" in vlc) echo "sudo dnf install vlc  (from RPM Fusion)" ;; webkit) echo "sudo dnf install webkit2gtk4.1" ;; esac ;;
    *suse*)
      case "$dep" in vlc) echo "sudo zypper install vlc libvlc5" ;; webkit) echo "sudo zypper install libwebkit2gtk-4_1-0" ;; esac ;;
    *)
      case "$dep" in vlc) echo "install VLC (libvlc.so.5) with your package manager" ;; webkit) echo "install WebKitGTK 4.1 with your package manager" ;; esac ;;
  esac
}

has_library() {
  local name="$1"
  # No grep -q: with pipefail, an early grep exit makes ldconfig fail with SIGPIPE.
  if command -v ldconfig >/dev/null 2>&1 && ldconfig -p 2>/dev/null | grep -F -- "$name" >/dev/null; then return 0; fi
  local dir
  for dir in /usr/lib /usr/lib64 /usr/lib/x86_64-linux-gnu /usr/lib/aarch64-linux-gnu /usr/local/lib; do
    compgen -G "$dir/$name*" >/dev/null && return 0
  done
  return 1
}

check_dependencies() {
  local missing=0 cmd
  if ! has_library libvlc.so.5; then
    missing=1
    cmd="$(distro_hint vlc)"
    warn "VLC (libvlc) is not installed. Video playback needs it."
    if [[ "$cmd" == sudo\ * && "$cmd" != *"("* ]] && confirm "    Run '$cmd' now?"; then
      if [[ "$EUID" -eq 0 ]]; then ${cmd#sudo } || warn "Installing VLC failed."; else $cmd || warn "Installing VLC failed."; fi
      has_library libvlc.so.5 && missing=0
    else
      echo "    Install it with: $cmd"
    fi
  fi
  if ! has_library libwebkit2gtk-4.1.so.0 && ! has_library libwebkit2gtk-4.0.so.37; then
    warn "WebKitGTK is not installed. It is optional: it solves Cloudflare checks on some torrent sites."
    echo "    Install it with: $(distro_hint webkit)"
  fi
  if ! has_library libpulse.so.0 && ! has_library libasound.so.2; then
    warn "Neither PulseAudio/PipeWire (libpulse) nor ALSA was found: voice calls will have no sound."
  fi
  return "$missing"
}

# ---------------------------------------------------------------------------------------------
install_from() {
  local src="$1" version
  [[ -x "$src/WatchTorrent" || -f "$src/WatchTorrent" ]] || die "No WatchTorrent build found in $src."
  [[ -f "$src/VERSION" ]] || die "$src/VERSION is missing; this does not look like a WatchTorrent package."
  read -r version package_arch < "$src/VERSION" || true
  [[ "${package_arch:-}" == "linux-$ARCH" ]] || die "This package is for ${package_arch:-an unknown platform}, but this computer needs linux-$ARCH."

  local previous; previous="$(installed_version)"
  if app_running; then
    if confirm "WatchTorrent is running. Close it now to continue?"; then
      pkill -f -- "$APP_DIR/WatchTorrent" || true
      for _ in 1 2 3 4 5 6 7 8 9 10; do app_running || break; sleep 0.5; done
      app_running && die "WatchTorrent did not close. Quit it and run the installer again."
    else
      die "Close WatchTorrent and run the installer again."
    fi
  fi

  if [[ -n "$previous" ]]; then say "Updating WatchTorrent $previous -> $version ($SCOPE)"; else say "Installing WatchTorrent $version ($SCOPE)"; fi

  # Stage next to the target, then swap folders: a failed copy never leaves a half-updated app.
  mkdir -p -- "$(dirname "$APP_DIR")" "$BIN_DIR" "$(dirname "$DESKTOP_FILE")"
  local staging="$APP_DIR.new.$$"
  rm -rf -- "$staging"
  trap "rm -rf -- '$staging'" EXIT
  cp -a -- "$src/." "$staging/"
  cp -- "$HERE/install.sh" "$staging/install.sh"
  chmod 755 "$staging/WatchTorrent" "$staging/install.sh"
  [[ -f "$staging/run.sh" ]] && chmod 755 "$staging/run.sh"
  if [[ -d "$APP_DIR" ]]; then
    rm -rf -- "$APP_DIR.old"
    mv -- "$APP_DIR" "$APP_DIR.old"
  fi
  mv -- "$staging" "$APP_DIR"
  trap - EXIT
  rm -rf -- "$APP_DIR.old"

  cat > "$LAUNCHER" <<EOF
#!/usr/bin/env bash
# Generated by the WatchTorrent installer.
APP_DIR="$APP_DIR"
export LD_LIBRARY_PATH="\$APP_DIR\${LD_LIBRARY_PATH:+:\$LD_LIBRARY_PATH}"
exec "\$APP_DIR/WatchTorrent" "\$@"
EOF
  chmod 755 "$LAUNCHER"


  # Exec uses the absolute launcher path: ~/.local/bin is not always on PATH in a desktop session.
  cat > "$DESKTOP_FILE" <<EOF
[Desktop Entry]
Type=Application
Name=WatchTorrent
GenericName=Torrent Video Player
Comment=Stream torrents while they download
Exec="$LAUNCHER"
Icon=$APP_DIR/watchtorrent.png
Terminal=false
Categories=AudioVideo;Video;Player;Network;P2P;
Keywords=torrent;video;stream;movie;
StartupWMClass=WatchTorrent
EOF
  chmod 644 "$DESKTOP_FILE"
  refresh_desktop_caches

  check_dependencies || true

  say "WatchTorrent $version is installed."
  echo "    Start it from the application menu, or run: $LAUNCHER"
  if [[ "$SCOPE" == user && ":$PATH:" != *":$BIN_DIR:"* ]]; then
    echo "    ($BIN_DIR is not on your PATH, so type the full path above in a terminal.)"
  fi
  echo "    Update later with: $APP_DIR/install.sh --update$([[ "$SCOPE" == system ]] && echo " --system")"
}

# ---------------------------------------------------------------------------------------------
update_from_github() {
  command -v curl >/dev/null 2>&1 || die "curl is required for --update."
  local api="https://api.github.com/repos/$REPO/releases/latest" json latest url
  say "Checking $REPO for a newer release"
  json="$(curl -fsSL -H 'Accept: application/vnd.github+json' "$api")" || die "Could not reach GitHub releases."
  latest="$(printf '%s' "$json" | grep -m1 '"tag_name"' | sed -E 's/.*"tag_name": *"v?([^"]+)".*/\1/')"
  url="$(printf '%s' "$json" | grep -o "\"browser_download_url\": *\"[^\"]*linux-$ARCH\.zip\"" | head -n1 | sed -E 's/.*"(https[^"]+)"/\1/')"
  [[ -n "$latest" && -n "$url" ]] || die "The latest release has no linux-$ARCH.zip package."
  local current; current="$(installed_version)"
  if [[ -n "$current" && "$current" == "$latest" ]]; then
    say "WatchTorrent $current is already the newest version."
    return
  fi
  local work; work="$(mktemp -d)"
  trap "rm -rf -- '$work'" EXIT
  say "Downloading WatchTorrent $latest"
  curl -fL --progress-bar -o "$work/package.zip" "$url" || die "Download failed."
  mkdir -p "$work/package"
  if command -v unzip >/dev/null 2>&1; then
    unzip -q "$work/package.zip" -d "$work/package"
  elif command -v bsdtar >/dev/null 2>&1; then
    bsdtar -xf "$work/package.zip" -C "$work/package"
  else
    die "unzip (or bsdtar) is required for --update."
  fi
  local script; script="$(find "$work/package" -maxdepth 2 -name install.sh -print -quit)"
  [[ -n "$script" ]] || die "The downloaded package has no install.sh."
  local args=(--yes)
  [[ "$SCOPE" == system ]] && args+=(--system)
  bash "$script" "${args[@]}"
}

case "$MODE" in
  uninstall) uninstall ;;
  update) update_from_github ;;
  install) install_from "$HERE/app" ;;
esac
