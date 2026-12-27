// Composer, scroll position, and voice mode of the Netclaw web chat.

let page, config, transcript, composer, box, voiceStatus, fileList;
let voice = null;

export function attach(composerElement, transcriptElement, dotnet, options) {
    [composer, transcript, page, config] = [composerElement, transcriptElement, dotnet, options];
    box = composer.querySelector('textarea');
    voiceStatus = document.querySelector('[data-voice-status]');
    fileList = composer.querySelector('[data-files]');

    box.addEventListener('input', resize);
    box.addEventListener('keydown', e => {
        if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) {
            e.preventDefault();
            submit();
        }
    });
    composer.addEventListener('click', e => {
        const action = e.target.closest('[data-action]')?.dataset.action;
        if (action === 'send') submit();
        if (action === 'attach') pickFiles();
        if (action === 'voice') (voice ? stopVoice() : startVoice());
    });
    box.addEventListener('paste', e => {
        if (e.clipboardData.files.length && mayAttach()) {
            e.preventDefault();
            addFiles(e.clipboardData.files);
        }
    });
    // Without these handlers, the browser leaves the page and opens the dropped file.
    window.addEventListener('dragover', e => {
        if (!e.dataTransfer.types.includes('Files')) return;
        e.preventDefault();
        if (!mayAttach()) e.dataTransfer.dropEffect = 'none';
    });
    window.addEventListener('drop', e => {
        if (!e.dataTransfer.types.includes('Files')) return;
        e.preventDefault();
        if (mayAttach()) addFiles(e.dataTransfer.files);
    });
    transcript.addEventListener('click', e => {
        const button = e.target.closest('[data-download]');
        if (button) download(button);
    });
    followOutput();
    box.focus();

    // The daemon answers but does not know this page, for example after a restart. The address has the session.
    document.getElementById('components-reconnect-modal').addEventListener('components-reconnect-state-changed', e => {
        if (e.detail.state === 'rejected') location.reload();
    });
}

let lastSend = Promise.resolve();
function submit() {
    const text = box.value;
    const files = selected;
    if (!text.trim() && !files.length) return;
    // Clear now, so the next message can start. Put the input back if the daemon refuses it.
    box.value = '';
    selected = [];
    showFiles();
    resize();
    // One send at a time keeps the order, and the first send of a new chat creates the session.
    lastSend = lastSend.then(async () => {
        let accepted = false;
        try {
            files.forEach(({ id, file }) => sending.set(id, file));
            accepted = await page.invokeMethodAsync('SubmitAsync', text,
                files.map(({ id, file }) => ({ id, name: file.name, type: file.type || 'application/octet-stream', size: file.size })));
        } catch (error) {
            console.error('The message was not sent.', error);
        } finally {
            files.forEach(({ id }) => sending.delete(id));
        }
        if (!accepted) {
            box.value = [text, box.value].filter(Boolean).join('\n');
            selected = [...files, ...selected];
            showFiles();
            resize();
        }
    });
}

// ── Files ──

let selected = [];
const sending = new Map();

// The page shows the button only when the daemon permits files.
const mayAttach = () => composer.querySelector('[data-action=attach]') !== null;

function pickFiles() {
    const input = document.createElement('input');
    input.type = 'file';
    input.multiple = true;
    input.addEventListener('change', () => { addFiles(input.files); box.focus(); });
    input.click();
}

function addFiles(files) {
    selected = [...selected, ...Array.from(files, file => ({ id: crypto.getRandomValues(new Uint32Array(4)).join('-'), file }))];
    showFiles();
}

function showFiles() {
    fileList.replaceChildren(...selected.map(entry => {
        const chip = document.createElement('span');
        chip.className = 'chip';
        const name = document.createElement('span');
        name.textContent = `${entry.file.name} (${formatSize(entry.file.size)})`;
        const remove = document.createElement('button');
        remove.type = 'button';
        remove.textContent = '\u00d7';
        remove.setAttribute('aria-label', `Remove ${entry.file.name}`);
        remove.addEventListener('click', () => {
            selected = selected.filter(other => other !== entry);
            showFiles();
            box.focus();
        });
        chip.append(name, remove);
        return chip;
    }));
}

