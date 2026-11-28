# Vorschlag: Scanpult, eine eigene Scan-App für den MFC-J5730DW

Stand 28.11.2026, Entwurf. Die Rückmeldung von `brother-drucker-re` (Protokolle, OCR-Engine, Statuscodes) kann ihn
noch ändern.

## Ziel

Eine kleine WinUI-3-App, die zuverlässig und schnell scannt, sich bei Gerätefehlern nicht aufhängt, lokal ein gutes
OCR macht und Benennen und Seitenkorrektur gleich mit erledigt. Sie ist nur für Daniel privat gedacht. Daten gehen
nicht in die Cloud.

## Heute (Stand 28.11.2026)

Zuerst Brother Utilities öffnen und den Drucker wählen, was nicht immer zuverlässig klappt. Dann ControlCenter4 öffnen,
Reiter „Benutzerdefiniert 1“, dort meist **„Beidseitig DE“** (Scan to OCR, 300 dpi, leere Seiten fallen weg, Ablage im
Scaneingang auf dem NAS mit fortlaufender Nummer). Weitere Schaltflächen sind „Text (OCR)“, „Bild“ und „Einseitig DE“.
Im Zweifel scannt Daniel beidseitig und verlässt sich darauf, dass leere Seiten entfernt werden. Scanpult löst diesen
Ablauf ganz ab, mit einem Programm und ohne Gerätewahl. Es muss nur für dieses eine Gerät funktionieren (MFC-J5730DW,
Business Smart Series, Tinte LC3217 und LC3219XL).

Hinweis: Claude Code darf das NAS nicht ansprechen (Hook). Getestet wird deshalb mit einem lokalen Ordner. Den
Ablageordner trägt Daniel selbst in der App ein.

## Oberfläche (eine Seite)

```
┌ Gerät ───────────────────────────────────────────────┐
│ ● USB bereit   ● Netz bereit (192.168.1.23)          │
│ Tinte  C ▁  M ▇  Y ▇  BK ▇     Papier ok · ADF: 1 Blatt │
└──────────────────────────────────────────────────────┘
 [ Einseitig ]  [ Beidseitig ]  [ Buch/Serie ▸ Weiter | Fertig ]
 Sprache: (•) Auto ( ) Deutsch ( ) Englisch
┌ Letztes Dokument ─────────────┐┌ Seiten ──────────────┐
│ Vorschau (PDF, Textebene      ││ ⟲ ⟳  Zuschnitt:      │
│ einblendbar, unsichere Wörter ││ A4 · A4 quer · A5 ·  │
│ markiert)                     ││ Auto · frei          │
│ Name: [2026-11-28_007      ]  ││ Seite löschen/sortier│
└───────────────────────────────┘└──────────────────────┘
 Warteschlange: #008 wird gescannt … #007 OCR fertig
```

- Ein **Assistent** führt zum Zustand „bereit“: Gerät gefunden? Deckel zu? Papier im Einzug? Fehler wie Papierstau
  erscheinen im Klartext mit dem nächsten Schritt.
- **Einseitig und beidseitig** über den Einzug. **Buch/Serie** mit dem Vorlagenglas: scannen, umblättern, „Weiter“
  und am Ende „Fertig“ ergeben ein gemeinsames PDF.
- **Weiterarbeiten während der Verarbeitung:** Das nächste Dokument läuft schon, während du das vorige ansiehst,
  korrigierst und benennst. Ohne Namen bleibt der generische Name (`JJJJ-MM-TT_NNN.pdf`, fortlaufend, Ablageordner
  einstellbar).
- **Leere Seiten entfernen** (Standard an): Die Rückseiten beim Beidseitig-Scan fallen weg. Weggefallene Seiten
  zeigt die Vorschau ausgegraut an, damit du sie mit einem Klick zurückholen kannst.
