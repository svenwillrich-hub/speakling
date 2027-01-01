// Statistik über alle eigenen Aufnahmen, für Administratoren auch über die aller Personen zusammen: Umfang und Dauer je Tag, Schnitt je Schritt, längste Wartezeiten.
import { bars, inOut, longest, tokens } from "/detail.js";
import { $, el, when } from "/dom.js";
import { STEPS, duration, nr, processing } from "/steps.js";

const KEYS = STEPS.slice(1); // ohne das Sprechen selbst
const NAMES = Object.fromEntries(KEYS);
const RANGES = [[7, "7 Tage"], [30, "30 Tage"], [90, "90 Tage"], [0, "Gesamt"]];
const DAILY = 92; // Tage, darüber ein Balken je Monat
const minutes = (s) => (s >= 36000 ? `${nr(s / 3600)} Std.` : `${nr(s / 60, s < 600 ? 1 : 0)} Min.`);
const KINDS = {
  audio: { name: "Minuten", of: (b) => b.audio / 60, text: (v) => `${nr(v, v < 10 ? 1 : 0)} Min. Ton` },
  words: { name: "Wörter", of: (b) => b.words, text: (v) => `${nr(v, 0)} ${v === 1 ? "Wort" : "Wörter"}` },
  count: { name: "Aufnahmen", of: (b) => b.count, text: (v) => `${nr(v, 0)} ${v === 1 ? "Aufnahme" : "Aufnahmen"}` },
};
const WHO = [["mine", "Meine"], ["all", "Alle zusammen"]];
const known = { mine: null, all: null };
let data = null, who = "mine", range = 30, kind = "audio", shown = false;

/* ---------- Zusammenzählen ---------- */

const iso = (d) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
const day = (s) => { const [y, m, d] = s.split("-").map(Number); return new Date(y, m - 1, d || 1); };
const next = (d) => new Date(d.getFullYear(), d.getMonth(), d.getDate() + 1);

function total(days) {
  const s = { count: 0, words: 0, audio: 0, spoken_words: 0, spoken: 0, timed: 0, polished: 0, ahead: 0, wait: 0, steps: {}, tokens: {} };
  for (const d of days) {
    for (const k of Object.keys(s)) if (typeof s[k] === "number") s[k] += d[k];
    for (const [k] of KEYS) s.steps[k] = (s.steps[k] || 0) + d.steps[k];
    for (const [k, [sum, n]] of Object.entries(d.tokens)) s.tokens[k] = [(s.tokens[k]?.[0] || 0) + sum, (s.tokens[k]?.[1] || 0) + n];
  }
  return s;
}

// Ein Eintrag je Tag oder Monat, auch wenn nichts war: Lücken gehören zur Nutzung dazu.
function buckets(days) {
  const now = new Date(), today = new Date(now.getFullYear(), now.getMonth(), now.getDate());
  const first = range ? new Date(today.getFullYear(), today.getMonth(), today.getDate() - range + 1) : day(days[0].day);
  const monthly = (today - first) / 864e5 > DAILY, groups = new Map();
  for (let d = first; d <= today; d = next(d)) groups.set(monthly ? iso(d).slice(0, 7) : iso(d), []);
  for (const d of days) groups.get(monthly ? d.day.slice(0, 7) : d.day)?.push(d);
  return [...groups].map(([key, list]) => {
    const d = day(key);
    return {
      ...total(list),
      name: d.toLocaleDateString("de-DE", monthly ? { month: "long", year: "numeric" } : { weekday: "short", day: "numeric", month: "long" }),
      tick: d.toLocaleDateString("de-DE", monthly ? { month: "short", year: "2-digit" } : { day: "numeric", month: "numeric" }),
    };
  });
}

/* ---------- Säulen ---------- */

function scale(most) {
  const rough = (most || 1) / 4, base = 10 ** Math.floor(Math.log10(rough)), step = [1, 2, 5, 10].map((f) => f * base).find((s) => s >= rough);
  return { step, top: Math.max(step, Math.ceil(most / step - 1e-9) * step) };
}

