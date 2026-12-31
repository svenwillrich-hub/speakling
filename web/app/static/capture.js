// Läuft im Audio-Thread: gibt den Ton des Mikrofons als 16-kHz-Stücke weiter, für das Mitlesen beim Sprechen.
const RATE = 16000;

registerProcessor("capture", class extends AudioWorkletProcessor {
  constructor() {
    super();
    this.out = new Float32Array(RATE / 10);
    this.n = this.sum = this.count = this.phase = 0;
  }

  process([[channel]]) {
    if (!channel) return true;
    for (const v of channel) { // Mittelwert je Zielwert genügt für Sprache
      this.sum += v;
      this.count++;
      this.phase += RATE;
      if (this.phase < sampleRate) continue;
      this.phase -= sampleRate;
      this.out[this.n++] = this.sum / this.count;
      this.sum = this.count = 0;
      if (this.n === this.out.length) {
        this.port.postMessage(this.out);
        this.n = 0;
      }
    }
    return true;
  }
});