- **Seiten drehen und zuschneiden** pro Seite (Vorlagen A4, A4 quer, A5, automatische Randerkennung oder frei). Das
  geschieht auf den Rohbildern vor dem OCR, damit Textebene und Seite zusammenpassen.

## Technik

| Baustein | Wahl | Warum |
|---|---|---|
| App | WinUI 3, .NET 10, CommunityToolkit.Mvvm wie RomanCalculator (`workspace\winapp`) | bekannter Stack, Native-AOT-Publish vorhanden |
| Scannen | **NAPS2.Sdk** (LGPL, für privat unproblematisch) mit WIA (USB und Netz) und eSCL, falls das Gerät es kann. Das Brother-Protokoll auf 54921 nur, wenn die Analyse es nahelegt. | ausgereift, C#, unterstützt ADF und Duplex über WIA |
| Absturzsicherheit | Scannen in einem **eigenen Worker-Prozess** (NAPS2 bietet das). Jeder Gerätezugriff mit Timeout und Abbruch, nie im UI-Thread. Hängt ein Treiber, beendet die App nur diesen Worker (eine PID) und startet ihn neu. | Genau das fehlt heute: Abschießen oder Windows neu starten. |
| Gerätestatus | USB über PnP-Präsenz, Netz über SNMP (Printer-MIB und Brother-MIB, nur lesen), dazu `status.html` und eSCL-ScannerStatus, alle 5 s parallel mit Timeout | Tinte, Papierstau, Deckel, ADF leer |
| OCR | **ocrmypdf + Tesseract** mit `tessdata_best` für `deu` und `eng`, dazu `--rotate-pages --deskew`. Die Sprache wird automatisch erkannt: Seite 1 kurz mit `deu+eng` lesen, die Sprache am Text bestimmen und mit dem passenden Modell sauber erkennen. | lokal, kostenlos, sehr gut bei gedrucktem Text. PaddleOCR oder Surya bleiben Plan B, falls die Qualität nicht reicht. |
| OCR-Kontrolle | Konfidenz je Wort aus dem hOCR, unsichere Wörter in der Vorschau markiert, Textebene ein- und ausblendbar | Du siehst sofort, ob das OCR taugt. |
| PDF | PDF/A mit Textebene. Die Seitengröße folgt dem Zuschnitt, also gemischt A4, A5 und quer. | |

Kosten: 0 €, alles Open Source. Nötig sind ocrmypdf (pip), Ghostscript und die Tesseract-Modelle `deu` und `eng`
(`tessdata_best`).

## Schritte

1. **Analyse abwarten** (`brother-drucker-re`). Danach zusammen eine Sitzung mit Mitschnitt: ControlCenter4 scannt,
   `pktmon` filtert auf 192.168.1.23, dazu Process Monitor und eine Bildschirmaufnahme. Nur mit dir, nach deinem Ja.
2. **Prototyp ohne Oberfläche:** ein Kommandozeilenprogramm, das über WIA einseitig und beidseitig scannt, ocrmypdf
   aufruft und den Status liest. Daran messen wir die OCR-Qualität an deinen echten Dokumenten.
3. **App v1:** Gerätestatus, die drei Scan-Modi, Vorschau und Benennen, Warteschlange.
4. **App v2:** Drehen und Zuschneiden, OCR-Kontrolle.
5. Später: Verschieben und Ablage, PDF-Bearbeitung.

## Reverse Engineer Anything (REA)

REA ist ein Projekt eines Drittanbieters (MCP-Server, CLI und Skill), das Disassembler wie Ghidra, IDA und Hopper an
den Agenten anbindet. Für unseren Fall bringt es wenig: Viel von ControlCenter4 dürfte .NET sein, und dafür reicht
`ilspycmd`. Wo ein Disassembler nötig ist, kann die RE-Instanz Ghidra direkt nutzen. Einen viral verbreiteten
MCP-Server mit weitreichenden Rechten installiere ich nicht ungeprüft.
