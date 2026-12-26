# Omnia Local

[Türkçe](README.md) | **English**

A Windows toolbox that processes your files on your own computer. It brings video downloading, file conversion, PDF editing, speech-to-text, OCR and translation together in one interface. The user interface is in Turkish.

Files you convert, edit, OCR or transcribe are not uploaded to any server. The internet is used only to download videos, to install and update tools and models, and to send text to a translation service if you have set one up.

![Convert page: three files of different types with their target formats](docs/images/donustur.png)

## Features

- **Download:** video or audio, subtitles and playlists from sites supported by yt-dlp.
- **Convert:** documents, PDFs, images, video, audio, e-books and archives, in batches; AI image upscaling (2×, 3× or 4×) with Real-ESRGAN.
- **PDF:** merge, split, compress, encrypt, watermark, PDF/A and repair. The editor supports text, signatures, highlights, notes, form filling and permanent redaction.
- **Speech to text:** transcripts and subtitles with Whisper, on the GPU when it supports Vulkan.
- **OCR:** text from images, scanned PDFs, the clipboard or a screen capture.
- **Translate:** images, text and video subtitles through DeepL or LibreTranslate.
- **Windows context menu:** convert a file by right-clicking it, without opening the app.

| PDF editor | OCR |
|---|---|
| ![PDF editor with its toolbar and an open document](docs/images/pdf-duzenleyici.png) | ![OCR page with a scanned document and the extracted text](docs/images/ocr.png) |

## Tech stack

| Layer | Technologies |
|---|---|
| Backend | C#, .NET 10, ASP.NET Core Minimal API, Serilog |
| Frontend | React 19, TypeScript, Vite, pdf.js, pdf-lib |
| In-process libraries | Whisper.net (Vulkan), Magick.NET, Markdig |
| External tools | yt-dlp, FFmpeg, qpdf, 7-Zip, Ghostscript, Tesseract, LibreOffice, Calibre, Real-ESRGAN |

## How it works

- **One desktop process:** the backend serves the built React app and runs from the system tray, without a console window. A mutex and a named pipe keep it to a single instance.
- **Job queue:** long tasks go through a `Channel`-based queue with a configurable concurrency limit. Progress reaches the browser live over Server-Sent Events, and cancelling a job ends its whole process tree.
- **Safe process calls:** user input never passes through a shell. External tools receive their arguments through `ArgumentList`.
- **Verified downloads:** tools that Omnia installs itself are checked against a SHA-256 hash.
- **API protection:** in local mode the server listens only on `127.0.0.1`. Requests that change something need a custom header, which blocks calls from other websites.
- **Server mode:** optional access from other devices, with a PBKDF2-hashed password and cookie sessions. It can run as a Windows Service.

### Source layout

| Path | Contents |
|---|---|
| `src/Omnia/Jobs` | Job queue and live progress |
| `src/Omnia/Tools` | External tool detection, installation and process handling |
| `src/Omnia/Download`, `Convert`, `Pdf`, `Transcribe`, `Ocr`, `Translate` | One module per feature |
| `web/src/pages`, `web/src/components` | React pages and shared components |
| `web/src/pdf` | PDF editor |

## Getting started

There is no prebuilt installer, so the app is built from source. You need 64-bit Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Node.js 20+](https://nodejs.org).

```powershell
git clone https://github.com/GokmenArdali/omnia-local.git
cd omnia-local
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
```

When the build finishes, open the **`Omnia.lnk`** shortcut in the project root. On first launch, install missing tools such as FFmpeg from the **Araçlar** (Tools) page.

Settings, command-line options and server setup are described in the [Turkish README](README.md).

## Status

This is a personal project. These parts have not been tested end to end yet: server mode, e-book conversion with Calibre, Word (docx) conversion with LibreOffice, and translation with a real DeepL account.

## Responsible use

Download only content that you own or have the right to download. You are responsible for respecting copyright and the terms of the sites you use.

## License

The code is released under the [MIT License](LICENSE). The external tools are not included in this repository, and each has its own license.
