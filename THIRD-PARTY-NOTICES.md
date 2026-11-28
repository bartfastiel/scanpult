# Third-party components

Scanpult itself is MIT licensed (see LICENSE). The portable build bundles these components, each under its own license:

| Component | License | Source |
|---|---|---|
| .NET runtime, Windows App SDK (WinUI 3) | MIT | https://github.com/dotnet/runtime, https://github.com/microsoft/WindowsAppSDK |
| CommunityToolkit.Mvvm | MIT | https://github.com/CommunityToolkit/dotnet |
| NAPS2.Sdk, NAPS2.Images.Gdi, NAPS2.Escl | LGPL-2.1-or-later (NAPS2.Wia: MIT) | https://github.com/cyanfish/naps2 |
| System.Management | MIT | https://github.com/dotnet/runtime |
| Python (embeddable) | PSF License | https://www.python.org |
| OCRmyPDF | MPL-2.0 | https://github.com/ocrmypdf/OCRmyPDF |
| pikepdf | MPL-2.0 | https://github.com/pikepdf/pikepdf |
| img2pdf | LGPL-3.0-or-later | https://gitlab.mister-muffin.de/josch/img2pdf |
| pypdf | BSD-3-Clause | https://github.com/py-pdf/pypdf |
| pypdfium2 / PDFium | Apache-2.0 / BSD-3-Clause | https://github.com/pypdfium2-team/pypdfium2 |
| Pillow | MIT-CMU (HPND) | https://github.com/python-pillow/Pillow |
| NumPy | BSD-3-Clause | https://github.com/numpy/numpy |
| pdfminer.six, rich, pluggy, pydantic and other OCRmyPDF dependencies | MIT / BSD / Apache-2.0 | see each package's metadata in runtime\python\Lib\site-packages |
| Tesseract OCR (incl. Leptonica and bundled DLLs) | Apache-2.0 (Leptonica: BSD-2-Clause) | https://github.com/tesseract-ocr/tesseract |
| tessdata_best (deu, eng, osd) | Apache-2.0 | https://github.com/tesseract-ocr/tessdata_best |

The LGPL libraries are used as unmodified, separately replaceable files (NAPS2 DLLs; img2pdf as a Python package).

"Brother" and "MFC-J5730DW" are trademarks of Brother Industries, Ltd. Scanpult is an independent project and is
not affiliated with or endorsed by Brother. It talks to the device through the open eSCL (AirScan) protocol.
