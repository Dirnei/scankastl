# Proposal

## Why

Scanning with the Brother DS-940DW currently depends on iPrint&Scan, which is unpleasant to use and asks for updates every few days. Tests on 2026-12-30 showed that the scanner reports inserted paper and delivers duplex scans over standard eSCL, by Wi-Fi as well as USB, without any Brother software. So a small shared station can replace it for everyone in the house.

## What Changes

- Add a self-hosted scan station: insert a sheet and both sides are scanned without pressing anything.
- Let the scanner's START/STOP button scan a loaded sheet, for example while automatic scanning is paused.
- Combine sheets inserted shortly after each other into one document.
- Turn each document into a cleaned-up, searchable PDF: straightened, cropped, without blank sides.
- Add a small web UI for phones and PCs: live scanner status, previews, rename, download, delete, finish document, pause scanning.
- Delete documents automatically after a configurable retention period, unless they are marked "keep".
- Ship the station as one container image that talks to the scanner over Wi-Fi.

Out of scope for this change:

- Kubernetes manifests. The operator deploys the image; the project documents what it needs.
- Connecting the scanner by USB.
- Printing (CUPS), which gets its own change.
- Login or user accounts. Anyone who can reach the station on the home network can see and delete every scan.
- Sending documents elsewhere (network folder, Google Drive, Paperless, email).
- The HP OfficeJet or any other scanner.
- Single sheets longer than 14 inches, which the scanner cannot scan in duplex.

## Capabilities

### New Capabilities

- `walkup-scanning`: Detecting inserted paper, scanning it, reacting to the scanner's button, grouping sheets into documents, pausing, and recovering from jams and disconnects.
- `document-processing`: Turning scanned sides into one cleaned-up, searchable PDF without losing pages.
- `scan-library`: The web UI and downloads for viewing scanner status and managing scanned documents.
- `document-retention`: Automatic removal of documents after a configured period, and exempting documents from it.

### Modified Capabilities

None.

## Impact

- **Code**: new .NET 10 service, web UI and tests. The repository contains no application code yet.
- **Dependencies**: Akka.NET with Akka.Streams and Akka.Reminders; SQLite; Magick.NET; Tesseract; qpdf.
- **Systems**: a container host, intended to be the home lab Kubernetes cluster, with one instance, persistent storage and network access to the scanner. The scanner needs a fixed address and permanent power.
- **Privacy**: scans can contain sensitive papers and are visible to everyone on the home network. The station must not be reachable from the internet.
