#!/usr/bin/env bash
# Fetches pinned local vision models into src/Layka.Core/Models for development and CI.
# Set LAYKA_MODELS_DIR to that path when testing model-dependent functions.
#   usage: scripts/models/fetch.sh [--all|--selection]
# --selection and its --all alias include the editor's active selection models.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
DIR="$ROOT/src/Layka.Core/Models"

fetch() {
  local file="$1" url="$2" sha="$3" bytes="$4" path="$DIR/$1"
  if [ -f "$path" ] && [ "$(sha256sum "$path" | cut -d' ' -f1)" = "$sha" ]; then
    echo "fetch.sh: $file is present and verified"
    return 0
  fi
  echo "fetch.sh: fetching $file ($((bytes / 1024 / 1024)) MB) from $url"
  mkdir -p "$DIR"
  curl -fsSL --retry 3 -o "$path.part" "$url"
  local actual
  actual="$(sha256sum "$path.part" | cut -d' ' -f1)"
  if [ "$actual" != "$sha" ] || [ "$(stat -c %s "$path.part" 2>/dev/null || stat -f %z "$path.part")" != "$bytes" ]; then
    rm -f "$path.part"
    echo "fetch.sh: $file did not match its pin (SHA-256 $actual, expected $sha); nothing was kept." >&2
    exit 1
  fi
  mv "$path.part" "$path"
  echo "fetch.sh: $file verified"
}

fetch depth_anything_v2_small.onnx \
  "https://huggingface.co/onnx-community/depth-anything-v2-small/resolve/4472b7362082ad9968fee890ca0f1e5aca36b93d/onnx/model.onnx" \
  afb6a5c28f3b6bf1618c6e43f02073ef9dfdc70e937502d51603e57b0a1df10c 99060839

fetch moge2_vits_normal_official.onnx \
  "https://huggingface.co/Ruicheng/moge-2-vits-normal-onnx/resolve/e50ffda41565591092adea54c6ac83d6212e1e23/model.onnx" \
  24eacb5dc7a2c54c7bc98f7de085ffbed79ad006ea5b664c2c2cdc02ff3a52f0 140852051

if [ "${1:-}" = "--selection" ] || [ "${1:-}" = "--all" ]; then
  fetch birefnet-v1-lite-matting.onnx \
    "https://huggingface.co/FixedSeed/lattice-vision/resolve/05b78163725b64f55203468f26117cffd2d0de0b/birefnet-lite-matting-1024-fp16.onnx" \
    7e17ba063a09305b3d7864a3207307c73dfa8d3778ac625a0145f117372608f3 98957678
  fetch birefnet-v2-lite-dis5k-fp16.onnx \
    "https://huggingface.co/ZhengPeng7/BiRefNet-V2_lite-DIS5K/resolve/467ee245366e9c8d7c3bc0cfb0e2b47ce7c4a0bd/onnx/model_fp16.onnx" \
    e43369393a48ff4fd4d3ece9bc5fb42fab89a94777a2115787edae3b87891a31 72118460
  selection="https://github.com/alvasafin-art/Layka/releases/download/models-selection-v1"
  fetch mobile-sam-encoder-int8.onnx "$selection/mobile-sam-encoder-int8.onnx" \
    172ddd5320be132dd2081fc516d43d398b004607c0a89f64b59f2b34ddde3a32 11242614
  fetch mobile-sam-decoder-int8.onnx "$selection/mobile-sam-decoder-int8.onnx" \
    f3e64817237ed8b7018e7240dda0ca08d904e55b57920712c07021983dd15880 4443780
  fetch vitmatte-small-d646.onnx "$selection/vitmatte-small-d646.onnx" \
    fc815b104a3df608a4bb7aee742537969b699c0f9d4fe356b732a44cdc50490e 52312449
fi
