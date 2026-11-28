"""Blank-page removal + OCR on scanned page images, and accuracy against the ground truth.

Usage: python ocr_eval.py OUT.pdf TRUTH.txt page1.jpg page2.jpg ...
"""
import difflib
import os
import re
import subprocess
import sys
import time
from pathlib import Path

import img2pdf
import pypdf

sys.path.insert(0, str(Path(__file__).parent))
from escl_scan import TESSDATA, TESSERACT_DIR, ink_fraction  # noqa: E402


def norm(s):
    return re.sub(r"\s+", " ", s).strip()


def main():
    out, truth_file, *images = sys.argv[1:]
    kept = []
    for p in images:
        f = ink_fraction(p)
        blank = f < 0.0005
        print(f"{Path(p).name}: ink {f * 100:.3f} % -> {'BLANK' if blank else 'keep'}")
        if not blank:
            kept.append(p)
    raw = Path(out).with_suffix(".raw.pdf")
    raw.write_bytes(img2pdf.convert(kept))
    env = dict(os.environ, TESSDATA_PREFIX=str(TESSDATA), PATH=f"{TESSERACT_DIR};{os.environ['PATH']}")
    t = time.monotonic()
    res = subprocess.run([sys.executable, "-m", "ocrmypdf", "-l", "deu+eng", "--output-type", "pdf",
                          "--rotate-pages", "--rotate-pages-threshold", "2", "--deskew", "--optimize", "1",
                          str(raw), out], env=env, capture_output=True, text=True)
    print(f"ocrmypdf rc={res.returncode} in {time.monotonic() - t:.1f} s")
    if res.returncode:
        print(res.stderr[-1500:])
        return 1
    raw.unlink()

    pages_truth = [norm(b) for b in open(truth_file, encoding="utf-8").read().split("=== page ")[1:]]
    pages_truth = [re.sub(r"^\d+ ", "", t) for t in pages_truth]
    reader = pypdf.PdfReader(out)
    print(f"pages in PDF: {len(reader.pages)} (expected {len(pages_truth)})")
    for i, (page, truth) in enumerate(zip(reader.pages, pages_truth), 1):
        got = norm(page.extract_text() or "")
        ratio = difflib.SequenceMatcher(None, truth, got, autojunk=False).ratio()
        print(f"--- page {i}: char similarity {ratio * 100:.2f} %")
        tl, gl = truth.split(" "), got.split(" ")
        for op, a1, a2, b1, b2 in difflib.SequenceMatcher(None, tl, gl, autojunk=False).get_opcodes():
            if op != "equal":
                print(f"   {op}: {' '.join(tl[a1:a2])!r} -> {' '.join(gl[b1:b2])!r}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
