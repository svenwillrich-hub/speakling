// Gemeinsamer Verlauf mit Protokoll. Liegt auf dem Server, sichtbar für alle mit Zugang.
import { FILE_STEP, STEPS, duration, nr, processing, waited } from "/steps.js";

const OLD_KEY = "speakling.verlauf"; // frühere Fassung: Verlauf nur in diesem Browser
const STATS_KEY = "speakling.statistik";
const PAGE = 50;
const $ = (id) => document.getElementById(id);
const expanded = new Set();
let me = "", person = null, limit = PAGE, data = { people: [], items: [] }, shown = "", poll, stats = false, undoTimer, renaming = false;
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
    return false;
  }
  await load();
  return true;
}

// Löscht sofort, ohne Rückfrage. Dafür lässt es sich ein paar Sekunden lang zurückholen.
async function discard(e) {
  const { text, raw, lines, audio, parts, bytes, times, tokens: used, file, kind, client, at, title: name } = e;
  if (!(await remove(`/${e.id}`))) return;
  const box = $("undo"), done = () => { clearTimeout(undoTimer); box.hidden = true; };
  box.firstElementChild.textContent = "Gelöscht.";
  box.hidden = false;
  clearTimeout(undoTimer);
  undoTimer = setTimeout(done, 8000);
  box.lastElementChild.onclick = async () => {
    done();
    const r = await api("", "POST", { text, raw, lines, audio, parts, bytes, times, tokens: used, file, kind, client, at, title: name }).catch(() => null);
    if (!r?.ok) $("history-info").textContent = "Zurückholen ging nicht.";
    await load();
  };
}

const el = (tag, cls, text) => {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text != null) e.textContent = text;
  return e;
};
// Kurzer Name vom Server. Fehlt er, tut es der Anfang des Textes.
const title = (e) => e.title || e.text.split(/\s+/).slice(0, 6).join(" ") + (words(e.text) > 6 ? " …" : "");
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
function breakdown({ steps: sums, timed: count, polished, tokens: t, ahead }) {
  const steps = Object.fromEntries(STEPS.slice(1).map(([key]) => [key, (sums[key] || 0) / ((key === "polish" ? polished : count) || 1)]));
  const box = $("breakdown"), total = processing(steps);
  box.hidden = !stats || !count || !total;
  if (box.hidden) return;
  const top = longest(steps), mean = (key) => (t[key] ? t[key][0] / t[key][1] : 0), sum = (key) => t[key]?.[0] || 0;
  $("slowest").textContent = `Am längsten dauert „${STEPS.find(([key]) => key === top)[1]}“: ${nr((steps[top] / total) * 100, 0)} % der Rechenzeit`;
  $("export").href = `/api/recordings.csv${person ? `?person=${encodeURIComponent(person)}` : ""}`;
  const used = { recognize: t.recognize && `Tokens: ${tokens(mean("recognize"))}`, polish: t.polish_in && `Tokens: ${inOut(mean("polish_in"), mean("polish_out"))}` };
  box.querySelector(".bars").replaceChildren(...bars(STEPS.slice(1).map(([key, name]) => ({
    key, name, ms: key === "polish" && !polished ? null : steps[key], tokens: used[key],
    note: key === "polish" && polished && polished < count ? `(${polished} von ${count})` : "",
  }))));
  const claude = [sum("polish_in") + sum("name_in"), sum("polish_out") + sum("name_out")];
  $("token-sum").textContent = `Mittelwerte je Aufnahme.${ahead / count >= 1 ? ` Davon liefen ${duration(ahead / count)} schon beim Sprechen.` : ""}${sum("recognize") ? ` Tokens insgesamt: Spracherkennung ${tokens(sum("recognize"))} (eigener Server)` : ""}${
    claude[0] ? `, Claude ${inOut(...claude)} (mit Namen)` : ""}${sum("recognize") ? "." : ""}`;
}

