// Die sechs Schritte einer Aufnahme: Anzeige unter der Kopfleiste und Namen für das Protokoll.
export const STEPS = [
  ["record", "Aufnehmen"],
  ["upload", "Übertragen"],
  ["decode", "Ton aufbereiten"],
  ["recognize", "Sprache erkennen"],
  ["polish", "Text glätten"],
  ["output", "Text ausgeben"],
];

export const nr = (n, digits = 1) => n.toLocaleString("de-DE", { maximumFractionDigits: digits });
export function duration(ms) {
  if (ms < 1) return "< 1 ms";
  if (ms < 1000) return `${Math.round(ms)} ms`;
  if (ms < 60000) return `${nr(ms / 1000)} s`;
  const s = Math.round(ms / 1000);
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")} min`;
}
// Alles nach dem Stopp, also ohne die Aufnahme selbst
// Was schon beim Sprechen lief, darauf hat niemand gewartet.
export const waited = (t) => Math.max(0, processing(t) - (t.ahead || 0));
export const processing = (t) => STEPS.slice(1).reduce((sum, [key]) => sum + (t[key] || 0), 0);

const list = document.getElementById("steps");
const total = document.getElementById("total");
for (const [key, name] of STEPS) {
  const li = document.createElement("li");
  li.dataset.step = key;
  li.innerHTML = '<span class="dot"><svg viewBox="0 0 12 12" aria-hidden="true"><path d="M2 6.5 5 9.5 10 3"/></svg></span><span class="name"></span><span class="ms">–</span>';
  li.querySelector(".name").textContent = name;
  list.append(li);
}
const row = (key) => list.querySelector(`[data-step=${key}]`);
let live;

export const FILE_STEP = "Datei öffnen"; // ersetzt bei hochgeladenen Dateien den ersten Schritt

export function reset() {
  clearInterval(live);
  for (const [key, name] of STEPS) {
    const li = row(key);
    delete li.dataset.is;
    li.querySelector(".name").textContent = name;
    li.querySelector(".ms").textContent = "–";
  }
  total.textContent = "–";
}

export function begin(key) {
  clearInterval(live);
  const li = row(key), since = performance.now();
  li.dataset.is = "active";
  const show = () => (li.querySelector(".ms").textContent = `${nr(Math.floor((performance.now() - since) / 100) / 10)} s`);
  show();
  live = setInterval(show, 100);
}

export function note(key, text) {
  row(key).querySelector(".name").textContent = text;
}

export function end(key, ms, name = STEPS.find(([k]) => k === key)[1]) {
  clearInterval(live);
  const li = row(key);
  li.dataset.is = "done";
  li.querySelector(".name").textContent = name;
  li.querySelector(".ms").textContent = duration(ms);
}

export function off(key) {
  row(key).dataset.is = "off";
  row(key).querySelector(".ms").textContent = "aus";
}

export function fail() {
  clearInterval(live);
  const li = list.querySelector("[data-is=active]");
  if (!li) return;
  li.dataset.is = "error";
  li.querySelector(".ms").textContent = "Fehler";
}

export const finish = (times) => (total.textContent = duration(processing(times)));
