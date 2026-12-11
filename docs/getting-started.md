---
title: Getting started
description: Get PDF Viewer Native for Windows, try it in your browser, or use its engine in your own app.
permalink: /getting-started/
---

# Getting started

PDF Viewer Native is a private, script-free PDF viewer and editor for Windows, with its own
open-source PDF engine. This page tells you where to get each part.

## Get the Windows app

| Where | How |
| --- | --- |
| [Microsoft Store]({{ site.links.store }}) | Recommended. Install it from the Store. Microsoft signs the package, and the Store updates it. |
| [GitHub releases]({{ site.links.releases }}) | For a machine without the Store: `PdfViewer.exe` (portable app) or `PdfViewerSetup.exe` (installer). Windows 10 version 2004 or later, or Windows 11, x64. Needs the [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0). |

GitHub release binaries after v4.3.0 are Authenticode-signed and timestamped with a code signing
certificate from Certum, issued to "Open Source Developer Ramana Reddy Chamakura". v4.3.0 and earlier
used the project's own self-signed certificate, so Windows showed "unknown publisher". A new
certificate still builds its SmartScreen reputation over time, so SmartScreen can show a warning at
first. Each release states the certificate thumbprint. See the
[code signing policy]({{ site.links.repo }}/blob/main/CODE_SIGNING_POLICY.md).

Then read the [features and user guide](features.md).

## Try it in your browser

[Open the web demo]({{ '/demo/' | relative_url }}). The same engine runs in the page as WebAssembly. Nothing is
uploaded.

## Show PDF files in your web page

Use the [web embed SDK](sdk/index.md): a script with an API like the Adobe PDF Embed API, but with no
client ID, no server and no telemetry.

```bash
npm install pdfviewer-embed
```

See the [examples]({{ '/sdk/examples/' | relative_url }}).

## Use the engine in a .NET app

The engine is also a set of NuGet packages (stable since 1.0):

```shell
dotnet add package PdfEngine.Vector.Skia
```

Read [Use the engine as a library](developers.md) and the [API reference]({{ '/api/' | relative_url }}).

## Android

The Android app (version 0.5.1) is [on Google Play](https://play.google.com/store/apps/details?id=io.github.ramanacr.pdfviewer). It reads, fills forms, annotates
(markup, ink, notes, shapes, text boxes and stamps) and saves into the opened file or as a copy.
A Tools sheet brings the Windows app's document tools: pages, forms, passwords, signing and redaction, export to Word, Excel, PowerPoint, text and
images, PDF/A, PDFs from pictures or the camera, OCR on the device, editing text and pictures,
read mode, read aloud, checks, compare and print. It asks for no permission. Not on Android:
signature timestamps and Office files as a source for Create PDF.
Build it from source, or take the APK artifact of the `android.yml` workflow. See [its README]({{ site.links.repo }}/blob/main/src/PdfViewer.Android/README.md).

## Build it yourself

See [Build from source](building.md) and [Architecture](architecture.md).
