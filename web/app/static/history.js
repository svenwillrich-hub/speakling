// Gemeinsamer Verlauf mit Protokoll. Liegt auf dem Server, sichtbar für alle mit Zugang.
import { FILE_STEP, STEPS, duration, nr, processing } from "/steps.js";

const OLD_KEY = "speakling.verlauf"; // frühere Fassung: Verlauf nur in diesem Browser
const PAGE = 50;
const $ = (id) => document.getElementById(id);
const expanded = new Set();
let me = "", person = null, limit = PAGE, data = { people: [], items: [] }, shown = "", poll;
let onInsert = () => {};

const same = (a, b) => a.toLowerCase() === b.toLowerCase();
const api = (path, method = "GET", body) =>
  fetch(`/api/recordings${path}`, { method, headers: body ? { "Content-Type": "application/json" } : {}, body: body && JSON.stringify(body) });

async function load() {
  const wanted = person;
  try {
    const r = await api(`?limit=${limit}${wanted ? `&person=${encodeURIComponent(wanted)}` : ""}`);
    if (!r.ok || wanted !== person || !me) return;
    data = await r.json();
  } catch { return; } // offline: letzten Stand stehen lassen
  render();
}

async function remove(path) {
  try {
    const r = await api(path, "DELETE");
    if (!r.ok) throw new Error((await r.json()).detail);
  } catch (err) {
    $("history-info").textContent = err instanceof TypeError ? "Keine Verbindung. Nichts gelöscht." : err.message;
    return;
  }
  await load();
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

const longest = (t) => STEPS.slice(1).map(([key]) => key).reduce((a, b) => ((t[b] || 0) > (t[a] || 0) ? b : a));

// Schnitt je Schritt. Glätten zählt nur, wo es an war, sonst sähe es schneller aus, als es ist.
function breakdown(sums, count, polished) {
  const steps = Object.fromEntries(STEPS.slice(1).map(([key]) => [key, (sums[key] || 0) / ((key === "polish" ? polished : count) || 1)]));
  const box = $("breakdown"), total = processing(steps);
  box.hidden = !count || !total;
  if (box.hidden) return;
  const top = longest(steps);
  $("slowest").textContent = `Am längsten dauert „${STEPS.find(([key]) => key === top)[1]}“: ${nr((steps[top] / total) * 100, 0)} % der Zeit nach dem Stopp`;
  $("export").href = `/api/recordings.csv${person ? `?person=${encodeURIComponent(person)}` : ""}`;
  const parts = STEPS.slice(1).map(([key, name]) => {
    const bar = el("i"), row = el("div", key === top ? "longest" : ""), mark = el("i");
    bar.dataset.c = mark.dataset.c = key;
    bar.style.flexGrow = Math.max(steps[key] / total, .001) * 1000;
    const rare = key === "polish" && polished < count;
    row.append(mark, el("dt", "", name), el("dd", "", !rare ? duration(steps[key]) : polished ? `${duration(steps[key])} (${polished} von ${count})` : "aus"));
    return [bar, row];
  });
  box.querySelector(".split").replaceChildren(...parts.map(([bar]) => bar));
  box.querySelector("dl").replaceChildren(...parts.map(([, row]) => row));
}

function protocol(e) {
  const box = el("div", "log"), bar = el("div", "split"), dl = el("dl");
  const slowest = longest(e.times);
  const line = (name, value, color, cls) => {
    const row = el("div", cls);
    if (color) row.append(el("i")), (row.firstChild.dataset.c = color);
    row.append(el("dt", "", name), el("dd", "", value));
    dl.append(row);
  };
  for (const [key, name] of STEPS) {
    const off = key === "polish" && e.times.polish == null;
    const label = e.file && key === "record" ? FILE_STEP : key === "polish" && !off && !e.raw ? "Glätten ging nicht" : name;
    line(label, off ? "aus" : duration(e.times[key] || 0), key, key === slowest ? "longest" : "");
    if (key === "record" || off) continue;
    const part = el("i");
    part.dataset.c = key;
    part.style.flexGrow = Math.max(e.times[key] || 0, 1);
    bar.append(part);
  }
  const sum = processing(e.times);
  line("Verarbeitung", duration(sum), "", "sum");
  line("Tempo", `${nr((e.audio * 1000) / Math.max(sum, 1), 0)}-fache Echtzeit`, "", "meta");
  line("Umfang", `${words(e.text)} ${words(e.text) === 1 ? "Wort" : "Wörter"}, ${nr(e.bytes / 1024, 0)} KB Ton`, "", "meta");
  if (e.file) line("Tonlänge", duration(e.audio * 1000), "", "meta");
  if (e.parts > 1) line("Abschnitte", String(e.parts), "", "meta");
  bar.setAttribute("aria-hidden", "true");
  box.append(bar, dl);
  return box;
}

function item(e) {
  const li = el("li"), row = el("button", "row"), detail = el("div", "entry");
  const head = el("span", "when");
  if (!person) head.append(el("span", "who", e.person), " ");
  head.append(when(e.at));
  const snippet = el("span", "snippet");
  if (e.kind === "notes") snippet.append(el("span", "tag", "Notizen"), " ");
  snippet.append(e.text);
  row.append(head, snippet, el("span", "took", `${duration(e.audio * 1000)} Ton in ${duration(processing(e.times))}`));
  row.insertAdjacentHTML("beforeend", '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="m4 6 4 4 4-4"/></svg>');
  const left = el("div"), actions = el("div", "do");
  actions.append(
    button("Kopieren", async (b) => {
      try { await navigator.clipboard.writeText(e.text); b.textContent = "Kopiert"; } catch { b.textContent = "Nicht möglich"; }
      setTimeout(() => (b.textContent = "Kopieren"), 1600);
    }),
    button("In den Text übernehmen", () => onInsert(e.text)),
  );
  if (same(e.person, me)) actions.append(button("Löschen", () => remove(`/${e.id}`)));
  if (e.file) left.append(el("p", "file", e.file));
  const full = el("p", "full", e.text);
  if (e.raw) actions.append(button("Original zeigen", (b) => {
    const original = b.textContent === "Original zeigen";
    full.textContent = original ? e.raw : e.text;
    b.textContent = original ? "Geglättet zeigen" : "Original zeigen";
  }));
  left.append(full, actions);
  const show = (yes) => {
    row.setAttribute("aria-expanded", yes);
    detail.hidden = !yes;
    yes ? expanded.add(e.id) : expanded.delete(e.id);
    if (yes && !detail.firstChild) detail.append(left, protocol(e));
  };
  row.addEventListener("click", () => show(detail.hidden));
  show(expanded.has(e.id));
  li.append(row, detail);
  return li;
}

function chip(name, count, value) {
  const b = el("button", "", name);
  b.append(el("span", "", String(count)));
  b.setAttribute("aria-pressed", value === null ? person === null : person !== null && same(person, value));
  b.addEventListener("click", () => {
    person = value;
    limit = PAGE;
    b.parentElement.querySelectorAll("button").forEach((x) => x.setAttribute("aria-pressed", x === b));
    load();
  });
  return b;
}

function render() {
  const key = JSON.stringify([data, person, me]);
  if (key === shown) return; // nichts Neues: Auswahl und Fokus in Ruhe lassen
  shown = key;
  const { people, items } = data;
  const none = { count: 0, timed: 0, polished: 0, steps: {} };
  const all = people.reduce((s, p) => ({
    count: s.count + p.count, timed: s.timed + p.timed, polished: s.polished + p.polished,
    steps: Object.fromEntries(STEPS.slice(1).map(([key]) => [key, (s.steps[key] || 0) + p.steps[key]])),
  }), none);
  const now = person === null ? all : people.find((p) => same(p.name, person)) || none;
  breakdown(now.steps, now.timed, now.polished);
  $("history").replaceChildren(...items.map(item));
  $("people").hidden = !people.length;
  $("people").replaceChildren(chip("Alle", all.count, null), ...people.map((p) => chip(p.name, p.count, p.name)));
  $("history-empty").hidden = items.length > 0;
  $("history-empty").textContent = person && !same(person, me) ? "Hier ist nichts mehr." : "Noch keine Aufnahmen. Jede neue steht hier mit Text und Protokoll.";
  $("history-clear").hidden = !people.some((p) => same(p.name, me));
  $("history-more").hidden = items.length >= now.count;
  $("history-info").textContent = now.count
    ? `${now.count} ${now.count === 1 ? "Aufnahme" : "Aufnahmen"}${now.timed ? `, im Schnitt ${duration(processing(now.steps) / now.timed)}` : ""}` : "";
}

export async function add(entry) {
  try {
    const r = await api("", "POST", entry);
    if (!r.ok) return false;
  } catch { return false; }
  await load();
  return true;
}

/* ---------- Übernahme aus der früheren Fassung ---------- */

function old() {
  try {
    const saved = JSON.parse(localStorage.getItem(OLD_KEY));
    return Array.isArray(saved) ? saved.filter((e) => e?.text && e.times) : [];
  } catch { return []; }
}

function offerImport() {
  const n = old().length;
  $("history-import").hidden = !n;
  $("history-import").firstElementChild.textContent = `${n} frühere ${n === 1 ? "Aufnahme liegt" : "Aufnahmen liegen"} nur in diesem Browser.`;
}

async function importOld(b) {
  b.disabled = true;
  let rest = old();
  while (rest.length) {
    const { text, audio, parts, bytes, times, at } = rest.at(-1); // älteste zuerst
    try { if (!(await api("", "POST", { text, audio, parts, bytes, times, at })).ok) break; } catch { break; }
    rest = rest.slice(0, -1);
    rest.length ? localStorage.setItem(OLD_KEY, JSON.stringify(rest)) : localStorage.removeItem(OLD_KEY);
  }
  b.disabled = false;
  offerImport();
  load();
}

/* ---------- Anfang und Ende einer Anmeldung ---------- */

export function open(name) {
  close();
  me = name;
  offerImport();
  load();
  poll = setInterval(() => document.hidden || load(), 15000); // Neues von anderen
}

export function close() {
  clearInterval(poll);
  me = "";
  person = null;
  limit = PAGE;
  shown = "";
  data = { people: [], items: [] };
  expanded.clear();
  $("history").replaceChildren();
}

export function init(insert) {
  onInsert = insert;
  const clear = $("history-clear");
  let armed;
  const calm = () => { clearTimeout(armed); armed = null; clear.textContent = "Meine löschen"; };
  clear.addEventListener("click", () => {
    if (!armed) {
      const n = data.people.find((p) => same(p.name, me))?.count;
      clear.textContent = `Wirklich alle ${n} von dir löschen?`;
      return (armed = setTimeout(calm, 4000));
    }
    calm();
    remove("");
  });
  $("history-more").addEventListener("click", () => { limit += PAGE; load(); });
  $("history-import").lastElementChild.addEventListener("click", (e) => importOld(e.target));
  document.addEventListener("visibilitychange", () => { if (me && !document.hidden) load(); });
}
