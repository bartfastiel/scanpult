# Bestandsaufnahme (28.11.2026)

Nur lesend erhoben, nichts geändert.

## Gerät

- Brother MFC-J5730DW, IP 192.168.1.23, zugleich per **USB** (`VID_04F9&PID_03D5`) und per **Ethernet** angebunden.
- Die Web-Oberfläche ohne Login zeigt Status und Tinte (`/general/status.html`). Am 28.11. war **Cyan fast leer**
  (Balken 3 von etwa 25), M, Y und BK waren gut gefüllt. Andere Seiten verlangen einen Admin-Login.

## Windows-Seite

| Bereich | Stand |
|---|---|
| Warteschlangen | `Brother MFC-J5730DW Printer` (WSD, Standard), `… (Kopie 1)` (USB001). Beide drucken einseitig, in Farbe, auf A4. |
| Scanner | WIA über USB und WSD-Scan über das Netz, beide „OK“ |
| Brother-Software (15.06.2025) | BrLauncher 2.0.17, ControlCenter4 4.6.21 und CSDK 4.3.2, Scanner Driver 1.0.38, Printer Driver 3.3.0, Port Driver 1.5.16, ScannerUtility, BrSupportTools, DeviceDetect, AppLogLib, BrLogRx, HowToGuide |
| Hintergrund | kein Brother-Dienst, kein Autostart, keine geplante Aufgabe |
| Telemetrie | `HKCU\Software\Brother\ControlCenter\4.x\TrackLog`: `GoogleAnalyticsEnable=1`, `GoogleAnalyticsAccepted=0` |
| OCR-Werkzeuge | Tesseract 5.5 (nur `eng`, `osd`), Python 3.13. Es fehlen ocrmypdf, Ghostscript, `deu` |
| Eigene Skripte | keine (`workspace` und `C:\tmp` durchsucht) |
| Scan-Ordner CC4 | `Pictures\ControlCenter4\Scan` ist leer |

## Netzwerk-Ports laut Brother und Community

- TCP 54921: Netzwerk-Scan (Brother-eigenes Protokoll, Antworten wie `+OK 200` oder `-NG 401`)
- UDP 54925: Scan-Taste am Gerät meldet sich am PC („Scan to PC“)
- UDP 161: SNMP (Status, Tinte)
- WSD (HTTP 80, `/WebServices/…`), möglicherweise eSCL (`/eSCL/…`), wird noch geprüft

Die Analyse der Brother-Programme läuft in einer eigenen Instanz `brother-drucker-re`
(`C:\Users\danie\workspace\brother-drucker-re`, bewusst ohne git).