const formatSize = size => size < 1024 ? `${size} B`
    : size < 1048576 ? `${(size / 1024).toFixed(1)} KiB` : `${(size / 1048576).toFixed(1)} MiB`;

// The server reads the file as a stream when the daemon asks for it.
export function openFile(id) {
    const file = sending.get(id);
    if (!file) throw new Error('The page does not have this file.');
    return file;
}

async function download(button) {
    if (button.disabled) return;
    const label = button.textContent;
    button.disabled = true;
    try {
        const parts = [];
        let offset = 0, length = null;
        do {
            const part = await page.invokeMethodAsync('DownloadAsync', Number(button.dataset.download), offset, length);
            if (!part) return;
            parts.push(part.data);
            offset += part.data.length;
            length = part.length;
            button.textContent = length ? `${Math.floor(offset / length * 100)}%` : label;
        } while (offset < length);
        // This type makes the browser save the file. It never shows the content with the rights of the page.
        const url = URL.createObjectURL(new Blob(parts, { type: 'application/octet-stream' }));
        const link = document.createElement('a');
        link.href = url;
        link.download = button.dataset.name;
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 60000);
    } finally {
        button.textContent = label;
        button.disabled = false;
    }
}

function resize() {
    box.style.height = 'auto';
    box.style.height = `${Math.min(box.scrollHeight, 220)}px`;
}

// Follow new output only while the reader is at the end.
function followOutput() {
    let atEnd = true;
    transcript.addEventListener('scroll', () => {
        atEnd = transcript.scrollHeight - transcript.scrollTop - transcript.clientHeight < 80;
    }, { passive: true });
    new MutationObserver(() => { if (atEnd) transcript.scrollTop = transcript.scrollHeight; })
        .observe(transcript, { childList: true, subtree: true, characterData: true });
}

function setStatus(text) {
    if (voiceStatus) voiceStatus.textContent = text;
}

function fail(message) {
    page.invokeMethodAsync('VoiceFailed', message);
}

// ── Voice mode ──

async function startVoice() {
    const session = voice = { stop() { } };
    try {
        session.audio = new AudioContext();
        await session.audio.resume();
        const input = config.stt === 'browser' ? browserInput() : await serverInput(session.audio);
        if (voice !== session) return input.stop();
        Object.assign(session, input);
        await page.invokeMethodAsync('VoiceChanged', true, null);
        showListening();
    } catch (error) {
        if (voice !== session) return;
        const reason = error.name === 'NotAllowedError' ? 'The browser refused microphone access.' : error.message;
        await stopVoice(`Voice mode stopped. ${reason}`);
    }
}

async function stopVoice(error = null) {
    const session = voice;
    voice = null;
    stopSpeech();
    session?.stop();
    await session?.audio?.close();
    setStatus('');
    await page.invokeMethodAsync('VoiceChanged', false, error);
}

function showListening() {
    if (voice && !speaking()) setStatus('Listening. Speak, then stop for a moment.');
}

async function deliver(text) {
    if (voice && text.trim()) {
        setStatus('Sent. Wait for the reply, or continue to speak.');
        await page.invokeMethodAsync('VoiceTranscriptAsync', text);
    } else {
        showListening();
    }
}

// Speech detection: a level above the background noise starts an utterance, and silence ends it.
const START_MS = 100, START_OVER_SPEECH_MS = 260, END_MS = 800, MIN_VOICED_MS = 300, MAX_MS = 60000, PREROLL_MS = 400;

