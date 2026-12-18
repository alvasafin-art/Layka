"""Fetch the two pinned MobileSAM fixtures used by development tests."""
import hashlib
from pathlib import Path
import sys
import tempfile
from urllib.request import urlretrieve
from zipfile import ZipFile

directory = Path(sys.argv[1])
models = {
    "mobile_sam_encoder.onnx": (28157093, "20deef402855b31222b528f52b04807e41ebe47216ac0e39a0729f43491a0209"),
    "mobile_sam_decoder.onnx": (16500272, "22cf85e35d14182f4b4712364264c06b22edbef63f065189586f080ef4e2f325"),
}

def verified(path, size, checksum):
    return path.is_file() and path.stat().st_size == size and hashlib.sha256(path.read_bytes()).hexdigest() == checksum

missing = [(name, *pin) for name, pin in models.items() if not verified(directory / name, *pin)]
if missing:
    directory.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=directory) as temp:
        archive = Path(temp, "mobile-sam.zip")
        urlretrieve(
            "https://huggingface.co/vietanhdev/segment-anything-onnx-models/resolve/main/mobile_sam_20230629.zip",
            archive,
        )
        with ZipFile(archive) as source:
            for name, size, checksum in missing:
                candidates = [member for member in source.infolist() if member.file_size == size]
                staged = Path(temp, name)
                for member in candidates:
                    staged.write_bytes(source.read(member))
                    if verified(staged, size, checksum):
                        staged.replace(directory / name)
                        break
                else:
                    raise SystemExit(f"No verified MobileSAM payload for {name}")
