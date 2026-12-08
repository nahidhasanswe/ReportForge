#!/usr/bin/env bash
# Rebuilds the vendored Monaco editor used by the preview studio.
# To upgrade: change VERSION and INTEGRITY (from https://registry.npmjs.org/monaco-editor/<version>), run, and test.
set -euo pipefail

VERSION="0.58.0"
INTEGRITY="sha512-Lj5hlfT4zdM5GSG9VxTHslWnwibGBvO6d9Mq/+9zmb1CkTZnib4+uAZUKl1zg+tMHRgY2OGax6hHKZNBtldR1g=="

root="$(cd "$(dirname "$0")/.." && pwd)"
target="$root/src/ReportForge/Preview/Studio/monaco"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

curl -sSfo "$work/monaco.tgz" "https://registry.npmjs.org/monaco-editor/-/monaco-editor-$VERSION.tgz"
actual="sha512-$(openssl dgst -sha512 -binary "$work/monaco.tgz" | base64 | tr -d '\n')"
[ "$actual" = "$INTEGRITY" ] || { echo "Checksum mismatch for monaco-editor $VERSION" >&2; exit 1; }

mkdir "$work/x" && tar -xzf "$work/monaco.tgz" -C "$work/x"
package="$work/x/package"

rm -rf "$target" && mkdir -p "$target"
cp "$package/LICENSE" "$package/ThirdPartyNotices.txt" "$target/"
echo "$VERSION" > "$target/VERSION"

# Left out: translations and the TypeScript language service (several MB), which report templates do not need.
# The small ts.worker/tsMode stubs outside assets/ stay: editor.main loads them at startup.
(cd "$package/min" && find vs -type f ! -path 'vs/nls/lang/*' ! -path 'vs/assets/ts.worker*' | LC_ALL=C sort) |
while read -r file; do
  mkdir -p "$target/$(dirname "$file")"
  gzip -9 -n -c "$package/min/$file" > "$target/$file.gz"
done

echo "Vendored monaco-editor $VERSION: $(find "$target" -name '*.gz' | wc -l | tr -d ' ') files, $(du -sh "$target" | cut -f1)"
