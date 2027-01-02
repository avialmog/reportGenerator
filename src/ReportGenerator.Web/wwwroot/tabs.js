"use strict";
// סרגל הלשוניות. כל דוח רץ בדף משלו בתוך iframe, ולכן אפשר להריץ דוח אחד ולערוך אחר בלי שהם יפריעו זה לזה.
window.reportTabs = (() => {
  const MAX = 12, $ = id => document.getElementById(id), list = [];
  let current = null, leaving = false, timer = 0, count = 0;
  const page = t => t?.frame.contentWindow, info = t => page(t)?.reportTab?.info() || { name: "נטען…", state: "", login: false, screen: false, id: null };
  const of = w => list.find(t => page(t) === w);

  function draw() {
    clearTimeout(timer); timer = 0; if (!current) return;
    const all = list.map(info);
    $("strip").hidden = all[list.indexOf(current)].login; $("addReport").disabled = list.length >= MAX;
    // הכפתורים נשארים אותם כפתורים, כדי שהמיקוד לא יאבד בכל עדכון
    list.forEach((t, i) => {
      const x = all[i]; t.label.textContent = x.name; t.label.title = x.name; t.label.setAttribute("aria-selected", String(t === current)); t.label.tabIndex = t === current ? 0 : -1;
      t.mark.className = `mark ${x.state}`; t.mark.title = x.state === "running" ? "הדוח רץ" : x.state ? "יש שינויים שלא נשמרו" : ""; t.close.setAttribute("aria-label", `סגירת ${x.name}`); t.item.classList.toggle("on", t === current);
    });
    document.title = page(current)?.document.title || "מחולל דוחות"; history_(all[list.indexOf(current)].screen);
  }
  /** כפתור החזרה של הדפדפן חוזר מהמסך הפתוח בלשונית הנוכחית. ללשוניות עצמן אין היסטוריה. */
  function history_(screen) {
    if (leaving) return;
    if (screen && !history.state?.screen) history.pushState({ screen: true }, "");
    else if (!screen && history.state?.screen) { leaving = true; history.back(); }
  }
  if (history.state?.screen) history.replaceState(null, "");
  addEventListener("popstate", () => { if (leaving) leaving = false; else if (info(current).screen) page(current).reportTab.back(); draw(); });

  function activate(t) {
    current = t; for (const x of list) x.frame.classList.toggle("on", x === t);
    draw(); t.label.scrollIntoView({ block: "nearest", inline: "nearest" }); page(t)?.focus();
  }
  function open(start = null) {
    if (list.length >= MAX) throw new Error(`אפשר לפתוח עד ${MAX} דוחות יחד. סגרו לשונית אחת ונסו שוב.`);
    const make = (tag, props) => Object.assign(document.createElement(tag), props), t = { start, frame: make("iframe", { src: "report.html", allow: "fullscreen", title: `דוח ${++count}` }), item: make("span", { className: "tabItem" }), label: make("button", { type: "button" }), mark: make("span", {}), close: make("button", { type: "button", textContent: "✕", className: "close" }) };
    t.label.setAttribute("role", "tab"); t.label.onclick = () => activate(t); t.close.onclick = () => close(t); t.item.onauxclick = e => { if (e.button === 1) { e.preventDefault(); close(t); } };
    t.label.onkeydown = e => { const step = { ArrowLeft: 1, ArrowRight: -1 }[e.key]; if (!step) return; e.preventDefault(); const next = list[(list.indexOf(t) + step + list.length) % list.length]; activate(next); next.label.focus(); };
    t.item.append(t.mark, t.label, t.close); $("reports").append(t.item); $("stage").append(t.frame); list.push(t); activate(t);
  }
  function close(t) {
    const x = info(t); if (x.state) { activate(t); if (!confirm(x.state === "running" ? `הדוח ${x.name} עדיין רץ. לעצור אותו ולסגור?` : `בדוח ${x.name} יש שינויים שלא נשמרו. לסגור בלי לשמור?`)) return; }
    const i = list.indexOf(t); page(t)?.reportTab?.stop(); list.splice(i, 1); t.frame.remove(); t.item.remove();
    if (!list.length) open(); else activate(current === t ? list[Math.min(i, list.length - 1)] : current);
  }

  const states = () => list.map(t => info(t).state);
  window.closingState = () => states().includes("running") ? "running" : states().includes("unsaved") ? "unsaved" : "";
  addEventListener("beforeunload", e => { if (closingState()) e.preventDefault(); });
  $("addReport").onclick = () => open({ database: info(current).database });
  for (const b of document.querySelectorAll("div[hidden] > button")) b.onclick = () => page(current).document.getElementById(b.id)?.click();
  // קיצור שנלחץ כשהמיקוד על הסרגל פועל על הדוח הפתוח
  addEventListener("keydown", e => {
    if (!(e.key === "F1" || e.key === "F5" || e.ctrlKey || e.metaKey) || !page(current)) return;
    const copy = new (page(current).KeyboardEvent)("keydown", { key: e.key, code: e.code, ctrlKey: e.ctrlKey, metaKey: e.metaKey, altKey: e.altKey, shiftKey: e.shiftKey, repeat: e.repeat, cancelable: true });
    if (!page(current).dispatchEvent(copy)) e.preventDefault();
  });
  // קישור או שורת פקודה שפותחים דוח: ?report=שם&p.פרמטר=ערך
  const asked = new URLSearchParams(location.search); let first = null;
  if (asked.get("report")) {
    const values = {}; for (const k of new Set(asked.keys())) if (k.startsWith("p.")) { const all = asked.getAll(k); values[k.slice(2)] = all.length > 1 ? JSON.stringify(all) : all[0]; }
    first = { report: asked.get("report"), database: asked.get("database"), last: asked.get("last") === "1", run: asked.get("run") !== "0", values };
    history.replaceState(null, "", location.pathname); // טעינה מחדש של הדף לא תריץ שוב
  }
  if (asked.get("dashboard")) { first = { dashboard: { id: asked.get("dashboard") } }; history.replaceState(null, "", location.pathname); }
  setTimeout(() => open(first));
  return {
    open, closingState: () => window.closingState(),
    changed: now => { if (now) draw(); else timer ||= setTimeout(draw, 50); },
    /** עובר ללשונית שבה הדוח השמור הזה כבר פתוח. שתי לשוניות של אותו דוח היו דורסות זו את זו בשמירה. */
    show: id => { const t = list.find(t => info(t).id === id || t.start?.id === id || id && t.start?.dashboard?.id === id); if (t) activate(t); return !!t; },
    start: w => of(w)?.start, started: w => { const t = of(w); if (t) t.start = null; },
    refreshOthers: w => { for (const t of list) if (page(t) !== w) page(t).reportTab?.refresh(); },
    theme: () => { window.applyTheme(); for (const t of list) page(t).applyTheme?.(); },
    /** אחרי יציאה של משתמש כל הלשוניות נסגרות */
    restart: () => { for (const t of list) page(t)?.reportTab?.stop(); location.reload(); },
    active: () => page(current), count: () => list.length,
  };
})();
