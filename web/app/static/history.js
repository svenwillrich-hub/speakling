// Der eigene Verlauf, links. Liegt auf dem Server, sichtbar nur mit dem eigenen Passwort. Was ausgewählt ist, zeigt detail.js.
import * as detail from "/detail.js";
import { $, api, button, dots, el, plain, title, when } from "/dom.js";
import * as notes from "/notes.js";
import { duration, waited } from "/steps.js";

const OLD_KEY = "speakling.verlauf"; // frühere Fassung: Verlauf nur in diesem Browser
const PAGE = 50;
const wide = matchMedia("(min-width: 60rem)"); // darunter liegt die Aufnahme über dem Verlauf
let me = "", query = "", limit = PAGE, data = null, loaded = "", shown = "", poll, undoTimer, typing;
let live = null; // was gerade aufgenommen oder umgewandelt wird
let selected = null, current = null, before = null; // Nummer, letzter Stand und was vor der Aufnahme offen war
const unsaved = []; // fertig, aber noch nicht auf dem Server

async function load() {
  const wanted = query, what = `?limit=${limit}${wanted ? `&query=${encodeURIComponent(wanted)}` : ""}`;
  try {
    const r = await api(what + (data && loaded === what ? `&known=${data.stand}` : "")); // dann kommt nur Neues
    if (!r.ok || wanted !== query || !me) return;
    const d = await r.json();
    if (!d.same) { data = d; loaded = what; }
  } catch { return; } // offline: letzten Stand stehen lassen
  render();
}

/* ---------- Auswahl: immer genau eine Aufnahme ---------- */

const items = () => data?.items || [];
const all = () => [...(live ? [live] : []), ...(query ? [] : unsaved), ...items()];

function select(id) {
  selected = id;
  current = all().find((e) => e.id === id) || null;
  $("studio").classList.toggle("reading", !!current); // auf dem Handy
  mark();
}

function mark() {
  for (const li of $("history").children) {
    const on = li.dataset.id === String(selected);
    li.classList.toggle("selected", on);
    li.querySelector(".row").setAttribute("aria-pressed", on);
  }
  detail.show(current);
}

async function remove(path) {
  try {
    const r = await api(path, "DELETE");
    if (!r.ok) throw new Error((await r.json()).detail);
  } catch (err) {
    $("history-info").textContent = err instanceof TypeError ? "Keine Verbindung. Nichts gelöscht." : err.message;
    return false;
  }
  await load();
  return true;
}

// Löscht sofort, ohne Rückfrage. Dafür lässt es sich ein paar Sekunden lang zurückholen.
async function discard(e) {
  const { id, text, raw, lines, audio, parts, bytes, times, tokens: used, file, kind, client, at, title: name, summary } = e;
  const n = items().findIndex((x) => x.id === id), next = items()[n + 1] || items()[n - 1];
  await notes.flush(); // sonst fehlte beim Zurückholen der letzte Satz
  if (selected === id) { notes.leave(); selected = wide.matches && next ? next.id : null; current = null; }
  if (!(await remove(`/${id}`))) return load();
  const box = $("undo"), done = () => { clearTimeout(undoTimer); box.hidden = true; };
  box.firstElementChild.textContent = "Gelöscht.";
  box.hidden = false;
  clearTimeout(undoTimer);
  undoTimer = setTimeout(done, 8000);
  box.lastElementChild.onclick = async () => {
    done();
    const r = await api("", "POST", { restore: id, text, raw, lines, audio, parts, bytes, times, tokens: used, file, kind, client, at, title: name, summary }).catch(() => null);
    if (!r?.ok) $("history-info").textContent = "Zurückholen ging nicht.";
    await load();
    if (r?.ok) select((await r.json()).id);
  };
}

const COPY = '<svg viewBox="0 0 20 20" aria-hidden="true"><rect x="7" y="7" width="9.5" height="9.5" rx="2"/><path d="M13 7V5.5a2 2 0 0 0-2-2H5.5a2 2 0 0 0-2 2V11a2 2 0 0 0 2 2H7"/></svg>';
const CHECK = '<svg viewBox="0 0 20 20" aria-hidden="true"><path d="m4 10.5 4 4 8-9"/></svg>';
const CROSS = '<svg viewBox="0 0 20 20" aria-hidden="true"><path d="m5 5 10 10M15 5 5 15"/></svg>';

