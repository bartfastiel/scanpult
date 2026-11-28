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

Unter *Releases* liegt eine portable ZIP für Windows 11 (x64) mit allem, was nötig ist (Texterkennung
Tesseract, Sprachmodelle). Entpacken, `Einrichten.ps1` ausführen oder `Scanpult.exe` starten. Siehe `tools/LIESMICH.txt`.

## Selbst bauen

```powershell
.\tools\make-runtime.ps1      # portable Laufzeit: Tesseract und Sprachmodelle
.\publish.ps1 -Zip            # App bauen, Laufzeit beilegen, dist\Scanpult-<version>-win-x64.zip
.\publish.ps1 -Install        # nach %LOCALAPPDATA%\Programs\Scanpult installieren (aktualisiert eine laufende App)
```

Voraussetzungen zum Bauen: .NET 10 SDK, Tesseract 5 (für `make-runtime.ps1`), Modelle `deu`, `eng`, `osd` aus
`tessdata_best` unter `%LOCALAPPDATA%\Scanpult\tessdata`.

Texterkennung messen: Testseiten drucken (`.\tools\print-testpages.ps1`), scannen, dann
`dotnet run -c Release --project tools\OcrCheck -- testpages\scanpult-testseiten.truth.txt <Seitenbilder>`.

## Fernsteuerung und Protokoll (nur lokal)

- Endpunkt `http://localhost:47811/`, Header `X-Scanpult-Token` (Inhalt von `%LOCALAPPDATA%\Scanpult\control-token`),
  z. B. `.\tools\scanpult.ps1 state`, `.\tools\scanpult.ps1 events -Follow`
- Jeder Knopfdruck, jeder Scan und jedes Ergebnis landet in `%LOCALAPPDATA%\Scanpult\events.jsonl` (ohne
  Dokumentinhalte)

## Aufbau

| Pfad | Inhalt |
|---|---|
| `src/Scanpult/Core/` | Gerätestatus, Scannen (NAPS2/eSCL), Texterkennung (Tesseract), Bildverbesserung, PDF, Datum, Benennung, Fernsteuerung |
| `src/Scanpult/ViewModels/` | Ablauf: Warteschlange, Benennen, Glas-Modus, Automatik |
| `testpages/` | synthetische Testvorlage mit Grundwahrheit (PDF und Druckbilder) |
| `tools/` | Laufzeit bauen, Einrichtung, Fernsteuerung, Testseiten drucken, OCR messen (`OcrCheck`) |
| `notes/` | Messergebnisse und Entwurf |

## Lizenz

MIT, siehe `LICENSE`. Scanpult baut auf vielen Open-Source-Projekten auf. Die Übersicht steht in
`THIRD-PARTY-NOTICES.md`, die vollständigen Lizenztexte liegen in `licenses/`; in der App unter Zahnrad > Lizenzen.
Nach einer Änderung der Abhängigkeiten `.\tools\collect-licenses.ps1` ausführen. `publish.ps1` bricht ab, wenn ein
Lizenztext fehlt.
