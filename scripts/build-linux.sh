#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ARCH="$(uname -m)"
RID="linux-x64"
TRIPLET="x64-linux"
VOICE_KEY="linux"
SKIP_VOICE=0
SKIP_TESTS=0
ALLOW_MISSING_NATIVE=0
CONFIGURATION="Release"

for arg in "$@"; do
  case "$arg" in
    --arm64)
      RID="linux-arm64"
      TRIPLET="arm64-linux"
      VOICE_KEY="linuxArm64"
      ;;
    --debug)
      CONFIGURATION="Debug"
      ;;
    --skip-voice)
      SKIP_VOICE=1
      ;;
    --skip-tests)
      SKIP_TESTS=1
      ;;
    --managed-only)
      ALLOW_MISSING_NATIVE=1
      ;;
    *)
      echo "Unknown option: $arg" >&2
      echo "Usage: $0 [--arm64] [--debug] [--skip-voice] [--skip-tests] [--managed-only]" >&2
      exit 1
      ;;
  esac
done

if [[ "$ARCH" == "aarch64" || "$ARCH" == "arm64" ]] && [[ "$RID" == "linux-x64" ]] && [[ "$*" != *"--x64"* ]]; then
  RID="linux-arm64"
  TRIPLET="arm64-linux"
  VOICE_KEY="linuxArm64"
fi

echo "==> Building WatchTorrent for $RID ($CONFIGURATION)"
dotnet --version

