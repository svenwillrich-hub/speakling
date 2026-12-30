const $ = (id) => document.getElementById(id);
const touch = matchMedia("(pointer: coarse)").matches;
const IDLE = touch ? "Tippen und lossprechen." : "Klicken oder Leertaste drücken und lossprechen.";

let state = "idle"; // idle | starting | recording | working
let maxSeconds = 600;
let recorder, stream, audioCtx, chunks, startedAt, ticker, frame, discarded, lastBlob;

function setState(next, message = "", isError = false) {
  state = next;
  $("studio").dataset.state = next;
  $("record").disabled = next === "working" || next === "starting";
  $("record-label").textContent = next === "recording" ? "Aufnahme beenden" : "Aufnahme starten";
  $("discard").hidden = next !== "recording";
  $("retry").hidden = !(next === "idle" && lastBlob);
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

function append(text) {
  const box = $("text");
  const before = box.value.trimEnd();
  box.value = before ? `${before} ${text}` : text;
  box.scrollTop = box.scrollHeight;
  showText();
}

/* ---------- Anmeldung ---------- */

function showLogin(message = "") {
  $("studio").hidden = $("logout").hidden = true;
  $("login").hidden = false;
  $("login-error").textContent = message;
  $("password").focus();
}

async function enter() {
  let r;
  try { r = await fetch("/api/me"); } catch { return showLogin("Speakling ist gerade nicht erreichbar."); }
  if (!r.ok) return showLogin();
  maxSeconds = (await r.json()).max_seconds;
  $("login").hidden = true;
  $("studio").hidden = $("logout").hidden = false;
  setState("idle", lastBlob ? "Deine letzte Aufnahme ist noch da." : IDLE);
}

$("login-form").addEventListener("submit", async (e) => {
  e.preventDefault();
  $("login-error").textContent = "";
  try {
    const r = await fetch("/api/login", {
      method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ password: $("password").value }),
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
  lastBlob = null;
  $("text").value = "";
  showText();
  showLogin();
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
  lastBlob = null;
  recorder.ondataavailable = (e) => e.data.size && chunks.push(e.data);
  recorder.onstop = finish;
  stream.getAudioTracks()[0].onended = () => stop(); // Mikrofon abgezogen: bis dahin Gesagtes behalten
  recorder.start(1000);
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
  recorder.stop();
}

function finish() {
  release();
  if (discarded) {
    $("time").textContent = "0:00";
    return setState("idle", "Verworfen.");
  }
  lastBlob = new Blob(chunks, { type: recorder.mimeType });
  send();
}

async function send() {
  setState("working", "Wird in Text umgewandelt …");
  try {
    const r = await fetch("/api/transcribe", { method: "POST", headers: { "Content-Type": lastBlob.type }, body: lastBlob });
    if (r.status === 401) {
      state = "idle";
      return showLogin("Bitte melde dich neu an. Deine Aufnahme bleibt erhalten.");
    }
    const data = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(data.detail || "Das hat nicht geklappt.");
    lastBlob = null;
    $("time").textContent = "0:00";
    if (!data.text) return setState("idle", "Ich habe nichts verstanden. Sprich etwas lauter oder prüf das Mikrofon.", true);
    append(data.text);
    setState("idle", `Fertig nach ${data.seconds.toLocaleString("de-DE", { maximumFractionDigits: 1 })} s.`);
  } catch (err) {
    setState("idle", err instanceof TypeError ? "Keine Verbindung. Deine Aufnahme ist noch da." : err.message, true);
  }
}

$("record").addEventListener("click", () => (state === "recording" ? stop() : start()));
$("discard").addEventListener("click", () => stop(true));
$("retry").addEventListener("click", send);

document.addEventListener("keydown", (e) => {
  if ($("studio").hidden || e.repeat) return;
  if (e.key === "Escape" && state === "recording") return stop(true);
  // In Textfeld und auf Knöpfen behält die Leertaste ihre normale Aufgabe.
  if (e.code === "Space" && !e.target.closest("textarea, input, button")) {
    e.preventDefault();
    state === "recording" ? stop() : start();
  }
});
window.addEventListener("beforeunload", (e) => { if (state === "recording" || lastBlob) e.preventDefault(); });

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

enter();
