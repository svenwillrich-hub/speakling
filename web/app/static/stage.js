// Die Aufnahme groß: Mikrofon, das mit der Stimme wächst, Wellen, danach der entstehende Text zum Kopieren.
import { $, clock, el } from "/dom.js";

const HISTORY = 96; // so viele Ausschläge zeigt die Welle
const QUIET = 3500; // Millisekunden ganz ohne Ton, dann stimmt etwas mit dem Mikrofon nicht
const still = matchMedia("(prefers-reduced-motion: reduce)");
const HINTS = { idle: "Tippen und sprechen", starting: "Mikrofon wird geöffnet …", working: "", done: "" };
const LABELS = { idle: "Aufnahme starten", starting: "Mikrofon wird geöffnet", recording: "Aufnahme beenden", working: "Wird umgewandelt", done: "Neue Aufnahme" };
const levels = new Array(HISTORY).fill(0);
let phase = "idle", level = 0, heardAt = 0, last = 0, shown = "", whole = "", hint = "", paint;

export function show(next, text = HINTS[next] || "", isError = false) {
  phase = next;
  hint = text;
  $("stage").dataset.phase = next;
  $("orb").disabled = next === "starting" || next === "working";
  $("orb").setAttribute("aria-label", LABELS[next]);
  $("status").textContent = text;
  $("status").classList.toggle("error", isError);
  if (next === "recording") { levels.fill(0); level = 0; heardAt = last = performance.now(); write("", ""); }
  if (next !== "recording") { level = 0; ripple(); }
}

export const time = (s) => { $("time").textContent = clock(s); };

/* ---------- Stimme ---------- */

// Drei Wellen laufen dem Mikrofon hinterher: Jede zeigt, wie laut es kurz davor war.
function ripple() {
  const s = $("orb").style, at = (back) => levels[HISTORY - 1 - back];
  s.setProperty("--level", level.toFixed(3));
  for (const [n, back] of [[1, 2], [2, 5], [3, 9]]) s.setProperty(`--wave-${n}`, (phase === "recording" ? at(back) : 0).toFixed(3));
}

// Lautstärke 0 bis 1, kommt bei jedem Bild. Steigt sofort, fällt langsam: So wirkt es wie eine Stimme, nicht wie Flackern.
export function voice(loud) {
  const now = performance.now();
  level = loud > level ? loud : level * 0.88 + loud * 0.12;
  if (loud > 0.05) heardAt = now;
  if (now - last >= 45) {
    last = now;
    levels.push(level);
    levels.shift();
    const silent = now - heardAt > QUIET, text = silent ? "Ich höre nichts. Ist das richtige Mikrofon gewählt?" : hint;
    if ($("status").textContent !== text) $("status").textContent = text;
    wave();
  }
  ripple();
}

// Die letzten Sekunden als Balken, in der Mitte das Neueste. Nach außen wird es älter und blasser.
function wave() {
  const c = $("wave"), ratio = devicePixelRatio || 1, w = c.clientWidth, h = c.clientHeight;
  if (!w) return;
  if (c.width !== Math.round(w * ratio)) { c.width = Math.round(w * ratio); c.height = Math.round(h * ratio); }
  paint ||= c.getContext("2d");
  paint.setTransform(ratio, 0, 0, ratio, 0, 0);
  paint.clearRect(0, 0, w, h);
  paint.fillStyle = getComputedStyle(c).color;
  const step = 7, half = Math.min(Math.floor(w / 2 / step), HISTORY - 1);
  for (let i = 0; i <= half; i++) {
    const v = levels[HISTORY - 1 - i], tall = 4 + v * (h - 4);
    paint.globalAlpha = 1 - (i / half) * 0.85;
    for (const x of i ? [w / 2 + i * step, w / 2 - i * step] : [w / 2]) {
      paint.beginPath();
      paint.roundRect(x - 2, (h - tall) / 2, 4, tall, 2);
      paint.fill();
    }
  }
}

/* ---------- Text ---------- */

// Fester Text ist hell, was sich noch ändern kann, blasser. Neue Wörter blenden nacheinander ein.
export function write(text, draft = "") {
  const box = $("result-text"), key = `${text}\n${draft}`;
  if (key === shown) return;
  const before = box.querySelector(".firm")?.textContent || "", firm = el("span", "firm"), bottom = box.scrollTop + box.clientHeight >= box.scrollHeight - 30;
  shown = key;
  whole = [text, draft].filter(Boolean).join(" ");
  const old = text.startsWith(before) ? before : "", fresh = text.slice(old.length).split(/(?<=\s)/);
  firm.append(old);
  if (still.matches || !text) firm.append(fresh.join(""));
  else {
    const pause = Math.min(28, 900 / fresh.length); // auch ein langer Text steht nach einer Sekunde ganz da
    fresh.forEach((word, i) => { const s = el("span", "word", word); s.style.animationDelay = `${i * pause}ms`; firm.append(s); });
  }
  box.replaceChildren(firm, ...(draft ? [text ? " " : "", el("span", "pale", draft)] : []));
  box.hidden = !text && !draft;
  if (bottom && phase === "recording") box.scrollTop = box.scrollHeight;
}

export const text = () => whole;
