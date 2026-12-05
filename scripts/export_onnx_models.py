#!/usr/bin/env python3
"""Prepare Fermata's pinned, upstream ONNX exports outside the runtime image.

Download and verify both exports (standard library only):
    python scripts/export_onnx_models.py

Offline: put upstream nmp.onnx and model.onnx in a directory, then run:
    python scripts/export_onnx_models.py --source-dir ./upstream-models

Mount the output directory at /app/models, or set FERMATA_MODELS_DIR locally.
No training framework or conversion is needed: the upstream projects publish
the models in ONNX format already. See the upstream projects for licensing.
"""

import argparse
import hashlib
from pathlib import Path
from urllib.request import urlopen


MODELS = {
    "basic_pitch.onnx": (
        "nmp.onnx",
        "https://raw.githubusercontent.com/spotify/basic-pitch/"
        "9991303bba609a3b93089d13ec80d1d495083596/basic_pitch/saved_models/icassp_2022/nmp.onnx",
        "2c3c1d144bfa61ad236e92e169c13535c880469a12a047d4e73451f2c059a0ec",
    ),
    "swiftf0.onnx": (
        "model.onnx",
        "https://raw.githubusercontent.com/lars76/swift-f0/"
        "d1ba77fe5331310b778ebe126b6cb3656d41d24f/swift_f0/model.onnx",
        "6385e8c2ebc3872e82c9ff5946228de44cd3be77a750ea53698b7dbfe94b0a22",
    ),
}


def load_model(source_dir, filename, url):
    if source_dir is not None:
        return (source_dir / filename).read_bytes()
    with urlopen(url, timeout=30) as response:
        return response.read()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--source-dir", type=Path, help="Local upstream exports; disables networking")
    parser.add_argument("--output-dir", type=Path, default=Path("models"))
    args = parser.parse_args()
    try:
        for output, (filename, url, expected) in MODELS.items():
            contents = load_model(args.source_dir, filename, url)
            if hashlib.sha256(contents).hexdigest() != expected:
                raise ValueError(f"{filename} does not match the pinned upstream export")
            args.output_dir.mkdir(parents=True, exist_ok=True)
            target = args.output_dir / output
            target.write_bytes(contents)
            print(target)
    except (OSError, ValueError) as error:
        parser.exit(1, f"Could not prepare models: {error}\n")


if __name__ == "__main__":
    main()
