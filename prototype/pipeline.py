"""Scanpult OCR pipeline: page images -> blank-page removal -> searchable PDF (local only, no network).

Called by the app: python pipeline.py --out FINAL.pdf --lang deu+eng [--keep-blank] img1.jpg img2.jpg ...
Prints one JSON object per line: {"event": "blank"|"done"|"error", ...}
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

TESSDATA = Path(os.environ["LOCALAPPDATA"]) / "Scanpult" / "tessdata"
TESSERACT_DIR = Path(r"C:\Program Files\Tesseract-OCR")
BLANK_THRESHOLD = 0.0005  # share of pixels darker than 160 (see notes/prototyp-ergebnisse.md)


def emit(**kw):
    print(json.dumps(kw, ensure_ascii=False), flush=True)


def ink_fraction(path):
    from PIL import Image, ImageFilter
    with Image.open(path) as im:
        img = im.convert("L")
    w, h = img.size
    img = img.crop((int(w * 0.04), int(h * 0.04), int(w * 0.96), int(h * 0.96)))
    img = img.resize((max(1, img.width // 4), max(1, img.height // 4))).filter(ImageFilter.MedianFilter(3))
    hist = img.histogram()
    return sum(hist[:160]) / (img.width * img.height)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", required=True)
    ap.add_argument("--lang", default="deu+eng")
    ap.add_argument("--keep-blank", action="store_true")
    ap.add_argument("images", nargs="+")
    a = ap.parse_args()

    kept = []
    for i, p in enumerate(a.images, 1):
        f = ink_fraction(p)
        blank = f < BLANK_THRESHOLD and not a.keep_blank
        emit(event="page", index=i, ink=round(f * 100, 4), blank=blank)
        if not blank:
            kept.append(p)
    if not kept:
        emit(event="error", message="Alle Seiten sind leer.")
        return 3

    import img2pdf
    out = Path(a.out)
    with tempfile.TemporaryDirectory(prefix="scanpult-") as tmp:
        raw = Path(tmp) / "raw.pdf"
        raw.write_bytes(img2pdf.convert(kept))
        env = dict(os.environ, TESSDATA_PREFIX=str(TESSDATA), PATH=f"{TESSERACT_DIR};{os.environ['PATH']}")
        tmp_out = Path(tmp) / "ocr.pdf"
        t = time.monotonic()
        cmd = [sys.executable, "-m", "ocrmypdf", "-l", a.lang, "--output-type", "pdf", "--rotate-pages",
               "--rotate-pages-threshold", "2", "--deskew", "--optimize", "1", str(raw), str(tmp_out)]
        res = subprocess.run(cmd, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace")
        if res.returncode != 0:
            emit(event="error", message="ocrmypdf: " + res.stderr.strip()[-600:])
            return 4
        out.parent.mkdir(parents=True, exist_ok=True)
        shutil.move(str(tmp_out), out)
    emit(event="done", path=str(out), pages=len(kept), total=len(a.images), ocr_seconds=round(time.monotonic() - t, 1))
    return 0


if __name__ == "__main__":
    sys.exit(main())
