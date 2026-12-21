#!/usr/bin/env bash
# Collects corresponding source for the pinned Windows DLLs. No source is fetched by Layka at runtime.
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
output="${1:?provide an output directory}"
mkdir -p "$output"
output="$(cd "$output" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT

source_zip() {
  local repo="$1" commit="$2" name="$3"
  curl --fail --silent --show-error --location --retry 3 \
    "https://codeload.github.com/$repo/zip/$commit" -o "$work/$name.zip"
  unzip -tq "$work/$name.zip" >/dev/null
  printf '%s\t%s\t%s\n' "$name.zip" "$repo" "$commit" >> "$work/commits.tsv"
}

source_zip dlemstra/Magick.NET 298053457c16f413a9df6edaca668b12289bea2d Magick.NET
source_zip dlemstra/Magick.Native 77c935e38d379b22d981770a91c466c16cba148b Magick.Native
source_zip ImageMagick/ImageMagick fb965f1b54a65ddb633f8c2eac4452c782c66d7f ImageMagick
source_zip ImageMagick/Configure 27b7cb91b4a4719c0e7a1b70301b789259071f7e Configure
source_zip ImageMagick/Dependencies 16eafcbcc657f1f70102df24f8a0fbaf3edfa2a2 Dependencies
unzip -p "$work/Dependencies.zip" '*/clone-dependencies.sh' > "$work/clone-dependencies.sh"
mapfile -t delegates < <(sed -nE "s/^  clone '([^']+)' '([0-9a-f]{40})'.*/\1 \2/p" "$work/clone-dependencies.sh")
# Fail if upstream rearranged the pinned manifest or any of the LGPL inputs disappeared.
for name in cairo croco de265 fribidi gdk-pixbuf glib heif lqr pango raw rsvg; do
  printf '%s\n' "${delegates[@]}" | grep "^$name " >/dev/null
done
for delegate in "${delegates[@]}"; do
  read -r name commit <<< "$delegate"
  source_zip "ImageMagick/$name" "$commit" "$name"
done
cp "$root/docs/imagemagick-distribution.md" "$work/README.md"
(cd "$work" && zip -q -0 "$output/Layka-ImageMagick-14.17.1-Sources.zip" ./*.zip commits.tsv clone-dependencies.sh README.md)