if [[ "$ALLOW_MISSING_NATIVE" -eq 0 ]]; then
  VCPKG_DIR="$ROOT/.tools/vcpkg"
  VCPKG_REV="0df93a05b9de080129e653ec4776d7e14a1b2e4f"
  export VCPKG_DEFAULT_BINARY_CACHE="${VCPKG_DEFAULT_BINARY_CACHE:-$ROOT/.tools/vcpkg-cache}"
  mkdir -p "$VCPKG_DEFAULT_BINARY_CACHE"

  if [[ ! -d "$VCPKG_DIR/.git" ]]; then
    git init "$VCPKG_DIR"
    git -C "$VCPKG_DIR" remote add origin https://github.com/microsoft/vcpkg.git
    git -C "$VCPKG_DIR" fetch --depth 1 origin "$VCPKG_REV"
    git -C "$VCPKG_DIR" checkout --detach FETCH_HEAD
  fi

  ACTUAL_REV="$(git -C "$VCPKG_DIR" rev-parse HEAD)"
  if [[ "$ACTUAL_REV" != "$VCPKG_REV" ]]; then
    echo "vcpkg revision mismatch: expected $VCPKG_REV, found $ACTUAL_REV" >&2
    exit 1
  fi

  if [[ ! -x "$VCPKG_DIR/vcpkg" ]]; then
    "$VCPKG_DIR/bootstrap-vcpkg.sh" -disableMetrics
  fi

  NATIVE_BUILD="$ROOT/artifacts/native-build/$RID"
  VCPKG_INSTALLED="$ROOT/.tools/vcpkg-installed/$RID"
  NATIVE_OUT="$ROOT/native/artifacts/$RID"

  CMAKE_GEN=()
  if command -v ninja >/dev/null 2>&1; then
    CMAKE_GEN=(-G Ninja)
  fi

  cmake --fresh -S "$ROOT/native" -B "$NATIVE_BUILD" "${CMAKE_GEN[@]}" \
    "-DCMAKE_TOOLCHAIN_FILE=$VCPKG_DIR/scripts/buildsystems/vcpkg.cmake" \
    "-DVCPKG_TARGET_TRIPLET=$TRIPLET" \
    "-DVCPKG_INSTALLED_DIR=$VCPKG_INSTALLED" \
    -DCMAKE_BUILD_TYPE=Release \
    "-DVCPKG_OVERLAY_TRIPLETS=$ROOT/native/triplets" \
    "-DCMAKE_INSTALL_PREFIX=$NATIVE_OUT" \
    -DVCPKG_MANIFEST_INSTALL=ON

  cmake --build "$NATIVE_BUILD" --parallel "$(nproc)"
  cmake --install "$NATIVE_BUILD" --strip
  ctest --test-dir "$NATIVE_BUILD" --output-on-failure

  mkdir -p "$NATIVE_OUT/licenses"
  for dir in "$VCPKG_INSTALLED/$TRIPLET/share"/*; do
    if [[ -f "$dir/copyright" ]]; then
      cp "$dir/copyright" "$NATIVE_OUT/licenses/$(basename "$dir").txt"
    fi
  done
  echo "==> Native libtorrent ready: $NATIVE_OUT/libwatchtorrent_libtorrent.so"

  if [[ "$SKIP_VOICE" -eq 0 ]]; then
    VOICE_CACHE="$ROOT/.tools/voice-downloads"
    VOICE_ARTIFACTS="$ROOT/native/artifacts/voice"
    VOICE_OUT="$VOICE_ARTIFACTS/$RID"
    mkdir -p "$VOICE_CACHE" "$VOICE_ARTIFACTS/licenses" "$VOICE_OUT"
    cp "$ROOT/native/voice/LICENSE.ntgcalls.txt" "$ROOT/native/voice/THIRD_PARTY_NOTICES.md" "$VOICE_ARTIFACTS/licenses/"

    VOICE_INFO="$(python3 -c "import json; d=json.load(open('$ROOT/native/voice/upstream.json'))['$VOICE_KEY']; print(d['url']); print(d['sha256'])")"
    VOICE_URL="$(echo "$VOICE_INFO" | sed -n '1p')"
    VOICE_SHA="$(echo "$VOICE_INFO" | sed -n '2p')"
    VOICE_ZIP="$VOICE_CACHE/ntgcalls-3.0.7-$RID.zip"

    if [[ ! -f "$VOICE_ZIP" ]] || [[ "$(sha256sum "$VOICE_ZIP" | awk '{print $1}')" != "$VOICE_SHA" ]]; then
      curl --fail --location --silent --show-error --retry 3 --max-time 300 --output "$VOICE_ZIP" "$VOICE_URL"
    fi
    if [[ "$(sha256sum "$VOICE_ZIP" | awk '{print $1}')" != "$VOICE_SHA" ]]; then
      echo "Voice dependency SHA256 mismatch!" >&2
      exit 1
    fi

    VOICE_PKG="$VOICE_CACHE/$RID-3.0.7"
    VOICE_BUILD="$VOICE_CACHE/$RID-build"
    rm -rf "$VOICE_PKG"
    unzip -q "$VOICE_ZIP" -d "$VOICE_PKG"

    cmake -S "$ROOT/native/voice" -B "$VOICE_BUILD" -DCMAKE_BUILD_TYPE=Release "-DVOICE_NATIVE_PACKAGE=$VOICE_PKG"
    cmake --build "$VOICE_BUILD" --parallel "$(nproc)"
    cp "$VOICE_BUILD"/*.so* "$VOICE_OUT/"
    echo "==> VoiceConnection native ready: $VOICE_OUT"
  fi
fi

if [[ "$SKIP_TESTS" -eq 0 ]]; then
  echo "==> Running EngineTests"
  dotnet build "$ROOT/WatchTorrent.EngineTests/WatchTorrent.EngineTests.csproj" -c "$CONFIGURATION" --nologo -warnaserror
  dotnet run --project "$ROOT/WatchTorrent.EngineTests/WatchTorrent.EngineTests.csproj" -c "$CONFIGURATION" --no-build --no-restore
fi

OUT_DIR="$ROOT/artifacts/$RID"
rm -rf "$OUT_DIR"
mkdir -p "$OUT_DIR"

PUBLISH_PROPS=()
if [[ "$ALLOW_MISSING_NATIVE" -eq 1 || "$SKIP_VOICE" -eq 1 ]]; then
  PUBLISH_PROPS+=(-p:AllowMissingNative=true)
fi

echo "==> Publishing WatchTorrent.Desktop for $RID"
dotnet publish "$ROOT/WatchTorrent.Desktop/WatchTorrent.Desktop.csproj" \
  -c "$CONFIGURATION" \
  -r "$RID" \
  --self-contained true \
  -p:WatchTorrentTarget=net10.0 \
  --nologo \
  -o "$OUT_DIR" \
  "${PUBLISH_PROPS[@]}"

cp "$ROOT/README.md" "$OUT_DIR/"
cp "$ROOT/WatchTorrent/Resources/AppIcon/appicon.png" "$OUT_DIR/watchtorrent.png"

cat > "$OUT_DIR/run.sh" <<'EOF'
#!/usr/bin/env bash
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
export LD_LIBRARY_PATH="$HERE${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
exec "$HERE/WatchTorrent" "$@"
EOF
chmod +x "$OUT_DIR/run.sh" "$OUT_DIR/WatchTorrent"

VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/WatchTorrent.Desktop/WatchTorrent.Desktop.csproj" | head -n1)"
[[ -n "$VERSION" ]] || { echo "Could not read <Version> from WatchTorrent.Desktop.csproj" >&2; exit 1; }
# install.sh refuses packages whose VERSION names another architecture.
echo "$VERSION $RID" > "$OUT_DIR/VERSION"

echo "==> Packaging installer zip"
PKG_NAME="watchtorrent-$VERSION-$RID"
PKG_PARENT="$ROOT/artifacts/package-$RID"
PKG_ROOT="$PKG_PARENT/$PKG_NAME"
PKG_ZIP="$ROOT/artifacts/$PKG_NAME.zip"
rm -rf "$PKG_PARENT" "$PKG_ZIP"
mkdir -p "$PKG_ROOT/app"
cp -a "$OUT_DIR/." "$PKG_ROOT/app/"
install -m 755 "$ROOT/scripts/linux/install.sh" "$PKG_ROOT/install.sh"
cat > "$PKG_ROOT/README.txt" <<EOF
WatchTorrent $VERSION for Linux ($RID)

Install or update (for your user, no root needed):
    bash install.sh

Install for every user:              sudo bash install.sh --system
Update to the newest release later:  ~/.local/opt/watchtorrent/install.sh --update
Uninstall (settings are kept):       ~/.local/opt/watchtorrent/install.sh --uninstall

Requires VLC (libvlc). WebKitGTK 4.1 is optional, for Cloudflare-protected sites.
On Arch/CachyOS: sudo pacman -S --needed vlc webkit2gtk-4.1
EOF
if command -v zip >/dev/null 2>&1; then
  (cd "$PKG_PARENT" && zip -qry "$PKG_ZIP" "$PKG_NAME")
elif command -v bsdtar >/dev/null 2>&1; then
  (cd "$PKG_PARENT" && bsdtar -a -cf "$PKG_ZIP" "$PKG_NAME")
else
  echo "zip or bsdtar is required to package $PKG_ZIP" >&2
  exit 1
fi
rm -rf "$PKG_PARENT"

echo "==> Linux build ready in: $OUT_DIR"
echo "    Run without installing: $OUT_DIR/run.sh"
echo "    Installer package:      $PKG_ZIP"
