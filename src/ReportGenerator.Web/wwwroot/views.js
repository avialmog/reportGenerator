"use strict";
// התצוגות של התוצאה: צבע בתאים, כרטיסים, טבלת ציר וסיכום שדות. גם הלוחות משתמשים בהן.
const LOOKS = [["table", "טבלה"], ["bars", "טבלה עם עמודות צבע"], ["cards", "כרטיסים"], ["pivot", "טבלת ציר"], ["fields", "סיכום שדות"]];
const RAW_LOOKS = [["json", "JSON"], ["xml", "XML"]];
const NO_VIEW = { kind: "table", row: "", column: "", value: "", fn: "sum", heat: true, bars: null };

/** הערך של תא מספרי לפי הטקסט שלו. תאריך או טקסט מחזירים null. */
const numberOf = t => /^-?[\d,]*\.?\d+$/.test(t || "") ? Number(t.replaceAll(",", "")) : null;
/** העמודות שאפשר להציג בהן צבע, לפי המקום של השדה בדוח */
const barAble = r => r.columns.filter(c => numeric(c.kind) && r.rows.some(x => x.kind === "detail" && numberOf(x.cells[r.columns.indexOf(c)]) !== null));
/** צובע את התאים המספריים לפי הגודל, מול הערך הגדול ביותר באותה עמודה. fields: המקומות של השדות שנבחרו. */
function barPainter(r, fields) {
  const most = r.columns.map((c, i) => !fields.includes(c.field) ? 0 : r.rows.reduce((m, x) => x.kind === "detail" ? Math.max(m, Math.abs(numberOf(x.cells[i]) || 0)) : m, 0));
  return (td, text, i) => { const v = most[i] && numberOf(text); if (!v) return; td.classList.add("fill"); if (v < 0) td.classList.add("minus"); td.style.setProperty("--part", `${(Math.abs(v) / most[i] * 100).toFixed(1)}%`); };
}

/** כרטיס לכל שורה, עם שם השדה ליד כל ערך. בדוח ארוך הכרטיסים נוספים תוך כדי גלילה. */
function cardsView(r, lazy) {
  const box = el("div", { className: "records" }), STEP = 90; let at = 0;
  const value = (t, c) => numeric(c.kind) || c.kind === "date" ? el("bdi", { dir: "ltr", textContent: t }) : t;
  const card = row => {
    if (row.kind !== "detail") return el(row.kind === "groupHeader" ? "h3" : "p", { className: row.kind }, row.text || "", ...(row.kind === "groupHeader" ? [] : row.cells.flatMap((t, i) => t === "" ? [] : [el("span", {}, `${r.columns[i].header}: `, value(t, r.columns[i]))])));
    const named = Math.max(0, r.columns.findIndex((c, i) => c.kind === "text" && row.cells[i]));
    return el("article", {}, el("h4", {}, row.cells[named] ? value(row.cells[named], r.columns[named]) : "ללא שם"), el("dl", {}, ...r.columns.flatMap((c, i) => i === named ? [] : [el("dt", { textContent: c.header }), el("dd", {}, row.cells[i] === "" ? "—" : value(row.cells[i], c))])));
  };
  const add = n => { box.append(...r.rows.slice(at, at + n).map(card)); at += n; };
  if (!lazy) { add(r.rows.length); return box; }
  add(STEP); if (at >= r.rows.length) return box;
  const end = el("div", { className: "more" }), watch = new IntersectionObserver(list => { if (!list.some(x => x.isIntersecting)) return; end.remove(); add(STEP); if (at < r.rows.length) { box.append(end); watch.unobserve(end); watch.observe(end); } else watch.disconnect(); }, { rootMargin: "900px" });
  box.append(end); watch.observe(end); return box;
}

function pivotView(p, heat) {
  const all = p.rows.flatMap(r => r.values).filter(v => v !== null), most = all.reduce((m, v) => Math.max(m, Math.abs(v)), 0), least = all.some(v => v < 0) ? 0 : all.reduce((m, v) => Math.min(m, v), most), num = (t, tag = "td") => el(tag, { className: "num" }, el("span", { textContent: t }));
  return el("figure", { className: "pivot" }, el("figcaption", { textContent: p.title }), el("table", { className: "report" },
    el("thead", {}, el("tr", {}, el("th", { textContent: p.corner }), ...p.columns.map(t => el("th", { textContent: t })), el("th", { textContent: p.columns.length ? "סה״כ" : "ערך" }))),
    el("tbody", {}, ...p.rows.map(r => el("tr", {}, el("th", { scope: "row", textContent: r.name }), ...r.texts.map((t, i) => { const td = num(t), v = r.values[i]; if (heat && v) { td.classList.add("heat"); if (v < 0) td.classList.add("minus"); td.style.setProperty("--part", `${Math.round(6 + (most > least ? (Math.abs(v) - least) / (most - least) : .5) * 44)}%`); } return td; }), el("td", { className: "num sum" }, el("span", { textContent: r.total })))),
      el("tr", { className: "total" }, el("td", { textContent: "סה״כ" }), ...p.totals.map(t => num(t)), num(p.total)))));
}