async function serverInput(audio) {
    const stream = await navigator.mediaDevices.getUserMedia({
        audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true, channelCount: 1 }
    });
    await audio.audioWorklet.addModule('/webui/capture-worklet.js');
    const source = audio.createMediaStreamSource(stream);
    const capture = new AudioWorkletNode(audio, 'netclaw-capture', { numberOfOutputs: 0 });
    source.connect(capture);

    let floor = 0.005, loudMs = 0, quietMs = 0, voicedMs = 0, recording = false, blocks = [];
    capture.port.onmessage = ({ data }) => {
        const ms = data.length / audio.sampleRate * 1000;
        const level = Math.sqrt(data.reduce((sum, x) => sum + x * x, 0) / data.length);
        const loud = level > Math.max(0.012, floor * 3) * (speaking() ? 2 : 1);
        if (!loud && !recording) floor = floor * 0.95 + level * 0.05;

        blocks.push(data);
        loudMs = loud ? loudMs + ms : 0;
        if (!recording) {
            while (blocks.length * ms > PREROLL_MS) blocks.shift();
            if (loudMs < (speaking() ? START_OVER_SPEECH_MS : START_MS)) return;
            if (speaking()) interrupt();
            recording = true;
            quietMs = 0;
            voicedMs = loudMs;
            setStatus('Recording');
            return;
        }

        if (loud) voicedMs += ms;
        quietMs = loud ? 0 : quietMs + ms;
        if (quietMs < END_MS && blocks.length * ms < MAX_MS) return;
        const utterance = blocks;
        const enough = voicedMs >= MIN_VOICED_MS;
        recording = false;
        blocks = [];
        loudMs = 0;
        if (enough) transcribe(encodeWav(utterance, audio.sampleRate)); else showListening();
    };

    return {
        stop() {
            capture.port.onmessage = null;
            source.disconnect();
            stream.getTracks().forEach(track => track.stop());
        }
    };
}

async function transcribe(wav) {
    const session = voice;
    setStatus('Transcribing');
    try {
        const response = await fetch('/api/voice/transcriptions', {
            method: 'POST', headers: { 'Content-Type': 'audio/wav' }, body: wav
        });
        if (!response.ok) throw new Error(await errorText(response));
        const { text } = await response.json();
        if (voice === session) await deliver(text);
    } catch (error) {
        if (voice !== session) return;
        fail(error.message);
        showListening();
    }
}

async function errorText(response) {
    const body = await response.json().catch(() => null);
    return body?.error ?? `The daemon refused the voice request (HTTP ${response.status}).`;
}

// 16 kHz mono PCM, because whisper.cpp accepts it without a converter.
function encodeWav(blocks, sourceRate) {
    const rate = 16000;
    const samples = new Float32Array(blocks.reduce((sum, block) => sum + block.length, 0));
    blocks.reduce((offset, block) => (samples.set(block, offset), offset + block.length), 0);
    const step = sourceRate / rate;
    const count = Math.floor(samples.length / step);
    const view = new DataView(new ArrayBuffer(44 + count * 2));
    const ascii = (offset, text) => [...text].forEach((c, i) => view.setUint8(offset + i, c.charCodeAt(0)));
    ascii(0, 'RIFF'); view.setUint32(4, 36 + count * 2, true); ascii(8, 'WAVEfmt ');
    view.setUint32(16, 16, true); view.setUint16(20, 1, true); view.setUint16(22, 1, true);
    view.setUint32(24, rate, true); view.setUint32(28, rate * 2, true);
    view.setUint16(32, 2, true); view.setUint16(34, 16, true);
    ascii(36, 'data'); view.setUint32(40, count * 2, true);
    for (let i = 0; i < count; i++) {
        // The mean of the source samples limits the aliases of the lower rate.
        const from = Math.floor(i * step), to = Math.max(from + 1, Math.floor((i + 1) * step));
        let sum = 0;
        for (let j = from; j < to; j++) sum += samples[j];
        view.setInt16(44 + i * 2, Math.max(-1, Math.min(1, sum / (to - from))) * 32767, true);
    }
    return view.buffer;
}

