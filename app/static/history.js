// Verlauf mit Protokoll. Liegt nur in diesem Browser, der Server speichert nichts.
import { STEPS, duration, nr, processing } from "/steps.js";

const KEY = "speakling.verlauf";
const MAX = 200;
const $ = (id) => document.getElementById(id);
const open = new Set();
let entries = [];
let onInsert = () => {};

try {
  const saved = JSON.parse(localStorage.getItem(KEY));
  if (Array.isArray(saved)) entries = saved.filter((e) => e?.id && e.text && e.times);
} catch { /* gesperrter oder beschädigter Speicher: leer beginnen */ }

function save() {
  for (;;) {
    try { return localStorage.setItem(KEY, JSON.stringify(entries)); } catch {
      if (entries.length < 2) return; // Speicher gesperrt: Verlauf gilt bis zum Neuladen
      entries.pop(); // Speicher voll: älteste Einträge fallen weg
    }
  }
}

const el = (tag, cls, text) => {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text != null) e.textContent = text;
  return e;
};
const words = (t) => t.split(/\s+/).filter(Boolean).length;

function when(iso) {
  const d = new Date(iso), today = new Date(), yesterday = new Date();
  yesterday.setDate(today.getDate() - 1);
  const time = d.toLocaleTimeString("de-DE", { hour: "2-digit", minute: "2-digit" });
  if (d.toDateString() === today.toDateString()) return `Heute ${time}`;
  if (d.toDateString() === yesterday.toDateString()) return `Gestern ${time}`;
  return `${d.toLocaleDateString("de-DE", { day: "2-digit", month: "2-digit" })} ${time}`;
}

function button(text, action) {
  const b = el("button", "quiet", text);
  b.addEventListener("click", () => action(b));
  return b;
}

function protocol(e) {
  const box = el("div", "log"), bar = el("div", "split"), dl = el("dl");
  const line = (name, value, color, cls) => {
    const row = el("div", cls);
    if (color) row.append(el("i")), (row.firstChild.dataset.c = color);
    row.append(el("dt", "", name), el("dd", "", value));
    dl.append(row);
  };
  for (const [key, name] of STEPS) {
    line(name, duration(e.times[key] || 0), key);
    if (key === "record") continue;
    const part = el("i");
    part.dataset.c = key;
    part.style.flexGrow = Math.max(e.times[key] || 0, 1);
    bar.append(part);
  }
  const sum = processing(e.times);
  line("Nach dem Stopp", duration(sum), "", "sum");
  line("Tempo", `${nr((e.audio * 1000) / Math.max(sum, 1), 0)}-fache Echtzeit`, "", "meta");
  line("Umfang", `${words(e.text)} ${words(e.text) === 1 ? "Wort" : "Wörter"}, ${nr(e.bytes / 1024, 0)} KB Ton`, "", "meta");
  if (e.parts > 1) line("Abschnitte", String(e.parts), "", "meta");
  bar.setAttribute("aria-hidden", "true");
  box.append(bar, dl);
  return box;
}

function item(e) {
  const li = el("li"), row = el("button", "row"), detail = el("div", "entry");
  row.append(el("span", "when", when(e.at)), el("span", "snippet", e.text), el("span", "took", `${duration(e.times.record)} Ton in ${duration(processing(e.times))}`));
  row.insertAdjacentHTML("beforeend", '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="m4 6 4 4 4-4"/></svg>');
  const left = el("div"), actions = el("div", "do");
  actions.append(
    button("Kopieren", async (b) => {
      try { await navigator.clipboard.writeText(e.text); b.textContent = "Kopiert"; } catch { b.textContent = "Nicht möglich"; }
      setTimeout(() => (b.textContent = "Kopieren"), 1600);
    }),
    button("In den Text übernehmen", () => onInsert(e.text)),
    button("Löschen", () => {
      entries = entries.filter((x) => x.id !== e.id);
      save();
      render();
    }),
  );
  left.append(el("p", "full", e.text), actions);
  const show = (yes) => {
    row.setAttribute("aria-expanded", yes);
    detail.hidden = !yes;
    yes ? open.add(e.id) : open.delete(e.id);
    if (yes && !detail.firstChild) detail.append(left, protocol(e));
  };
  row.addEventListener("click", () => show(detail.hidden));
  show(open.has(e.id));
  li.append(row, detail);
  return li;
}

function render() {
  $("history").replaceChildren(...entries.map(item));
  $("history-empty").hidden = entries.length > 0;
  $("history-clear").hidden = !entries.length;
  const mean = entries.reduce((s, e) => s + processing(e.times), 0) / (entries.length || 1);
  $("history-info").textContent = entries.length
    ? `${entries.length} ${entries.length === 1 ? "Aufnahme" : "Aufnahmen"}, im Schnitt ${duration(mean)}. Nur in diesem Browser gespeichert.` : "";
}

export function add(entry) {
  entries = [{ id: `${Date.now()}-${Math.random().toString(36).slice(2, 7)}`, at: new Date().toISOString(), ...entry }, ...entries].slice(0, MAX);
  save();
  render();
}

export function init(insert) {
  onInsert = insert;
  let armed;
  const button = $("history-clear");
  const calm = () => { clearTimeout(armed); armed = null; button.textContent = "Alle löschen"; };
  button.addEventListener("click", () => {
    if (!armed) {
      button.textContent = "Wirklich alle löschen?";
      return (armed = setTimeout(calm, 4000));
    }
    calm();
    entries = [];
    open.clear();
    save();
    render();
  });
  render();
}