// parts(b) liefert die Stücke einer Säule von unten nach oben: { c, value }. detail(b) die Zeilen beim Hinzeigen.
function columns(box, list, { parts, axis, detail, label }) {
  const sums = list.map((b) => parts(b).reduce((s, p) => s + p.value, 0)), { step, top } = scale(Math.max(...sums));
  const plot = el("div", "plot"), grid = el("div", "grid"), cols = el("div", "cols"), tip = el("div", "tip"), every = Math.ceil(list.length / 8);
  for (let v = 0; v <= top + 1e-9; v += step) {
    const line = el("i");
    line.style.bottom = `${(v / top) * 100}%`;
    line.append(el("span", "", axis(v)));
    grid.append(line);
  }
  list.forEach((b, i) => {
    const col = el("div", "col"), stack = el("div", "stack");
    stack.style.height = `${(sums[i] / top) * 100}%`;
    for (const p of parts(b)) {
      if (!(p.value > 0)) continue;
      const s = el("i");
      s.dataset.c = p.c;
      s.style.flexGrow = p.value;
      stack.append(s);
    }
    col.append(stack);
    const back = list.length - 1 - i; // der letzte Tag ist immer beschriftet, auf dem Handy nur jeder zweite
    if (back % every === 0) col.append(el("span", (back / every) % 2 ? "x wide" : "x", b.tick));
    cols.append(col);
  });
  tip.hidden = true;
  let at = -1;
  const show = (i) => {
    cols.children[at]?.classList.remove("on");
    at = i;
    tip.hidden = i < 0;
    if (i < 0) return;
    cols.children[i].classList.add("on");
    tip.replaceChildren(el("b", "", list[i].name), ...detail(list[i]).map(([c, name, value]) => {
      const row = el("div");
      if (c) { const key = el("i"); key.dataset.c = c; row.append(key); }
      row.append(el("span", "", name), el("strong", "", value));
      return row;
    }));
    const middle = ((i + 0.5) / list.length) * 100;
    tip.style.left = `${middle}%`;
    tip.dataset.side = middle > 50 ? "left" : "right";
  };
  cols.addEventListener("pointermove", (e) => show(Math.min(list.length - 1, Math.max(0, Math.floor(((e.clientX - cols.getBoundingClientRect().left) / cols.clientWidth) * list.length)))));
  cols.addEventListener("pointerleave", () => show(-1));
  cols.tabIndex = 0;
  cols.setAttribute("role", "img");
  cols.setAttribute("aria-label", `${label}. Alle Werte stehen darunter in der Tabelle.`);
  cols.addEventListener("keydown", (e) => {
    const move = { ArrowLeft: -1, ArrowRight: 1 }[e.key];
    if (move) { e.preventDefault(); show(Math.min(list.length - 1, Math.max(0, (at < 0 ? list.length - 1 - move : at) + move))); }
  });
  cols.addEventListener("blur", () => show(-1));
  plot.append(grid, cols, tip);
  box.replaceChildren(plot);
}

/* ---------- Seite ---------- */

function choices(box, list, now, pick) {
  const focused = box.contains(document.activeElement);
  box.replaceChildren(...list.map(([value, name]) => {
    const b = el("button", "", name);
    b.setAttribute("aria-pressed", value === now);
    b.addEventListener("click", () => { pick(value); render(); });
    return b;
  }));
  if (focused) box.querySelector("[aria-pressed=true]").focus();
}

function tile(name, value, more) {
  const box = el("div", "tile");
  box.append(el("span", "", name), el("strong", "", value), el("small", "", more || ""));
  return box;
}

function table(list) {
  const t = el("table"), head = el("tr"), body = el("tbody");
  for (const name of ["Tag", "Aufnahmen", "Ton", "Wörter", "Warten", ...KEYS.map(([, n]) => n)]) { const th = el("th", "", name); th.scope = "col"; head.append(th); }
  for (const b of list.filter((x) => x.count).reverse()) {
    const tr = el("tr"), each = (v) => (b.timed ? duration(v / b.timed) : "–"), th = el("th", "", b.name);
    th.scope = "row";
    tr.append(th, ...[nr(b.count, 0), minutes(b.audio), nr(b.words, 0), each(b.wait), ...KEYS.map(([k]) => each(b.steps[k]))].map((x) => el("td", "", x)));
    body.append(tr);
  }
  const top = el("thead");
  top.append(head);
  t.append(top, body);
  $("usage-table").replaceChildren(t);
}

