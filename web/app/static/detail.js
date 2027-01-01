// Rechte Seite: die ausgewählte Aufnahme mit Transkript, Notizen und Statistik.
import { $, api, button, clock, el, plain, summary, title, when, words } from "/dom.js";
import * as notes from "/notes.js";
import { FILE_STEP, STEPS, duration, nr, waited } from "/steps.js";

const TABS = ["transcript", "summary", "notes", "stats"];
const SHORT = 60; // Wörter, darunter ist nichts zusammenzufassen
let usual = null; // Durchschnitt aller eigenen Aufnahmen ohne Gespräche
let entry = null, clever = false, busy = null, tab = "transcript", original = false, shown = "";
let reload = () => {}, resave = () => {};
export let renaming = false;

/* ---------- Balken und Zahlen ---------- */

export const longest = (t) => STEPS.slice(1).map(([key]) => key).reduce((a, b) => ((t[b] || 0) > (t[a] || 0) ? b : a));
export const tokens = (n) => nr(n, 0);
export const inOut = (a, b) => `${tokens(a)} ein, ${tokens(b)} aus`;

// Wie viel mehr oder weniger als sonst
function against(ms, mean) {
  if (!ms || !mean) return "";
  const change = Math.round((ms / mean - 1) * 100);
  return change >= 100 ? `${nr(ms / mean)}-fach` : Math.abs(change) < 5 ? "wie sonst" : `${change > 0 ? "+" : "−"}${Math.abs(change)} %`;
}

// Eine Zeile je Schritt: Name, Balken, Dauer und bei Bedarf Tokens. Mit mean steht der Durchschnitt als schmaler Balken darunter. Der längste Balken füllt die Spalte.
export function bars(rows) {
  const top = Math.max(...rows.map((r) => r.ms || 0), 1), most = Math.max(top, ...rows.map((r) => r.mean || 0)), wide = rows.some((r) => r.tokens), compared = rows.some((r) => r.mean);
  return rows.map(({ key, name, ms, tokens: n, note, mean }) => {
    const tr = el("tr", ms === top ? "longest" : ""), head = el("th", "", name), track = el("td", "track"), bar = el("i");
    head.scope = "row";
    bar.dataset.c = key;
    bar.style.width = `${((ms || 0) / most) * 100}%`;
    if (ms) track.append(bar);
    if (mean) {
      const usually = el("i", "mean");
      usually.style.width = `${(mean / most) * 100}%`;
      track.append(usually);
    }
    tr.append(head, track, el("td", "ms", ms == null ? "aus" : duration(ms)));
    if (compared) tr.append(el("td", "usual", mean ? `Ø ${duration(mean)}` : ""), el("td", "change", against(ms, mean)));
    if (wide) tr.append(el("td", "tokens", n || ""));
    if (note) head.append(el("small", "", ` ${note}`));
    return tr;
  });
}

// s: Summen vom Server. Erst ab zwei Aufnahmen gibt es etwas zu vergleichen.
export function compare(s) {
  usual = s?.timed > 1 ? { count: s.timed, audio: (s.audio / s.timed) * 1000, wait: s.wait / s.timed, steps: Object.fromEntries(Object.entries(s.steps).map(([k, v]) => [k, v / ((k === "polish" ? s.polished : s.timed) || 1)])) } : null;
  if (entry) $("log").replaceChildren(protocol(entry));
}

