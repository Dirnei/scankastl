# Spec Delta

## Purpose

Turns the scanned sides of a document into one readable, searchable PDF while making sure that no scanned content is lost along the way.

## ADDED Requirements

### Requirement: One PDF per document
The system SHALL produce one PDF for each closed document, with pages in scan order and the front of each sheet before its back.

#### Scenario: Three double-sided sheets
- **WHEN** a document with three double-sided sheets is closed
- **THEN** the system produces one PDF with six pages in the correct order

### Requirement: Pages are straightened and cropped
The system SHALL straighten slightly tilted pages and remove scanner background around the sheet without cutting off document content.

#### Scenario: Slightly tilted sheet
- **WHEN** a sheet was fed at an angle of up to 5 degrees
- **THEN** its text lines are within 0.5 degrees of horizontal in the PDF

#### Scenario: Sheet smaller than the scan area
- **WHEN** a receipt narrower than A4 is scanned
- **THEN** the PDF page is approximately the size of the receipt

#### Scenario: No reliable edge or angle found
- **WHEN** the page edges or tilt cannot be determined
- **THEN** the page is kept uncropped and unrotated

### Requirement: Blank sides are removed
The system SHALL leave blank sides out of the PDF and SHALL report how many were removed. If every side appears blank, the system SHALL keep all of them.

#### Scenario: Single-sided letter
- **WHEN** a sheet printed on one side is scanned
- **THEN** the PDF contains only the printed side and the document shows one removed side

#### Scenario: Sparse content
- **WHEN** a side contains only a signature or a short handwritten note
- **THEN** that side is kept

#### Scenario: Only blank sides
- **WHEN** every side of a document appears blank
- **THEN** the PDF contains all sides

### Requirement: PDF text is searchable
The system SHALL recognise text on each page and make it searchable and selectable in the PDF. Recognition languages SHALL be configurable and default to German and English.

#### Scenario: Search in a German letter
- **WHEN** a person searches the PDF of a clearly printed German letter for a word it contains
- **THEN** a PDF viewer finds the word at its position on the page

### Requirement: Page failures do not lose content
The system SHALL include the original image of a page in the PDF when that page cannot be processed, and SHALL mark the document as partly processed.

#### Scenario: Text recognition fails for one page
- **WHEN** processing fails repeatedly for one page of a three-page document
- **THEN** the PDF has three pages, the affected page shows its original image, and the document is marked

### Requirement: Failed documents can be retried
The system SHALL mark a document as failed when its PDF cannot be created, SHALL keep its original images, and SHALL let a person start processing again.

#### Scenario: Retry succeeds
- **WHEN** a person retries a failed document after the cause is resolved
- **THEN** the system creates the PDF from the stored images without scanning again

### Requirement: Processing survives a restart
The system SHALL continue unfinished processing after a restart without rescanning and without repeating or losing pages.

#### Scenario: Restart during processing
- **WHEN** the system restarts after two of five pages were processed
- **THEN** the remaining pages are processed and the PDF contains each page once

### Requirement: Scanning continues during processing
The system SHALL accept and scan new sheets while earlier pages are still being processed.

#### Scenario: Sheets fed faster than they are processed
- **WHEN** sheets are inserted faster than their pages can be processed
- **THEN** every sheet is scanned and stored, and its pages are processed later
