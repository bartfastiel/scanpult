# Scanpult

<img src="notes/logo.png" width="96" align="right" alt="Scanpult-Logo" />

Eine kleine Windows-App zum Scannen mit einem Multifunktionsgerät im Heimnetz: Einzug beidseitig oder einseitig,
Vorlagenglas, durchsuchbare PDFs mit Texterkennung auf dem eigenen PC. Entwickelt und getestet mit einem
A3-Tintenstrahl-Multifunktionsgerät, das eSCL (AirScan) spricht. Andere eSCL-Geräte sollten ebenfalls funktionieren,
sind aber nicht getestet.

**Keine Daten ins Internet.** Scanpult spricht nur mit dem Gerät im Heimnetz; die Texterkennung läuft lokal.

## Funktionen

- **Beidseitig ∞ / Einseitig ∞** scannt bei jedem Einlegen von selbst, **1×** scannt einmal, **Vom Glas** mit
  Weiterscannen und Fertigstellen für Bücher und Einzelseiten
- Scannen über **eSCL** (HTTP) ohne Herstellertreiber: Papierstau oder Abbruch enden mit Zeitlimit, nichts hängt
- Gerätestatus: Papier im Einzug, Stau, Deckel, Tintenstand (soweit das Gerät ihn meldet); das Gerät wird im Netz
  automatisch gefunden
- **Leere Seiten** werden entfernt, auch wenn die Rückseite durchscheint; **Bildverbesserung** (Papier weiß, Text
  schwarz)
- **Texterkennung** (Deutsch, Englisch) schon während des Scans; Ergebnis als durchsuchbares PDF
- Vorschau mit Überblendung zwischen Scan und erkanntem Text; Seiten drehen, löschen, umsortieren
- **Datum aus dem Brief** für den Dateinamen (anklickbare Rahmen in der Vorschau); doppelte Scans werden erkannt
- Texterkennung je Dokument neu ausführen oder entfernen (z. B. bei Handschrift)

## Download und Einrichtung

Unter *Releases* liegt eine portable ZIP für Windows 11 (x64) mit allem, was nötig ist (Python, OCRmyPDF, Tesseract,
Sprachmodelle). Entpacken, `Einrichten.ps1` ausführen oder `Scanpult.exe` starten. Siehe `tools/LIESMICH.txt`.

## Selbst bauen

```powershell
.\tools\make-runtime.ps1      # portable Laufzeit: eingebettetes Python + OCRmyPDF, Tesseract, Sprachmodelle
.\publish.ps1 -Zip            # App bauen, Laufzeit beilegen, dist\Scanpult-<version>-win-x64.zip
.\publish.ps1 -Install        # nach %LOCALAPPDATA%\Programs\Scanpult installieren (aktualisiert eine laufende App)
```

Voraussetzungen zum Bauen: .NET 10 SDK, Python 3.13, Tesseract 5 (für `make-runtime.ps1`), Modelle `deu`, `eng`,
`osd` aus `tessdata_best` unter `%LOCALAPPDATA%\Scanpult\tessdata`.

## Fernsteuerung und Protokoll (nur lokal)

- Endpunkt `http://localhost:47811/`, Header `X-Scanpult-Token` (Inhalt von `%LOCALAPPDATA%\Scanpult\control-token`),
  z. B. `.\tools\scanpult.ps1 state`, `.\tools\scanpult.ps1 events -Follow`
- Jeder Knopfdruck, jeder Scan und jedes Ergebnis landet in `%LOCALAPPDATA%\Scanpult\events.jsonl` (ohne
  Dokumentinhalte)

## Aufbau

| Pfad | Inhalt |
|---|---|
| `src/Scanpult/Core/` | Gerätestatus, Scannen (NAPS2/eSCL), OCR-Pipeline, Datumserkennung, Benennung, Fernsteuerung |
| `src/Scanpult/ViewModels/` | Ablauf: Warteschlange, Benennen, Glas-Modus, Automatik |
| `prototype/pipeline.py` | Leerseiten, Bildverbesserung, OCRmyPDF, PDF bearbeiten (wird mit der App ausgeliefert) |
| `prototype/` | Messwerkzeuge: Testvorlage mit Grundwahrheit, Druck, eSCL-Experiment, OCR-Auswertung |
| `tools/` | Laufzeit bauen, Logo, Einrichtung, Fernsteuerung |
| `notes/` | Messergebnisse und Entwurf |

## Lizenz

MIT, siehe `LICENSE`. Mitgelieferte Komponenten und ihre Lizenzen: `THIRD-PARTY-NOTICES.md`.
