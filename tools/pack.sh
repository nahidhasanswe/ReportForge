#!/usr/bin/env bash
# Builds every NuGet package, with its symbols, into artifacts/ (or the folder given as the first argument).
# Nothing is published.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
output="${1:-$root/artifacts}"

# Old versions left in artifacts/ could be published by mistake. A folder you name may be a shared feed, so nothing
# there is removed.
if [ $# -eq 0 ]; then
  rm -f "$output"/AspNet.Core.ReportForge*.nupkg "$output"/AspNet.Core.ReportForge*.snupkg
fi

for project in "$root"/src/*/*.csproj; do
  dotnet pack "$project" -c Release -o "$output" --nologo -v quiet
done

ls "$output"
