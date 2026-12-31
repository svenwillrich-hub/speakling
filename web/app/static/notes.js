// Notizen zu einer Aufnahme: oben das eigene Feld mit Text und Bildern, darunter lesbar die der anderen. Gespeichert wird von selbst, beim Wechseln und mit Strg+S.
import { $, api, el, when } from "/dom.js";

const IMAGE = /\/api\/images\/([0-9a-f]{32})$/, WIDEST = 1600;
const cache = new Map(); // Nummer der Aufnahme: { id, box, dirty, saving, uploads, timer, at, message }
let open = null, onSaved = () => {}, inner = false;

const isBlock = (n) => n?.nodeType === 1 && /^(DIV|P|LI|UL|OL|H[1-6]|BLOCKQUOTE|PRE|TR)$/.test(n.tagName);

// Liest das Feld als Folge von Texten und Bildern. Der Browser legt Zeilen als <div> an.
export function read(root) {
  const blocks = [];
  let text = "";
  const walk = (parent) => {
    for (const n of parent.childNodes) {
      if (n.previousSibling && (isBlock(n) || isBlock(n.previousSibling))) text += "\n";
      if (n.nodeType === 3) text += n.nodeValue.replace(/\u00a0/g, " ");
      else if (n.nodeType !== 1) continue;
      else if (n.tagName === "BR") { if (n.nextSibling || !isBlock(parent)) text += "\n"; } // sonst hält es nur die leere Zeile offen
      else if (n.tagName === "IMG") {
        const id = IMAGE.exec(n.getAttribute("src") || "")?.[1];
        if (!id) continue;
        if (text) blocks.push({ text });
        text = "";
        blocks.push({ image: id });
      } else walk(n);
    }
  };
  walk(root);
  if (text) blocks.push({ text });
  return blocks;
}

function nodes(blocks) {
  const all = document.createDocumentFragment();
  for (const b of blocks) {
    if (b.text) { all.append(b.text); continue; }
    const img = new Image();
    img.src = `/api/images/${b.image}`;
    img.alt = "Bild in der Notiz";
    all.append(img);
  }
  return all;
}

function status(n) {
  if (n !== open) return;
  $("notes-info").textContent = n.uploads ? "Bild wird gespeichert …" : n.saving ? "Speichert …" : n.message
    || (n.dirty ? "Noch nicht gespeichert" : n.at ? `Gespeichert ${new Date(n.at).toLocaleString("de-DE", { day: "2-digit", month: "2-digit", hour: "2-digit", minute: "2-digit" })}` : "");
  $("notes-info").classList.toggle("error", !!n.message);
  $("notes-save").disabled = !n.dirty || n.saving;
}

function changed(n) {
  n.dirty = true;
  n.message = "";
  n.box.classList.toggle("empty", !read(n.box).length);
  clearTimeout(n.timer);
  n.timer = setTimeout(save, 1200, n);
  status(n);
}

async function save(n, more) {
  clearTimeout(n.timer);
  if (!n.dirty || n.saving) return;
  const blocks = read(n.box);
  n.saving = true;
  n.dirty = false;
  status(n);
  try {
    const r = await api(`/${n.id}/notes`, "PUT", { blocks }, more);
    if (!r.ok) throw r.status;
    n.at = (await r.json()).at;
    n.message = "";
    const filled = blocks.some((b) => b.image || b.text.trim());
    if (!filled) n.at = null;
    onSaved(n.id, filled || n.others.length > 0);
  } catch (err) {
    n.dirty = true;
    n.message = err === 401 ? "Nicht gespeichert. Bitte neu anmelden." : err === 404 ? "Nicht gespeichert, die Aufnahme ist gelöscht." : "Noch nicht gespeichert, ich versuche es weiter.";
    if (![401, 404, 422].includes(err)) n.timer = setTimeout(save, 5000, n);
  }
  n.saving = false;
  if (n.dirty && !n.message) n.timer = setTimeout(save, 300, n); // inzwischen weitergeschrieben
  status(n);
}

/* ---------- Bilder ---------- */

// Große Bilder verkleinern: spart Platz auf dem Server und lädt schneller.
async function smaller(file) {
  if (file.type === "image/gif" && file.size < 2 ** 20) return file;
  const map = await createImageBitmap(file), scale = Math.min(1, WIDEST / Math.max(map.width, map.height));
  if (scale === 1 && file.size < 400 * 1024 && /png|jpeg|webp/.test(file.type)) return file;
  const canvas = document.createElement("canvas");
  canvas.width = Math.round(map.width * scale);
  canvas.height = Math.round(map.height * scale);
  canvas.getContext("2d").drawImage(map, 0, 0, canvas.width, canvas.height);
  const blob = await new Promise((ok) => canvas.toBlob(ok, "image/webp", 0.9));
  return scale === 1 && blob.size > file.size ? file : blob;
}

function insert(n, range, blocks) {
  const all = nodes(blocks);
  if (n === open && n.box.isConnected && !n.box.closest("[hidden]")) {
    n.box.focus();
    const s = getSelection();
    s.removeAllRanges();
    s.addRange(range);
    const box = document.createElement("div");
    box.append(all);
    if (document.execCommand("insertHTML", false, box.innerHTML)) return; // so bleibt Strg+Z möglich
  }
  range.deleteContents();
  range.insertNode(all);
  range.collapse(false);
}

function here(n) {
  const s = getSelection();
  if (s.rangeCount && n.box.contains(s.getRangeAt(0).commonAncestorContainer)) return s.getRangeAt(0).cloneRange();
  const end = document.createRange();
  end.selectNodeContents(n.box);
  end.collapse(false);
  return end;
}

