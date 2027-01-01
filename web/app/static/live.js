// Mitlesen beim Sprechen. Schneidet in Sprechpausen wie die Apps (Chunker): Fertige Abschnitte stehen fest,
// der offene wird alle paar Sekunden vorläufig erkannt. Den endgültigen Text macht am Ende die ganze Aufnahme.
const RATE = 16000, MAX = 28 * RATE, EARLY = 12 * RATE, PAUSE = RATE / 2, SHORT = RATE / 50;

const level = (s, from, to) => {
  let e = 0;
  for (let i = from; i < to; i++) e += s[i] * s[i];
  return Math.sqrt(e / (to - from));
};
export function loudness(s, from, to) {
  const all = [];
  for (let i = from; i + SHORT <= to; i += SHORT) all.push(level(s, i, i + SHORT));
  return all;
}

function wav(s) {
  const b = new DataView(new ArrayBuffer(44 + s.length * 2));
  const text = (at, t) => [...t].forEach((c, i) => b.setUint8(at + i, c.charCodeAt(0)));
  let peak = 0;
  for (const v of s) peak = Math.max(peak, Math.abs(v));
  const gain = peak === 0 || peak > 0.5 ? 1 : Math.min(20, 0.7 / peak); // Leises anheben
  text(0, "RIFF"); b.setUint32(4, 36 + s.length * 2, true); text(8, "WAVEfmt "); b.setUint32(16, 16, true);
  b.setUint16(20, 1, true); b.setUint16(22, 1, true); b.setUint32(24, RATE, true); b.setUint32(28, RATE * 2, true); b.setUint16(32, 2, true); b.setUint16(34, 16, true);
  text(36, "data"); b.setUint32(40, s.length * 2, true);
  for (let i = 0; i < s.length; i++) b.setInt16(44 + i * 2, Math.max(-1, Math.min(1, s[i] * gain)) * 32767, true);
  return b.buffer;
}

// show(fest, vorläufig). wanted() sagt, ob gerade jemand mitliest: Sonst wird nur gesammelt, und Einschalten holt alles nach. Liefert eine Funktion zum Beenden. Klappt etwas nicht, fehlt nur das Mitlesen.
export async function listen(ctx, source, show, wanted) {
  const buffer = new Float32Array(MAX + RATE), ready = [], stop = new AbortController();
  let n = 0, seen = 0, cuts = 0, voice = 0, fixed = "", tries = 0;
  await ctx.audioWorklet.addModule("/capture.js");
  const node = new AudioWorkletNode(ctx, "capture", { numberOfOutputs: 0, channelCount: 1, channelCountMode: "explicit" });

  const cut = (at) => {
    ready.push(buffer.slice(0, at));
    buffer.copyWithin(0, at, n);
    n -= at;
    seen = 0;
    cuts++;
  };
  node.port.onmessage = ({ data }) => {
    if (stop.signal.aborted) return;
    buffer.set(data, n);
    n += data.length;
    if (n > MAX) { // keine Pause: an der leisesten Stelle der letzten 10 Sekunden
      let best = n - 10 * RATE, least = Infinity;
      for (let i = best; i + RATE / 5 <= n; i += RATE / 5) {
        const l = level(buffer, i, i + RATE / 5);
        if (l < least) [least, best] = [l, i];
      }
      return cut(best + RATE / 10);
    }
    if (n < EARLY) return;
    const loud = loudness(buffer, 0, n).sort((a, b) => a - b);
    voice = Math.max(voice, loud[Math.floor(loud.length * 0.9)]);
    if (loudness(buffer, n - PAUSE, n).every((v) => v <= Math.max(voice * 0.15, 0.0015))) cut(n - PAUSE / 2);
  };
  source.connect(node);

  async function recognize(samples) {
    const r = await fetch("/api/transcribe", { method: "POST", headers: { "Content-Type": "audio/wav" }, body: wav(samples), signal: stop.signal });
    if (!r.ok) throw new Error(r.status);
    const last = JSON.parse((await r.text()).trim().split("\n").at(-1));
    if (last.step !== "done") throw new Error(last.detail);
    return last.text;
  }

  (async () => {
    let wait = 1000;
    while (!stop.signal.aborted) {
      await new Promise((ok) => setTimeout(ok, wait));
      if (stop.signal.aborted) return;
      wait = 400;
      if (!wanted()) continue;
      const since = performance.now();
      try {
        if (ready.length) {
          const text = await recognize(ready[0]);
          ready.shift();
          tries = 0;
          fixed = [fixed, text].filter(Boolean).join(" ");
          show(fixed, "");
        } else if (n - seen >= RATE && loudness(buffer, seen, n).filter((v) => v > 0.0015).length >= 8) {
          const at = cuts;
          seen = n;
          const text = await recognize(buffer.slice(0, n));
          if (at === cuts) show(fixed, text);
          wait = Math.max(1000, (performance.now() - since) * 2); // der Server bleibt für anderes frei
        }
      } catch {
        if (ready.length && ++tries >= 3) { ready.shift(); tries = 0; }
        wait = 4000;
      }
    }
  })();
  return () => { stop.abort(); node.disconnect(); };
}
