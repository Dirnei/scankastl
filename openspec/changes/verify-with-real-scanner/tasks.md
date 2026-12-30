# Tasks

Earlier findings are in `openspec/changes/archive/2026-12-30-add-walkup-scan-station/design.md`.

## 1. Long idle times

- [ ] 1.1 Leave the station polling the idle scanner for 3 hours, then insert a sheet, and verify that it is scanned and that the log shows no lost connection
- [ ] 1.2 If the web server hangs again, find the cause, adapt the status checks, and verify with another 3-hour run
- [ ] 1.3 Leave the station idle overnight, then insert a sheet, and verify that it is scanned without touching anything else; if the scanner switched itself off, change Auto Power Off and document it in docs/deployment.md
- [ ] 1.4 Update the note about the hanging web server in README.md, and verify that it matches the results

## 2. Paper

- [ ] 2.1 Scan a single page, a multi-sheet letter and a receipt, and verify the PDFs on a phone and a PC
- [ ] 2.2 Cause a jam, clear it and insert the sheet again, and verify that the page shows the jam and the sheet ends up in the PDF

## 3. START/STOP button

- [ ] 3.1 Set up the button as described in docs/deployment.md, scan a sheet with it, and verify the PDF
- [ ] 3.2 Restart the scanner, then the station, and verify after each that the button still works

## 4. Removal

- [ ] 4.1 Run a separate station with a short retention period and its own volume, scan a sheet, and verify that the document disappears together with its files
