import * as steps from "/steps.js";
import { $, clock } from "/dom.js";
import * as history from "/history.js";
import { listen } from "/live.js";
import * as stage from "/stage.js";
import * as usage from "/usage.js";

const touch = matchMedia("(pointer: coarse)").matches;

let state = "idle"; // idle | starting | recording | working
let maxSeconds = 600, maxBytes = Infinity;
const jobs = []; // noch nicht umgewandelte Aufnahmen und Dateien: { blob, ms, file }
let recorder, stream, audioCtx, chunks, startedAt, ticker, frame, discarded, recordMs, unlisten, awake, view = "history", finished = null, toasting;

// done: Der fertige Text steht groß da. Sonst zeigt die Bühne, was gerade läuft.
function setState(next, message, { error = false, done = false } = {}) {
  state = next;
  stage.show(done ? "done" : next, message, error);
  $("studio").dataset.state = next;
  $("retry").hidden = !(next === "idle" && jobs.length);
  const busy = { starting: "Mikrofon öffnet", recording: "Aufnahme läuft", working: "Wird umgewandelt" }[next];
  $("nav-record-label").textContent = busy || "Neue Aufnahme";
  $("quick").setAttribute("aria-label", busy || "Neue Aufnahme");
  for (const r of document.querySelectorAll(".running")) r.hidden = next !== "recording";
  if (next === "idle" && message && view !== "stage") toast(message, error);
}

function toast(text, error = false) {
  clearTimeout(toasting);
  $("toast").textContent = text;
  $("toast").classList.toggle("error", error);
  $("toast").hidden = false;
  toasting = setTimeout(() => ($("toast").hidden = true), error ? 8000 : 4000);
}

/* ---------- Ansichten und Menü ---------- */

const NAV_KEY = "speakling.menue", LIVE_KEY = "speakling.mitlesen";
const wide = matchMedia("(min-width: 60rem)"); // darunter schiebt sich das Menü über die Seite
const remember = (key, value) => { try { localStorage.setItem(key, value); } catch { /* gilt dann bis zum Neuladen */ } };
const recall = (key) => { try { return localStorage.getItem(key); } catch { return null; } };

const current = (b, yes) => (yes ? b.setAttribute("aria-current", "page") : b.removeAttribute("aria-current"));

function go(next) {
  view = next;
  $("studio").dataset.view = next;
  $("home").hidden = next !== "history";
  $("stage").hidden = next !== "stage";
  usage.show(next === "usage");
  for (const b of document.querySelectorAll("#nav [data-view]")) current(b, b.dataset.view === next);
  current($("nav-record"), next === "stage");
  if (!wide.matches) menu(false);
}

function menu(open) {
  const was = $("studio").classList.contains("menu");
  $("studio").classList.toggle("menu", open);
  $("nav").inert = !wide.matches && !open;
  for (const id of ["menu", "nav-toggle"]) $(id).setAttribute("aria-expanded", open);
  $("nav-toggle").setAttribute("aria-label", open ? "Menü einklappen" : "Menü ausklappen");
  $("nav-toggle").title = open ? "Menü einklappen" : "Menü ausklappen";
  if (wide.matches) return remember(NAV_KEY, open ? "offen" : "zu");
  if (open && !was) $("nav-record").focus();
  if (!open && was && $("nav").contains(document.activeElement)) $("menu").focus();
}
const settle = () => menu(wide.matches && recall(NAV_KEY) === "offen"); // am Handy immer zu, am Rechner wie zuletzt

$("menu").addEventListener("click", () => menu(true));
$("scrim").addEventListener("click", () => menu(false));
$("nav-toggle").addEventListener("click", () => menu(!$("studio").classList.contains("menu")));
wide.addEventListener("change", settle);
function home() { go("history"); history.list(); }
for (const b of document.querySelectorAll(".home")) b.addEventListener("click", home);
for (const b of document.querySelectorAll("#nav [data-view]")) b.addEventListener("click", () => (b.dataset.view === "history" ? home() : go(b.dataset.view)));
$("usage-link").addEventListener("click", () => go("usage"));
$("stage-close").addEventListener("click", home);