function steps(s) {
  const mean = Object.fromEntries(KEYS.map(([k]) => [k, s.steps[k] / ((k === "polish" ? s.polished : s.timed) || 1)])), sum = processing(mean);
  $("usage-steps").hidden = !s.timed || !sum;
  if ($("usage-steps").hidden) return;
  const most = longest(mean), t = s.tokens, all = (k) => t[k]?.[0] || 0, each = (k) => (t[k] ? t[k][0] / t[k][1] : 0);
  $("usage-slowest").textContent = `Am längsten dauert „${NAMES[most]}“: ${nr((mean[most] / sum) * 100, 0)} % der Rechenzeit.${s.ahead / s.timed >= 1 ? ` Im Schnitt laufen ${duration(s.ahead / s.timed)} schon beim Sprechen, darauf wartest du nicht.` : ""}`;
  // Glätten zählt nur, wo es an war, sonst sähe es schneller aus, als es ist
  const used = { recognize: t.recognize && `Tokens: ${tokens(each("recognize"))}`, polish: t.polish_in && `Tokens: ${inOut(each("polish_in"), each("polish_out"))}` };
  $("usage-bars").replaceChildren(...bars(KEYS.map(([key, name]) => ({
    key, name, ms: key === "polish" && !s.polished ? null : mean[key], tokens: used[key], note: key === "polish" && s.polished && s.polished < s.timed ? `(${s.polished} von ${s.timed})` : "",
  }))));
  const claude = [all("polish_in") + all("name_in") + all("sum_in"), all("polish_out") + all("name_out") + all("sum_out")];
  $("usage-tokens").textContent = [all("recognize") && `Tokens im Zeitraum: Spracherkennung ${tokens(all("recognize"))} (eigener Server)`, claude[0] && `Claude ${inOut(...claude)} (mit Namen und Zusammenfassungen)`].filter(Boolean).join(", ");
}

// Nur bei allen zusammen: wer wie viel genutzt hat, in der gewählten Einheit
function people(days) {
  const sums = new Map();
  for (const d of days) for (const [name, p] of Object.entries(d.people)) {
    const s = sums.get(name) || { count: 0, words: 0, audio: 0 };
    for (const k of Object.keys(s)) s[k] += p[k];
    sums.set(name, s);
  }
  $("usage-people").hidden = who !== "all" || !sums.size;
  const k = KINDS[kind], list = [...sums].sort((a, b) => k.of(b[1]) - k.of(a[1])), most = Math.max(...list.map(([, s]) => k.of(s)), 1e-9);
  $("usage-people-bars").replaceChildren(...list.map(([name, s]) => {
    const tr = el("tr"), head = el("th", "", name), track = el("td", "track"), bar = el("i");
    head.scope = "row";
    bar.dataset.c = "amount";
    bar.style.width = `${(k.of(s) / most) * 100}%`;
    track.append(bar);
    tr.append(head, track, el("td", "ms", k === KINDS.audio ? minutes(s.audio) : k.text(k.of(s))));
    return tr;
  }));
}

function slow(days) {
  const all = days.flatMap((d) => d.slow).sort((a, b) => b.wait - a.wait).slice(0, 5);
  $("usage-slow").hidden = !all.length;
  $("usage-slow-list").replaceChildren(...all.map((e) => {
    const li = el("li"), text = el("span", "", e.title);
    text.append(el("small", "", `${when(e.at)} · ${duration(e.audio * 1000)} Ton · vor allem „${NAMES[e.step]}“`));
    li.append(text, el("strong", "", duration(e.wait)));
    return li;
  }));
}