function protocol(e) {
  const box = el("div", "log"), table = el("table", "bars"), dl = el("dl"), t = e.tokens;
  table.append(...bars(STEPS.map(([key, name]) => ({
    key,
    name: e.file && key === "record" ? FILE_STEP : key === "polish" && e.times.polish != null && !e.raw ? "Glätten ging nicht" : name,
    ms: key === "polish" ? e.times.polish : e.times[key] || 0,
  })).slice(1)));
  const line = (name, value, cls = "meta") => {
    const row = el("div", cls);
    row.append(el("dt", "", name), el("dd", "", value));
    dl.append(row);
  };
  const sum = waited(e.times);
  line("Nach dem Stopp", duration(sum), "sum");
  line(e.file ? FILE_STEP : "Aufnehmen", duration(e.times.record || 0));
  const ahead = e.times.ahead || 0;
  if (ahead >= 1) line("Schon beim Sprechen", duration(ahead));
  line("Tempo", `${nr((e.audio * 1000) / Math.max(sum + ahead, 1), 0)}-fache Echtzeit`);
  line("Umfang", `${words(e.text)} ${words(e.text) === 1 ? "Wort" : "Wörter"}, ${nr(e.bytes / 1024, 0)} KB Ton`);
  if (e.file) line("Tonlänge", duration(e.audio * 1000));
  if (e.parts > 1) line("Abschnitte", String(e.parts));
  if (t.recognize != null) line("Tokens Sprache", tokens(t.recognize));
  if (t.polish_in != null) line("Tokens Glätten", inOut(t.polish_in, t.polish_out));
  if (t.name_in) line("Tokens Name", inOut(t.name_in, t.name_out));
  box.append(table, dl);
  return box;
}

