"""Prototype: duplex ADF scan over eSCL, blank-page removal, local OCR -> searchable PDF.

No vendor software involved. Every network call has a timeout; on any error the scan job is deleted.
Usage: python -I escl_scan.py --out DIR [--simplex] [--gray] [--dpi 300] [--wait-paper 600]
"""
import argparse
import os
import shutil
import subprocess
import sys
import time
import urllib.error
import urllib.request
import xml.etree.ElementTree as ET
from datetime import datetime
from pathlib import Path

PRINTER = "http://" + (os.environ.get("SCANPULT_HOST") or "printer.local")  # set SCANPULT_HOST to the device address
NS = {"scan": "http://schemas.hp.com/imaging/escl/2011/05/03", "pwg": "http://www.pwg.org/schemas/2010/12/sm"}
TESSDATA = Path(os.environ["LOCALAPPDATA"]) / "Scanpult" / "tessdata"
TESSERACT_DIR = Path(r"C:\Program Files\Tesseract-OCR")


def log(msg):
    print(f"{datetime.now():%H:%M:%S.%f}"[:-3] + f" {msg}", flush=True)


def http(method, url, body=None, timeout=30):
    req = urllib.request.Request(url, data=body, method=method)
    if body is not None:
        req.add_header("Content-Type", "text/xml")
    return urllib.request.urlopen(req, timeout=timeout)


def scanner_status():
    with http("GET", f"{PRINTER}/eSCL/ScannerStatus", timeout=5) as r:
        root = ET.fromstring(r.read())
    state = root.findtext("pwg:State", default="?", namespaces=NS)
    adf = root.findtext("scan:AdfState", default="?", namespaces=NS)
    return state, adf


def settings_xml(duplex, color_mode, dpi, source="Feeder"):
    # A4 in 1/300 inch: 2480 x 3508. Element order as sane-airscan sends it; the device firmware silently
    # falls back to Letter/200 dpi when it sees Intent + pwg:DocumentFormat (observed 28.11.2026).
    # Second attempt (ADF ignored the first format): exactly the NAPS2 EsclClient order.
    duplex_xml = f"<scan:Duplex>{'true' if duplex else 'false'}</scan:Duplex>" if source == "Feeder" else ""
    return f"""<?xml version="1.0" encoding="UTF-8"?>
<scan:ScanSettings xmlns:scan="{NS['scan']}" xmlns:pwg="{NS['pwg']}">
  <pwg:Version>2.0</pwg:Version>
  <scan:Intent>TextAndGraphic</scan:Intent>
  <pwg:ScanRegions pwg:MustHonor="true">
    <pwg:ScanRegion>
      <pwg:Height>3508</pwg:Height>
      <pwg:ContentRegionUnits>escl:ThreeHundredthsOfInches</pwg:ContentRegionUnits>
      <pwg:Width>2480</pwg:Width>
      <pwg:XOffset>0</pwg:XOffset>
      <pwg:YOffset>0</pwg:YOffset>
    </pwg:ScanRegion>
  </pwg:ScanRegions>
  <pwg:InputSource>{source}</pwg:InputSource>
  {duplex_xml}
  <scan:ColorMode>{color_mode}</scan:ColorMode>
  <scan:XResolution>{dpi}</scan:XResolution>
  <scan:YResolution>{dpi}</scan:YResolution>
  <pwg:DocumentFormat>image/jpeg</pwg:DocumentFormat>
</scan:ScanSettings>""".encode()


def job_state(job_url):
    """State of one job from ScannerStatus (Processing, Completed, Canceled, Aborted, ...)."""
    with http("GET", f"{PRINTER}/eSCL/ScannerStatus", timeout=5) as r:
        root = ET.fromstring(r.read())
    uuid = job_url.rstrip("/").rsplit("/", 1)[-1]
    for info in root.iter(f"{{{NS['scan']}}}JobInfo"):
        uri = info.findtext("pwg:JobUri", default="", namespaces=NS)
        if uri.rstrip("/").endswith(uuid):
            return info.findtext("pwg:JobState", default="?", namespaces=NS)
    return "?"


