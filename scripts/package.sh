#!/usr/bin/env bash
# Builds the release zip for Unity Mod Manager and Nexus Mods: dist/DVPerformance-<version>.zip, one 0DVPerformance
# folder with exactly the files the mod needs. Fails on any compiler warning and on a dirty tree. Also writes
# <zip>.json with the commit, size and SHA-256. Never installs or publishes anything.
set -euo pipefail
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
source="$repo/src/Performance"
version="$(python3 -I -c 'import json, sys; print(json.load(open(sys.argv[1]))["Version"])' "$source/Info.json")"
zipfile="$repo/dist/DVPerformance-$version.zip"

[[ -z "$(git -C "$repo" status --porcelain)" ]] || { echo "Commit first: the tree has changes" >&2; exit 1; }
grep -q "<Version>$version</Version>" "$source/DVPerformance.csproj" || { echo "Info.json and the project disagree on the version" >&2; exit 1; }
grep -q "^## $version" "$repo/CHANGELOG.md" || { echo "No $version in CHANGELOG.md" >&2; exit 1; }

# Every part has to know the game installed here.
dotnet build "$repo/tools/known" -c Release -nologo -v quiet >/dev/null
mono "$repo/tools/known/bin/Release/net48/known.exe" "${DV_INSTALL_DIR:-$HOME/.local/share/Steam/steamapps/common/Derail Valley}/DerailValley_Data/Managed"

log="$(dotnet build "$source/DVPerformance.csproj" -p:DvInstallDir="${DV_INSTALL_DIR:-$HOME/.local/share/Steam/steamapps/common/Derail Valley}" -c Release --no-incremental -nologo 2>&1)" || { grep error <<<"$log" | sort -u >&2; exit 1; }
if grep -q "warning CS" <<<"$log"; then grep "warning CS" <<<"$log" | sort -u >&2; exit 1; fi

stage="$repo/dist/stage"
rm -rf "${stage:?}" "${zipfile:?}" "${zipfile:?}.json"
mkdir -p "$stage/0DVPerformance"
cp "$(find "$source/bin/Release" -name DVPerformance.dll | head -1)" "$source/Info.json" "$repo/LICENSE" "$repo/CHANGELOG.md" "$stage/0DVPerformance/"
cp "$repo/docs/player-readme.md" "$stage/0DVPerformance/README.md"
(cd "$stage" && TZ=UTC zip -q -r -X "$zipfile" 0DVPerformance)
rm -rf "${stage:?}"
python3 -I - "$zipfile" "$(git -C "$repo" rev-parse HEAD)" "$version" <<'PY'
import hashlib, json, sys
from pathlib import Path
z = Path(sys.argv[1])
info = {"file": z.name, "version": sys.argv[3], "commit": sys.argv[2], "size": z.stat().st_size, "sha256": hashlib.sha256(z.read_bytes()).hexdigest()}
Path(str(z) + ".json").write_text(json.dumps(info, indent=2) + "\n")
print(json.dumps(info, indent=2))
PY
