# Design

## Context

See proposal.md for the motivation. The repository is empty apart from OpenSpec.

Measured with the real scanner on 2026-12-30:

- The DS-940DW answers eSCL 2.63, over USB and over Wi-Fi. In Wi-Fi mode its USB port only offers the memory card, so the two cannot be combined.
- `AdfState` reports `ScannerAdfEmpty`, `ScannerAdfLoaded` and `ScannerAdfJam`. A jam cleared by itself after the cover was opened and closed.
- `POST /eSCL/ScanJobs` with duplex, RGB24, 300 dpi and JPEG returned `201` and a relative `Location`. `NextDocument` returned front, back, then `404`, with 3 to 4.5 MB per side.
- Over Wi-Fi, a duplex sheet took about 22 seconds and a status request 1.1 seconds in the morning. After a probable firmware change the same day it was about 14 and 0.2 seconds.
- **HTTPS is required over Wi-Fi.** Plain HTTP answers with a fixed, wrong `AdfState` (`ScannerAdfProcessing`). The certificate is not issued by a trusted authority.
- **Requests must arrive in one piece.** A job request whose headers and body were sent separately was dropped without an answer; the same request sent at once worked.
- Answers may be chunked and the connection may stay open, depending on firmware.
- After a restart the scanner needed at least 40 seconds to answer again.
- Reported limits: feeder capacity 1, 100 to 600 dpi, duplex length up to 14 inches (4200 units of 1/300 inch).
- Pages had slight tilt and thin grey edges.
- **Button**: after registering over SNMP and selecting the station under Scan to PC on the scanner's web page, START/STOP with paper loaded sent a UDP message, repeated about 2 seconds later without a sequence number. With an empty feeder, and for the other three buttons, nothing was sent. An eSCL scan right after a press worked.
- **WS-Scan must not be used**: a subscription request crashed the scanner's WS-Scan service until it was restarted, twice.

Not yet verified: whether the scanner's web server stays usable for hours, and how a scan area longer than the sheet is returned.

## Goals / Non-Goals

**Goals:**

- One deployable .NET service that owns scanning, processing, storage, web UI and retention.
- Actors own state and decisions; streams move and transform data.
- Any crash or restart leaves a state from which work can continue.
- Everything can be developed and tested without the scanner.

**Non-Goals:**

- More than one scanner or service instance. There is no Akka cluster.
- A general scanning framework or a SANE integration.
- Internet exposure, TLS for the web UI and authentication.

## Decisions

### 1. Talk eSCL directly over Wi-Fi

A typed `HttpClient` implements the few eSCL calls needed: capabilities, status, create job, next document and delete job. The scanner address is configurable. HTTPS is the default, and plain HTTP is accepted only for the simulator.

The scanner's certificate is accepted without a trusted issuer, for this client only. Job requests are buffered so that headers and body leave in one write, which a test checks on the wire.

Alternatives: USB through `ipp-usb` is faster but ties the station to one machine and needs USB access from the container. SANE with `sane-airscan` adds a layer and makes paper detection harder. Brother's Linux driver is x86-only.

### 2. One container image

The image contains the service, Tesseract with German and English data, and qpdf. It runs as a non-root user and keeps all state under `/data`. The operator writes the Kubernetes manifests; `docs/deployment.md` lists the requirements:

- exactly one instance, with the old one stopped before a new one starts
- a persistent volume on local or block storage, because SQLite locking is unreliable on many network file systems
- outgoing access to the scanner on TCP 443 and, for the button, UDP 161
- for the button, incoming UDP at an address the scanner can reach
- at least 60 seconds to shut down, so a running sheet can finish

Liveness and readiness do not depend on the scanner. A scanner that is switched off must not cause restarts.

### 3. Actors own state

- **ScannerActor** (one instance): the only component that talks to the scanner. States: Disconnected, Empty, Settling, Scanning, Attention, and WaitingForEmpty. WaitingForEmpty covers startup, resume and failed scans, so a loaded sheet is never scanned twice by accident. Pause is a flag next to the state. It checks free storage before each scan.
- **IntakeActor** (one instance): owns the open document, the grouping timer and the "finish" command. It suspends the timer while a sheet needs attention.
- **DocumentActor** (one per document, created on demand by a parent actor that routes by document id): owns the lifecycle from open through processing to ready, partly processed, or failed. It handles rename, retry, delete and expiry. Its state is in the database, so the actor is small and stays until the document is removed.

Scan HTTP calls run outside the actor's message handling and report back with messages, so status and pause stay responsive. A pause during a scan takes effect after that sheet.

### 4. The button is an optional extra trigger

**ButtonActor** registers the station with Brother's Scan to PC protocol: an SNMPv1 set request with community `internal`, a lease of 360 seconds, renewed every 120 seconds. It listens on UDP 54925, accepts messages only from the scanner's address, and ignores repeats within 5 seconds.

A press asks ScannerActor to scan the loaded sheet. This also works when paused and in WaitingForEmpty, but never while scanning or after a jam that has not been cleared. The actor starts only when an address is configured at which the scanner can reach the station, since a pod does not know that address itself.

The protocol is undocumented and was learned from the open-source project openskey. Walk-up scanning must therefore never depend on it.

### 5. Streams move data

