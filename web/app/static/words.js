// Das eigene Wörterbuch als Ansicht: eine Zeile je Begriff. Was noch nicht gespeichert ist, bleibt beim Wechsel der Ansicht stehen.
import { $ } from "/dom.js";

const text = $("words-text");
let saved = null; // Stand auf dem Server, null: noch nicht geladen

const info = (message, isError = false) => {
  $("words-info").textContent = message;
  $("words-info").classList.toggle("error", isError);
};
export const pending = () => saved !== null && text.value !== saved;

function fill(words) {
  text.value = words.map((w) => (w.wrong.length ? `${w.word} = ${w.wrong.join(", ")}` : w.word)).join("\n");
  saved = text.value; // nach dem Einsetzen gelesen: Der Browser vereinheitlicht Zeilenenden
  mark();
}

function mark() {
  text.disabled = saved === null;
  $("words-save").disabled = !pending();
}

// „Hostinger = Haustinger, Hostiga“: links, wie es heißt, rechts, was Speakling stattdessen hört
function term(line) {
  const [word, ...rest] = line.split("=");
  return { word: word.trim(), wrong: rest.join("=").split(",").map((w) => w.trim()).filter(Boolean) };
}

const count = (n) => `${n} ${n === 1 ? "Begriff" : "Begriffe"}`;

export async function show(on) {
  $("words").hidden = !on;
  if (!on || pending()) return;
  mark();
  if (saved === null) info("Wird geladen …");
  try {
    const r = await fetch("/api/words");
    if (!r.ok) throw 0;
    const { words } = await r.json();
    if (pending()) return; // inzwischen getippt
    fill(words);
    info(words.length ? count(words.length) : "");
  } catch { info("Das Wörterbuch ist gerade nicht erreichbar.", true); }
}

async function save() {
  const sent = text.value;
  let problem = "Nicht gespeichert. Versuch es noch einmal.";
  $("words-save").disabled = true;
  try {
    const r = await fetch("/api/words", {
      method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ words: sent.split("\n").map(term) }),
    });
    if (r.ok) {
      const { words } = await r.json();
      if (text.value === sent) fill(words);
      else saved = sent; // beim Speichern weitergetippt
      mark();
      return info(`Gespeichert, ${count(words.length)}`);
    }
    if (r.status === 422) problem = "Höchstens 300 Begriffe mit je 80 Zeichen und 20 Varianten.";
  } catch { /* Meldung unten */ }
  mark();
  info(problem, true);
}

export function forget() {
  saved = null;
  text.value = "";
  info("");
}

text.addEventListener("input", () => { mark(); info(pending() ? "Noch nicht gespeichert" : ""); });
$("words-save").addEventListener("click", save);
