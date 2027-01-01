// Nutzerverwaltung, nur für Administratoren: wer ein Konto hat, neue anlegen, Passwörter und Rechte vergeben, löschen.
import { $, button, el, when } from "/dom.js";

let me = "", fresh = null;
const named = (b, label) => { b.setAttribute("aria-label", label); return b; };

const info = (message, isError = false) => {
  $("people-info").textContent = message;
  $("people-info").classList.toggle("error", isError);
};

// Liefert die Antwort, oder null mit einer Meldung
async function call(method = "GET", body, path = "") {
  try {
    const r = await fetch(`/api/people${path}`, { method, headers: body ? { "Content-Type": "application/json" } : {}, body: body && JSON.stringify(body) });
    const d = await r.json();
    if (r.ok) return d;
    info(typeof d.detail === "string" ? d.detail : "Das ging nicht. Versuch es noch einmal.", true);
  } catch { info("Keine Verbindung. Versuch es noch einmal.", true); }
  return null;
}

function remover(p) {
  let armed;
  const calm = () => { clearTimeout(armed); armed = null; b.textContent = "Löschen"; b.classList.remove("sure"); };
  const b = button("Löschen", async () => {
    if (!armed) {
      b.textContent = p.count ? `Wirklich samt ${p.count} ${p.count === 1 ? "Aufnahme" : "Aufnahmen"} löschen?` : "Wirklich löschen?";
      b.classList.add("sure");
      return (armed = setTimeout(calm, 5000));
    }
    calm();
    b.disabled = true;
    if (await call("DELETE", { name: p.name })) {
      if (fresh?.name === p.name) credentials(null);
      info(`${p.name} ist gelöscht.`);
    }
    load();
  });
  return named(b, `${p.name} löschen`);
}

// Klappt in der Zeile der Person auf
function reset(li, p) {
  document.querySelector("#people-list .reset")?.remove();
  const form = el("form", "reset"), field = el("input"), bar = el("div", "page-bar"), go = el("button", "primary", "Setzen");
  Object.assign(field, { type: "text", autocomplete: "off", minLength: 10, maxLength: 200, placeholder: "Passwort (leer: automatisch)" });
  field.setAttribute("aria-label", `Neues Passwort für ${p.name}, leer lassen für ein automatisches`);
  const cancel = button("Abbrechen", () => form.remove());
  cancel.type = "button";
  bar.append(go, cancel);
  form.append(field, bar, el("small", "", "Geräte und Apps mit dem bisherigen Passwort werden abgemeldet."));
  form.addEventListener("keydown", (e) => { if (e.key === "Escape") form.remove(); });
  form.addEventListener("submit", async (e) => {
    e.preventDefault();
    info("");
    go.disabled = true;
    const d = await call("PUT", { name: p.name, password: field.value }, "/password");
    go.disabled = false;
    if (d) present(d, `Neues Passwort für ${d.name}`);
  });
  li.append(form);
  field.focus();
}

function row(p) {
  const li = el("li"), who = el("div", "who"), name = el("strong", "", p.name), self = p.name === me;
  if (self) name.append(" ", el("span", "tag", "Du"));
  const state = p.access ? "" : "Kein Zugang, setz ein Passwort";
  who.append(name, el("small", "", [state, `${p.count} ${p.count === 1 ? "Aufnahme" : "Aufnahmen"}`, p.last && `zuletzt ${when(p.last)}`].filter(Boolean).join(" · ")));
  const label = el("label", "switch"), box = el("input");
  box.type = "checkbox";
  box.setAttribute("role", "switch");
  box.setAttribute("aria-label", `${p.name} ist Administrator`);
  box.checked = p.admin;
  box.disabled = self || !p.access;
  label.title = self ? "Deine eigenen Rechte kann nur ein anderer Administrator ändern." : p.access ? "" : "Geht erst mit Passwort.";
  label.append(box, "Administrator");
  box.addEventListener("change", async () => {
    box.disabled = true;
    if (await call("PUT", { name: p.name, admin: box.checked })) info(box.checked ? `${p.name} ist jetzt Administrator.` : `${p.name} ist kein Administrator mehr.`);
    load();
  });
  li.append(who, label);
  const space = el("div", "act");
  if (p.given && !self) space.append(named(button("Passwort zeigen", async () => {
    const d = await call("POST", { name: p.name }, "/password");
    if (d) credentials(d, `Zugang für ${d.name}`);
  }), `Passwort von ${p.name} zeigen`));
  if (!self) space.append(named(button("Passwort setzen", () => {
    const open = li.querySelector(".reset");
    open ? open.remove() : reset(li, p);
  }), `Passwort für ${p.name} setzen`));
  if (!p.admin) space.append(remover(p));
  li.append(space);
  return li;
}

async function load() {
  const d = await call();
  if (d) $("people-list").replaceChildren(...d.people.map(row));
}

function credentials(d, title = "") {
  fresh = d;
  $("people-new").hidden = !d;
  $("people-new-title").textContent = title;
  for (const k of ["url", "name", "password"]) $(`people-new-${k}`).textContent = d?.[k] || "";
}

function present(d, title) {
  credentials(d, title);
  $("people-new").scrollIntoView({ block: "nearest" });
  $("people-new-copy").focus({ preventScroll: true });
  load();
}

export function show(on, name) {
  $("people").hidden = !on;
  if (!on) return credentials(null); // das Passwort bleibt nicht stehen
  me = name;
  info("");
  load();
}

export function forget() {
  credentials(null);
  info("");
  $("people-list").replaceChildren();
  $("people-form").reset();
}

$("people-form").addEventListener("submit", async (e) => {
  e.preventDefault();
  info("");
  const d = await call("POST", { name: $("people-name").value, password: $("people-password").value });
  if (!d) return;
  $("people-form").reset();
  present(d, `${d.name} ist angelegt`);
});
$("people-new-copy").addEventListener("click", async () => {
  const b = $("people-new-copy");
  try {
    await navigator.clipboard.writeText(`Speakling: ${fresh.url}\nName: ${fresh.name}\nPasswort: ${fresh.password}`);
    b.textContent = "Kopiert";
  } catch { b.textContent = "Kopieren ging nicht"; }
  setTimeout(() => (b.textContent = "Zugangsdaten kopieren"), 1800);
});
$("people-new-close").addEventListener("click", () => credentials(null));