const clock = (s) => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, "0")}`;
const plain = (e) => (e.lines ? e.lines.map((z) => `${clock(z.at)} ${z.who}: ${z.text}`).join("\n\n") : e.text);

// Mitschrift: je Absatz, wer ihn wann gesagt hat. Ein Klick auf den Namen benennt die Person überall in diesem Gespräch.
function transcript(e) {
  const box = el("div", "talk"), voices = [...new Set(e.lines.map((z) => z.who))];
  e.lines.forEach((z, n) => {
    const p = el("div"), head = el("div", "by"), mine = same(e.person, me);
    const name = el(mine ? "button" : "span", "name", z.who);
    name.dataset.voice = voices.indexOf(z.who) % 6;
    if (mine) {
      name.title = z.who.endsWith("?") ? "Vermutet. Klicken zum Bestätigen oder Ändern" : "Umbenennen";
      name.addEventListener("click", () => rename(e, n, name));
    }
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
    await load();
  };
  field.addEventListener("keydown", (k) => { if (k.key === "Enter") end(true); if (k.key === "Escape") end(false); });
  field.addEventListener("blur", () => end(field.value !== old.replace(/\?$/, "")));
  renaming = true;
  name.replaceWith(field);
  field.select();
}

function item(e) {
  const li = el("li"), line = el("div", "line"), row = el("button", "row"), detail = el("div", "entry");
  const head = el("span", "when");
  if (!person) head.append(el("span", "who", e.person), " ");
  head.append(when(e.at));
  const snippet = el("span", "snippet");
  if (e.kind === "notes") snippet.append(el("span", "tag", "Notizen"), " ");
  snippet.append(title(e));
  row.append(head, snippet, el("span", "took", `${duration(e.audio * 1000)} Ton in ${duration(waited(e.times))}`));
  row.insertAdjacentHTML("beforeend", '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="m4 6 4 4 4-4"/></svg>');
  const left = el("div"), actions = el("div", "do");
  actions.append(
    button("Kopieren", async (b) => {
      try { await navigator.clipboard.writeText(plain(e)); b.textContent = "Kopiert"; } catch { b.textContent = "Nicht möglich"; }
      setTimeout(() => (b.textContent = "Kopieren"), 1600);
    }),
    button("In den Text übernehmen", () => onInsert(plain(e))),
  );
  if (e.file) left.append(el("p", "file", e.file));
  const full = e.lines ? transcript(e) : el("p", "full", e.text);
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
  line.append(row, copier(e));
  if (same(e.person, me)) {
    const bin = button("", () => discard(e));
    bin.className = "icon bin";
    bin.title = "Löschen";
    bin.setAttribute("aria-label", `„${title(e)}“ löschen`);
    bin.innerHTML = '<svg viewBox="0 0 20 20" aria-hidden="true"><path d="M3.5 5.5h13M8 5.5V3.5h4v2M5 5.5l.8 11h8.4l.8-11M8.3 8.8v4.6M11.7 8.8v4.6"/></svg>';
    line.append(bin);
  }
  li.append(line, detail);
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
  const key = JSON.stringify([data, person, me, stats]);
  if (key === shown || renaming) return; // nichts Neues: Auswahl und Fokus in Ruhe lassen
  shown = key;
  const { people, items } = data;
  const none = { count: 0, timed: 0, polished: 0, ahead: 0, steps: {}, tokens: {} };
  const all = people.reduce((s, p) => ({
    count: s.count + p.count, timed: s.timed + p.timed, polished: s.polished + p.polished, ahead: s.ahead + p.ahead,
    steps: Object.fromEntries(STEPS.slice(1).map(([key]) => [key, (s.steps[key] || 0) + p.steps[key]])),
    tokens: Object.entries(p.tokens).reduce((all, [key, [n, k]]) => ({ ...all, [key]: [(all[key]?.[0] || 0) + n, (all[key]?.[1] || 0) + k] }), s.tokens),
  }), none);
  const now = person === null ? all : people.find((p) => same(p.name, person)) || none;
  breakdown(now);
  $("history").replaceChildren(...items.map(item));
  $("people").hidden = !people.length;
  const mine = people.find((p) => same(p.name, me)) || { name: me, count: 0 };
  $("people").replaceChildren(chip(mine.name, mine.count, mine.name), chip("Alle", all.count, null),
    ...people.filter((p) => p !== mine).map((p) => chip(p.name, p.count, p.name)));
  $("history-empty").hidden = items.length > 0;
  $("history-empty").textContent = person && !same(person, me) ? "Hier ist nichts mehr." : "Noch keine Aufnahmen. Jede neue steht hier mit Text und Protokoll.";
  $("history-clear").hidden = !people.some((p) => same(p.name, me));
  $("history-more").hidden = items.length >= now.count;
  $("history-info").textContent = now.count
    ? `${now.count} ${now.count === 1 ? "Aufnahme" : "Aufnahmen"}` : "";
}

export async function add(entry) {
  try {
    const r = await api("", "POST", entry);
    if (!r.ok) return false;
  } catch { return false; }
  await load();
  if (entry.times.polish != null) [1500, 4000].forEach((ms) => setTimeout(load, ms)); // der Name kommt etwas später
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
  me = person = name; // zuerst nur die eigenen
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
  clearTimeout(undoTimer);
  $("undo").hidden = true;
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
  const showStats = () => { $("stats").setAttribute("aria-expanded", stats); render(); };
  try { stats = localStorage.getItem(STATS_KEY) === "an"; } catch { /* dann ausgeblendet */ }
  $("stats").setAttribute("aria-expanded", stats);
  $("stats").addEventListener("click", () => {
    stats = !stats;
    try { localStorage.setItem(STATS_KEY, stats ? "an" : "aus"); } catch { /* gilt bis zum Neuladen */ }
    showStats();
  });
  $("history-more").addEventListener("click", () => { limit += PAGE; load(); });
  $("history-import").lastElementChild.addEventListener("click", (e) => importOld(e.target));
  document.addEventListener("visibilitychange", () => { if (me && !document.hidden) load(); });
}