function protocol(e) {
  const mean = e.kind === "notes" ? null : usual; // stundenlange Gespräche lassen sich nicht mit Diktaten vergleichen
  const beside = (ms, other) => duration(ms) + (other ? ` (Ø ${duration(other)})` : "");
  const box = el("div", "log"), table = el("table", "bars"), dl = el("dl"), t = e.tokens || {};
  table.append(...bars(STEPS.map(([key, name]) => ({
    key,
    name: key === "polish" && e.times.polish != null && !e.raw ? "Glätten ging nicht" : name,
    ms: key === "polish" ? e.times.polish : e.times[key] || 0,
    mean: mean?.steps[key],
  })).slice(1)));
  if (mean) {
    const legend = el("p", "versus"), own = el("span", "", "Diese Aufnahme"), all = el("span", "", `Durchschnitt aus ${nr(mean.count, 0)} Aufnahmen`);
    all.title = "Alle deine Aufnahmen, ohne Gespräche";
    own.prepend(el("i"));
    all.prepend(el("i", "mean"));
    legend.append(own, all);
    box.append(legend);
  }
  const line = (name, value, cls = "meta") => {
    const row = el("div", cls);
    row.append(el("dt", "", name), el("dd", "", value));
    dl.append(row);
  };
  const sum = waited(e.times), ahead = e.times.ahead || 0;
  line("Nach dem Stopp", beside(sum, mean?.wait), "sum");
  line(e.file ? FILE_STEP : "Aufnehmen", beside(e.times.record || 0, !e.file && mean?.audio));
  if (ahead >= 1) line("Schon beim Sprechen", duration(ahead));
  line("Tempo", `${nr((e.audio * 1000) / Math.max(sum + ahead, 1), 0)}-fache Echtzeit`);
  line("Umfang", `${words(e.text)} ${words(e.text) === 1 ? "Wort" : "Wörter"}, ${nr(e.bytes / 1024, 0)} KB Ton`);
  if (e.file) line("Tonlänge", beside(e.audio * 1000, mean?.audio));
  if (e.parts > 1) line("Abschnitte", String(e.parts));
  if (t.recognize != null) line("Tokens Sprache", tokens(t.recognize));
  if (t.polish_in != null) line("Tokens Glätten", inOut(t.polish_in, t.polish_out));
  if (t.name_in) line("Tokens Name", inOut(t.name_in, t.name_out));
  if (t.sum_in) line("Tokens Zusammenfassung", inOut(t.sum_in, t.sum_out));
  box.append(table, dl);
  return box;
}

/* ---------- Transkript ---------- */

// Mitschrift: je Absatz, wer ihn wann gesagt hat. Ein Klick auf den Namen benennt die Person überall in diesem Gespräch.
function talk(e) {
  const box = el("div", "talk"), voices = [...new Set(e.lines.map((z) => z.who))];
  e.lines.forEach((z, n) => {
    const p = el("div"), head = el("div", "by"), name = el("button", "name", z.who);
    name.dataset.voice = voices.indexOf(z.who) % 6;
    name.title = z.who.endsWith("?") ? "Vermutet. Klicken zum Bestätigen oder Ändern" : "Umbenennen";
    name.addEventListener("click", () => rename(e, n, name));
    head.append(name, el("time", "", clock(z.at)));
    p.append(head, el("p", "", z.text));
    box.append(p);
  });
  return box;
}

function rename(e, line, name) {
  const field = el("input", "rename"), old = e.lines[line].who;
  field.value = old.replace(/\?$/, "");
  field.maxLength = 60;
  field.setAttribute("aria-label", `Name für ${old}`);
  let done = false;
  const end = async (save) => {
    if (done) return;
    done = true;
    renaming = false;
    const to = field.value.trim();
    field.replaceWith(name);
    if (!save || !to || to === old) return;
    const r = await api(`/${e.id}/speaker`, "PUT", { line, name: to }).catch(() => null);
    if (!r?.ok) $("history-info").textContent = "Umbenennen ging nicht.";
    await reload();
  };
  field.addEventListener("keydown", (k) => { if (k.key === "Enter") end(true); if (k.key === "Escape") end(false); });
  field.addEventListener("blur", () => end(field.value !== old.replace(/\?$/, "")));
  renaming = true;
  name.replaceWith(field);
  field.select();
}

/* ---------- Zusammenfassung ---------- */

// Gespräche bekommen sie von selbst, Dateien auf Wunsch. Für Diktate gibt es keinen Reiter.
const summable = (e) => !!e?.summary || (!!e && !e.unsaved && (e.kind === "notes" || !!e.file));

function brief(e) {
  const s = e.summary, working = busy === e.id, enough = words(e.text) >= SHORT;
  const list = (name, items) => (items?.length ? [el("h3", "", name), items.reduce((ul, x) => (ul.append(el("li", "", x)), ul), el("ul"))] : []);
  const why = !clever ? "Zusammenfassen ist auf diesem Server nicht eingerichtet." : enough ? "Noch keine Zusammenfassung. Nach einem Gespräch kommt sie von selbst, das dauert bis zu einer Minute." : "Zu kurz zum Zusammenfassen.";
  $("summary-text").replaceChildren(...(s ? [el("p", "", s.text), ...list("Entscheidungen", s.decisions), ...list("Nächste Schritte", s.steps)] : [el("p", "later", why)]));
  $("summary-copy").hidden = !s;
  $("summarize").hidden = !clever || !enough;
  $("summarize").disabled = working;
  $("summarize").textContent = working ? "Fasst zusammen …" : s ? "Neu erstellen" : "Jetzt zusammenfassen";
}

