#!/usr/bin/env bash
# Builds every NuGet package, with its symbols, into artifacts/ (or the folder given as the first argument).
# Nothing is published.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
output="${1:-$root/artifacts}"

# Old versions left here could be published by mistake.
rm -f "$output"/*.nupkg "$output"/*.snupkg

for project in "$root"/src/*/*.csproj; do
  dotnet pack "$project" -c Release -o "$output" --nologo -v quiet
done

ls "$output"
