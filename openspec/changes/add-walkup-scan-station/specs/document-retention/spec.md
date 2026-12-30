# Spec Delta

## Purpose

Keeps sensitive scans from piling up on the station by removing documents after a configured time, while letting people protect the ones they need.

## ADDED Requirements

### Requirement: Documents expire
The system SHALL remove a document, including its PDF, original images and previews, once its retention period has passed. The period SHALL start when the document is closed and SHALL default to 30 days.

#### Scenario: Retention period passes
- **WHEN** 30 days have passed since a document was closed and it is not marked "keep"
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

### Requirement: Documents can be kept
The system SHALL let a person exempt a document from automatic removal and undo this later. Undoing it SHALL start a full new retention period.

#### Scenario: Kept document
- **WHEN** a document is marked "keep" before its removal date
- **THEN** it is not removed automatically

#### Scenario: Keep undone
- **WHEN** a person undoes "keep" on a document that is 60 days old
- **THEN** the document is removed 30 days later with the default period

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
