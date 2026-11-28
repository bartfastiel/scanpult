# Third-party components

Scanpult itself is MIT licensed (see LICENSE). Thanks to everyone behind the projects below. The app and the portable
build use these components, each under its own license; the license texts ship with the components (NuGet packages,
`runtime\tesseract`).

| Component | License | Source |
|---|---|---|
| .NET runtime (incl. System.Drawing.Common) | MIT | https://github.com/dotnet/runtime |
| Windows App SDK / WinUI 3 | MIT | https://github.com/microsoft/WindowsAppSDK |
| CommunityToolkit.Mvvm | MIT | https://github.com/CommunityToolkit/dotnet |
| NAPS2.Sdk, NAPS2.Images.Gdi, NAPS2.Escl (Ben Olden-Cooligan and contributors) | LGPL-2.1-or-later | https://github.com/cyanfish/naps2 |
| PDFsharp 6.2.4 (empira Software GmbH and contributors) | MIT | https://github.com/empira/PDFsharp |
| PdfPig (UglyToad and contributors) | Apache-2.0 | https://github.com/UglyToad/PdfPig |
| Tesseract OCR | Apache-2.0 | https://github.com/tesseract-ocr/tesseract |
| Leptonica and image libraries inside the Tesseract build (libpng, libjpeg, libtiff, zlib, …) | BSD-2-Clause and their own permissive licenses | http://www.leptonica.org |
| tessdata_best (deu, eng, osd) | Apache-2.0 | https://github.com/tesseract-ocr/tessdata_best |

The LGPL libraries (NAPS2) are used unmodified as separately replaceable DLLs.

The test pages in `testpages/` are synthetic; their PDF embeds subsets of the Windows fonts Arial, Times New Roman and
Consolas.

Ideas and protocol knowledge: sane-airscan (eSCL device quirks), the eSCL/AirScan protocol as documented by the
Mopria Alliance and the open-source community.