function render() {
  const all = data?.days || [], any = all.length > 0;
  choices($("usage-who"), WHO, who, (v) => { who = v; data = known[v]; load(); });
  $("export").hidden = who === "all"; // die Datei enthält nur Eigenes
  $("usage-empty").hidden = any;
  $("usage-body").hidden = !any;
  if (!any) { $("usage-empty").textContent = data ? "Noch keine Zahlen. Sie kommen mit der ersten Aufnahme." : "Wird geladen …"; return; }
  choices($("usage-range"), RANGES, range, (v) => { range = v; });
  choices($("usage-kind"), Object.entries(KINDS).map(([k, v]) => [k, v.name]), kind, (v) => { kind = v; });
  const from = range ? iso(new Date(new Date().setDate(new Date().getDate() - range + 1))) : "", days = all.filter((d) => d.day >= from), s = total(days), ever = total(all), list = buckets(all.filter((d) => d.day >= from || !range));
  const overall = (text) => (range ? `insgesamt ${text}` : `seit ${day(all[0].day).toLocaleDateString("de-DE", { day: "numeric", month: "long", year: "numeric" })}`);
  $("usage-tiles").replaceChildren(
    tile("Ton umgewandelt", minutes(s.audio), overall(minutes(ever.audio))),
    tile("Wörter", nr(s.words, 0), overall(nr(ever.words, 0))),
    tile("Aufnahmen", nr(s.count, 0), overall(nr(ever.count, 0))),
    tile("Warten nach dem Stopp", s.timed ? duration(s.wait / s.timed) : "–", "im Schnitt, ohne Gespräche"),
    tile("Sprechtempo", s.spoken ? `${nr((s.spoken_words / s.spoken) * 60, 0)}` : "–", "Wörter je Minute"),
  );
  const k = KINDS[kind];
  columns($("usage-amount"), list, { parts: (b) => [{ c: "amount", value: k.of(b) }], axis: (v) => nr(v), label: `${k.name} über die Zeit`, detail: (b) => Object.entries(KINDS).map(([, x]) => ["", x.name, x === KINDS.audio ? minutes(b.audio) : nr(x.of(b), 0)]) });
  const timed = list.some((b) => b.timed);
  $("usage-time").hidden = !timed;
  if (timed) columns($("usage-duration"), list, {
    parts: (b) => KEYS.map(([c]) => ({ c, value: b.timed ? b.steps[c] / b.timed / 1000 : 0 })), axis: (v) => `${nr(v, 2)} s`, label: "Rechenzeit je Aufnahme über die Zeit",
    detail: (b) => (b.timed ? [...KEYS.map(([c, name]) => [c, name, duration(b.steps[c] / b.timed)]).reverse(), ["", "Gewartet", duration(b.wait / b.timed)]] : [["", "Keine Aufnahme", ""]]),
  });
  people(days);
  steps(s);
  slow(days);
  table(list);
  $("usage-imported").textContent = data.imported ? `${nr(data.imported, 0)} übernommene ${data.imported === 1 ? "Gespräch zählt" : "Gespräche zählen"} nicht mit, die hat Speakling nicht selbst umgewandelt.` : "";
}

async function load() {
  render();
  const wanted = who;
  try {
    const r = await fetch(wanted === "all" ? "/api/usage/all" : "/api/usage");
    if (!r.ok) throw 0;
    const d = await r.json();
    if (wanted !== who) return;
    data = known[wanted] = d;
  } catch {
    if (wanted === who && !data) $("usage-empty").textContent = "Die Statistik ist gerade nicht erreichbar. Versuch es noch einmal.";
    return;
  }
  if (shown) render();
}

export function show(on, admin) {
  shown = on;
  $("usage-who").hidden = !admin;
  if (!admin && who === "all") { who = "mine"; data = known.mine; }
  $("usage").hidden = !on;
  if (on) load();
}

export function forget() {
  data = known.mine = known.all = null;
  who = "mine";
}

export function init() {
  const legend = $("usage-legend");
  for (const [c, name] of KEYS) { const li = el("li", "", name), key = el("i"); key.dataset.c = c; li.prepend(key); legend.append(li); }
}
