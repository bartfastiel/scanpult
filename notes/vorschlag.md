# Entwurf und Entscheidungen

## Ziel

Eine kleine Windows-App, die zuverlässig und schnell scannt, sich bei Gerätefehlern nicht aufhängt, lokal eine gute
Texterkennung macht und Benennen und Seitenkorrektur gleich mit erledigt. Sie ersetzt eine umständliche Hersteller-
Software (zwei Programme, eigene Schaltflächen, Hänger bei Papierstau, die nur ein Neustart löste).

## Grundsätze der Oberfläche

- So wenig wie möglich zeigen; nichts erklären, was die Oberfläche selbst zeigt; gesunde Zustände leise, Probleme
  deutlich.
- Nur klickbar, was gerade Sinn ergibt; keine sich widersprechenden Bedienelemente nebeneinander.
- Ruhiges, stabiles Layout: feste Plätze, nichts schiebt andere Elemente weg.
- Zustände mit starken Verben („Scannt beim Einlegen“, „Entfernt leere Seiten“), Aktionen im Imperativ („Scannen“,
  „Fertigstellen“).
- Nichts startet ohne frische Aktion: Der Automatikmodus ist beim Start und nach einem Glas-Dokument immer aus.

## Technik

| Baustein | Wahl | Warum |
|---|---|---|
| App | WinUI 3, .NET 10, CommunityToolkit.Mvvm | nativ, schnell, eine Datei zum Starten |
| Scannen | NAPS2.Sdk mit eSCL | HTTP statt exklusiver USB-Treiber; ausgereift; Zeitlimits und Abbruch |
| Gerätestatus | eSCL ScannerStatus, Statusseite des Geräts | Papier im Einzug, Stau, Deckel, Tinte |
| Texterkennung | OCRmyPDF + Tesseract (tessdata_best) | lokal, kostenlos, sehr gut bei gedrucktem Text |
| PDF bearbeiten | pikepdf, pdfminer.six | kommen mit OCRmyPDF, keine weiteren Abhängigkeiten |
| Absturzsicherheit | jeder Gerätezugriff mit Zeitlimit; OCR in eigenem Prozess | ein hängender Teil blockiert die App nie |

## Abhängigkeiten, geprüft

- **NAPS2.Sdk** bleibt: ein eigener eSCL-Nachbau ist am Einzug gescheitert (siehe Messergebnisse).
- **CommunityToolkit.Mvvm** bleibt: Quellgeneratoren statt viel Handarbeit, MIT.
- **USB-Erkennung entfernt** (und damit `System.Management`): gescannt wird ausschließlich über das Netz.
- In der Pipeline ersetzt: `numpy` (Pillow-Histogramm und Tabelle), `pypdf` (pikepdf), `pypdfium2` (pdfminer.six).
  Die Laufzeit wurde dadurch etwa 55 MB kleiner.
