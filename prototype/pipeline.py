"""Scanpult OCR pipeline (local only, no network).

Serve mode (used by the app): OCR runs page by page while the scanner is still feeding.
    python pipeline.py --serve --lang deu+eng
    stdin, one JSON per line:  {"cmd": "page", "index": 1, "path": "...jpg"}
                               {"cmd": "finish", "out": "...pdf"}
    stdout, one JSON per line: {"event": "page", "index", "ink", "blank"}
                               {"event": "ocr", "index", "seconds"}
                               {"event": "done", "path", "pages", "total", "seconds"}
                               {"event": "error", "message"}
Batch mode (tests):  python pipeline.py --out FINAL.pdf --lang deu+eng img1.jpg img2.jpg ...
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

# portable build: the app points to the bundled Tesseract and language models
TESSDATA = Path(os.environ.get("SCANPULT_TESSDATA") or Path(os.environ["LOCALAPPDATA"]) / "Scanpult" / "tessdata")
TESSERACT_DIR = Path(os.environ.get("SCANPULT_TESSERACT") or r"C:\Program Files\Tesseract-OCR")
BLANK_THRESHOLD = 0.0005  # share of pixels darker than 160 (see notes/prototyp-ergebnisse.md)
WORKERS = max(1, min(3, (os.cpu_count() or 2) - 1))
OPTIONS = {"keep_blank": False, "enhance": True}
FAILED = set()  # pages whose OCR failed (saved image-only)

_print_lock = threading.Lock()


def emit(**kw):
    with _print_lock:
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


def enhance(src, dst):
    """Document look: paper -> pure white (removes show-through), text -> black, gentle sharpening.

    Levels come from the page itself: the paper level is the 60th percentile, the darkest ink the 0.3rd.
    """
    import numpy as np
    from PIL import Image, ImageFilter
    with Image.open(src) as im:
        img = im.convert("RGB")
        dpi = im.info.get("dpi", (300, 300))
    g = np.asarray(img.convert("L"), dtype=np.float32)
    paper = float(np.percentile(g, 60))
    ink = float(np.percentile(g, 0.3))
    white = paper - 12
    black = ink + (white - ink) * 0.25
    arr = np.asarray(img, dtype=np.float32)
    out = np.clip((arr - black) / max(1.0, white - black), 0, 1) ** 1.15 * 255
    res = Image.fromarray(out.astype(np.uint8)).filter(ImageFilter.UnsharpMask(radius=1.2, percent=80, threshold=2))
    res.save(dst, quality=88, dpi=dpi)


def ocr_env():
    # one thread per Tesseract: pages run in parallel processes instead (measured: 3 pages 6 s vs. 18 s)
    return dict(os.environ, TESSDATA_PREFIX=str(TESSDATA), OMP_THREAD_LIMIT="1",
                PATH=f"{TESSERACT_DIR};{os.environ['PATH']}")


def ocr_page(image, tmp, index, lang, force=False):
    try:
        return _ocr_page(image, tmp, index, lang, force)
    except Exception as e:  # noqa: BLE001 - keep the page as image-only PDF instead of losing the document
        import img2pdf
        emit(event="ocr_failed", index=index, detail=f"{type(e).__name__}: {e}")
        FAILED.add(index)
        raw = Path(tmp) / f"raw_{index:03d}.pdf"
        raw.write_bytes(img2pdf.convert([str(image)]))
        return raw


def _ocr_page(image, tmp, index, lang, force=False):
    """One page: blank check, then image -> single-page searchable PDF. Returns the PDF path or None if blank."""
    f = ink_fraction(image)
    blank = f < BLANK_THRESHOLD and not OPTIONS["keep_blank"] and not force
    emit(event="page", index=index, ink=round(f * 100, 4), blank=blank)
    if blank:
        return None
    import img2pdf
    enhanced = Path(tmp) / f"enh_{index:03d}.jpg"
    if OPTIONS["enhance"]:
        enhance(image, enhanced)
    else:
        shutil.copyfile(image, enhanced)
    raw = Path(tmp) / f"raw_{index:03d}.pdf"
    raw.write_bytes(img2pdf.convert([str(enhanced)]))
    if lang == "none":  # "Ohne Texterkennung": image only, on purpose
        emit(event="ocr", index=index, seconds=0)
        return raw
    out = Path(tmp) / f"ocr_{index:03d}.pdf"
    t = time.monotonic()
    cmd = [sys.executable, "-m", "ocrmypdf", "-l", lang, "--output-type", "pdf", "--rotate-pages",
           "--rotate-pages-threshold", "2", "--deskew", "--optimize", "1", "--jobs", "1", str(raw), str(out)]
    res = subprocess.run(cmd, env=ocr_env(), capture_output=True, text=True, encoding="utf-8", errors="replace")
    if res.returncode != 0:
        # keep the page anyway (image only), the app says "ohne Texterkennung"
        emit(event="ocr_failed", index=index, detail=res.stderr.strip()[-400:])
        FAILED.add(index)
        return raw
    emit(event="ocr", index=index, seconds=round(time.monotonic() - t, 1))
    return out


def merge(pdfs, out):
    from pypdf import PdfWriter
    writer = PdfWriter()
    for p in pdfs:
        writer.append(str(p))
    out = Path(out)
    out.parent.mkdir(parents=True, exist_ok=True)
    tmp_out = out.with_suffix(".part")
    with open(tmp_out, "wb") as fh:
        writer.write(fh)
    shutil.move(str(tmp_out), out)


def serve(lang):
    t0 = time.monotonic()
    with tempfile.TemporaryDirectory(prefix="scanpult-") as tmp, ThreadPoolExecutor(WORKERS) as pool:
        futures = {}
        for line in sys.stdin:
            line = line.strip()
            if not line:
                continue
            msg = json.loads(line)
            if msg["cmd"] == "page":
                futures[msg["index"]] = pool.submit(ocr_page, msg["path"], tmp, msg["index"], lang, msg.get("force", False))
            elif msg["cmd"] == "finish":
                try:
                    results = [(i, futures[i].result()) for i in sorted(futures)]
                except Exception as e:  # noqa: BLE001 - report any OCR failure to the app
                    emit(event="error", message=str(e))
                    return 4
                pdfs = [p for _, p in results if p is not None]
                if not pdfs:
                    emit(event="error", message="allblank")
                    return 3
                merge(pdfs, msg["out"])
                without = len(FAILED)
                emit(event="done", path=msg["out"], pages=len(pdfs), total=len(results), without_text=without,
                     seconds=round(time.monotonic() - t0, 1))
                return 0
            elif msg["cmd"] == "drop":
                futures.pop(msg["index"], None)
            elif msg["cmd"] == "abort":
                return 1
    return 1


def batch(out, lang, images):
    t0 = time.monotonic()
    with tempfile.TemporaryDirectory(prefix="scanpult-") as tmp, ThreadPoolExecutor(WORKERS) as pool:
        results = list(pool.map(lambda a: ocr_page(a[1], tmp, a[0], lang), enumerate(images, 1)))
        pdfs = [p for p in results if p is not None]
        if not pdfs:
            emit(event="error", message="Alle Seiten sind leer.")
            return 3
        merge(pdfs, out)
    emit(event="done", path=out, pages=len(pdfs), total=len(images), seconds=round(time.monotonic() - t0, 1))
    return 0


def words(pdf_path):
    """Recognized words per page with boxes normalized to the displayed (rotated) page, 0..1 from top-left."""
    import pypdfium2 as pdfium
    doc = pdfium.PdfDocument(pdf_path)
    pages = []
    for page in doc:
        w, h = page.get_size()
        rot = page.get_rotation() % 360
        tp = page.get_textpage()
        n = tp.count_chars()
        items, cur, box = [], "", None

        def flush():
            nonlocal cur, box
            if cur.strip() and box:
                l, b, r, t = box
                # PDF (bottom-left origin, unrotated) -> top-left normalized, then apply page rotation
                x0, y0, x1, y1 = l / w, 1 - t / h, r / w, 1 - b / h
                if rot == 90:
                    x0, y0, x1, y1 = 1 - y1, x0, 1 - y0, x1
                elif rot == 180:
                    x0, y0, x1, y1 = 1 - x1, 1 - y1, 1 - x0, 1 - y0
                elif rot == 270:
                    x0, y0, x1, y1 = y0, 1 - x1, y1, 1 - x0
                items.append({"t": cur.strip(), "x": round(x0, 5), "y": round(y0, 5),
                              "w": round(x1 - x0, 5), "h": round(y1 - y0, 5)})
            cur, box = "", None

        for i in range(n):
            ch = tp.get_text_range(i, 1)
            if not ch or ch.isspace():
                flush()
                continue
            l, b, r, t = tp.get_charbox(i, loose=False)
            box = (l, b, r, t) if box is None else (min(box[0], l), min(box[1], b), max(box[2], r), max(box[3], t))
            cur += ch
        flush()
        pages.append({"rotation": rot, "words": items})
    print(json.dumps({"pages": pages}, ensure_ascii=False), flush=True)
    return 0


def edit(pdf_path, ops_json):
    """Rewrite a PDF with a new page list: [{"page": 0, "rotate": 90}, ...]; pages not listed are removed.

    The text layer stays (pages are copied, rotation is a page attribute). Writes to a temp file, then replaces.
    """
    import io
    from pypdf import PdfReader, PdfWriter
    ops = json.loads(ops_json)
    data = Path(pdf_path).read_bytes()
    reader = PdfReader(io.BytesIO(data))
    writer = PdfWriter()
    for op in ops:
        page = reader.pages[int(op["page"])]
        rot = int(op.get("rotate", 0)) % 360
        if rot:
            page.rotate(rot)
        writer.add_page(page)
    tmp = Path(pdf_path).with_suffix(".edit.part")
    with open(tmp, "wb") as fh:
        writer.write(fh)
    os.replace(tmp, pdf_path)
    emit(event="done", path=str(pdf_path), pages=len(ops))
    return 0


def strip(pdf_path, out_path=None):
    """Rebuild the PDF from its page images: no text layer (e.g. handwriting that OCR turned into nonsense)."""
    import io
    import img2pdf
    from pypdf import PdfReader, PdfWriter
    reader = PdfReader(io.BytesIO(Path(pdf_path).read_bytes()))
    writer = PdfWriter()
    for page in reader.pages:
        images = list(page.images)
        if not images:
            writer.add_page(page)
            continue
        image = max(images, key=lambda im: len(im.data))
        box = page.mediabox
        layout = img2pdf.get_layout_fun((float(box.width), float(box.height)))
        new_page = PdfReader(io.BytesIO(img2pdf.convert(image.data, layout_fun=layout))).pages[0]
        rotation = int(page.get("/Rotate", 0) or 0) % 360
        if rotation:
            new_page.rotate(rotation)
        writer.add_page(new_page)
    target = Path(out_path or pdf_path)
    tmp = target.with_suffix(".strip.part")
    with open(tmp, "wb") as fh:
        writer.write(fh)
    os.replace(tmp, target)
    emit(event="done", path=str(target))
    return 0


def reocr(pdf_path, lang):
    """Recognize the text again (other language): strip the old layer, then OCR."""
    with tempfile.TemporaryDirectory(prefix="scanpult-") as tmp:
        bare = Path(tmp) / "bare.pdf"
        strip(pdf_path, bare)
        out = Path(tmp) / "ocr.pdf"
        cmd = [sys.executable, "-m", "ocrmypdf", "-l", lang, "--output-type", "pdf", "--optimize", "1", str(bare), str(out)]
        res = subprocess.run(cmd, env=ocr_env(), capture_output=True, text=True, encoding="utf-8", errors="replace")
        if res.returncode != 0:
            emit(event="error", message=res.stderr.strip()[-400:])
            return 4
        os.replace(out, pdf_path)
    emit(event="done", path=str(pdf_path))
    return 0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--edit", help="PDF to rewrite with --ops")
    ap.add_argument("--strip", help="remove the text layer of this PDF")
    ap.add_argument("--reocr", help="recognize the text of this PDF again (with --lang)")
    ap.add_argument("--ops", help="JSON page list for --edit")
    ap.add_argument("--serve", action="store_true")
    ap.add_argument("--words", help="print recognized words with positions of this PDF")
    ap.add_argument("--out")
    ap.add_argument("--lang", default="deu+eng")
    ap.add_argument("--keep-blank", action="store_true")
    ap.add_argument("--no-enhance", action="store_true")
    ap.add_argument("images", nargs="*")
    a = ap.parse_args()
    OPTIONS["keep_blank"] = a.keep_blank
    OPTIONS["enhance"] = not a.no_enhance
    if a.words:
        return words(a.words)
    if a.edit:
        return edit(a.edit, a.ops)
    if a.strip:
        return strip(a.strip)
    if a.reocr:
        return reocr(a.reocr, a.lang)
    if a.serve:
        return serve(a.lang)
    return batch(a.out, a.lang, a.images)


if __name__ == "__main__":
    sys.exit(main())
