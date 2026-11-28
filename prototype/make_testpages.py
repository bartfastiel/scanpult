"""Generate a 3-page OCR test document (black text only, low ink) plus the ground-truth text.

Printed duplex: sheet 1 = pages 1+2, sheet 2 = page 3 with an empty back (tests blank-page removal).
Page 3 is upside down (tests auto-rotation).
Usage: python make_testpages.py OUT_DIR
"""
import sys
from pathlib import Path

from reportlab.lib.pagesizes import A4
from reportlab.lib.units import mm
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.pdfgen import canvas

FONTS = {"sans": "arial.ttf", "serif": "times.ttf", "mono": "consola.ttf"}
for name, file in FONTS.items():
    pdfmetrics.registerFont(TTFont(name, f"C:/Windows/Fonts/{file}"))

W, H = A4
truth = []


def block(c, x, y, lines, font="sans", size=11, leading=None):
    leading = leading or size * 1.35
    c.setFont(font, size)
    for line in lines:
        c.drawString(x, y, line)
        truth.append(line)
        y -= leading
    return y - leading * 0.5


def page1(c):
    y = H - 25 * mm
    y = block(c, 25 * mm, y, ["Scanpult OCR-Test, Seite 1 von 3 (Deutsch)"], size=16)
    y = block(c, 25 * mm, y, [
        "Sehr geehrter Herr Mustermann,",
        "anbei erhalten Sie die Rechnung Nr. 2026-1142 vom 28.11.2026 über 1.234,56 € (brutto).",
        "Bitte überweisen Sie den Betrag bis zum 15. Dezember 2026 auf das unten genannte Konto.",
        "Umlaute und Sonderzeichen: Ärger, Öl, Übung, Größe, Maß, Straße, äöüß ÄÖÜ § % & @ #",
    ], size=11)
    y = block(c, 25 * mm, y, [
        "Serifenschrift 10 pt: Die Kündigungsfrist beträgt drei Monate zum Quartalsende.",
        "Zwischen Vermieter und Mieter wird folgender Nachtrag zum Mietvertrag geschlossen.",
    ], font="serif", size=10)
    y = block(c, 25 * mm, y, [
        "Kleingedrucktes 8 pt: Es gelten die Allgemeinen Geschäftsbedingungen in der Fassung vom 01.01.2026.",
    ], size=8)
    y = block(c, 25 * mm, y, [
        "Sehr klein 6,5 pt: Diese Zeile prüft, ob auch Fußnoten noch sicher erkannt werden.",
    ], size=6.5)
    # thin table
    rows = [("Pos.", "Bezeichnung", "Menge", "Betrag"),
            ("1", "Wartung Heizungsanlage", "2", "240,00 €"),
            ("2", "Ersatzteil Ventil DN 15", "1", "37,90 €"),
            ("3", "Anfahrtspauschale", "1", "45,00 €")]
    xs = [25 * mm, 40 * mm, 120 * mm, 145 * mm]
    c.setLineWidth(0.3)
    for i, row in enumerate(rows):
        c.setFont("sans", 10)
        for x, cell in zip(xs, row):
            c.drawString(x, y, cell)
        truth.append(" ".join(row))
        c.line(25 * mm, y - 2.5 * mm, 170 * mm, y - 2.5 * mm)
        y -= 7 * mm
    y -= 4 * mm
    y = block(c, 25 * mm, y, [
        "IBAN DE12 3456 7890 1234 5678 90   BIC TESTDEFFXXX",
        "Verwechslungsgefahr: 0O 1lI| 5S 8B rn m cl d vv w 2Z 6b",
    ], font="mono", size=10)


def page2(c):
    y = H - 25 * mm
    y = block(c, 25 * mm, y, ["Scanpult OCR test, page 2 of 3 (English)"], size=16)
    y = block(c, 25 * mm, y, [
        "Dear Mr Smith,",
        "thank you for your order of 28 November 2026. Your parcel will ship within 3-5 business days.",
        "Order number: A-77310-QX, total amount: EUR 89.95 including VAT.",
        "Please contact support@example.com or visit https://www.example.com/help for questions.",
    ], size=11)
    y = block(c, 25 * mm, y, [
        "Serif 10 pt: The quick brown fox jumps over the lazy dog. 1234567890",
        "Mixed language: Die Lieferung erfolgt per DHL, tracking ID 00340434161094000000.",
    ], font="serif", size=10)
    y = block(c, 25 * mm, y, [
        "Small print 8 pt: Returns are accepted within 30 days of delivery in original packaging.",
    ], size=8)


def page3(c):
    # upside down: rotate the whole page content by 180 degrees
    c.translate(W, H)
    c.rotate(180)
    y = H - 25 * mm
    y = block(c, 25 * mm, y, ["Scanpult OCR-Test, Seite 3 von 3 (auf dem Kopf)"], size=16)
    block(c, 25 * mm, y, [
        "Diese Seite wurde absichtlich um 180 Grad gedreht gedruckt.",
        "Die Rückseite dieses Blattes ist leer und soll automatisch entfernt werden.",
    ], size=11)


def main():
    out = Path(sys.argv[1])
    out.mkdir(parents=True, exist_ok=True)
    pdf = out / "scanpult-testseiten.pdf"
    c = canvas.Canvas(str(pdf), pagesize=A4)
    c.setTitle("Scanpult OCR-Test")
    for i, fn in enumerate((page1, page2, page3), 1):
        truth.append(f"=== page {i}")
        fn(c)
        c.showPage()
    c.save()
    (out / "scanpult-testseiten.truth.txt").write_text("\n".join(truth) + "\n", encoding="utf-8")
    print(pdf)


if __name__ == "__main__":
    main()