async function summarize() {
  const e = entry;
  busy = e.id;
  $("summary-info").textContent = "";
  brief(e);
  let problem = "";
  try {
    const r = await api(`/${e.id}/summary`, "POST");
    if (!r.ok) problem = (await r.json()).detail;
  } catch { problem = "Keine Verbindung. Versuch es noch einmal."; }
  busy = null;
  await reload();
  if (entry?.id !== e.id) return;
  $("summary-info").textContent = problem;
  brief(entry);
}

function render() {
  const e = entry, text = $("transcript-text");
  $("detail-empty").hidden = !!e;
  $("detail").hidden = !e;
  if (!e) return;
  $("detail-title").textContent = title(e);
  $("detail-info").textContent = [when(e.at), e.file || (e.kind === "notes" ? "Gespräch" : ""), `${words(e.text)} ${words(e.text) === 1 ? "Wort" : "Wörter"}`].filter(Boolean).join(" · ");
  $("unsaved").hidden = !e.unsaved;
  $("original").hidden = !e.raw;
  $("original").textContent = original ? "Geglättet zeigen" : "Original zeigen";
  text.replaceChildren(original ? el("p", "full", e.raw) : e.lines ? talk(e) : el("p", "full", e.text));
  text.scrollTop = 0;
  if (summable(e)) brief(e);
  $("log").replaceChildren(protocol(e));
}

function tabs() {
  $("tab-summary").hidden = !summable(entry);
  if (tab === "summary" && !summable(entry)) tab = "transcript";
  for (const t of TABS) {
    const b = $(`tab-${t}`), on = t === tab;
    b.setAttribute("aria-selected", on);
    b.tabIndex = on ? 0 : -1;
    $(`pane-${t}`).hidden = !on;
  }
  const ready = entry && !entry.unsaved;
  $("notes-later").hidden = !!ready;
  $("notes-field").hidden = !ready;
  if (tab === "notes" && ready) notes.show(entry.id); else notes.leave();
}

export function open(next) {
  tab = next;
  tabs();
}

export function show(e) {
  const key = e ? JSON.stringify(e) : "", other = e?.id !== entry?.id;
  if (!other && (key === shown || renaming)) return;
  if (other) { original = false; $("summary-info").textContent = ""; }
  shown = key;
  entry = e;
  const text = $("transcript-text"), at = text.scrollTop;
  render();
  if (!other && e) text.scrollTop = at;
  $("tab-notes").classList.toggle("has", !!e?.noted);
  tabs();
}

export const ready = (polish) => { clever = polish; }; // kann der Server zusammenfassen?

async function copy(b, text) {
  try { await navigator.clipboard.writeText(text); b.textContent = "Kopiert"; } catch { b.textContent = "Nicht möglich"; }
  setTimeout(() => (b.textContent = "Kopieren"), 1600);
}

export function init(callbacks) {
  ({ reload, resave } = callbacks);
  notes.init(callbacks.noted);
  for (const t of TABS) $(`tab-${t}`).addEventListener("click", () => open(t));
  $("tabs").addEventListener("keydown", (e) => {
    const step = { ArrowRight: 1, ArrowLeft: -1 }[e.key];
    if (!step) return;
    const there = TABS.filter((t) => !$(`tab-${t}`).hidden);
    open(there[(there.indexOf(tab) + step + there.length) % there.length]);
    $(`tab-${tab}`).focus();
  });
  $("copy").addEventListener("click", () => copy($("copy"), original ? entry.raw : plain(entry)));
  $("summary-copy").addEventListener("click", () => copy($("summary-copy"), summary(entry.summary)));
  $("summarize").addEventListener("click", summarize);
  $("original").addEventListener("click", () => { original = !original; render(); });
  $("resave").addEventListener("click", () => resave(entry));
}
