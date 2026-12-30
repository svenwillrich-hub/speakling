import * as steps from "/steps.js";
import * as history from "/history.js";

const $ = (id) => document.getElementById(id);
const touch = matchMedia("(pointer: coarse)").matches;
const IDLE = touch ? "Tippen und lossprechen." : "Klicken oder Leertaste drücken und lossprechen.";

let state = "idle"; // idle | starting | recording | working
let maxSeconds = 600, maxBytes = Infinity;
const jobs = []; // noch nicht umgewandelte Aufnahmen und Dateien: { blob, ms, file }
let recorder, stream, audioCtx, chunks, startedAt, ticker, frame, discarded, recordMs;

function setState(next, message = "", isError = false) {
  state = next;
  $("studio").dataset.state = next;
  $("record").disabled = next === "working" || next === "starting";
  $("record-label").textContent = next === "recording" ? "Aufnahme beenden" : "Aufnahme starten";
  $("discard").hidden = next !== "recording";
  $("retry").hidden = !(next === "idle" && jobs.length);
  $("status").textContent = message;
  $("status").classList.toggle("error", isError);
}

const clock = (s) => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, "0")}`;

function showText() {
  const text = $("text").value.trim();
  $("copy").disabled = $("clear").disabled = !text;
  const n = text ? text.split(/\s+/).length : 0;
  $("info").textContent = n ? `${n} ${n === 1 ? "Wort" : "Wörter"}` : "";
}

function append(text, gap = " ") {
  const box = $("text");
  const before = box.value.trimEnd();
  box.value = before ? before + gap + text : text;
  box.scrollTop = box.scrollHeight;
  showText();
}

/* ---------- Anmeldung ---------- */

function showLogin(message = "") {
  $("studio").hidden = true;
  $("login").hidden = false;
  $("login-error").textContent = message;
  history.close();
  try { $("name").value ||= localStorage.getItem("speakling.name") || ""; } catch { /* egal */ }
  $($("name").value ? "password" : "name").focus();
}

async function enter() {
  let r;
  try { r = await fetch("/api/me"); } catch { return showLogin("Speakling ist gerade nicht erreichbar."); }
  if (!r.ok) return showLogin();
  const me = await r.json();
  maxSeconds = me.max_seconds;
  maxBytes = me.max_bytes;
  $("me").textContent = me.name;
  showPolish(me.polish);
  try { localStorage.setItem("speakling.name", me.name); } catch { /* dann eben ohne Vorbelegung */ }
  history.open(me.name);
  $("login").hidden = true;
  $("studio").hidden = false;
  setState("idle", jobs.length ? "Deine Aufnahme ist noch da." : IDLE);
}

$("login-form").addEventListener("submit", async (e) => {
  e.preventDefault();
  $("login-error").textContent = "";
  try {
    const r = await fetch("/api/login", {
      method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ name: $("name").value, password: $("password").value }),
    });
    if (!r.ok) throw new Error((await r.json()).detail);
    $("password").value = "";
    await enter();
    $("record").focus();
  } catch (err) {
    $("login-error").textContent = err instanceof TypeError ? "Speakling ist gerade nicht erreichbar." : err.message;
  }
});

$("logout").addEventListener("click", async () => {
  if (state === "recording") stop(true);
  await fetch("/api/logout", { method: "POST" }).catch(() => {});
  jobs.length = 0;
  $("text").value = "";
  showText();
  showLogin();
});

/* ---------- Glätten und Wörterbuch ---------- */

const POLISH_KEY = "speakling.glaetten";

function showPolish(ready) {
  let off = false;
  try { off = localStorage.getItem(POLISH_KEY) === "aus"; } catch { /* dann gilt der Standard: an */ }
  $("polish").disabled = !ready;
  $("polish").checked = ready && !off;
  $("polish-label").title = ready
    ? "Entfernt Füllwörter und Versprecher und gibt Aufnahmen kurze Namen. Dafür geht der Text, nie der Ton, an Claude von Anthropic."
    : "Noch nicht eingerichtet: Auf dem Server fehlt der API-Schlüssel.";
}
$("polish").addEventListener("change", () => {
  try { localStorage.setItem(POLISH_KEY, $("polish").checked ? "an" : "aus"); } catch { /* gilt dann bis zum Neuladen */ }
});

// Liefert Text und Tokens, oder null, wenn es nicht klappt. Dann bleibt das Original.
async function polished(text) {
  try {
    const r = await fetch("/api/polish", {
      method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ text }), signal: AbortSignal.timeout(50000),
    });
    return r.ok ? await r.json() : null;
  } catch { return null; }
}

$("words").addEventListener("click", async () => {
  $("words-error").textContent = "";
  try {
    const r = await fetch("/api/words");
    if (!r.ok) throw 0;
    $("words-text").value = (await r.json()).words.join("\n");
  } catch { return setState(state, "Das Wörterbuch ist gerade nicht erreichbar.", true); }
  $("words-dialog").showModal();
});
$("words-save").addEventListener("click", async (e) => {
  e.preventDefault();
  let problem = "Nicht gespeichert. Versuch es noch einmal.";
  try {
    const r = await fetch("/api/words", {
      method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ words: $("words-text").value.split("\n") }),
    });
    if (r.ok) return $("words-dialog").close();
    if (r.status === 422) problem = "Höchstens 300 Begriffe mit je 80 Zeichen.";
  } catch { /* Meldung unten */ }
  $("words-error").textContent = problem;
});

/* ---------- Aufnahme ---------- */

const MIC_ERRORS = {
  NotAllowedError: "Der Browser darf das Mikrofon nicht nutzen. Erlaube es über das Symbol links neben der Adresse.",
  NotFoundError: "Kein Mikrofon gefunden. Schließ eines an und versuch es noch einmal.",
  NotReadableError: "Das Mikrofon ist belegt. Schließ andere Apps, die es nutzen.",
};

async function start() {
  if (state !== "idle") return;
  if (!navigator.mediaDevices || !window.MediaRecorder) {
    return setState("idle", "Dieser Browser kann hier nicht aufnehmen. Öffne Speakling über HTTPS oder localhost.", true);
  }
  setState("starting", "Mikrofon wird geöffnet …");
  try {
    stream = await navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true } });
    const type = ["audio/webm;codecs=opus", "audio/mp4", "audio/ogg;codecs=opus"].find((t) => MediaRecorder.isTypeSupported(t));
    recorder = new MediaRecorder(stream, { mimeType: type, audioBitsPerSecond: 48000 });
  } catch (err) {
    release();
    return setState("idle", MIC_ERRORS[err.name] || "Das Mikrofon ließ sich nicht öffnen.", true);
  }
  chunks = [];
  discarded = false;
  recorder.ondataavailable = (e) => e.data.size && chunks.push(e.data);
  recorder.onstop = finish;
  stream.getAudioTracks()[0].onended = () => stop(); // Mikrofon abgezogen: bis dahin Gesagtes behalten
  recorder.start(1000);
  steps.reset();
  steps.begin("record");
  startedAt = performance.now();
  setState("recording", touch ? "Ich höre zu. Tippen zum Beenden." : "Ich höre zu. Leertaste beendet, Esc verwirft.");
  tick();
  ticker = setInterval(tick, 250);
  meter();
}

function tick() {
  const s = (performance.now() - startedAt) / 1000;
  $("time").textContent = clock(s);
  if (s >= maxSeconds) stop();
}

function meter() {
  audioCtx = new AudioContext();
  const analyser = audioCtx.createAnalyser();
  analyser.fftSize = 1024;
  audioCtx.createMediaStreamSource(stream).connect(analyser);
  const buf = new Float32Array(analyser.fftSize);
  const draw = () => {
    analyser.getFloatTimeDomainData(buf);
    const rms = Math.sqrt(buf.reduce((a, v) => a + v * v, 0) / buf.length);
    $("record").style.setProperty("--level", Math.min(1, rms * 6).toFixed(3));
    frame = requestAnimationFrame(draw);
  };
  draw();
}

function release() {
  clearInterval(ticker);
  cancelAnimationFrame(frame);
  stream?.getTracks().forEach((t) => t.stop());
  audioCtx?.close();
  stream = audioCtx = null;
  $("record").style.setProperty("--level", 0);
}

function stop(discard = false) {
  if (state !== "recording" || recorder.state === "inactive") return;
  discarded = discard;
  recordMs = performance.now() - startedAt;
  recorder.stop();
}

function finish() {
  release();
  if (discarded) {
    $("time").textContent = "0:00";
    steps.reset();
    return setState("idle", "Verworfen.");
  }
  jobs.push({ blob: new Blob(chunks, { type: recorder.mimeType }), ms: recordMs });
  state = "idle";
  work();
}

// Liest die Meldungen des Servers, eine JSON-Zeile je Schritt.
async function* messages(response) {
  const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
  let rest = "";
  for (;;) {
    const { done, value } = await reader.read();
    const lines = (rest + (value || "")).split("\n");
    rest = lines.pop();
    for (const line of lines) if (line) yield JSON.parse(line);
    if (done) return;
  }
}

class Failure extends Error {
  constructor(message, keep) { super(message); this.keep = keep; } // keep: später noch einmal versuchen
}
class LoggedOut extends Error {}

// Arbeitet alles Wartende der Reihe nach ab. Neue Dateien dürfen währenddessen dazukommen.
async function work() {
  if (state !== "idle" || !jobs.length) return;
  const problems = [], keep = [];
  let done = 0, unsaved = false;
  while (jobs.length) {
    const job = jobs[0];
    const total = done + problems.length + jobs.length;
    setState("working", total > 1 ? `${done + problems.length + 1} von ${total}: ${job.file || "Aufnahme"}` : job.file || "Einen Moment …");
    try {
      unsaved = !(await convert(job)) || unsaved;
      done++;
    } catch (err) {
      steps.fail();
      if (err instanceof LoggedOut) {
        jobs.push(...keep);
        state = "idle";
        return showLogin("Bitte melde dich neu an. Deine Aufnahme bleibt erhalten.");
      }
      if (!(err instanceof Failure)) { // keine Verbindung: der Rest würde genauso scheitern
        jobs.push(...keep);
        return setState("idle", "Keine Verbindung. Noch nicht umgewandelt, aber noch da.", true);
      }
      problems.push(job.file ? `${job.file}: ${err.message}` : err.message);
      if (err.keep) keep.push(job);
    }
    jobs.shift();
  }
  jobs.push(...keep);
  $("time").textContent = "0:00";
  if (problems.length) return setState("idle", problems.join(" "), true);
  if (unsaved) return setState("idle", "Der Text ist da, ließ sich aber nicht im Verlauf speichern.", true);
  setState("idle", done > 1 ? `Fertig, ${done} umgewandelt.` : "Fertig. Bereit für die nächste Aufnahme.");
}

async function convert({ blob, ms, file }) {
  const times = {}, tokens = {};
  let body = blob;
  steps.reset();
  if (file) {
    steps.begin("record");
    steps.note("record", steps.FILE_STEP);
    const opened = performance.now();
    try { body = await blob.arrayBuffer(); } catch { throw new Failure("Die Datei ließ sich nicht öffnen."); }
    times.record = performance.now() - opened;
    steps.end("record", times.record, steps.FILE_STEP);
  } else {
    steps.end("record", (times.record = ms));
  }
  steps.begin("upload");
  const began = performance.now();
  let audio = 0, parts = 1, result = null;
  const r = await fetch("/api/transcribe", { method: "POST", headers: { "Content-Type": blob.type || "application/octet-stream" }, body });
  if (r.status === 401) throw new LoggedOut();
  if (!r.ok) throw new Failure((await r.json().catch(() => ({}))).detail || "Das hat nicht geklappt.", r.status >= 500);
  for await (const m of messages(r)) {
    if (m.step === "error") throw new Failure(m.detail, m.retry);
    if (m.step === "received") {
      times.upload = performance.now() - began;
      steps.end("upload", times.upload);
      steps.begin("decode");
    } else if (m.step === "decoded") {
      ({ audio_seconds: audio, parts } = m);
      steps.end("decode", (times.decode = m.ms));
      steps.begin("recognize");
      if (parts > 1) steps.note("recognize", `Erkennen, Teil 1 von ${parts}`);
    } else if (m.step === "part") {
      steps.note("recognize", `Erkennen, Teil ${m.done + 1} von ${parts}`);
    } else if (m.step === "done") {
      steps.end("recognize", (times.recognize = m.ms));
      result = m.text;
      tokens.recognize = m.tokens;
    }
  }
  if (result === null) throw new TypeError("Verbindung abgebrochen");
  let raw = null;
  if (result && $("polish").checked) {
    steps.begin("polish");
    const since = performance.now();
    const answer = await polished(result);
    times.polish = performance.now() - since;
    steps.end("polish", times.polish, answer ? undefined : "Glätten ging nicht");
    if (answer) {
      [raw, result] = [result, answer.text];
      [tokens.polish_in, tokens.polish_out] = [answer.tokens_in, answer.tokens_out];
    }
  } else steps.off("polish");
  steps.begin("output");
  if (result) append(result, file ? "\n\n" : " ");
  // Rückweg über das Netz und Einsetzen: alles, was die übrigen Schritte nicht erklären.
  times.output = Math.max(0, performance.now() - began - times.upload - times.decode - times.recognize - (times.polish || 0));
  steps.end("output", times.output);
  steps.finish(times);
  if (!result) throw new Failure(file ? "Darin ist nichts zu verstehen." : "Ich habe nichts verstanden. Sprich etwas lauter oder prüf das Mikrofon.");
  return history.add({ text: result, raw, audio, parts, bytes: blob.size, times, tokens, file });
}

/* ---------- Dateien: ziehen, einfügen, auswählen ---------- */

function take(files) {
  if (!files.length) return;
  if (state === "recording" || state === "starting") {
    return setState(state, "Beende erst die Aufnahme, dann die Datei hierher ziehen.");
  }
  const large = files.filter((f) => f.size > maxBytes);
  jobs.push(...files.filter((f) => f.size <= maxBytes).map((f) => ({ blob: f, file: f.name.slice(-255) })));
  if (large.length && !jobs.length) {
    return setState("idle", `${large.map((f) => f.name).join(", ")}: zu groß, höchstens ${Math.round(maxBytes / 2 ** 20)} MB.`, true);
  }
  work();
}

const hasFiles = (e) => !$("studio").hidden && e.dataTransfer?.types.includes("Files");
const dragging = (yes) => $("sheet").classList.toggle("dragging", yes);
addEventListener("dragover", (e) => {
  if (!hasFiles(e)) return; // Text darf wie gewohnt ins Feld gezogen werden
  e.preventDefault();
  e.dataTransfer.dropEffect = "copy";
  dragging(true);
});
addEventListener("dragleave", (e) => e.relatedTarget || dragging(false));
addEventListener("drop", (e) => {
  dragging(false);
  if (!hasFiles(e)) return;
  e.preventDefault();
  take([...e.dataTransfer.files]);
});
addEventListener("paste", (e) => {
  if ($("studio").hidden || !e.clipboardData?.files.length) return;
  e.preventDefault();
  take([...e.clipboardData.files]);
});
$("pick").addEventListener("click", () => $("files").click());
$("files").addEventListener("change", (e) => {
  take([...e.target.files]);
  e.target.value = "";
});

$("record").addEventListener("click", () => (state === "recording" ? stop() : start()));
$("discard").addEventListener("click", () => stop(true));
$("retry").addEventListener("click", work);

document.addEventListener("keydown", (e) => {
  if ($("studio").hidden || e.repeat || $("words-dialog").open) return;
  if (e.key === "Escape" && state === "recording") return stop(true);
  // In Textfeld und auf Knöpfen behält die Leertaste ihre normale Aufgabe.
  if (e.code === "Space" && !e.target.closest("textarea, input, button")) {
    e.preventDefault();
    state === "recording" ? stop() : start();
  }
});
window.addEventListener("beforeunload", (e) => { if (state === "recording" || jobs.length) e.preventDefault(); });

/* ---------- Text ---------- */

$("text").addEventListener("input", showText);
$("copy").addEventListener("click", async () => {
  try {
    await navigator.clipboard.writeText($("text").value.trim());
    $("copy").textContent = "Kopiert";
  } catch {
    $("text").select();
    $("copy").textContent = "Strg+C drücken";
  }
  setTimeout(() => ($("copy").textContent = "Kopieren"), 1600);
});
$("clear").addEventListener("click", () => {
  $("text").value = "";
  showText();
  $("record").focus();
});

history.init((text) => {
  append(text);
  $("text").focus();
});
enter();
