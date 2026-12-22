"""Download the pinned offline U²-Net model during packaging."""
import hashlib
import urllib.request
from pathlib import Path

MODEL = Path(__file__).parent / "models" / "u2netp.onnx"
SHA256 = "309c8469258dda742793dce0ebea8e6dd393174f89934733ecc8b14c76f4ddd8"
URL = "https://github.com/danielgatis/rembg/releases/download/v0.0.0/u2netp.onnx"
PHOTO = MODEL.parent / "astronaut.png"
PHOTO_URL = "https://raw.githubusercontent.com/scikit-image/scikit-image/v0.25.2/skimage/data/astronaut.png"
PHOTO_SHA256 = "88431cd9653ccd539741b555fb0a46b61558b301d4110412b5bc28b5e3ea6cb5"

if __name__ == "__main__":
    data = MODEL.read_bytes() if MODEL.is_file() else urllib.request.urlopen(URL, timeout=120).read()
    if hashlib.sha256(data).hexdigest() != SHA256:
        raise RuntimeError("Unexpected U²-Net model checksum")
    MODEL.parent.mkdir(parents=True, exist_ok=True)
    MODEL.write_bytes(data)
    photo = PHOTO.read_bytes() if PHOTO.is_file() else urllib.request.urlopen(PHOTO_URL, timeout=120).read()
    if hashlib.sha256(photo).hexdigest() != PHOTO_SHA256:
        raise RuntimeError("Unexpected NASA astronaut test image checksum")
    PHOTO.write_bytes(photo)
