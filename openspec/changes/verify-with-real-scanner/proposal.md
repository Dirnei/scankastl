# Proposal

## Why

Scankastl was built and tried with a real DS-940DW, but some behaviour was only tested with the simulator. The scanner's own web server also hung twice, and the likely fix has not been confirmed over several hours.

## What Changes

- Confirm or correct the fix for the hanging web server.
- Check receipts, jams, the START/STOP button, long idle times and automatic removal with the real scanner.
- Fix what these checks reveal. A fix that changes a requirement gets its own delta spec.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

None. The checks cover existing requirements in `walkup-scanning`, `document-processing` and `document-retention`.

## Impact

- Needs the real scanner, switched on for several hours and once overnight.
- The note about the hanging web server in `README.md` depends on the result.
- Should be finished before the first release.