// Läuft schon etwas, führt der Knopf dorthin zurück. Sonst geht es gleich los.
function record() {
  go("stage");
  if (state === "idle") start();
  else $("orb").focus();
}
$("nav-record").addEventListener("click", record);
$("quick").addEventListener("click", record);

/* ---------- Anmeldung ---------- */

let me = null;

// Erst mit eigenem Passwort gibt es einen Verlauf, den sonst niemand sieht
function showClaim() {
  $("studio").hidden = true;
  $("login").hidden = false;
  $("login-form").hidden = true;
  $("claim-form").hidden = false;
  $("claim-name").value = me.name;
  $("claim-error").textContent = "";
  $("claim-password").focus();
}

function showLogin(message = "") {
  $("studio").hidden = true;
  $("login").hidden = false;
  $("login-form").hidden = false;
  $("claim-form").hidden = true;
  $("account-dialog").close();
  $("words-dialog").close();
  finished = null;
  stage.write("");
  $("login-error").textContent = message;
  history.close();
  usage.forget();
  try { $("name").value ||= localStorage.getItem("speakling.name") || ""; } catch { /* egal */ }
  $($("name").value ? "password" : "name").focus();
}

async function enter() {
  let r;
  try { r = await fetch("/api/me"); } catch { return showLogin("Speakling ist gerade nicht erreichbar."); }
  if (!r.ok) return showLogin();
  me = await r.json();
  try { localStorage.setItem("speakling.name", me.name); } catch { /* dann eben ohne Vorbelegung */ }
  if (!me.own_password) return showClaim();
  maxSeconds = me.max_seconds;
  maxBytes = me.max_bytes;
  $("me").textContent = me.name;
  showPolish(me.polish);
  history.open(me);
  $("login").hidden = true;
  $("studio").hidden = false;
  settle();
  go(jobs.length ? "stage" : "history");
  setState("idle", jobs.length ? "Deine Aufnahme ist noch da." : undefined);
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
  } catch (err) {
    $("login-error").textContent = err instanceof TypeError ? "Speakling ist gerade nicht erreichbar." : err.message;
  }
});

$("claim-form").addEventListener("submit", async (e) => {
  e.preventDefault();
  $("claim-error").textContent = await newPassword($("claim-password").value);
  if ($("claim-error").textContent) return;
  $("claim-password").value = "";
  await enter();
});

// Leerer Text: hat geklappt
async function newPassword(next, old = "") {
  try {
    const r = await fetch("/api/password", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ old, new: next }) });
    return r.ok ? "" : (await r.json()).detail;
  } catch { return "Speakling ist gerade nicht erreichbar."; }
}

/* ---------- Konto ---------- */

function info(id, text, isError = false) {
  $(id).textContent = text;
  $(id).classList.toggle("error", isError);
}

function showKey(key) {
  $("key-hint").textContent = me.mcp || key
    ? "Mit deinem Schlüssel kann ein Assistent wie Claude deinen Verlauf lesen, aber nichts ändern. Ein neuer ersetzt den bisherigen."
    : "Mit einem Schlüssel kann ein Assistent wie Claude deinen Verlauf lesen, aber nichts ändern.";
  $("key-make").textContent = me.mcp ? "Neuer Schlüssel" : "Schlüssel erzeugen";
  $("key-off").hidden = !me.mcp;
  $("key-new").hidden = !key;
  $("key").value = key?.key || "";
  $("key-url").value = key?.url || "";
}

$("account").addEventListener("click", () => {
  $("password-form").reset();
  $("password-name").value = me.name;
  info("password-info", "");
  info("key-info", "");
  showKey();
  if (!wide.matches) menu(false);
  $("account-dialog").showModal();
});
$("account-dialog").addEventListener("close", () => { $("key").value = ""; });

