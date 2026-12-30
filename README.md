# Scankastl

Insert paper, get a PDF. Scankastl turns a network scanner into a scan station for the whole household, without drivers or the manufacturer's software.

![A document being scanned](docs/screenshot.png)

- **Scans by itself.** Insert a sheet and both sides are scanned. Sheets inserted within 20 seconds become one PDF.
- **Searchable PDFs.** Pages are straightened and cropped, and their text is recognised (German and English by default).
- **Any device.** View, rename, download and delete documents in the browser of a phone or PC. The page is in English and German.
- **Cleans up.** Documents are deleted after 30 days, so download what you want to keep.
- **Stays at home.** Everything runs in one container, and nothing is sent to the internet.

> [!WARNING]
> There is no login. Everyone who can open the page can see and delete all scans. Use it only in a network you trust and never expose it to the internet.

## Getting started

You need Docker and a [supported scanner](#supported-scanners) in your network.

```sh
docker run -d --name scankastl -p 8080:8080 -v scankastl:/data \
  -e Scankastl__Scanner__Address=https://<scanner address> \
  -e TZ=Europe/Vienna --stop-timeout 60 \
  ghcr.io/dirnei/scankastl
```

Open `http://localhost:8080` and insert a sheet.

All settings, the scanner's START/STOP button, Kubernetes and backups are described in the [deployment guide](docs/deployment.md).

## Supported scanners

Scankastl needs no drivers. It uses eSCL (also called AirScan or AirPrint scanning), which most network scanners support. The scanner must have:

- a document feeder that scans both sides
- eSCL over HTTPS

So far only the **Brother DS-940DW** has been tested. The optional START/STOP button uses a protocol of Brother scanners.

## Development

You need the .NET 10 SDK.

```sh
dotnet test tests/Scankastl.Tests
```

Tests that need Tesseract, qpdf and pdftotext, or Chrome or Edge, are skipped if those are missing.

## Simulated Scanner

To run Scankastl without a scanner, start the simulator and use `https://127.0.0.1:8443` as the scanner's address:

```sh
dotnet run --project src/Scankastl.Simulator
curl -X POST http://localhost:5080/paper/loaded   # inserts a sheet
```

Requirements and design decisions are in [`openspec`](openspec).

## License

[GNU Affero General Public License v3.0](LICENSE). The bundled font Atkinson Hyperlegible Next is licensed under the [SIL Open Font License](src/Scankastl/wwwroot/font/OFL.txt).