/** כרטיס לכל שדה: כמה ערכים יש בו, מה הטווח, ומה נפוץ. keys: שדות מפתח, שאין טעם לסכם אותם. */
function fieldsView(fields, keys = []) {
  const n = v => v.toLocaleString("en"), ltr = t => el("bdi", { dir: "ltr", textContent: t });
  return el("div", { className: "fieldCards" }, ...fields.map(f => {
    const total = f.filled + f.empty, key = keys.includes(f.field), most = Math.max(...(f.steps || []), 1), pairs = [["ערכים שונים", n(f.distinct)], ["ריקים", f.empty ? `${n(f.empty)} (${Math.max(.1, f.empty / total * 100).toLocaleString("en", { maximumFractionDigits: 1 })}%)` : "אין"], ...(f.kind === "text" || f.kind === "boolean" || f.kind === "other" ? [] : [["מ", f.min], ["עד", f.max]]), ...(key ? [] : [["סכום", f.sum], ["ממוצע", f.average]])].filter(([, v]) => v !== null && v !== undefined);
    const bar = (text, count) => el("div", { className: "topValue" }, el("span", { textContent: text, title: text }), el("span", { className: "track" }, el("i", { style: `width:${(count / (f.top[0]?.count || 1) * 100).toFixed(1)}%` })), ltr(n(count)));
    return el("article", {}, el("h4", {}, f.header, " ", el("span", { className: "type", textContent: KINDS[f.kind] })), el("dl", {}, ...pairs.flatMap(([t, v]) => [el("dt", { textContent: t }), el("dd", {}, /\d/.test(v) ? ltr(v) : v)])),
      f.steps && !key ? el("div", { className: "steps", role: "img", ariaLabel: `כמה ערכים יש בכל חלק של הטווח, מ-${f.min} עד ${f.max}` }, ...f.steps.map(c => el("i", { style: `height:${c ? Math.max(4, c / most * 100) : 0}%`, title: n(c) }))) : f.distinct && f.distinct < f.filled ? el("div", {}, el("strong", { className: "type", textContent: f.distinct > f.top.length ? "הנפוצים ביותר" : "הערכים" }), ...f.top.map(t => bar(t.text, t.count))) : null);
  }));
}

/**
 * גוף התוצאה לפי התצוגה שנבחרה. view: kind, heat ו-bars (מקומות של שדות). table: איך לצייר טבלה רגילה.
 */
function lookBody(r, view, { lazy = false, keys = [], table = paint => reportTable(r, lazy, paint) } = {}) {
  if (!r.columns.length) return hint("הפרוצדורה הסתיימה ולא החזירה טבלה.");
  if (!r.rows.some(x => x.kind === "detail")) return hint("לא נמצאו שורות שמתאימות לדוח.");
  if (view.kind === "cards") return cardsView(r, lazy);
  if (view.kind === "pivot" || view.kind === "fields") {
    if (!r.look) return hint("מחשב…");
    return el("div", {}, ...(r.look.notes || []).map(textContent => el("p", { className: "notice", textContent })), view.kind === "pivot" ? r.look.pivot ? pivotView(r.look.pivot, view.heat) : "" : fieldsView(r.look.fields || [], keys));
  }
  return table(view.kind === "bars" ? barPainter(r, view.bars || barAble(r).map(c => c.field)) : null);
}