$("password-form").addEventListener("submit", async (e) => {
  e.preventDefault();
  const problem = await newPassword($("password-new").value, $("password-old").value);
  if (!problem) $("password-form").reset();
  info("password-info", problem || "Geändert. Andere Geräte und die Apps melden sich neu an.", !!problem);
});

async function changeKey(method) {
  info("key-info", "");
  try {
    const r = await fetch("/api/mcp-key", { method });
    if (!r.ok) throw 0;
    const key = await r.json();
    me.mcp = method === "POST";
    showKey(me.mcp ? key : null);
    if (me.mcp) $("key").select();
    else info("key-info", "Abgeschaltet.");
  } catch { info("key-info", "Das ging nicht. Versuch es noch einmal.", true); }
}
$("key-make").addEventListener("click", () => changeKey("POST"));
$("key-off").addEventListener("click", () => changeKey("DELETE"));

$("logout").addEventListener("click", async () => {
  if (state === "recording") stop(true);
  await history.flush();
  await fetch("/api/logout", { method: "POST" }).catch(() => {});
  jobs.length = 0;
  history.drop();
  showLogin();
});

/* ---------- Glätten und Wörterbuch ---------- */

const POLISH_KEY = "speakling.glaetten";

function showPolish(ready) {
  const off = recall(POLISH_KEY) === "aus";
  $("polish").disabled = !ready;
  $("polish").checked = ready && !off;
  $("polish-label").title = ready
    ? "Entfernt Füllwörter und Versprecher und gibt Aufnahmen kurze Namen. Dafür geht der Text, nie der Ton, an Claude von Anthropic."
    : "Noch nicht eingerichtet: Auf dem Server fehlt der API-Schlüssel.";
}
$("polish").addEventListener("change", () => {
  remember(POLISH_KEY, $("polish").checked ? "an" : "aus");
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
    $("words-text").value = (await r.json()).words.map((w) => (w.wrong.length ? `${w.word} = ${w.wrong.join(", ")}` : w.word)).join("\n");
  } catch { return toast("Das Wörterbuch ist gerade nicht erreichbar.", true); }
  if (!wide.matches) menu(false);
  $("words-dialog").showModal();
});
// „Hostinger = Haustinger, Hostiga“: links, wie es heißt, rechts, was Speakling stattdessen hört
function term(line) {
  const [word, ...rest] = line.split("=");
  return { word: word.trim(), wrong: rest.join("=").split(",").map((w) => w.trim()).filter(Boolean) };
}

$("words-save").addEventListener("click", async (e) => {
  e.preventDefault();
  let problem = "Nicht gespeichert. Versuch es noch einmal.";
  try {
    const r = await fetch("/api/words", {
      method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ words: $("words-text").value.split("\n").map(term) }),
    });
    if (r.ok) return $("words-dialog").close();
    if (r.status === 422) problem = "Höchstens 300 Begriffe mit je 80 Zeichen und 20 Varianten.";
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
  go("stage");
  finished = null;
  stage.write("");
  if (!navigator.mediaDevices || !window.MediaRecorder) {
    return setState("idle", "Dieser Browser kann hier nicht aufnehmen. Öffne Speakling über HTTPS oder localhost.", { error: true });
  }
  fetch(`/api/warm?polish=${$("polish").checked}`, { method: "POST" }).catch(() => {}); // läuft an, während gesprochen wird
  stage.time(0);
  setState("starting");
  try {
    stream = await navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true } });
    const type = ["audio/webm;codecs=opus", "audio/mp4", "audio/ogg;codecs=opus"].find((t) => MediaRecorder.isTypeSupported(t));
    recorder = new MediaRecorder(stream, { mimeType: type, audioBitsPerSecond: 48000 });
  } catch (err) {
    release();
    return setState("idle", MIC_ERRORS[err.name] || "Das Mikrofon ließ sich nicht öffnen.", { error: true });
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
  history.begin("Neue Aufnahme", "recording");
  setState("recording", touch ? "Ich höre zu. Tippen zum Beenden." : "Ich höre zu. Leertaste beendet, Esc verwirft.");
  if (view === "stage") $("orb").focus({ preventScroll: true });
  navigator.wakeLock?.request("screen").then((lock) => (state === "recording" ? (awake = lock) : lock.release())).catch(() => {}); // sonst endet die Aufnahme, wenn das Handy den Bildschirm sperrt
  tick();
  ticker = setInterval(tick, 250);
  meter();
}

