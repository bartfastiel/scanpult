# Community und Schnittstellen (Recherche 28.11.2026)

Quelle ist eine Web-Recherche ohne Gerätekontakt. **(?)** markiert Unbestätigtes.

## Kernaussagen für Scanpult

- **eSCL:** Laut sane-airscan unterstützt der MFC-J5730DW eSCL und WSD. Windows hat ebenfalls ein eSCL-Gerät
  angelegt. Ob Duplex über die ADF per eSCL geht, ist öffentlich nicht bestätigt **(?)**. Das ist der wichtigste
  erste Test.
- **NAPS2.Sdk / NAPS2.Escl** (NuGet 1.6.1, 14.11.2026, .NET 8 und 10): WIA, TWAIN und eSCL. Der NAPS2-Entwickler
  hält den Brother-WIA-Treiber für unzuverlässig. Daher eSCL bevorzugen.
- **Status per SNMP:** Das Feldmodell der Python-Bibliothek `bieniu/brother` (Home Assistant) übernehmen: Tinte
  C/M/Y/K in %, Zähler, Status, Papierstau, kein Papier, Tür offen, Tinte fast leer. Brother-Zähler liegen kodiert
  unter `1.3.6.1.4.1.2435.2.3.9.4.2.1.5.5.8`. Bei manchen Modellen meldet SNMP pauschal 50 % Tinte. Deshalb
  gegenprüfen mit `/etc/mnt_info.csv`, falls vorhanden **(?)**: Modell, Firmware, Tinte in %, Zähler, die letzten
  10 Fehler.
- **Scan-Taste am Gerät:** Die Anmeldung läuft per SNMP-SET (`1.3.6.1.4.1.2435.2.3.9.2.11.1.1.0`), das Ereignis
  kommt per UDP 54925. Das kommt später. Referenz: brother-mfc.sourceforge.net/network.html, brother-scand.
- **VueScan** (kommerziell) hat einen eigenen Treiber genau für dieses Modell. Damit lässt sich gegenprüfen, ob die
  Hardware Duplex kann.

## Sicherheit

Rapid7 hat im Juni 2025 acht CVEs gemeldet (CVE-2024-51977 bis -51984). Die schwerste ist CVE-2024-51978:
Aus der Seriennummer lässt sich das Standard-Admin-Passwort ableiten. Der MFC-J5730DW steht mit Firmware-Update in
der Liste. Empfehlung: Admin-Passwort ändern und Firmware aktualisieren, beides nur durch Daniel. Scanpult braucht
keine Admin-Zugangsdaten.

## KI und Firmware

Nichts speziell für dieses Modell. Ideen liefern paperless-gpt (LLM-Titel und -Tags) und ScanButler (Dateiname
aus OCR-Text plus Datum). Eigene Firmware: nicht gefunden.

## Links

- https://github.com/alexpevzner/sane-airscan
- https://www.nuget.org/packages/NAPS2.Escl · https://sourceforge.net/p/naps2/tickets/487
- https://github.com/bieniu/brother · https://www.home-assistant.io/integrations/brother/
- https://mibs.observium.org/mib/BROTHER-MIB/tables · https://github.com/saper-2/BRN-Printer-sCounters-Info
- https://brother-mfc.sourceforge.net/network.html · https://github.com/rumpeltux/brother-scand
- https://www.rapid7.com/blog/post/multiple-brother-devices-multiple-vulnerabilities-fixed/
- https://www.hamrick.com/vuescan/brother_mfc_j5730dw.html
- https://github.com/icereed/paperless-gpt
