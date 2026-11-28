# Scanpult

<img src="notes/logo.png" width="96" align="right" alt="Scanpult-Logo" />

Eine kleine Windows-App zum Scannen mit einem Multifunktionsgerät im Heimnetz: Einzug beidseitig oder einseitig,
Vorlagenglas, durchsuchbare PDFs mit Texterkennung auf dem eigenen PC. Entwickelt und getestet mit einem
A3-Tintenstrahl-Multifunktionsgerät, das eSCL (AirScan) spricht. Andere eSCL-Geräte sollten ebenfalls funktionieren,
sind aber nicht getestet.

**Keine Daten ins Internet.** Scanpult spricht nur mit dem Gerät im Heimnetz; die Texterkennung läuft lokal auf dem PC.

![Scanpult mit einer gescannten Rechnung: Liste der Scans, Seitenvorschau, blau umrahmte Datumsangaben](docs/scanpult.png)

<sub>Alle Screenshots zeigen die synthetische Testvorlage aus `testpages/`.</sub>

## Funktionen

- **Beidseitig ∞ / Einseitig ∞** scannt bei jedem Einlegen von selbst, **1×** scannt einmal, **Vom Glas** mit
  Weiterscannen und Fertigstellen für Bücher und Einzelseiten
- Scannen über **eSCL** (HTTP) ohne Herstellertreiber: Papierstau oder Abbruch enden mit Zeitlimit, nichts hängt
- Gerätestatus: Papier im Einzug, Stau, Deckel, Tintenstand (soweit das Gerät ihn meldet); das Gerät wird im Netz
  automatisch gefunden
- **Leere Seiten** werden entfernt, auch wenn die Rückseite durchscheint; **Bildverbesserung** (Papier weiß, Text
  schwarz), schief eingezogene und auf dem Kopf liegende Seiten werden gerade gerückt
- **Texterkennung** (Deutsch, Englisch) schon während des Scans; Ergebnis als durchsuchbares PDF
- Vorschau mit Überblendung zwischen Scan und erkanntem Text; Seiten drehen, löschen, umsortieren
- **Datum aus dem Brief** für den Dateinamen (anklickbare Rahmen in der Vorschau); doppelte Scans werden erkannt
- Texterkennung je Dokument neu ausführen oder entfernen (z. B. bei Handschrift)

## Voraussetzungen

- Windows 11 (x64)
- ein Multifunktionsgerät mit **eSCL/AirScan** im selben Netz wie der PC (WLAN oder Kabel). Viele Geräte, die mit
  „AirPrint“ beworben werden, können das. Gegebenenfalls in der Weboberfläche des Geräts eSCL bzw. AirPrint/AirScan
  einschalten.

## Download und Einrichtung

