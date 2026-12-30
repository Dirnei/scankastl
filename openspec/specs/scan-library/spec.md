# scan-library Specification

## Purpose

Gives everyone on the home network a simple web page to follow the scanner, and to find, download and manage scanned documents from a phone or PC.

## Requirements

### Requirement: Live station status
The web UI SHALL show whether the scanner is ready, scanning, paused, disconnected or needs attention, and SHALL update without reloading the page.

#### Scenario: Sheet inserted while the page is open
- **WHEN** a sheet is scanned while a person has the page open
- **THEN** the page shows the scan and the new sheet within 2 seconds of each change

#### Scenario: Connection to the station is lost
- **WHEN** the browser loses its connection to the station
- **THEN** the page shows that its status is outdated and refreshes it after reconnecting

### Requirement: Station controls
The web UI SHALL offer controls to finish the open document and to pause or resume scanning.

#### Scenario: Pause from a phone
- **WHEN** a person pauses scanning on one device
- **THEN** every open page shows that scanning is paused

### Requirement: Document list
The web UI SHALL list documents with the newest first, showing name, scan time, page count, preview, processing state and removal date.

#### Scenario: Document still processing
- **WHEN** a document has been closed but its PDF is not ready
- **THEN** it appears in the list as processing and cannot be downloaded yet

#### Scenario: No documents
- **WHEN** no documents exist
- **THEN** the page explains that inserting paper starts a scan

### Requirement: Document preview
The web UI SHALL let a person view the pages of a document without downloading the PDF.

#### Scenario: Open a document
- **WHEN** a person opens a finished document
- **THEN** the page shows its pages in order at a readable size

### Requirement: Document download
The system SHALL let a person download the PDF of a finished document. The file name SHALL match the document name.

#### Scenario: Download a renamed document
- **WHEN** a person downloads a document named "Rechnung März"
- **THEN** the browser saves it as "Rechnung März.pdf"

#### Scenario: Document no longer exists
- **WHEN** a person opens the download link of a removed document
- **THEN** the system responds that the document was not found

### Requirement: Document names
The system SHALL name new documents after their local scan date and time, and SHALL let a person rename them. Renaming SHALL NOT change the document's download link.

#### Scenario: Characters not allowed in file names
- **WHEN** a person names a document "Vertrag 1/2"
- **THEN** the list shows that name and the download uses a valid file name

#### Scenario: Empty name
- **WHEN** a person saves an empty name
- **THEN** the previous name is kept and the page explains why

### Requirement: Document deletion
The system SHALL let a person delete a document after confirming, and SHALL then remove its PDF, original images and previews.

#### Scenario: Confirmed deletion
- **WHEN** a person confirms deletion
- **THEN** the document disappears from every open page and its files are removed from storage

### Requirement: Usable on phones
The web UI SHALL support all functions on screens from 360 pixels wide, without horizontal scrolling and without installing an app.

#### Scenario: Download on a phone
- **WHEN** a person opens the page on a phone 360 pixels wide
- **THEN** they can find, preview, rename and download a document

### Requirement: Other websites cannot control the station
The system SHALL reject changes that a browser sends on behalf of another website.

#### Scenario: Request from another website
- **WHEN** another website makes a visitor's browser send a delete request to the station
- **THEN** the station rejects it and the document remains
