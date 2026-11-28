# Prototyp-Ergebnisse (28.11.2026)

## Beobachteter Scan mit ControlCenter4 („Beidseitig DE“, 1 Blatt)

| Zeit | Ereignis |
|---|---|
| 11:43:55 | Klick, Logs von ControlCenter4 |
| 11:44:04 | TWAIN-Dialog „Lesen vom Gerät“ (`TwDsUi.exe`) |
| 11:44:14 | Scan fertig, etwa 10 s |
| 11:44:18–26 | OCR mit `NuanceLS` (Nuance, lokal), etwa 8 s |
| 11:44:20 | Acrobat Reader öffnet `JJJJMMTT_hhmmss_CCO_NNNNNN.pdf` |

Die Brother-Prozesse haben keine einzige Netzwerkverbindung aufgebaut (Scan über USB, OCR lokal). Ins Internet ging
nur Acrobat Reader.

## eSCL

- Am Glas übernimmt das Gerät Format und Auflösung (2464 × 3490 px bei 300 dpi).
- Beim Einzug hat das selbstgebaute ScanSettings-XML dreimal nur ein Bild mit 200 dpi im Letter-Format geliefert.
  Die Ursache ist noch offen.
- **NAPS2 8.6.1 über eSCL funktioniert**: beidseitig aus dem Einzug, 4 Seiten A4 mit 300 dpi in 31 s. Scanpult nutzt
  deshalb NAPS2.Sdk und baut eSCL nicht selbst nach.
- Brother-Eigenheit (bekannt aus sane-airscan): Kommt die nächste Seitenabfrage sofort, meldet das Gerät fälschlich 404.
  Vor jeder weiteren Abfrage etwa 1 s warten.
- Bleibt ein eSCL-Auftrag offen, steht das Gerät auf `Processing` und lehnt neue Aufträge mit 503 ab. Deshalb immer
  `DELETE` auf den Auftrag senden.

## Leerseiten

Eine feste Schwelle funktioniert: Anteil der Pixel mit Grauwert unter 160, ohne Ränder, auf ein Viertel verkleinert.
Textseiten lagen bei 0,36–0,82 %, leere Rückseiten mit Durchscheinen bei 0,000 %. Eine Grenze von 0,05 % trennt beides
sicher. Autokontrast darf man vorher nicht anwenden, sonst wird das Durchscheinen zu „Text“.

## OCR (ocrmypdf 17.14.2, Tesseract 5.5, tessdata_best deu+eng, `--rotate-pages --deskew`)

| Seite | Inhalt | Zeichen richtig |
|---|---|---|
| 1 | Deutsch, 6,5–16 pt, Tabelle, IBAN, Verwechsler | 99,12 % |
| 2 | Englisch, gemischt | 99,82 % |
| 3 | Deutsch, auf dem Kopf gedruckt (automatisch gedreht) | 99,45 % |

Für 3 Seiten dauerte das 6 s. Fehler: `äöüß ÄÖÜ` → `ä6üß AOU` (einzeln stehende Großumlaute), `0O`→`00`,
`1lI`→`11I`, `8B`→`88`, `Pos.`→`Pos,`, `Lieferung`→`Lieferuny`, `werden.`→`werden,`.

Werkzeuge: `prototype/make_testpages.py` (Testvorlage mit Grundwahrheit), `prototype/print-pages.ps1` (Druck
beidseitig und schwarzweiß, nur für diesen Auftrag), `prototype/escl_scan.py`, `prototype/ocr_eval.py`.