- **Status stream**: a tick source of one second polls over one connection that stays open the scanner with at most one request in flight, drops unchanged results and sends changes to ScannerActor. It pauses during a scan and restarts with backoff when the scanner is unreachable.
- **Page stream**: a queue of page ids feeds straighten, crop and text recognition. Images are loaded inside the stage, never queued. Parallelism is configurable and defaults to 1, because an uncompressed A4 page at 300 dpi takes about 26 MB. A failing page is retried once and then falls back to its original image, so one bad page never stops the stream.
- **Event stream**: a broadcast hub sends changes to all browsers. Slow browsers are disconnected instead of slowing the station, and reload the full state after reconnecting.

A running stream is lost on restart. Pending page ids are therefore derived from the database at startup and queued again.

### 6. SQLite and files as the source of truth

One SQLite database holds documents and pages. Files live under `/data/documents/{documentId}/` as originals, processed pages, previews and the final PDF. File names come from ids, never from user input.

Order of writes: write to a temporary file, flush, rename, then commit the database row. A sheet is added in one transaction only after both sides are stored. At startup, files without a row are removed.

Originals are kept until the document is removed. This costs about 7 MB per sheet, but makes retries possible.

Alternative: Akka.Persistence with event sourcing. The UI needs queryable lists, so it would require projections for little benefit.

### 7. Image processing and PDF

- **Magick.NET** straightens and crops, and creates previews.
- **Tesseract** (command line) turns each processed page into a one-page PDF with a text layer. Default languages are `deu+eng`.
- **qpdf** (command line) joins the pages.

Each tool has a timeout and is called with an argument list, not a shell string. Alternative: OCRmyPDF does most of this in one step, but works on whole documents, adds Python, and makes per-page recovery harder.

Both sides of every sheet are kept, even empty ones, so that nothing scanned is missing. Cropping and rotation are skipped when no reliable edge or angle is found.

### 8. Retention with Akka.Reminders

When a document closes, DocumentActor stores the removal date in SQLite and schedules one durable reminder with a key derived from the document id. The handler checks the stored date before acting, then acknowledges, so duplicate or outdated reminders are harmless.

Removal marks the row as deleting, deletes files while ignoring missing ones, then deletes the row. The database is authoritative: at startup the service resumes interrupted removals and schedules reminders that are missing. That covers a crash between saving the date and scheduling the reminder.

Akka.Reminders runs in local mode, which its documentation supports for single-node applications without sharding. A resolver maps reminders to the parent of the document actors. Reminders use `Akka.Reminders.Sqlite` in a separate database file. The older `Akka.Reminders.Sql` package is retired and must not be used.

Alternatives: a cluster of one node with sharding adds a slow start and configuration without a benefit for one instance. A daily cleanup job is simpler. Reminders were chosen because they fit the per-document actor model and the preferred stack.

### 9. Small web UI without a frontend build

ASP.NET Core minimal APIs serve static HTML, CSS and plain JavaScript. The page is in German and English: it follows the browser and can be switched. All texts are in `texts.js`. Live updates use server-sent events fed by the event stream, since the browser only needs one-way updates. A regular heartbeat keeps the connection alive through an ingress. Commands are normal HTTP requests.

Alternatives: Blazor Server keeps a circuit per phone and reconnects poorly after sleep. A JavaScript framework adds a second toolchain for a handful of views.

Requests that change something are rejected when their `Origin` does not match the station's own host. Behind an ingress, the host comes from the forwarded headers of configured proxies. Document ids are random GUIDs.

### 10. Fake scanner for development

A small eSCL simulator serves the observed status and capability shapes with generated sample pages. It can simulate paper, jams, disconnects, missing sides, split-request drops, chunked answers and button messages. Real scans must not be committed, because they contain personal data.

## Risks / Trade-offs

- [The scanner switches itself off when idle] → A 3-hour test runs before the first release. If it switches off, Auto Power Off must be changed on the scanner. If that is impossible, revisit the walk-up concept.
- [A firmware update changes behaviour, as probably happened on 2026-12-30] → Tolerate both answer formats, treat unknown states as "needs attention", and recommend against automatic updates.
- [Unusual requests crash scanner services] → Send only the calls listed in this design. No WS-Scan.
- [The scanner's address changes] → Deployment guide asks for a fixed address in the router.
- [The scanner forgets the Scan to PC destination] → The button stops working, automatic scanning does not. Documented as a setup step.
- [Everyone on the network can read and delete scans] → Accepted for this change. Documented together with the warning not to expose the station to the internet.
- [Documents exist only on the station's volume] → Deployment guide recommends backing up the volume and downloading anything important. Export is a later change.
- [Reminders add a second source of truth for removal dates] → The database decides, and startup reconciliation repairs differences.
- [The scanner's web server hung twice on 2026-12-30: after 36 minutes and 964 status requests, and after about 10 minutes of faster polling, each request on a new connection] → The number of connections is the likely cause. The station now keeps one connection open and asks once a second. Six sheets were scanned this way without a problem. A test over several hours is still open.

## Migration Plan

There is nothing to migrate. Deployment means giving the scanner a fixed address, running the image with a volume, and optionally selecting the station under Scan to PC on the scanner's web page. iPrint&Scan can stay installed until the station has proven itself. Rollback means stopping the station; the data volume stays intact.
