#!/bin/sh
set -eu
cd "$(dirname "$0")/.."
version=$(sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' Directory.Build.props)
out="artifacts/release/v$version"
rm -rf "$out"
mkdir -p "$out"
for project in src/EsSoftware.*/; do
  name=$(basename "$project")
  stage="$out/stage/$name"
  dotnet publish "$project" -c Release -o "$stage" -p:DebugType=none --nologo -v quiet
  (cd "$stage" && zip -q -r -X "../../$name.zip" .)
done
rm -rf "$out/stage"
cd "$out"
shasum -a 256 ./*.zip
