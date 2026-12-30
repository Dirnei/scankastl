# walkup-scanning Specification

## Purpose

Lets anyone scan paper by inserting it into the scanner, without choosing settings or pressing a button, and groups the scanned sheets into documents.

## Requirements

### Requirement: Scan starts when paper is inserted
The system SHALL start a scan automatically when the feeder changes from empty to loaded. The scan SHALL start within 5 seconds of insertion, after a short configurable pause that lets the sheet settle.

#### Scenario: Sheet inserted
- **WHEN** the scanner is idle and a person inserts a sheet
- **THEN** the scan starts within 5 seconds without any further action

#### Scenario: Sheet removed before the scan starts
- **WHEN** a sheet is inserted and removed again during the settling pause
- **THEN** no scan is started

#### Scenario: Paper already loaded at startup
- **WHEN** the system starts while a sheet is in the feeder
- **THEN** that sheet is not scanned until it has been removed and inserted again, or the scanner's button is pressed

### Requirement: Scanner button scans a loaded sheet
The system SHALL scan the loaded sheet when START/STOP is pressed on a scanner whose Scan to PC destination is this station, even while automatic scanning is paused. It SHALL treat repeated messages for one press as a single press.

#### Scenario: Button pressed while paused
- **WHEN** automatic scanning is paused, a sheet is loaded and a person presses START/STOP
- **THEN** that one sheet is scanned and automatic scanning stays paused

#### Scenario: Scanner repeats the message
- **WHEN** the scanner sends the same button message twice within 5 seconds
- **THEN** only one scan is started

#### Scenario: Button pressed during automatic scanning
- **WHEN** a person inserts a sheet and presses START/STOP before the automatic scan has started
- **THEN** the sheet is scanned once

#### Scenario: Button not set up
- **WHEN** the operator has not configured an address at which the scanner can reach the station
- **THEN** the button has no effect and automatic scanning works normally

### Requirement: Default scan settings
The system SHALL scan both sides of each sheet in colour at 300 dpi by default. The operator SHALL be able to change resolution and colour mode through configuration.

#### Scenario: Default settings
- **WHEN** a sheet is scanned and no scan settings have been configured
- **THEN** the system stores a colour image of each side at 300 dpi

#### Scenario: Unsupported configuration
- **WHEN** the configured resolution is not supported by the connected scanner
- **THEN** the system does not scan and shows which setting is unsupported

### Requirement: Sheets are grouped into documents
The system SHALL add a sheet to the open document when it is inserted within a configurable time after the previous sheet finished scanning. The default time SHALL be 20 seconds. The system SHALL close the document when that time passes without a new sheet.

#### Scenario: Multi-sheet letter
- **WHEN** a second sheet is inserted 10 seconds after the first finished scanning
- **THEN** both sheets belong to the same document in the order they were inserted

#### Scenario: Separate documents
- **WHEN** a sheet is inserted 30 seconds after the previous one finished scanning
- **THEN** it starts a new document

#### Scenario: Restart with an open document
- **WHEN** the system restarts while a document is open
- **THEN** the document keeps its scanned sheets and the grouping time starts again

### Requirement: Document can be finished early
The system SHALL let a person close the open document immediately.

#### Scenario: Finish button
- **WHEN** a person finishes the open document and then inserts another sheet
- **THEN** the sheet starts a new document

### Requirement: Scanning can be paused
The system SHALL let a person pause and resume automatic scanning. The paused state SHALL survive a restart.

#### Scenario: Paper inserted while paused
- **WHEN** scanning is paused and a sheet is inserted
- **THEN** the sheet is not scanned automatically

#### Scenario: Resumed with paper loaded
- **WHEN** scanning is resumed while a sheet is in the feeder
- **THEN** that sheet is not scanned until it has been removed and inserted again, or the scanner's button is pressed

### Requirement: Failed sheets are not retried automatically
The system SHALL stop scanning after a jam or failed scan and SHALL show that attention is needed. It SHALL accept paper again only after the feeder has been empty.

#### Scenario: Paper jam
- **WHEN** a sheet jams during a scan
- **THEN** the system tells people to open the cover, remove the paper and close the cover, and does not try to scan the same sheet again

#### Scenario: Recovery after a jam
- **WHEN** the feeder has been cleared and a sheet is inserted
- **THEN** the system scans it normally

### Requirement: Incomplete sheets are discarded
The system SHALL add a sheet to a document only when all of its sides were received. It SHALL keep the document open while a failed sheet is still in the feeder, and SHALL restart the grouping time once the feeder is empty.

#### Scenario: Second side missing
- **WHEN** a scan fails after only the first side was received
- **THEN** neither side is added to the document and the person is told to insert the sheet again

#### Scenario: Sheet rescanned after a jam
- **WHEN** the jammed sheet is cleared and inserted again within the grouping time
- **THEN** it is added to the document that was open when it jammed

### Requirement: Scanner connection recovers automatically
The system SHALL show when the scanner cannot be reached and SHALL reconnect without a restart once it is available again.

#### Scenario: Scanner restarted
- **WHEN** the scanner is switched off and on again
- **THEN** the system shows it as disconnected and accepts paper again within 30 seconds of the scanner becoming available

### Requirement: Scanning stops when storage is low
The system SHALL NOT start a scan when free storage is below a configurable limit, and SHALL show the reason.

#### Scenario: Storage almost full
- **WHEN** free storage is below the limit and a sheet is inserted
- **THEN** the sheet is not scanned and the system reports that storage is low
