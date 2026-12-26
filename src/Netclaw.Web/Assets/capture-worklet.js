// Sends microphone samples to the page in blocks of 1024.
class Capture extends AudioWorkletProcessor {
    constructor() {
        super();
        this.block = new Float32Array(1024);
        this.used = 0;
    }

    process(inputs) {
        const input = inputs[0][0];
        if (!input) return true;
        for (const sample of input) {
            this.block[this.used++] = sample;
            if (this.used === this.block.length) {
                this.port.postMessage(this.block.slice());
                this.used = 0;
            }
        }
        return true;
    }
}

registerProcessor('netclaw-capture', Capture);
