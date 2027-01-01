// Das eigene Konto als Ansicht: Passwort ändern und Schlüssel für KI-Assistenten.
import { $ } from "/dom.js";

let me = null;

function info(id, text, isError = false) {
  $(id).textContent = text;
  $(id).classList.toggle("error", isError);
}

function showKey(key) {
  $("key-hint").textContent = me.mcp || key
    ? "Mit deinem Schlüssel kann ein Assistent wie Claude deinen Verlauf lesen, aber nichts ändern. Ein neuer ersetzt den bisherigen."
    : "Mit einem Schlüssel kann ein Assistent wie Claude deinen Verlauf lesen, aber nichts ändern.";
  $("key-make").textContent = me.mcp ? "Neuer Schlüssel" : "Schlüssel erzeugen";
  $("key-off").hidden = !me.mcp;
  $("key-new").hidden = !key;
  $("key").value = key?.key || "";
  $("key-url").value = key?.url || "";
}

// Beim Verlassen ist alles leer: Weder Passwort noch Schlüssel bleiben stehen
export function show(on, person) {
  $("account").hidden = !on;
  $("password-form").reset();
  info("password-info", "");
  info("key-info", "");
  if (person) me = person;
  if (!me) return;
  $("password-name").value = me.name;
  $("password-given").hidden = !me.given;
  showKey();
}

// Leerer Text: hat geklappt
async function change(old, next) {
  try {
    const r = await fetch("/api/password", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ old, new: next }) });
    return r.ok ? "" : (await r.json()).detail;
  } catch { return "Speakling ist gerade nicht erreichbar."; }
}

$("password-form").addEventListener("submit", async (e) => {
  e.preventDefault();
  const problem = await change($("password-old").value, $("password-new").value);
  if (!problem) {
    $("password-form").reset();
    me.given = false;
    $("password-given").hidden = true;
  }
  info("password-info", problem || "Geändert. Andere Geräte und die Apps melden sich neu an.", !!problem);
});

async function changeKey(method) {
  info("key-info", "");
  try {
    const r = await fetch("/api/mcp-key", { method });
    if (!r.ok) throw 0;
    const key = await r.json();
    me.mcp = method === "POST";
    showKey(me.mcp ? key : null);
    if (me.mcp) $("key").select();
    else info("key-info", "Abgeschaltet.");
  } catch { info("key-info", "Das ging nicht. Versuch es noch einmal.", true); }
}
$("key-make").addEventListener("click", () => changeKey("POST"));
$("key-off").addEventListener("click", () => changeKey("DELETE"));
