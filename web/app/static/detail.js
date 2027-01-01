// Rechte Seite: die ausgewählte Aufnahme mit Transkript, Notizen und Statistik.
import { $, api, button, clock, dots, el, plain, summary, title, when, words } from "/dom.js";
import * as notes from "/notes.js";
import { FILE_STEP, STEPS, duration, nr, processing, waited } from "/steps.js";

const TABS = ["transcript", "summary", "notes", "stats"];
const SHORT = 60; // Wörter, darunter ist nichts zusammenzufassen
let entry = null, clever = false, busy = null, tab = "transcript", original = false, shown = "";
let reload = () => {}, resave = () => {};
export let renaming = false;

/* ---------- Balken und Zahlen ---------- */

const longest = (t) => STEPS.slice(1).map(([key]) => key).reduce((a, b) => ((t[b] || 0) > (t[a] || 0) ? b : a));
const tokens = (n) => nr(n, 0);
const inOut = (a, b) => `${tokens(a)} ein, ${tokens(b)} aus`;

// Eine Zeile je Schritt: Name, Balken, Dauer und bei Bedarf Tokens. Der längste Balken füllt die Spalte.
function bars(rows) {
  const most = Math.max(...rows.map((r) => r.ms || 0), 1), wide = rows.some((r) => r.tokens);
  return rows.map(({ key, name, ms, tokens: n, note }) => {
    const tr = el("tr", ms === most ? "longest" : ""), head = el("th", "", name), track = el("td", "track"), bar = el("i");
    head.scope = "row";
    bar.dataset.c = key;
    bar.style.width = `${((ms || 0) / most) * 100}%`;
    if (ms) track.append(bar);
    tr.append(head, track, el("td", "ms", ms == null ? "aus" : duration(ms)));
    if (wide) tr.append(el("td", "tokens", n || ""));
    if (note) head.append(el("small", "", ` ${note}`));
    return tr;
  });
}

// Schnitt je Schritt. Glätten zählt nur, wo es an war, sonst sähe es schneller aus, als es ist.
export function average({ steps: sums, timed: count, polished, tokens: t, ahead }) {
  const steps = Object.fromEntries(STEPS.slice(1).map(([key]) => [key, (sums[key] || 0) / ((key === "polish" ? polished : count) || 1)]));
  const box = $("breakdown"), total = processing(steps);
  box.hidden = !count || !total;
  if (box.hidden) return;
  const top = longest(steps), each = (key) => (t[key] ? t[key][0] / t[key][1] : 0), sum = (key) => t[key]?.[0] || 0;
  $("breakdown-title").textContent = "Schnitt aller Aufnahmen";
  $("slowest").textContent = `Am längsten dauert „${STEPS.find(([key]) => key === top)[1]}“: ${nr((steps[top] / total) * 100, 0)} % der Rechenzeit`;
  const used = { recognize: t.recognize && `Tokens: ${tokens(each("recognize"))}`, polish: t.polish_in && `Tokens: ${inOut(each("polish_in"), each("polish_out"))}` };
  box.querySelector(".bars").replaceChildren(...bars(STEPS.slice(1).map(([key, name]) => ({
    key, name, ms: key === "polish" && !polished ? null : steps[key], tokens: used[key],
    note: key === "polish" && polished && polished < count ? `(${polished} von ${count})` : "",
  }))));
  const claude = [sum("polish_in") + sum("name_in") + sum("sum_in"), sum("polish_out") + sum("name_out") + sum("sum_out")];
  $("token-sum").textContent = `Mittelwerte je Aufnahme.${ahead / count >= 1 ? ` Davon liefen ${duration(ahead / count)} schon beim Sprechen.` : ""}${sum("recognize") ? ` Tokens insgesamt: Spracherkennung ${tokens(sum("recognize"))} (eigener Server)` : ""}${
    claude[0] ? `, Claude ${inOut(...claude)} (mit Namen und Zusammenfassungen)` : ""}${sum("recognize") ? "." : ""}`;
}

