# Spec Delta

## Purpose

Defines how an operator talks to a chat session: speech input, speech output, provider selection, and the spoken turn loop.

## ADDED Requirements

### Requirement: Independent speech providers

The operator SHALL select the speech-to-text provider and the text-to-speech provider independently. Each value SHALL be `none`, `browser`, or `openai-compatible`. The default SHALL be `none`.

#### Scenario: Default configuration

- **GIVEN** a configuration without a `Voice` section
- **WHEN** the chat page loads
- **THEN** it shows no voice control and asks for no microphone permission

#### Scenario: Mixed providers

- **GIVEN** speech-to-text is `openai-compatible` and text-to-speech is `browser`
- **WHEN** the operator talks to the session
- **THEN** the configured server transcribes the speech and the browser speaks the reply

### Requirement: Invalid voice configuration fails startup

Startup SHALL fail when an `openai-compatible` provider has no valid HTTP endpoint or no model. The error SHALL name the setting.

#### Scenario: Missing endpoint

- **GIVEN** `Voice.SpeechToText.Provider` is `openai-compatible` without an endpoint
- **WHEN** the web server starts
- **THEN** startup fails and the error names `Voice.SpeechToText.Endpoint`

### Requirement: Speech credentials stay in the web server

The web server SHALL call the speech server. The browser SHALL NOT receive the endpoint or the API key. A daemon SHALL NOT receive audio.

#### Scenario: Transcription with a key

- **GIVEN** a speech server that needs an API key
- **WHEN** the browser sends audio
- **THEN** the web server adds the key and returns only the transcript

### Requirement: Voice endpoints require authentication

The voice endpoints SHALL apply the same access rule as the chat page. They SHALL also bound the input size.

#### Scenario: Foreign origin

- **WHEN** a page from another origin posts text to the speech endpoint
- **THEN** the web server refuses the request and calls no speech server

#### Scenario: Oversized audio

- **WHEN** the browser posts audio above the size limit
- **THEN** the web server answers HTTP 413 and calls no speech server

### Requirement: Spoken turn loop

In voice mode, the page SHALL detect the end of an utterance, send its transcript as a chat message, speak the reply, and then listen again.

#### Scenario: One spoken turn

- **GIVEN** voice mode is on
- **WHEN** the operator speaks and then stops
- **THEN** the transcript appears as a user message
- **AND** the page speaks the reply in order
- **AND** the page listens again after the reply

#### Scenario: Silence

- **WHEN** an utterance has no recognized words
- **THEN** the page sends no message and continues to listen

### Requirement: Speech starts before the reply is complete

The page SHALL speak complete sentences while later reply text still streams. It SHALL NOT speak code blocks, tool output, or model thinking.

#### Scenario: Long reply

- **WHEN** the first sentence of a long reply is complete
- **THEN** the page speaks it before the turn completes

### Requirement: Operator can interrupt speech

The page SHALL stop speech when the operator leaves voice mode. With `openai-compatible` speech-to-text, the page SHALL also stop speech when the operator speaks. With `browser` speech-to-text, the page SHALL pause recognition while it speaks, because the browser recognizer can hear the reply as operator speech.

#### Scenario: Operator speaks over a reply

- **GIVEN** speech-to-text is `openai-compatible`
- **WHEN** the operator speaks during a spoken reply
- **THEN** the speech stops and the page records the new utterance
- **AND** the rest of the old reply stays visible and unspoken

#### Scenario: Browser recognition

- **GIVEN** speech-to-text is `browser`
- **WHEN** the page speaks a reply
- **THEN** recognition pauses, and it starts again after the reply

### Requirement: Voice cannot grant approval

Speech SHALL NOT answer an approval prompt. The page SHALL say that a prompt waits for a click.

#### Scenario: Spoken yes

- **GIVEN** an approval prompt is open in voice mode
- **WHEN** the operator says "yes"
- **THEN** the prompt stays open and the tool does not run

### Requirement: Voice failures are visible

The page SHALL show a speech failure and SHALL keep text chat available. It SHALL NOT change to another provider.

#### Scenario: Speech server down

- **GIVEN** the speech server does not answer
- **WHEN** the operator speaks
- **THEN** the page shows the failure and text chat continues

#### Scenario: Microphone denied

- **WHEN** the browser refuses microphone access
- **THEN** the page leaves voice mode and shows the reason