// Kopiert den ganzen Text direkt aus der Zeile, ohne sie aufzuklappen.
function copier(e) {
  let timer;
  const look = (icon, hint, label, is = "") => {
    b.innerHTML = icon;
    b.title = hint;
    b.setAttribute("aria-label", label);
    b.dataset.is = is;
  };
  const calm = () => look(COPY, "Kopieren", `„${title(e)}“ kopieren`);
  const b = button("", async () => {
    clearTimeout(timer);
    try {
      await navigator.clipboard.writeText(plain(e));
      look(CHECK, "Kopiert", "Kopiert", "done");
    } catch { look(CROSS, "Kopieren nicht möglich", "Kopieren nicht möglich", "error"); }
    timer = setTimeout(calm, 1600);
  });
  b.className = "icon";
  calm();
  return b;
}

function item(e) {
  const li = el("li"), line = el("div", "line"), row = el("button", "row"), head = el("span", "when"), snippet = el("span", "snippet");
  li.dataset.id = e.id;
  row.append(head, snippet);
  row.addEventListener("click", () => select(e.id));
  line.append(row);
  li.append(line);
  if (e.live) {
    li.classList.add("live");
    head.append(e.state === "recording" ? "Läuft gerade" : "Wird umgewandelt", dots());
    snippet.append(e.title);
    return li;
  }
  head.append(when(e.at));
  if (e.unsaved) snippet.append(el("span", "tag warn", "Nicht gespeichert"), " ");
  if (e.kind === "notes") snippet.append(el("span", "tag", "Gespräch"), " ");
  snippet.append(title(e));
  if (e.noted) snippet.insertAdjacentHTML("beforeend", '<svg class="pen" viewBox="0 0 16 16" role="img" aria-label="mit Notizen"><path d="M10.8 2.7 13.3 5.2 5.5 13H3v-2.5z"/></svg>');
  // Übernommene Gespräche hat Speakling nicht umgewandelt, da gibt es keine Wartezeit
  row.append(el("span", "took", `${duration(e.audio * 1000)} Ton${waited(e.times) ? ` in ${duration(waited(e.times))}` : ""}`));
  if (query && e.hit) row.append(el("span", "hit", e.hit));
  line.append(copier(e));
  if (!e.unsaved) {
    const bin = button("", () => discard(e));
    bin.className = "icon bin";
    bin.title = "Löschen";
    bin.setAttribute("aria-label", `„${title(e)}“ löschen`);
    bin.innerHTML = '<svg viewBox="0 0 20 20" aria-hidden="true"><path d="M3.5 5.5h13M8 5.5V3.5h4v2M5 5.5l.8 11h8.4l.8-11M8.3 8.8v4.6M11.7 8.8v4.6"/></svg>';
    line.append(bin);
  }
  return li;
}

// Nach einer neuen Aufnahme oder beim Abmelden wieder alles zeigen
function search(text) {
  clearTimeout(typing);
  $("search").value = query = text;
  limit = PAGE;
}

function render() {
  const found = all().find((e) => e.id === selected);
  if (found) current = found; // sonst weiter das Letzte zeigen, z. B. nach dem Wechsel der Person
  const key = JSON.stringify([data, query, me, unsaved, live && [live.state, live.title]]);
  if (key !== shown) list(key);
  if (!current && wide.matches && !live) { // am großen Bildschirm steht immer etwas da
    current = all()[0] || null;
    selected = current?.id ?? null;
  }
  mark();
}

function list(key) {
  shown = key;
  if (data) detail.average(data.sum);
  const focus = document.activeElement?.closest?.("#history li")?.dataset.id, count = data?.sum.count || 0, found = data?.found || 0;
  $("history").replaceChildren(...all().map(item));
  if (focus) $("history").querySelector(`[data-id="${focus}"] .row`)?.focus({ preventScroll: true });
  $("search").hidden = !count;
  $("history-empty").hidden = all().length > 0;
  $("history-empty").textContent = query ? "Nichts gefunden. Alle Wörter müssen vorkommen." : "Noch keine Aufnahmen. Jede neue steht hier.";
  $("history-clear").hidden = !count || !!query;
  $("history-more").hidden = items().length >= found;
  $("history-info").textContent = query ? `${found} von ${count}` : count ? `${count} ${count === 1 ? "Aufnahme" : "Aufnahmen"}` : "";
}

