# Spec Delta

## ADDED Requirements

### Requirement: The operator can send files

The page SHALL accept files from a file dialog, a drop, and a paste. It SHALL show the selected files and SHALL let the operator remove each one before the send. A message SHALL need a text or a file.

#### Scenario: Text and a file

- **WHEN** the operator selects `report.pdf`, writes a text, and sends
- **THEN** the session gets one message with the text and the path of the file in its inbox

#### Scenario: File without text

- **WHEN** the operator sends a file without a text
- **THEN** the session gets a message with the file

#### Scenario: Refused message

- **WHEN** the daemon refuses a message with files
- **THEN** the page shows the reason and keeps the text and the files in the input

#### Scenario: Daemon without permission

- **GIVEN** the daemon does not permit attachments, or does not know them
- **WHEN** the page shows a chat of that daemon
- **THEN** the page has no attach button

### Requirement: The operator can download files of the agent

The page SHALL show a download button for each file that the agent attaches in an open chat. The browser SHALL save the file and SHALL NOT open it in the page.

#### Scenario: Download

- **GIVEN** the agent attached `result.csv` in the open chat
- **WHEN** the operator selects the download button
- **THEN** the browser saves `result.csv` with the content of the file

#### Scenario: File is gone

- **GIVEN** the agent attached a file, and the file was then deleted
- **WHEN** the operator selects the download button
- **THEN** the page shows the reason at the file