async function addImages(n, files, range) {
  n.uploads++;
  status(n);
  let problem = "";
  for (const file of files) {
    try {
      let body;
      try { body = await smaller(file); } catch { throw "Das ist kein lesbares Bild."; }
      const r = await fetch("/api/images", { method: "POST", headers: { "Content-Type": "application/octet-stream" }, body });
      if (!r.ok) throw (await r.json().catch(() => ({}))).detail || "Das Bild ließ sich nicht speichern.";
      insert(n, range, [{ image: (await r.json()).id }]);
      range = here(n);
      changed(n);
    } catch (err) { problem = typeof err === "string" ? err : "Keine Verbindung, das Bild fehlt. Füge es noch einmal ein."; }
  }
  n.uploads--;
  if (problem) n.message = problem;
  status(n);
}

const images = (data) => [...(data?.files || [])].filter((f) => f.type.startsWith("image/"));

function editor(n) {
  const box = n.box = document.createElement("div");
  box.className = "note empty";
  box.contentEditable = "true";
  box.spellcheck = true;
  box.setAttribute("role", "textbox");
  box.setAttribute("aria-multiline", "true");
  box.setAttribute("aria-label", "Meine Notizen");
  box.dataset.hint = "Schreib hier deine Notizen. Bilder fügst du mit Strg+V ein oder ziehst sie hierher.";
  box.addEventListener("input", () => changed(n));
  box.addEventListener("beforeinput", (e) => e.inputType.startsWith("format") && e.preventDefault()); // Fett und Kursiv werden nicht gespeichert
  box.addEventListener("paste", (e) => {
    e.preventDefault();
    e.stopPropagation(); // sonst hält die Seite das Bild für eine Tondatei
    const html = e.clipboardData.getData("text/html"), files = images(e.clipboardData);
    const own = html && read(new DOMParser().parseFromString(html, "text/html").body);
    if (own && own.some((b) => b.image)) insert(n, here(n), own); // aus einer Notiz kopiert
    else if (files.length && !e.clipboardData.getData("text/plain").trim()) return void addImages(n, files, here(n));
    else document.execCommand("insertText", false, e.clipboardData.getData("text/plain"));
    changed(n);
  });
  box.addEventListener("dragstart", () => (inner = true));
  box.addEventListener("dragend", () => (inner = false));
  box.addEventListener("dragover", (e) => {
    e.stopPropagation();
    $("panel").classList.remove("dragging");
    if (!inner) e.preventDefault();
  });
  box.addEventListener("drop", (e) => {
    if (inner) return e.stopPropagation(); // innerhalb der Notiz verschoben
    const files = images(e.dataTransfer);
    if (!files.length && e.dataTransfer.files.length) return; // Tondatei: umwandeln
    e.preventDefault();
    e.stopPropagation();
    const range = document.caretRangeFromPoint?.(e.clientX, e.clientY) || here(n);
    if (files.length) return void addImages(n, files, range);
    insert(n, range, [{ text: e.dataTransfer.getData("text/plain") }]);
    changed(n);
  });
  box.addEventListener("keydown", (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "s") { e.preventDefault(); save(n); }
  });
}

/* ---------- Öffnen und schließen ---------- */

function fill(n) {
  const others = n.others.map((o) => {
    const part = el("section", "other"), text = el("div", "text");
    text.append(nodes(o.blocks));
    part.append(el("h3", "", `Notizen von ${o.person}`), el("p", "at", when(o.at)), text);
    return part;
  });
  $("notes-box").replaceChildren(n.box, ...others);
}

export async function show(id) {
  if (open?.id === id) return;
  leave();
  let n = cache.get(id);
  if (!n) cache.set(id, (n = { id, dirty: false, saving: false, uploads: 0, at: null, message: "", others: [] }));
  open = n;
  if (n.box && (n.dirty || n.saving || n.uploads)) { // noch nicht auf dem Server: das hier ist neuer
    fill(n);
    return status(n);
  }
  $("notes-box").replaceChildren();
  $("notes-info").textContent = "Lädt …";
  $("notes-info").classList.remove("error");
  $("notes-save").disabled = true;
  let saved;
  try {
    const r = await api(`/${id}/notes`);
    if (!r.ok) throw 0;
    saved = await r.json();
  } catch {
    if (open !== n) return;
    open = null; // nächster Klick versucht es erneut
    $("notes-info").textContent = "Notizen gerade nicht erreichbar. Klick noch einmal auf den Reiter.";
    return $("notes-info").classList.add("error");
  }
  if (open !== n) return;
  editor(n);
  n.at = saved.at;
  n.others = saved.others;
  n.message = "";
  n.box.append(nodes(saved.blocks));
  n.box.classList.toggle("empty", !saved.blocks.length);
  fill(n);
  status(n);
}

export function leave() {
  if (open) save(open);
  open = null;
}

export const unsaved = () => [...cache.values()].some((n) => n.dirty || n.saving || n.uploads);

export const flush = () => Promise.all([...cache.values()].map((n) => save(n)));

export function forget() {
  cache.forEach((n) => clearTimeout(n.timer));
  cache.clear();
  open = null;
  $("notes-box").replaceChildren();
}

export function init(saved) {
  onSaved = saved;
  $("notes-save").addEventListener("click", () => open && save(open));
  addEventListener("pagehide", () => cache.forEach((n) => save(n, { keepalive: true })));
}
