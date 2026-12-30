# document-retention Specification

## Purpose

Keeps sensitive scans from piling up on the station by removing documents after a configured time, and tells people in time so that they can save what they need elsewhere.

## Requirements

### Requirement: Documents expire
The system SHALL remove a document, including its PDF, original images and previews, once its retention period has passed. The period SHALL start when the document is closed and SHALL default to 30 days.

#### Scenario: Retention period passes
- **WHEN** 30 days have passed since a document was closed
- **THEN** the document and all of its files are removed within one hour

#### Scenario: Failed document
- **WHEN** the retention period of a document that failed processing passes
- **THEN** it is removed like any other document

### Requirement: Retention period is configurable
The operator SHALL be able to set the retention period or turn automatic removal off. A changed period SHALL apply only to documents closed after the change.

#### Scenario: Shorter period configured
- **WHEN** the operator changes the period from 30 to 7 days
- **THEN** existing documents keep their removal date and new documents expire after 7 days

#### Scenario: Automatic removal turned off
- **WHEN** a document is closed while automatic removal is off
- **THEN** the document has no removal date and is not removed automatically

#### Scenario: Invalid period
- **WHEN** the configured period is zero or negative
- **THEN** the system refuses to start and explains the invalid setting

### Requirement: No exemption from removal
The system SHALL NOT offer to exempt single documents from automatic removal. The document list SHALL show when each document is removed, so that people can download it in time.

#### Scenario: Document is needed for longer
- **WHEN** a person needs a document beyond its removal date
- **THEN** they download it and store it elsewhere, and the station removes its own copy on that date

### Requirement: Expiry survives downtime
The system SHALL remove documents whose removal date passed while it was not running after it starts again.

#### Scenario: Station was switched off
- **WHEN** a document's removal date passes while the station is off
- **THEN** the document is removed within one hour of the next start

### Requirement: Removal is safe to repeat
The system SHALL finish an interrupted removal and SHALL treat files that are already missing as removed.

#### Scenario: Restart during removal
- **WHEN** the system stops after removing only some files of an expired document
- **THEN** the remaining files are removed after it starts again and no error is shown
