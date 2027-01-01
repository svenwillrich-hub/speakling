// Kleine Helfer für alle Teile der Oberfläche.
export const $ = (id) => document.getElementById(id);
export const el = (tag, cls, text) => {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text != null) e.textContent = text;
  return e;
};
export const words = (t) => t.split(/\s+/).filter(Boolean).length;
export const clock = (s) => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, "0")}`;
// Kurzer Name vom Server. Fehlt er, tut es der Anfang des Textes.
export const title = (e) => e.title || e.text.split(/\s+/).slice(0, 6).join(" ") + (words(e.text) > 6 ? " …" : "");
export const summary = (s) => [s.text, ...[["Entscheidungen", s.decisions], ["Nächste Schritte", s.steps]].filter(([, x]) => x?.length).map(([name, x]) => `${name}\n${x.map((y) => `- ${y}`).join("\n")}`)].join("\n\n");
export const plain = (e) => (e.lines ? e.lines.map((z) => `${clock(z.at)} ${z.who}: ${z.text}`).join("\n\n") : e.text);

export function when(iso) {
  const d = new Date(iso), today = new Date(), yesterday = new Date();
  yesterday.setDate(today.getDate() - 1);
  const time = d.toLocaleTimeString("de-DE", { hour: "2-digit", minute: "2-digit" });
  if (d.toDateString() === today.toDateString()) return `Heute ${time}`;
  if (d.toDateString() === yesterday.toDateString()) return `Gestern ${time}`;
  return `${d.toLocaleDateString("de-DE", { day: "2-digit", month: "2-digit" })} ${time}`;
}

export function button(text, action) {
  const b = el("button", "quiet", text);
  b.addEventListener("click", () => action(b));
  return b;
}

// Drei Punkte, die nacheinander aufleuchten, wie in der Mitschrift der Apps.
export function dots() {
  const d = el("span", "dots");
  d.setAttribute("aria-hidden", "true");
  d.append(el("i"), el("i"), el("i"));
  return d;
}

export const api = (path, method = "GET", body, more) =>
  fetch(`/api/recordings${path}`, { method, headers: body ? { "Content-Type": "application/json" } : {}, body: body && JSON.stringify(body), ...more });
