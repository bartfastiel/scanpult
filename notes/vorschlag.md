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
| Texterkennung | Tesseract (tessdata_best), direkt aufgerufen | lokal, kostenlos, sehr gut bei gedrucktem Text; erzeugt selbst durchsuchbare PDF-Seiten |
| Bild | eigener C#-Code: Leerseiten, Ausrichtung (Tesseract OSD), Geraderichten, Bildverbesserung | wenige Zeilen, keine Abhängigkeit |
| PDF bearbeiten | PDFsharp 6.2.4 (MIT), PdfPig (Apache-2.0) | Zusammenfügen, Drehen, Umsortieren, Text entfernen; Wortpositionen |
| Absturzsicherheit | jeder Gerätezugriff mit Zeitlimit; Tesseract in eigenem Prozess | ein hängender Teil blockiert die App nie |

## Abhängigkeiten, geprüft

- **NAPS2.Sdk** bleibt: ein eigener eSCL-Nachbau ist am Einzug gescheitert (siehe Messergebnisse).
- **CommunityToolkit.Mvvm** bleibt: Quellgeneratoren statt viel Handarbeit, MIT.
- **USB-Erkennung entfernt** (und damit `System.Management`): gescannt wird ausschließlich über das Netz.
- **Python entfernt** (vorher OCRmyPDF, pikepdf, pdfminer.six, Pillow, img2pdf mit eingebettetem Python): Die App ist
  reines .NET, nur Tesseract läuft als eigenes Programm. Die Erkennung ist praktisch gleich gut (siehe
  Messergebnisse) und schneller, die portable Laufzeit wesentlich kleiner.
- **PDFsharp bleibt auf 6.2.4**: ab 6.5 steht es unter AGPL-3.0 mit Lizenzprüfung.