def ink_fraction(path):
    """Share of clearly dark pixels inside the page, margins ignored.

    A fixed threshold (grey < 160) ignores show-through from the other side, which stays light grey.
    Measured 28.11.2026: text pages 0.36-0.82 %, blank backs with show-through 0.000 %.
    """
    from PIL import Image, ImageFilter
    img = Image.open(path).convert("L")
    w, h = img.size
    img = img.crop((int(w * 0.04), int(h * 0.04), int(w * 0.96), int(h * 0.96)))
    img = img.resize((img.width // 4, img.height // 4)).filter(ImageFilter.MedianFilter(3))
    hist = img.histogram()
    return sum(hist[:160]) / (img.width * img.height)


def scan(out_dir, duplex, color_mode, dpi):
    log(f"POST ScanJobs duplex={duplex} mode={color_mode} dpi={dpi}")
    with http("POST", f"{PRINTER}/eSCL/ScanJobs", settings_xml(duplex, color_mode, dpi), timeout=15) as r:
        job = r.headers["Location"]
    if job.startswith("/"):
        job = PRINTER + job
    log(f"job {job}")
    pages = []
    try:
        idle_since = time.monotonic()
        misses = 0
        while True:
            if pages:
                # device quirk (as in sane-airscan's quirk_next_load_delay): an immediate next LOAD gets a false 404.
                time.sleep(1.0)
            try:
                with http("GET", f"{job}/NextDocument", timeout=90) as r:
                    data = r.read()
                p = out_dir / f"page_{len(pages) + 1:03d}.jpg"
                p.write_bytes(data)
                pages.append(p)
                from PIL import Image
                with Image.open(p) as im:
                    log(f"page {len(pages)}: {len(data) // 1024} KB, {im.size[0]}x{im.size[1]} px, dpi {im.info.get('dpi')}")
                idle_since = time.monotonic()
                misses = 0
            except urllib.error.HTTPError as e:
                if e.code == 404:
                    # A 404 can be premature on some devices; confirm with the job state and two retries.
                    st = job_state(job)
                    misses += 1
                    log(f"404 (job {st}, miss {misses})")
                    if (st == "Processing" or misses < 3) and time.monotonic() - idle_since < 60:
                        time.sleep(1.0)
                        continue
                    log("no more pages")
                    break
                if e.code == 503:
                    if time.monotonic() - idle_since > 60:
                        raise TimeoutError("device busy for 60 s without a page")
                    time.sleep(0.5)
                    continue
                raise
            state, adf = scanner_status()
            log(f"status {state} adf={adf}")
    except BaseException:
        log("error -> DELETE job")
        try:
            http("DELETE", job, timeout=5).close()
        except Exception as e:  # best effort cleanup
            log(f"delete failed: {e}")
        raise
    return pages


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", required=True)
    ap.add_argument("--simplex", action="store_true")
    ap.add_argument("--gray", action="store_true")
    ap.add_argument("--dpi", type=int, default=300)
    ap.add_argument("--wait-paper", type=int, default=0, help="seconds to wait for paper in the ADF")
    ap.add_argument("--blank-threshold", type=float, default=0.0005)
    a = ap.parse_args()

    stamp = datetime.now().strftime("%Y-%m-%d_%H%M%S")
    work = Path(a.out) / f"{stamp}_work"
    work.mkdir(parents=True)

    state, adf = scanner_status()
    log(f"status {state} adf={adf}")
    deadline = time.monotonic() + a.wait_paper
    while adf != "ScannerAdfLoaded" and time.monotonic() < deadline:
        time.sleep(1)
        state, adf = scanner_status()
    if adf != "ScannerAdfLoaded":
        log("no paper in the ADF")
        return 2

    t_idle = time.monotonic() + 30
    while state != "Idle" and time.monotonic() < t_idle:
        time.sleep(0.5)
        state, adf = scanner_status()
    if state != "Idle":
        log(f"scanner not idle ({state})")
        return 5

    t0 = time.monotonic()
    pages = scan(work, not a.simplex, "Grayscale8" if a.gray else "RGB24", a.dpi)
    t_scan = time.monotonic() - t0

    kept = []
    for p in pages:
        f = ink_fraction(p)
        blank = f < a.blank_threshold
        log(f"{p.name}: ink {f * 100:.3f} % -> {'BLANK' if blank else 'keep'}")
        if not blank:
            kept.append(p)
    if not kept:
        log("all pages blank")
        return 3

    import img2pdf
    raw_pdf = work / "raw.pdf"
    raw_pdf.write_bytes(img2pdf.convert([str(p) for p in kept]))

    final = Path(a.out) / f"{stamp}.pdf"
    env = dict(os.environ, TESSDATA_PREFIX=str(TESSDATA), PATH=f"{TESSERACT_DIR};{os.environ['PATH']}")
    t1 = time.monotonic()
    cmd = [sys.executable, "-m", "ocrmypdf", "-l", "deu+eng", "--output-type", "pdf", "--rotate-pages",
           "--deskew", "--clean", "--optimize", "1", str(raw_pdf), str(final)]
    if not shutil.which("unpaper"):
        cmd.remove("--clean")
    res = subprocess.run(cmd, env=env, capture_output=True, text=True, timeout=600)
    t_ocr = time.monotonic() - t1
    if res.returncode != 0:
        log("ocrmypdf failed:\n" + res.stderr[-2000:])
        return 4
    log(f"done: {final} ({len(kept)}/{len(pages)} pages, scan {t_scan:.1f} s, ocr {t_ocr:.1f} s)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