function tick() {
  const s = (performance.now() - startedAt) / 1000;
  stage.time(s);
  for (const r of document.querySelectorAll(".running")) r.textContent = clock(s);
  if (s >= maxSeconds) stop();
}

function meter() {
  audioCtx = new AudioContext();
  const analyser = audioCtx.createAnalyser();
  analyser.fftSize = 1024;
  const source = audioCtx.createMediaStreamSource(stream), ctx = audioCtx;
  source.connect(analyser);
  unlisten = null;
  listen(ctx, source, (fixed, draft) => { if (state === "recording" && $("live").checked) stage.write(fixed, draft); }, () => $("live").checked).then((end) => (ctx === audioCtx ? (unlisten = end) : end())).catch(() => {}); // ohne Mitlesen geht es auch
  const buf = new Float32Array(analyser.fftSize);
  const draw = () => {
    analyser.getFloatTimeDomainData(buf);
    const rms = Math.sqrt(buf.reduce((a, v) => a + v * v, 0) / buf.length);
    stage.voice(Math.min(1, Math.sqrt(rms) * 1.9));
    frame = requestAnimationFrame(draw);
  };
  draw();
}

function release() {
  clearInterval(ticker);
  cancelAnimationFrame(frame);
  unlisten?.();
  unlisten = null;
  stream?.getTracks().forEach((t) => t.stop());
  audioCtx?.close();
  stream = audioCtx = null;
  awake?.release().catch(() => {});
  awake = null;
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
    steps.reset();
    history.end();
    stage.write("");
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
  finished = null;
  while (jobs.length) {
    const job = jobs[0];
    history.begin(job.file || "Neue Aufnahme", "working");
    stage.write("");
    const total = done + problems.length + jobs.length;
    setState("working", total > 1 ? `${done + problems.length + 1} von ${total}: ${job.file || "Aufnahme"}` : job.file || "Einen Moment …");
    try {
      finished = await convert(job);
      unsaved ||= !finished.saved;
      done++;
    } catch (err) {
      steps.fail();
      history.end();
      if (err instanceof LoggedOut) {
        jobs.push(...keep);
        state = "idle";
        return showLogin("Bitte melde dich neu an. Deine Aufnahme bleibt erhalten.");
      }
      if (!(err instanceof Failure)) { // keine Verbindung: der Rest würde genauso scheitern
        jobs.push(...keep);
        return setState("idle", "Keine Verbindung. Noch nicht umgewandelt, aber noch da.", { error: true });
      }
      problems.push(job.file ? `${job.file}: ${err.message}` : err.message);
      if (err.keep) keep.push(job);
    }
    jobs.shift();
  }
  jobs.push(...keep);
  if (problems.length) return setState("idle", problems.join(" "), { error: true, done: done > 0 });
  if (unsaved) return setState("idle", "Der Text ist da, aber noch nicht im Verlauf gespeichert.", { error: true, done: true });
  setState("idle", done > 1 ? `Fertig, ${done} umgewandelt. Hier steht der letzte Text.` : `Fertig nach ${steps.duration(finished.wait)}`, { done: true });
  if (view === "stage") $("result-copy").focus({ preventScroll: true });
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
  let audio = 0, parts = 1, result = null, heard = "";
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
    } else if (m.step === "slow" && parts === 1) {
      steps.note("recognize", m.reason === "cold" ? "Erkennen, läuft erst an" : "Erkennen, wartet kurz");
    } else if (m.step === "part") {
      steps.note("recognize", `Erkennen, Teil ${m.done + 1} von ${parts}`);
      if (m.text) stage.write("", (heard = [heard, m.text].filter(Boolean).join(" ")));
    } else if (m.step === "done") {
      steps.end("recognize", (times.recognize = m.ms));
      result = m.text;
      tokens.recognize = m.tokens;
      stage.write("", result); // lesbar, aber noch blass: Das Glätten ändert vielleicht etwas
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
  // Rückweg über das Netz: alles, was die übrigen Schritte nicht erklären.
  times.output = Math.max(0, performance.now() - began - times.upload - times.decode - times.recognize - (times.polish || 0));
  steps.end("output", times.output);
  steps.finish(times);
  if (!result) throw new Failure(file ? "Darin ist nichts zu verstehen." : "Ich habe nichts verstanden. Sprich etwas lauter oder prüf das Mikrofon.");
  stage.write(result);
  return { ...(await history.add({ text: result, raw, audio, parts, bytes: blob.size, times, tokens, file })), wait: steps.processing(times) };
}