// The Web Speech API gives no echo cancellation control, so recognition pauses while the page speaks.
function browserInput() {
    const Recognition = window.SpeechRecognition ?? window.webkitSpeechRecognition;
    if (!Recognition) throw new Error('This browser has no speech recognition. Configure a speech server.');
    const recognition = new Recognition();
    if (config.sttLanguage) recognition.lang = config.sttLanguage;
    let stopped = false, active = false;
    const start = () => {
        if (stopped || active || speaking()) return;
        active = true;
        recognition.start();
    };
    recognition.onresult = e => deliver(e.results[e.results.length - 1][0].transcript);
    recognition.onend = () => { active = false; setTimeout(start, 200); };
    recognition.onerror = e => {
        if (e.error === 'no-speech' || e.error === 'aborted') return;
        stopped = true;
        stopVoice(`Voice mode stopped. Speech recognition failed: ${e.error}.`);
    };
    start();
    return {
        stop() { stopped = true; recognition.abort(); },
        speechStarted() { recognition.abort(); },
        speechEnded: start
    };
}

// ── Speech output ──

let queue = [];
let playing = null;

const speaking = () => playing !== null;

export function speak(sentences) {
    if (!voice) return;
    queue.push(...sentences.map(text => ({ text })));
    if (playing) prefetch(); else play();
}

// Request the next sentence during the current one, so no gap follows.
function prefetch() {
    const next = queue[0];
    if (!next || next.audio || config.tts === 'browser') return;
    next.audio = requestSpeech(next.text, playing.signal);
    // The player reports a failure when it reaches this sentence.
    next.audio.catch(() => { });
}

export function stopSpeech() {
    queue = [];
    const current = playing;
    playing = null;
    current?.abort();
}

function interrupt() {
    stopSpeech();
    page.invokeMethodAsync('VoiceInterrupted');
}

async function play() {
    const run = playing = new AbortController();
    const session = voice;
    session.speechStarted?.();
    setStatus(config.stt === 'browser' ? 'Speaking' : 'Speaking. Talk to interrupt.');
    try {
        while (queue.length && !run.signal.aborted) {
            const item = queue.shift();
            if (config.tts === 'browser') {
                await browserSpeak(item.text, run.signal);
                continue;
            }
            const audio = item.audio ?? requestSpeech(item.text, run.signal);
            prefetch();
            await playAudio(session.audio, await audio, run.signal);
        }
    } catch (error) {
        if (!run.signal.aborted) {
            queue = [];
            fail(error.message);
        }
    }
    if (playing !== run) return;
    playing = null;
    if (voice !== session) return;
    session.speechEnded?.();
    showListening();
}

async function requestSpeech(text, signal) {
    const response = await fetch('/api/voice/speech', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text }), signal
    });
    if (!response.ok) throw new Error(await errorText(response));
    return response.arrayBuffer();
}

async function playAudio(audio, bytes, signal) {
    const source = audio.createBufferSource();
    source.buffer = await audio.decodeAudioData(bytes);
    if (signal.aborted) return;
    source.connect(audio.destination);
    await new Promise(resolve => {
        source.onended = resolve;
        signal.addEventListener('abort', () => source.stop(), { once: true });
        source.start();
    });
}

function browserSpeak(text, signal) {
    return new Promise((resolve, reject) => {
        const utterance = new SpeechSynthesisUtterance(text);
        if (config.ttsLanguage) utterance.lang = config.ttsLanguage;
        const selected = config.ttsVoice && speechSynthesis.getVoices().find(v => v.name === config.ttsVoice);
        if (selected) utterance.voice = selected;
        utterance.onend = resolve;
        utterance.onerror = e => signal.aborted ? resolve() : reject(new Error(`Speech output failed: ${e.error}.`));
        signal.addEventListener('abort', () => speechSynthesis.cancel(), { once: true });
        speechSynthesis.speak(utterance);
    });
}
