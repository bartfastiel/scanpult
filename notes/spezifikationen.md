# MFC-J5730DW: Technische Daten für Scanpult

Quellen: Brother-Datenblatt (DE) und Online-Benutzerhandbuch, Technische Daten (abgerufen am 28.11.2026). Am Gerät
selbst per eSCL bestätigte Werte sind mit ✔ markiert.

## Scanner

| Merkmal | Wert |
|---|---|
| Vorlagenglas | nur A4 (Scanfläche 213,9 × 295 mm), A3 nur beim Drucken |
| ADF | 50 Blatt, 64–90 g/m², 105–215,9 × 148–355,6 mm (Langpapier bis 900 mm) |
| ADF-Duplex | **ja, ein Durchlauf (Dual-CIS)**, bis A4/Legal ✔ (eSCL: Duplex) |
| Auflösung | Glas bis 1200 × 2400 dpi, ADF bis 600 × 600 dpi, eSCL 100–600 dpi ✔, WIA höchstens 1200 dpi |
| Farbtiefe | Eingang 48 Bit (einseitig) bzw. 30 Bit (Duplex), Ausgabe 24 Bit; Grau 8 Bit |
| Tempo | ADF bis 14 Seiten/min |
| Schnittstellen | TWAIN, WIA, WSD-Scan, **eSCL 2.62** ✔ (PDF/JPEG, ScannerStatus mit AdfState) |

## Gerät

| Merkmal | Wert |
|---|---|
| Anschlüsse | USB 2.0 Hi-Speed, LAN 10/100, WLAN b/g/n, Wi-Fi Direct, kein NFC |
| Druck | 22/20 S/min, Duplex nur bis A4, 2 × 250 Blatt bis A3, Mehrzweckfach 100 Blatt, keine PCL/PS-Emulation |
| Tinte | LC3217 je 550 Seiten; LC3219XL BK 3000, C/M/Y je 1500 Seiten (ISO/IEC 24711) |
| Display, Speicher | 3,7″-Touchscreen, 256 MB |
| Verwaltung | Web Based Management, SNMPv1/v2c/v3, BRAdmin |
| Markteinführung | etwa Anfang 2017 |

## Folgen für Scanpult

- Duplex nur über den Einzug, Buch- und Serienmodus nur über das Glas (höchstens A4).
- Für Duplex über das Netz eSCL nutzen, über USB WIA (die Duplex-Fähigkeit des WIA-Treibers wird noch getestet).
- Ein Duplex-Scan hat weniger Farbtiefe. Für Textdokumente mit OCR spielt das keine Rolle.