/* ---------- Dateien: ziehen, einfügen, auswählen ---------- */

function take(files) {
  if (!files.length) return;
  if (state === "recording" || state === "starting") {
    return toast("Beende erst die Aufnahme, dann die Datei hierher ziehen.");
  }
  const large = files.filter((f) => f.size > maxBytes);
  jobs.push(...files.filter((f) => f.size <= maxBytes).map((f) => ({ blob: f, file: f.name.slice(-255) })));
  if (large.length && !jobs.length) {
    return setState("idle", `${large.map((f) => f.name).join(", ")}: zu groß, höchstens ${Math.round(maxBytes / 2 ** 20)} MB.`, { error: true });
  }
  go("stage");
  work();
}

const hasFiles = (e) => !$("studio").hidden && e.dataTransfer?.types.includes("Files");
const dragging = (yes) => document.body.classList.toggle("dragging", yes);
addEventListener("dragover", (e) => {
  if (!hasFiles(e)) return;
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

$("orb").addEventListener("click", () => (state === "recording" ? stop() : start()));
$("result-new").addEventListener("click", start);
$("result-open").addEventListener("click", () => { go("history"); history.reveal(finished.id); });
$("result-copy").addEventListener("click", async () => {
  const b = $("result-copy");
  try { await navigator.clipboard.writeText(stage.text()); b.textContent = "Kopiert"; b.dataset.is = "done"; } catch { b.textContent = "Kopieren ging nicht"; }
  setTimeout(() => { b.textContent = "Kopieren"; delete b.dataset.is; }, 1800);
});
$("live").checked = recall(LIVE_KEY) === "an";
$("live").addEventListener("change", () => {
  remember(LIVE_KEY, $("live").checked ? "an" : "aus");
  if (!$("live").checked && state === "recording") stage.write("");
});
$("discard").addEventListener("click", () => stop(true));
$("retry").addEventListener("click", work);

document.addEventListener("keydown", (e) => {
  if ($("studio").hidden || e.repeat || document.querySelector("dialog[open]")) return;
  if (e.key === "Escape" && !wide.matches && $("studio").classList.contains("menu")) return menu(false);
  if (e.key === "Escape" && state === "recording") return stop(true);
  // In Feldern und auf Knöpfen behält die Leertaste ihre normale Aufgabe.
  if (e.code === "Space" && !e.target.closest("textarea, input, button, a, [contenteditable]")) {
    e.preventDefault();
    state === "recording" ? stop() : start();
  }
});
window.addEventListener("beforeunload", (e) => { if (state === "recording" || jobs.length || history.pending()) e.preventDefault(); });

history.init(() => go("stage"));
usage.init();
enter();
