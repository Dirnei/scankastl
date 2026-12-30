# Tasks

The simulator replaces the real scanner until group 10. Tasks 1.x need the real scanner and can run alongside the other groups.

## 1. Prove the hardware path

- [x] 1.1 Scan one sheet in duplex over Wi-Fi with a throwaway script and verify that two readable 300 dpi images arrive
- [x] 1.2 Verify over Wi-Fi that inserted paper, a jam and a button press are detected, and record the findings in design.md
- [ ] 1.3 Find out why the scanner's web server hung after 36 minutes, adapt the status checks, then poll the idle scanner over Wi-Fi for 3 hours, then insert a sheet, and verify that it is still detected; record the result in design.md, and if the scanner switched off, resolve Auto Power Off before the first release

## 2. Project setup

- [x] 2.1 Create the .NET 10 solution with service, simulator and test projects, central package management and a pinned SDK, and verify that `dotnet build` and `dotnet test` succeed
- [x] 2.2 Add validated settings for scanner address, scan defaults, grouping time, languages, storage limit, retention and button address, and verify with tests that invalid values stop startup with a clear message
- [x] 2.3 Host Akka.NET with Akka.Reminders in local mode on SQLite, and verify with a test that a reminder scheduled before a restart is delivered and acknowledged after it

## 3. Scanner access

- [x] 3.1 Build the eSCL simulator with controls for paper, jam, disconnect, missing sides, split-request drops and chunked answers, and verify its answers with tests
- [x] 3.2 Implement the eSCL client for capabilities, status, create job, next document and delete job, and verify with simulator tests including `503`, `404`, timeouts, invalid XML, an untrusted certificate and requests sent in one piece
- [x] 3.3 Implement the status stream with change detection and restart backoff, and verify with tests that it never has two requests in flight and recovers from a disconnect

## 4. Storage

- [x] 4.1 Create the SQLite schema and repository for documents and pages, and verify with tests against a real database file
- [x] 4.2 Implement the file store with write-then-rename and cleanup of files without a row, and verify with tests that interrupted writes leave no visible page

## 5. Walk-up scanning

- [x] 5.1 Implement ScannerActor including settling pause, WaitingForEmpty, attention state and scan setting checks, and verify each related scenario in the `walkup-scanning` spec with simulator tests
- [x] 5.2 Implement persistent pause and the free storage check, and verify both with tests, including a restart while paused
- [x] 5.3 Implement IntakeActor with grouping time, early finish, suspension during attention and recovery after restart, and verify with virtual-time tests
- [x] 5.4 Implement the open and closed states of DocumentActor below its parent, and verify that a sheet with a missing side is never added
- [x] 5.5 Implement ButtonActor with registration, renewal, sender check and repeat filter, and verify the button scenarios with simulated messages, including one that arrives during a scan

## 6. Document processing

- [x] 6.1 Implement straightening and cropping with Magick.NET, and verify with generated samples for tilt, small receipts and undetectable edges
- [x] 6.2 Keep both sides of every sheet, even empty ones, and verify it for the PDF and the preview
- [x] 6.3 Implement text recognition with Tesseract and joining with qpdf, and verify that text extracted from a generated German sample contains the expected words and that pages are in order
- [x] 6.4 Implement the page stream with bounded parallelism, retry and fallback to the original image, and verify that a failing page neither stops the stream nor goes missing
- [x] 6.5 Connect processing to DocumentActor including failed state, manual retry and resuming after restart, and verify with a test that restarts the service during a five-page document

## 7. Retention

- [x] 7.1 Implement removal date, and reminder scheduling, and verify every scenario in the `document-retention` spec with a controllable clock
- [x] 7.2 Implement repeatable removal and startup reconciliation, and verify with tests for duplicate reminders, missing files, a missing reminder and an interrupted removal

## 8. Web UI

- [x] 8.1 Create a mockup page for the status, document list and preview at phone and desktop width, and verify the layout with the user before building it
- [x] 8.2 Implement endpoints for listing, previews, download, rename, retry, delete, finish and pause, and verify with integration tests including special characters in names and unknown documents
- [x] 8.3 Reject changes from other origins, and verify with tests for matching, foreign and missing `Origin` headers, directly and behind a proxy
- [x] 8.4 Implement live updates with server-sent events and a heartbeat, and verify that two clients receive changes and that a slow client does not delay the other
- [x] 8.5 Build the web UI from the approved mockup, and verify the main flows with browser tests at 360 pixels and desktop width

## 9. Container image

- [x] 9.1 Add health endpoints and graceful shutdown, and verify that an unreachable scanner does not fail them and that a running sheet is finished or cleanly discarded on shutdown
- [x] 9.2 Write the Dockerfile with Tesseract language data and qpdf, running as a non-root user, and verify that the container processes a simulated document and keeps it across a restart with the same volume
- [x] 9.3 Write `docs/deployment.md` covering requirements, settings, scanner setup, backup, the missing login and the warning against internet exposure, and verify that the image starts by following it

## 10. Integration check with the real scanner

- [ ] 10.1 Scan a single page, a multi-sheet letter, a receipt, a sheet after a jam and a sheet by button, and verify the resulting PDFs on a phone and a PC
- [ ] 10.2 Verify that the button still works after restarting the scanner and after restarting the station
- [ ] 10.3 Leave the station idle overnight, then insert a sheet, and verify that it is scanned without touching anything else
- [ ] 10.4 Run with a short test retention period, and verify that a document disappears together with its files

## Workflow follow-up

- Test duplex scanning with sane-airscan in a Linux container and draft a report for its maintainer, without serial number or scanned content. The user decides whether to post it.