// ---- הבחירה בדוח הפתוח ----
/** שדה שהוא מפתח, שנה או חודש: מספר שאין טעם להשוות בצבע או לסכם */
const isCode = f => !!f && (!!column(f)?.isKey || /^(year|month)\d*$/i.test(f.column) || !!f.table && schema.foreignKeys.some(k => k.child === f.table && k.columns.some(c => c.left === f.column)) || !["", "none", undefined, null].includes(f.format?.numberDate) || !!f.table && !["", "none", undefined, null].includes(column(f)?.numberDate));
const codeFields = () => activeFields().flatMap((f, i) => isCode(f) && f.aggregate === "none" ? [i] : []);
/** בדוח שמציג כל שאילתה לחוד השדות של כל חלק אחרים, ולכן יש בו רק תצוגות שלא תלויות בשדות */
const currentLook = () => isSeparate() && !["table", "cards"].includes(report.view.kind) ? "table" : report.view.kind;
const barFields = () => report.view.bars || activeFields().filter(f => numeric(shown(f)) && !(isCode(f) && f.aggregate === "none")).map(f => f.uid);
const reportLook = () => { const list = activeFields(), codes = codeFields(); return { kind: currentLook(), heat: report.view.heat, bars: report.view.bars ? barFields().map(u => list.findIndex(f => f.uid === u)).filter(i => i >= 0) : list.length ? list.map((_, i) => i).filter(i => !codes.includes(i)) : null }; };
/** הגדרת התצוגה בפורמט של השרת. at: המקום של שדה ברשימה */
function viewToServer(at) {
  const v = report.view, place = u => at(u) >= 0 ? at(u) : null; if (v.kind === "table" && !v.row) return null;
  const bars = v.kind === "bars" ? barFields().map(at).filter(i => i >= 0) : [];
  return { kind: v.kind, row: place(v.row), column: place(v.column), value: place(v.value), function: v.fn, heat: v.heat, bars: v.bars || bars.length ? bars : null };
}
const viewFromServer = (v, fields) => !v ? { ...NO_VIEW } : { kind: v.kind || "table", row: fields[v.row]?.uid || "", column: fields[v.column]?.uid || "", value: fields[v.value]?.uid || "", fn: v.function || "sum", heat: v.heat !== false, bars: v.bars ? v.bars.map(i => fields[i]?.uid).filter(Boolean) : null };
/** בחירה ראשונה הגיונית לטבלת ציר: שורות ועמודות מטקסט או מתקופה, והסכום הראשון שאינו מפתח */
function pivotDefaults() {
  const v = report.view, list = activeFields(), has = u => list.some(f => f.uid === u); if (!list.length) return;
  const names = [...list.filter(f => !numeric(shown(f))), ...list.filter(f => numeric(shown(f)) && isCode(f) && !column(f)?.isKey), ...list];
  const sum = list.find(f => numeric(shown(f)) && !isCode(f));
  if (!has(v.row)) { v.row = names[0].uid; v.column = names.find(f => f.uid !== v.row && f !== sum && (!numeric(shown(f)) || isCode(f)) && !column(f)?.isKey)?.uid || ""; v.value = sum && sum.uid !== v.row ? sum.uid : ""; v.fn = v.value ? "sum" : "count"; }
  if (!has(v.column)) v.column = ""; if (!has(v.value)) { v.value = ""; v.fn = "count"; }
}
/** שורת ההגדרות של התצוגה, מעל התוצאה */
function drawLookBar() {
  const v = report.view, kind = ["json", "xml"].includes($("viewAs").value) ? "" : currentLook(), list = activeFields(), at = f => fieldOptions([f])[0], bar = $("lookBar");
  for (const o of $("viewAs").options) o.disabled = isSeparate() && ["bars", "pivot", "fields"].includes(o.value);
  bar.hidden = true; if (!last || !list.length || isSeparate()) return;
  const box = (text, on, set) => { const b = el("input", { type: "checkbox", checked: on }); b.onchange = () => set(b.checked); return el("label", { className: "check" }, b, ` ${text}`); };
  if (kind === "pivot") {
    const set = k => x => { v[k] = x; if (k === "value") { const f = list.find(f => f.uid === x); if (!f) v.fn = "count"; else if (v.fn === "count" && numeric(shown(f))) v.fn = "sum"; else if (!numeric(shown(f)) && ["sum", "average"].includes(v.fn)) v.fn = "count"; } lookChanged(); };
    bar.replaceChildren(labeled("שורות", select(list.map(at), v.row, set("row"))), labeled("עמודות", select([["", "בלי"], ...list.filter(f => f.uid !== v.row).map(at)], v.column, set("column"))), labeled("ערך", select([["", "מספר השורות"], ...list.map(at)], v.value, set("value"))),
      v.value ? labeled("איך לחשב", select(SUMMARIES.filter(([k]) => k !== "value"), v.fn, set("fn"))) : "", button("החלפת שורות ועמודות", () => { [v.row, v.column] = [v.column, v.row]; lookChanged(); }, { className: "small", disabled: !v.column }), box("צבע לפי הגודל", v.heat, x => { v.heat = x; redrawLook(); })); bar.hidden = false;
  } else if (kind === "bars") {
    const able = list.filter(f => numeric(shown(f))), on = barFields(); if (!able.length) { bar.replaceChildren(hint("אין בדוח שדות מספריים.")); bar.hidden = false; return; }
    bar.replaceChildren("צבע בעמודות:", ...able.map(f => box(title(f), on.includes(f.uid), x => { v.bars = able.map(a => a.uid).filter(u => u === f.uid ? x : barFields().includes(u)); redrawLook(); drawLookBar(); }))); bar.hidden = false;
  }
}
const redrawLook = () => { shell?.changed(); if (last?.parts) drawSeparate(); else if (last?.r) { $("output").replaceChildren(headingBlock(headingOf(last.at, last.by)), resultBody(last.r)); drawLookBar(); } };
/** טבלת ציר וסיכום שדות מחושבים בשרת, מהתוצאה ששמורה שם */
async function lookChanged() { if (currentLook() === "pivot") pivotDefaults(); if (last?.r) last.r = { ...last.r, look: null }; redrawLook(); if (last && ["pivot", "fields"].includes(currentLook())) { clearTimeout(refreshTimer); await refreshLayout(); } }
