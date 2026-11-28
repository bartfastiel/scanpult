# Messergebnisse aus dem Prototyp

Gemessen mit einem A3-Tintenstrahl-Multifunktionsgerät im Heimnetz und einer eigens gedruckten Testvorlage
(`testpages/`, mit Grundwahrheit für die OCR-Auswertung; messen mit `tools/OcrCheck`).

## eSCL

- Am Glas übernimmt das Gerät Format und Auflösung (2464 × 3490 px bei 300 dpi).
- Beim Einzug hat ein selbstgebautes ScanSettings-XML nur ein Bild mit 200 dpi im Letter-Format geliefert; die Ursache
  blieb offen. **NAPS2 über eSCL funktioniert** (beidseitig, 4 Seiten A4 mit 300 dpi in 31 s), deshalb nutzt
  Scanpult NAPS2.Sdk und baut eSCL nicht selbst nach.
- Manche Geräte melden fälschlich 404, wenn die nächste Seite sofort abgefragt wird (in sane-airscan als
  `quirk_next_load_delay` bekannt). Etwa 1 s warten hilft.
- Bleibt ein eSCL-Auftrag offen, steht das Gerät auf `Processing` und lehnt neue Aufträge mit 503 ab. Deshalb immer
  `DELETE` auf den Auftrag senden.
- Das Testgerät liefert Seiten aus dem Einzug (Vorder- und Rückseite) um 180° gedreht. Scanpult dreht sie beim
  Empfang (Einstellung `FeederPagesUpsideDown`).

## Leerseiten

Eine feste Schwelle funktioniert: Anteil der Pixel mit Grauwert unter 160, ohne Ränder, auf ein Viertel verkleinert.
Textseiten lagen bei 0,36–0,82 %, leere Rückseiten mit Durchscheinen bei 0,000 %. Eine Grenze von 0,05 % trennt beides
sicher. Autokontrast vorher würde das Durchscheinen zu „Text“ machen.

## Texterkennung (Tesseract 5.5, tessdata_best deu+eng)

| Seite | Inhalt | Prototyp (OCRmyPDF) ohne / mit Bildverbesserung | Scanpult (.NET, mit Bildverbesserung) |
|---|---|---|---|
| 1 | Deutsch, 6,5–16 pt, Tabelle, IBAN, Verwechsler | 99,12 % / 99,34 % | 99,34 % |
| 2 | Englisch, gemischt | 99,82 % / 100 % | 100 % |
| 3 | Deutsch, auf dem Kopf gedruckt (automatisch gedreht) | 99,45 % / 100 % | 99,45 % (ein Punkt als Komma) |

Ohne Geraderichten lag Seite 1 bei 98,74 %; die Blätter waren um 0,5–0,8° schief eingezogen. Scanpult richtet sie
über das Projektionsprofil der Zeilen gerade.

Zeichen richtig, gemessen gegen die Grundwahrheit. Ein Tesseract-Prozess je Seite mit `OMP_THREAD_LIMIT=1` ist deutlich
schneller als mehrere Threads pro Prozess (3 Seiten: 6 s statt 18 s); die Seiten werden schon während des Scans
erkannt. Ohne OCRmyPDF dauern 3 Seiten etwa 4 s.