/* ---------- Laufende Aufnahme ---------- */

export function begin(name, state) {
  if (!live) before = selected;
  const follow = !live || selected === "live";
  live = { id: "live", live: true, title: name, state, fixed: "", draft: "" };
  if (follow) {
    selected = "live";
    $("studio").classList.add("reading");
    detail.open("transcript");
  }
  render();
}

export function progress(change) {
  if (!live) return;
  live = { ...live, ...change };
  render();
}

export function end() { // verworfen oder misslungen
  if (!live) return;
  live = null;
  if (selected === "live") { selected = before; current = null; $("studio").classList.toggle("reading", all().some((e) => e.id === before)); }
  render();
}

async function store(entry) {
  try {
    const r = await api("", "POST", entry);
    return r.ok ? (await r.json()).id : null;
  } catch { return null; }
}

// Klappt das Speichern nicht, bleibt der Text in der Liste, bis es klappt.
export async function add(entry) {
  const id = await store(entry), follow = selected === "live" || selected === null;
  if (id === null) unsaved.unshift({ ...entry, id: `neu-${Date.now()}`, unsaved: true, person: me, at: new Date().toISOString() });
  else {
    search("");
    await load();
    if (entry.times.polish != null) [1500, 4000].forEach((ms) => setTimeout(load, ms)); // der Name kommt etwas später
  }
  live = null;
  if (follow) selected = id ?? unsaved[0].id;
  render();
  return id !== null;
}

async function resave(e) {
  const { id: _, unsaved: __, person: ___, ...entry } = e;
  const id = await store(entry);
  if (id === null) return ($("unsaved-info").textContent = "Immer noch keine Verbindung. Der Text ist weiter nur in diesem Fenster.");
  unsaved.splice(unsaved.findIndex((x) => x.id === e.id), 1);
  await load();
  select(id);
}

export const flush = () => notes.flush();
export const drop = () => { unsaved.length = 0; };
export const pending = () => unsaved.length > 0 || notes.unsaved();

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

export function open({ name, polish }) {
  close();
  me = name;
  detail.ready(polish);
  offerImport();
  load();
  poll = setInterval(() => document.hidden || load(), 15000); // Neues aus den Apps
}

export function close() {
  clearInterval(poll);
  me = "";
  search("");
  shown = "";
  data = null;
  selected = current = live = null;
  $("studio").classList.remove("reading");
  notes.forget();
  detail.show(null);
  clearTimeout(undoTimer);
  $("undo").hidden = true;
  $("history").replaceChildren();
}

export function init() {
  detail.init({
    reload: load,
    resave,
    noted: (id, yes) => { // sofort zeigen, nicht erst beim nächsten Laden
      const e = items().find((x) => x.id === id);
      if (e && e.noted !== yes) { e.noted = yes; render(); }
    },
  });
  const clear = $("history-clear");
  let armed;
  const calm = () => { clearTimeout(armed); armed = null; clear.textContent = "Alle löschen"; };
  clear.addEventListener("click", async () => {
    if (!armed) {
      clear.textContent = `Wirklich alle ${data.sum.count} samt Notizen löschen?`;
      return (armed = setTimeout(calm, 4000));
    }
    calm();
    if (current && !current.live) { notes.leave(); selected = current = null; $("studio").classList.remove("reading"); }
    await remove("");
  });
  $("search").addEventListener("input", () => { // erst suchen, wenn kurz niemand tippt
    clearTimeout(typing);
    typing = setTimeout(() => { query = $("search").value.trim(); limit = PAGE; load(); }, 250);
  });
  $("back").addEventListener("click", () => { select(null); });
  $("history-more").addEventListener("click", () => { limit += PAGE; load(); });
  $("history-import").lastElementChild.addEventListener("click", (e) => importOld(e.target));
  document.addEventListener("visibilitychange", () => { if (me && !document.hidden) load(); });
}
