# Third-party components

Scanpult itself is MIT licensed (see LICENSE). Thanks to everyone behind the projects below. The app and the portable
build use these components, each under its own license; the license texts ship with the components (NuGet packages,
`runtime\python\Lib\site-packages\*.dist-info`, `runtime\tesseract`).

| Component | License | Source |
|---|---|---|
| .NET runtime | MIT | https://github.com/dotnet/runtime |
| Windows App SDK / WinUI 3 | MIT | https://github.com/microsoft/WindowsAppSDK |
| CommunityToolkit.Mvvm | MIT | https://github.com/CommunityToolkit/dotnet |
| NAPS2.Sdk, NAPS2.Images.Gdi, NAPS2.Escl (Ben Olden-Cooligan and contributors) | LGPL-2.1-or-later | https://github.com/cyanfish/naps2 |
| Python (embeddable distribution) | PSF License | https://www.python.org |
| OCRmyPDF (James R. Barlow and contributors) | MPL-2.0 | https://github.com/ocrmypdf/OCRmyPDF |
| pikepdf | MPL-2.0 | https://github.com/pikepdf/pikepdf |
| QPDF (inside pikepdf) | Apache-2.0 | https://github.com/qpdf/qpdf |
| pdfminer.six | MIT | https://github.com/pdfminer/pdfminer.six |
| img2pdf | LGPL-3.0-or-later | https://gitlab.mister-muffin.de/josch/img2pdf |
| Pillow | MIT-CMU (HPND) | https://github.com/python-pillow/Pillow |
| other OCRmyPDF dependencies (rich, pluggy, pydantic, lxml, fpdf2, uharfbuzz, …) | MIT / BSD / Apache-2.0 / LGPL | see their `*.dist-info` |
| Tesseract OCR | Apache-2.0 | https://github.com/tesseract-ocr/tesseract |
| Leptonica (inside Tesseract) | BSD-2-Clause | http://www.leptonica.org |
| tessdata_best (deu, eng, osd) | Apache-2.0 | https://github.com/tesseract-ocr/tessdata_best |

The LGPL libraries are used unmodified as separately replaceable files (NAPS2 DLLs; img2pdf as a Python package).

Ideas and protocol knowledge: sane-airscan (eSCL device quirks), the eSCL/AirScan protocol as documented by the
Mopria Alliance and the open-source community.