1. Unter [Releases](https://github.com/bartfastiel/scanpult/releases/latest) die ZIP `Scanpult-<version>-win-x64.zip`
   herunterladen. Sie enthält alles, was nötig ist (auch Texterkennung und Sprachmodelle); es muss nichts installiert
   werden.
2. An einen festen Ort entpacken, z. B. `%LOCALAPPDATA%\Programs\Scanpult`.
3. `Scanpult.exe` starten. Windows warnt beim ersten Start, weil die App nicht signiert ist: „Weitere Informationen“ >
   „Trotzdem ausführen“.
4. Fragt Windows, ob Scanpult in privaten Netzwerken kommunizieren darf: zulassen. Das ist nötig, um das Gerät im
   Heimnetz zu finden.
5. Optional: `Einrichten.ps1` mit Rechtsklick > „Mit PowerShell ausführen“ legt eine Verknüpfung im Startmenü an
   (mit `-Desktop` auch auf dem Desktop).
6. Zahnrad > „Speichert in …“ > „Ändern“: den Ordner für die PDFs wählen.

**Aktualisieren:** Scanpult schließen, den Inhalt des Ordners durch die neue ZIP ersetzen. Einstellungen bleiben
erhalten. **Entfernen:** den Ordner löschen; Einstellungen und Protokoll liegen in `%LOCALAPPDATA%\Scanpult`.

## Bedienung

- **Papier in den Einzug legen** und **Beidseitig** oder **Einseitig** wählen. Der große Teil des Knopfs (∞) scannt
  ab jetzt bei jedem Einlegen von selbst; der kleine Teil (1×) scannt nur dieses eine Mal.
- **Vom Glas:** Seite auflegen, scannen, dann „Weiterscannen“ für die nächste Seite oder „Fertigstellen“.
- Während die Seiten noch einlaufen, startet schon die Texterkennung. Das neue Dokument erscheint links in der Liste;
  rechts kann man es ansehen und benennen, während schon das nächste gescannt wird.
- **Name:** Ins Namensfeld schreiben; ein Klick auf ein blau umrahmtes Datum in der Vorschau setzt es vorn ein
  (`2026-11-28 …`). Der Name wird beim Verlassen des Felds oder mit Strg+S gespeichert.
- **Seiten:** Mit der Leiste unten links blättern, drehen und löschen; bei mehreren Seiten lassen sie sich in der
  Vorschaubild-Leiste per Ziehen umsortieren.
- **Text oder Scan:** Der Regler über der Vorschau blendet zwischen dem Scan und dem erkannten Text über.
- **Löschen:** Papierkorb-Symbol in der Liste (zweimal klicken) oder Entf. Gelöschte Dokumente landen im
  Windows-Papierkorb.
- **Einstellungen** (Zahnrad): Tintenstand, Textsprache, Qualität, leere Seiten entfernen, Bildverbesserung, Ablage.

| Erkannter Text (Regler auf „Text“) | Einstellungen |
|---|---|
| ![Erkannter Text über der Vorschau](docs/scanpult-text.png) | ![Einstellungen mit Tintenstand, Textsprache, Qualität und Ablage](docs/scanpult-einstellungen.png) |

## Wenn etwas nicht klappt

- **Gerät wird nicht gefunden:** PC und Gerät müssen im selben Netz sein; das Gerät muss eingeschaltet sein und
  eSCL/AirScan anbieten. Wurde der Netzwerkzugriff beim ersten Start abgelehnt, in den Windows-Firewall-Einstellungen
  Scanpult für private Netzwerke zulassen.
- **Papierstau oder Deckel offen:** Scanpult zeigt das oben an. Nach dem Beheben einfach neu scannen; nichts muss neu
  gestartet werden.
- **Handschrift ergibt Buchstabensalat:** „Texterkennung ▾“ > „Ohne Text“ entfernt die erkannte Textebene.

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
- Die Umgebungsvariable `SCANPULT_DATA` lenkt Einstellungen und Protokoll in einen anderen Ordner, z. B. für eine
  zweite Instanz mit Testdaten (dann in deren `settings.json` einen anderen `ControlPort` eintragen)

## Aufbau

| Pfad | Inhalt |
|---|---|
| `src/Scanpult/Core/` | Gerätestatus, Scannen (NAPS2/eSCL), Texterkennung (Tesseract), Bildverbesserung, PDF, Datum, Benennung, Fernsteuerung |
| `src/Scanpult/ViewModels/` | Ablauf: Warteschlange, Benennen, Glas-Modus, Automatik |
| `testpages/` | synthetische Testvorlage mit Grundwahrheit (PDF und Druckbilder) |
| `tools/` | Laufzeit bauen, Einrichtung, Fernsteuerung, Testseiten drucken, OCR messen (`OcrCheck`), Lizenzen sammeln |
| `notes/` | Messergebnisse und Entwurf |
| `docs/` | Screenshots |

## Lizenz

MIT, siehe `LICENSE`. Scanpult baut auf vielen Open-Source-Projekten auf, allen voran
[NAPS2](https://github.com/cyanfish/naps2) (Scannen über eSCL) und [Tesseract](https://github.com/tesseract-ocr/tesseract)
(Texterkennung). Danke! Die Übersicht steht in `THIRD-PARTY-NOTICES.md`, die vollständigen Lizenztexte liegen in
`licenses/`; in der App unter Zahnrad > Lizenzen. Nach einer Änderung der Abhängigkeiten
`.\tools\collect-licenses.ps1` ausführen. `publish.ps1` bricht ab, wenn ein Lizenztext fehlt.
