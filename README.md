# brother-drucker

Brother MFC-J5730DW: Tooling verstehen und verbessern.

<img src="notes/logo.png" width="96" align="right" alt="Scanpult-Logo" />

**Scanpult** ist eine kleine WinUI-3-App, die Brother Utilities und ControlCenter4 zum Scannen ablöst:

- Scannen über **eSCL** (HTTP im Heimnetz) mit NAPS2.Sdk, ohne Brother-Treiber. Bei Papierstau oder einem toten Gerät
  greift ein Zeitlimit, nichts hängt.
- **Beidseitig** und **einseitig** über den Einzug, dazu **Buch/Glas** (Seite scannen, umblättern, „Weiter“,
  „Fertig“).
- Leere Seiten fallen weg, auch wenn die Vorderseite durchscheint.
- **Texterkennung lokal** mit ocrmypdf und Tesseract (`tessdata_best`, Deutsch und Englisch). Schiefe oder auf dem Kopf
  liegende Seiten werden gerade gerichtet. Es geht nichts ins Internet.
- Vorschau des fertigen PDFs. Das letzte Dokument lässt sich benennen, während das nächste schon scannt. Ohne Namen
  heißt es `JJJJ-MM-TT_NNNN.pdf`, mit Namen `JJJJ-MM-TT Name.pdf`.
- Gerätestatus: USB, Netz, Einzug (Papier, Stau, Deckel) und Tinte.

## Installation und Update

```powershell
.\publish.ps1 -Install    # baut, installiert nach %LOCALAPPDATA%\Programs\Scanpult, Startmenü-Verknüpfung
```

Läuft Scanpult gerade, beendet das Skript die App über den lokalen Endpunkt, ersetzt die Dateien und startet sie neu.

Voraussetzungen auf dem PC: Python 3.13 mit `ocrmypdf` (pip), Tesseract 5 unter `C:\Program Files\Tesseract-OCR` und die
Modelle `deu`, `eng`, `osd` aus `tessdata_best` unter `%LOCALAPPDATA%\Scanpult\tessdata`.

## Fernsteuerung und Protokoll (nur lokal)

- Endpunkt `http://localhost:47811/`, Header `X-Scanpult-Token` (Inhalt von `%LOCALAPPDATA%\Scanpult\control-token`).
- `.\tools\scanpult.ps1 state`, `.\tools\scanpult.ps1 cmd duplex|simplex|platen|book-finish|cancel|show|quit`,
  `.\tools\scanpult.ps1 cmd rename -Id 3 -Name "Rechnung"`, `.\tools\scanpult.ps1 events -Follow`.
- Jeder Knopfdruck, jeder Scan, jedes Ergebnis und jede Statusänderung landet in
  `%LOCALAPPDATA%\Scanpult\events.jsonl`.

## Aufbau

| Pfad | Inhalt |
|---|---|
| `src/Scanpult/Core/` | Gerätestatus, Scannen (NAPS2/eSCL), OCR-Pipeline, Benennung, Fernsteuerung, Ereignisprotokoll |
| `src/Scanpult/ViewModels/` | Ablauf: Warteschlange, Benennen, Buchmodus |
| `prototype/pipeline.py` | Leerseiten, img2pdf, ocrmypdf (wird mit der App ausgeliefert) |
| `prototype/` | Messwerkzeuge: Testvorlage mit Grundwahrheit, Druck, eSCL-Experiment, OCR-Auswertung |
| `tools/make-logo.py` | Logo und App-Icons |
| `notes/` | Bestandsaufnahme, Spezifikationen, Community, Messergebnisse, Vorschlag |

Analyse der Brother-Software: eigene Instanz `brother-drucker-re`, Ordner `C:\Users\danie\workspace\brother-drucker-re`
(lokal, ohne git).