function protocol(e) {
  const box = el("div", "log"), table = el("table", "bars"), dl = el("dl"), t = e.tokens || {};
  table.append(...bars(STEPS.map(([key, name]) => ({
    key,
    name: key === "polish" && e.times.polish != null && !e.raw ? "Glätten ging nicht" : name,
    ms: key === "polish" ? e.times.polish : e.times[key] || 0,
  })).slice(1)));
  const line = (name, value, cls = "meta") => {
    const row = el("div", cls);
    row.append(el("dt", "", name), el("dd", "", value));
    dl.append(row);
  };
  const sum = waited(e.times), ahead = e.times.ahead || 0;
  line("Nach dem Stopp", duration(sum), "sum");
  line(e.file ? FILE_STEP : "Aufnehmen", duration(e.times.record || 0));
  if (ahead >= 1) line("Schon beim Sprechen", duration(ahead));
  line("Tempo", `${nr((e.audio * 1000) / Math.max(sum + ahead, 1), 0)}-fache Echtzeit`);
  line("Umfang", `${words(e.text)} ${words(e.text) === 1 ? "Wort" : "Wörter"}, ${nr(e.bytes / 1024, 0)} KB Ton`);
  if (e.file) line("Tonlänge", duration(e.audio * 1000));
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

// Beim Sprechen: Fester Text ist dunkel, was sich noch ändern kann, blasser.
function running(e) {
  const p = el("p", "full", e.fixed);
  if (e.draft) p.append(e.fixed ? " " : "", el("span", "draft", e.draft));
  const hint = el("p", "listening", e.state === "recording" ? "Ich höre zu" : e.fixed || e.draft ? "Der fertige Text kommt gleich" : "Wird umgewandelt");
  hint.append(dots());
  return [p, hint];
}

/* ---------- Zusammenfassung ---------- */

// Gespräche bekommen sie von selbst, Dateien auf Wunsch. Für Diktate gibt es keinen Reiter.
const summable = (e) => !!e?.summary || (!!e && !e.live && !e.unsaved && (e.kind === "notes" || !!e.file));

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
  const e = entry, live = !!e?.live, text = $("transcript-text");
  $("detail-empty").hidden = !!e;
  $("detail").hidden = !e;
  if (!e) return;
  $("detail-title").textContent = live ? e.title : title(e);
  $("detail-info").textContent = live ? "" : [when(e.at), e.file || (e.kind === "notes" ? "Gespräch" : ""), `${words(e.text)} ${words(e.text) === 1 ? "Wort" : "Wörter"}`].filter(Boolean).join(" · ");
  $("unsaved").hidden = !e.unsaved;
  $("copy").disabled = live && !e.fixed && !e.draft;
  $("original").hidden = live || !e.raw;
  $("original").textContent = original ? "Geglättet zeigen" : "Original zeigen";
  const bottom = text.scrollTop + text.clientHeight >= text.scrollHeight - 30; // wer zurückgeblättert hat, bleibt dort
  text.replaceChildren(...(live ? running(e) : [original ? el("p", "full", e.raw) : e.lines ? talk(e) : el("p", "full", e.text)]));
  text.scrollTop = live && bottom ? text.scrollHeight : live ? text.scrollTop : 0;
  if (summable(e)) brief(e);
  $("log").replaceChildren(...(live ? [el("p", "hint", "Die Zahlen kommen, sobald der Text fertig ist.")] : [protocol(e)]));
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
  const ready = entry && !entry.live && !entry.unsaved;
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
  if (!other && e && !e.live) text.scrollTop = at;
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
  $("copy").addEventListener("click", () => copy($("copy"), entry.live ? [entry.fixed, entry.draft].filter(Boolean).join(" ") : original ? entry.raw : plain(entry)));
  $("summary-copy").addEventListener("click", () => copy($("summary-copy"), summary(entry.summary)));
  $("summarize").addEventListener("click", summarize);
  $("original").addEventListener("click", () => { original = !original; render(); });
  $("resave").addEventListener("click", () => resave(entry));
}
