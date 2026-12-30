"use strict";
const $ = id => document.getElementById(id);
const el = (tag, props = {}, ...kids) => { const e = document.createElement(tag); for (const [k, v] of Object.entries(props)) k in e ? e[k] = v : e.setAttribute(k, v); e.append(...kids.filter(k => k !== null && k !== undefined)); return e; };
const uid = (n => () => "f" + ++n)(0);
const select = (options, value, onchange, label) => { const s = el("select", { ariaLabel: label || "" }, ...options.map(([v, t]) => el("option", { value: v, textContent: t }))); s.value = value ?? ""; s.onchange = () => onchange(s.value); return s; };
const button = (textContent, onclick, props = {}) => el("button", { type: "button", textContent, onclick, ...props });

const KINDS = { text: "טקסט", integer: "מספר שלם", decimal: "מספר עשרוני", date: "תאריך", boolean: "כן/לא", other: "אחר" };
const AGGREGATES = [["none", "ללא"], ["count", "ספירה"], ["sum", "סכום"], ["average", "ממוצע"], ["min", "מינימום"], ["max", "מקסימום"]];
const SUMMARIES = [["value", "ערך השדה"], ["sum", "סכום"], ["average", "ממוצע"], ["count", "ספירה"], ["min", "מינימום"], ["max", "מקסימום"]];
const OPERATORS = { equal: "שווה ל", notEqual: "שונה מ", contains: "מכיל", startsWith: "מתחיל ב", greater: "גדול מ", greaterOrEqual: "גדול או שווה ל", less: "קטן מ", lessOrEqual: "קטן או שווה ל", isEmpty: "ריק", isNotEmpty: "לא ריק" };
const numeric = kind => kind === "integer" || kind === "decimal";
const name = (list, key) => list.find(x => x[0] === key)?.[1] || "";

let schema = { tables: [], foreignKeys: [], procedures: [], dateFormats: [] };
let databases = [], database = ""; // המסד הנבחר
let report, plan = null, planError = "", last = null, tab = "fields", source = "tables", values = {};
const empty = () => ({ id: null, name: "", fields: [], links: [], filters: [], sorts: [], parameters: [], groups: [], totals: [], procedure: null, database });

// ---- תקשורת ----
async function call(url, body, options = {}) {
  let r;
  try { r = await fetch(url, { method: body === undefined ? "GET" : "POST", headers: body === undefined ? {} : { "Content-Type": "application/json" }, body: body === undefined ? undefined : JSON.stringify(body), ...options }); }
  catch (e) { if (e.name === "AbortError") throw e; throw new Error("אין תקשורת עם השרת. בדקו שהתוכנה פועלת."); }
  if (!r.ok) { const e = new Error((await r.json().catch(() => ({}))).error || `השרת החזיר שגיאה ${r.status}.`); e.status = r.status; throw e; }
  return r;
}
const json = async (...a) => (await call(...a)).json();
const showError = m => { $("error").textContent = m || ""; $("error").hidden = !m; };
const guard = f => async (...a) => { try { showError(""); await f(...a); } catch (e) { if (e.name !== "AbortError") showError(e.message); } };

// ---- מידע על שדות ----
const table = id => schema.tables.find(t => t.id === id);
const column = f => table(f.table)?.columns.find(c => c.name === f.column);
const kindOf = f => f.table ? column(f)?.kind || "other" : f.kind || "other";
const title = f => f.header?.trim() || f.column;
const shown = f => f.aggregate === "count" ? "integer" : f.aggregate === "average" ? "decimal" : kindOf(f);
const fieldOptions = (list = report.fields) => list.map(f => [f.uid, title(f) + (f.table ? ` (${f.table.replace(/^dbo\./, "")})` : "")]);

// ---- הגדרת הדוח בפורמט של השרת: הפניות לפי מיקום השדה ----
function toServer() {
  const at = u => report.fields.findIndex(f => f.uid === u);
  const items = list => list.filter(i => at(i.uid) >= 0).map(i => ({ field: at(i.uid), function: i.fn, label: i.label || null }));
  const proc = report.procedure;
  return {
    name: report.name || null, database: report.database || null,
    fields: report.fields.map(f => ({ table: f.table, column: f.column, header: f.header || null, aggregate: f.aggregate, format: f.format })),
    links: proc ? [] : report.links.filter(l => !l.columns || (l.columns.length && l.columns.every(p => p.left && p.right))),
    filters: proc ? [] : report.filters.map(f => ({ table: f.table, column: f.column, operator: f.operator, value: f.parameter ? null : f.value, parameter: f.parameter || null })),
    sorts: report.sorts.filter(s => at(s.uid) >= 0).map(s => ({ field: at(s.uid), descending: s.descending })),
    parameters: report.parameters, procedure: proc,
    groups: report.groups.filter(g => at(g.uid) >= 0).map(g => ({ field: at(g.uid), descending: g.descending, pageBreak: g.pageBreak, header: items(g.header), footer: items(g.footer) })),
    totals: items(report.totals),
  };
}
function fromServer(id, d) {
  const fields = (d.fields || []).map(f => ({ uid: uid(), table: f.table || "", column: f.column, header: f.header || "", aggregate: f.aggregate || "none", format: f.format || {} }));
  const items = list => (list || []).map(i => ({ uid: fields[i.field]?.uid, fn: i.function, label: i.label || "" }));
  return { ...empty(), id, name: d.name || "", database: d.database || databases[0] || "", fields, links: d.links || [], filters: (d.filters || []).map(f => ({ ...f, value: f.value || "" })), parameters: d.parameters || [], procedure: d.procedure || null,
    sorts: (d.sorts || []).map(s => ({ uid: fields[s.field]?.uid, descending: s.descending })),
    groups: (d.groups || []).map(g => ({ uid: fields[g.field]?.uid, descending: g.descending, pageBreak: g.pageBreak, header: items(g.header), footer: items(g.footer) })), totals: items(d.totals) };
}

// ---- עדכון אחרי שינוי ----
let planTimer, refreshTimer, planSeq = 0;
function changed({ replan = false } = {}) {
  drawTree(); drawTabs(); drawPanel();
  if (replan) { clearTimeout(planTimer); planTimer = setTimeout(updatePlan, 150); }
  if (last) { clearTimeout(refreshTimer); refreshTimer = setTimeout(refreshLayout, 350); }
}
async function updatePlan() {
  const seq = ++planSeq;
  if (report.procedure || !report.fields.length) { plan = null; planError = ""; }
  else try { const p = await json("/api/plan", toServer()); if (seq !== planSeq) return; plan = p; planError = ""; }
  catch (e) { if (seq !== planSeq) return; planError = e.message; }
  drawTabs(); if (tab === "links") drawPanel();
}
// שינוי עיצוב מוצג מיד מהתוצאה השמורה. שינוי שדורש נתונים אחרים רק מסומן, כדי לא להריץ בלי שהתבקש.
async function refreshLayout() {
  if (!last || running) return;
  const run = last;
  try { const r = await json("/api/run", { report: toServer(), values: run.values, runId: run.runId, cachedOnly: true }); if (last === run && !running) drawResult(r, run.values); }
  catch (e) { if (last !== run) return; if (e.status === 409) $("stale").hidden = false; else showError(e.message); }
}

// ---- רשימת הטבלאות והפרוצדורות ----
const opened = new Set();
function drawTree() {
  for (const [id, key] of [["srcTables", "tables"], ["srcProcs", "procedures"]]) $(id).setAttribute("aria-selected", source === key);
  const q = $("search").value.trim().toLowerCase();
  if (source === "procedures") {
    const list = schema.procedures.filter(p => p.id.toLowerCase().includes(q));
    $("tree").replaceChildren(el("div", { className: "procs" }, ...list.map(p => button(p.id, () => pickProcedure(p), { ariaPressed: String(report.procedure?.id === p.id) }))),
      ...(list.length ? [] : [el("p", { className: "hint", textContent: "לא נמצאו פרוצדורות שיש הרשאה להריץ." })]));
    return;
  }
  const used = new Set(report.fields.map(f => f.table)), near = new Set();
  for (const k of schema.foreignKeys) { if (used.has(k.child)) near.add(k.parent); if (used.has(k.parent)) near.add(k.child); }
  const rows = [];
  for (const t of schema.tables) {
    const hit = t.id.toLowerCase().includes(q), cols = t.columns.filter(c => hit || c.name.toLowerCase().includes(q));
    if (!cols.length) continue;
    const d = el("details", { className: "table", open: opened.has(t.id) || (q !== "" && !hit) },
      el("summary", {}, t.id.replace(/^dbo\./, "") + " ", el("span", { className: "tag", textContent: used.has(t.id) ? "בדוח" : near.has(t.id) ? "מקושרת" : t.isView ? "תצוגה" : "" })),
      el("div", { className: "columns" }, ...cols.map(c => {
        const box = el("input", { type: "checkbox", checked: report.fields.some(f => f.table === t.id && f.column === c.name) });
        box.onchange = () => box.checked ? addField(t.id, c.name) : removeField(report.fields.find(f => f.table === t.id && f.column === c.name));
        return el("label", {}, box, c.name, el("span", { className: "type", textContent: KINDS[c.kind] + (c.isKey ? ", מפתח" : "") }));
      })));
    d.ontoggle = () => d.open ? opened.add(t.id) : opened.delete(t.id);
    rows.push(d);
  }
  $("tree").replaceChildren(...(rows.length ? rows : [el("p", { className: "hint", textContent: "לא נמצאו טבלאות." })]));
}
function addField(tableId, columnName) {
  if (report.procedure) { if (!confirm("המעבר לטבלאות יחליף את הדוח שמבוסס על הפרוצדורה. להמשיך?")) return drawTree(); report = { ...empty(), id: null, name: report.name }; clearResult(); }
  report.fields.push({ uid: uid(), table: tableId, column: columnName, header: "", aggregate: "none", format: {} });
  changed({ replan: true });
}
function removeField(f) {
  if (!f) return;
  report.fields = report.fields.filter(x => x !== f);
  const keep = list => list.filter(i => i.uid !== f.uid);
  report.sorts = keep(report.sorts); report.totals = keep(report.totals);
  report.groups = keep(report.groups).map(g => ({ ...g, header: keep(g.header), footer: keep(g.footer) }));
  changed({ replan: true });
}
function pickProcedure(p) {
  if (report.procedure?.id === p.id) return;
  if ((report.fields.length || report.procedure) && !confirm("בחירת פרוצדורה תחליף את השדות של הדוח הנוכחי. להמשיך?")) return;
  report = { ...empty(), name: report.name, procedure: { id: p.id, arguments: p.parameters.map(a => ({ name: a.name, mode: a.isOutput || !a.kind ? "omit" : "value", value: "", parameter: null })) } };
  clearResult(); tab = "procedure"; changed({ replan: true });
}

// ---- לשוניות ----
function drawTabs() {
  const tabs = [["fields", `שדות (${report.fields.length})`]];
  if (report.procedure) tabs.push(["procedure", "ערכים לפרוצדורה"]);
  else tabs.push(["links", `קישורים (${plan?.steps.length || 0})` + (plan?.unlinked.length || planError ? " !" : "")], ["filters", `סינון (${report.filters.length})`]);
  tabs.push(["parameters", `פרמטרים (${report.parameters.length})`], ["groups", `קבוצות וסיכומים (${report.groups.length})`]);
  if (!tabs.some(t => t[0] === tab)) tab = "fields";
  $("tabs").replaceChildren(...tabs.map(([k, t]) => button(t, () => { tab = k; drawTabs(); drawPanel(); }, { role: "tab", ariaSelected: String(tab === k) })));
}
const drawPanel = () => $("panel").replaceChildren(...{ fields: fieldsPanel, links: linksPanel, filters: filtersPanel, parameters: parametersPanel, groups: groupsPanel, procedure: procedurePanel }[tab]().filter(Boolean));
const hint = textContent => el("p", { className: "hint", textContent });
const move = (list, i, by) => { const j = i + by; if (j < 0 || j >= list.length) return; [list[i], list[j]] = [list[j], list[i]]; changed(); };
const arrows = (list, i) => [button("↑", () => move(list, i, -1), { disabled: i === 0, ariaLabel: "הזזה למעלה" }), button("↓", () => move(list, i, 1), { disabled: i === list.length - 1, ariaLabel: "הזזה למטה" })];

let dragged = null;
function fieldsPanel() {
  if (!report.fields.length) return [hint(report.procedure ? "השדות יופיעו כאן אחרי ההרצה הראשונה של הפרוצדורה." : "מסמנים שדות ברשימת הטבלאות. הקישורים בין הטבלאות נוצרים לבד לפי המפתחות.")];
  return [hint("גוררים שדה או לוחצים על החצים כדי להחליף את הסדר. השדה הראשון הוא העמודה הימנית."), ...report.fields.map((f, i) => {
    const s = report.sorts.findIndex(x => x.uid === f.uid), sort = report.sorts[s];
    const badges = [f.aggregate !== "none" && name(AGGREGATES, f.aggregate), f.format.hidden && "מוסתר", report.groups.some(g => g.uid === f.uid) && "קבוצה"].filter(Boolean);
    const row = el("div", { className: "item", draggable: true }, el("span", { className: "grip", textContent: "⠿", ariaHidden: "true" }),
      el("span", { className: "grow" }, el("strong", { textContent: title(f) }), " ", el("span", { className: "type", textContent: f.table ? `${f.table.replace(/^dbo\./, "")}.${f.column}` : f.column })),
      ...badges.map(b => el("span", { className: "badge", textContent: b })),
      el("span", { className: "icons" },
        button(sort ? `מיון ${s + 1} ${sort.descending ? "יורד" : "עולה"}` : "מיון", () => {
          if (!sort) report.sorts.push({ uid: f.uid, descending: false }); else if (!sort.descending) sort.descending = true; else report.sorts.splice(s, 1);
          changed(); }, { title: "לחיצות חוזרות: עולה, יורד, ללא" }),
        button("מאפיינים", () => fieldDialog(f)), ...arrows(report.fields, i), button("✕", () => removeField(f), { ariaLabel: `הסרת ${title(f)}` })));
    row.ondragstart = e => { dragged = f; e.dataTransfer.effectAllowed = "move"; e.dataTransfer.setData("text/plain", f.uid); row.classList.add("drag"); };
    row.ondragend = () => { dragged = null; row.classList.remove("drag"); };
    row.ondragover = e => { if (dragged && dragged !== f) { e.preventDefault(); row.classList.add("over"); } };
    row.ondragleave = () => row.classList.remove("over");
    row.ondrop = e => { e.preventDefault(); if (!dragged || dragged === f) return; const from = report.fields.indexOf(dragged), to = report.fields.indexOf(f); report.fields.splice(to, 0, report.fields.splice(from, 1)[0]); dragged = null; changed(); };
    return row;
  })];
}

// ---- קישורים ----
const samePair = (l, a, b) => (l.left === a && l.right === b) || (l.left === b && l.right === a);
function setLink(a, b, change) {
  const old = report.links.find(l => samePair(l, a, b));
  report.links = report.links.filter(l => l !== old);
  // הזוגות נשמרים לפי הכיוון שמוצג עכשיו
  report.links.push({ foreignKey: null, columns: null, type: "left", ...old, ...(old && old.left !== a && old.columns ? { columns: old.columns.map(p => ({ left: p.right, right: p.left })) } : {}), left: a, right: b, ...change });
  changed({ replan: true });
}
function pairEditor(a, b, pairs) {
  const cols = id => [["", "בחירת שדה"], ...(table(id)?.columns || []).map(c => [c.name, c.name])];
  const update = () => setLink(a, b, { foreignKey: null, columns: pairs });
  return el("div", { className: "grow" }, ...pairs.map((p, i) => el("div", { className: "row" }, select(cols(a), p.left, v => { p.left = v; update(); }, `שדה מתוך ${a}`), "=", select(cols(b), p.right, v => { p.right = v; update(); }, `שדה מתוך ${b}`),
    pairs.length > 1 ? button("✕", () => { pairs.splice(i, 1); update(); }, { ariaLabel: "הסרת זוג" }) : null)), button("שדה קישור נוסף", () => { pairs.push({ left: "", right: "" }); update(); }, { className: "small" }));
}
function linksPanel() {
  if (!report.fields.length) return [hint("אחרי שבוחרים שדות משתי טבלאות, הקישור ביניהן יופיע כאן.")];
  const out = [];
  if (planError) out.push(el("p", { className: "notice error", textContent: planError }));
  if (!plan) return out;
  if (!plan.steps.length && !plan.unlinked.length) out.push(hint("כל השדות מאותה טבלה, ולכן אין צורך בקישור."));
  for (const w of plan.warnings) out.push(el("p", { className: "notice", textContent: w }));
  for (const s of plan.steps) {
    const choice = report.links.find(l => samePair(l, s.left, s.right)), manual = !!choice?.columns;
    const pairs = manual ? (choice.left === s.left ? choice.columns : choice.columns.map(p => ({ left: p.right, right: p.left }))) : null;
    const options = [...s.options.map(k => [k.name, `מפתח ${k.name}`]), ["", "בחירת שדות ידנית"]];
    out.push(el("div", { className: "item" },
      el("span", { className: "grow" }, el("strong", {}, el("bdi", { textContent: s.left }), " ↔ ", el("bdi", { textContent: s.right })), " ", s.addedAutomatically ? el("span", { className: "badge", textContent: "טבלת ביניים" }) : null, " ",
        el("span", { className: "type", textContent: s.columns.map(p => `${p.left} = ${p.right}`).join(", ") })),
      select(options, manual ? "" : s.foreignKey, v => v ? setLink(s.left, s.right, { foreignKey: v, columns: null }) : setLink(s.left, s.right, { foreignKey: null, columns: s.columns.map(p => ({ ...p })) }), "מפתח הקישור"),
      select([["left", "גם שורות בלי התאמה"], ["inner", "רק שורות עם התאמה"]], s.type, v => setLink(s.left, s.right, { type: v }), "סוג הקישור"),
      manual ? pairEditor(s.left, s.right, pairs) : null));
  }
  const joined = [plan.root, ...plan.steps.map(s => s.right)];
  for (const t of plan.unlinked) {
    const pending = report.links.find(l => l.columns && (l.left === t || l.right === t));
    const other = pending ? (pending.right === t ? pending.left : pending.right) : joined[0];
    out.push(el("div", { className: "item" }, el("span", { className: "grow" }, el("strong", { textContent: t }), " אין מפתח שמקשר לשאר הטבלאות. בוחרים שדות קישור:"),
      select(joined.map(j => [j, j]), other, v => { report.links = report.links.filter(l => l !== pending); setLink(v, t, { columns: [{ left: "", right: "" }] }); }, "טבלה לקישור"),
      pairEditor(other, t, pending ? (pending.left === other ? pending.columns : pending.columns.map(p => ({ left: p.right, right: p.left }))) : [{ left: "", right: "" }])));
  }
  return out;
}

// ---- סינון ----
function valueInput(kind, value, onchange, label) {
  if (kind === "boolean") return select([["", "בחירה"], ["true", "כן"], ["false", "לא"]], value, onchange, label);
  const i = el("input", { type: kind === "date" ? "date" : numeric(kind) ? "number" : "text", value: value || "", ariaLabel: label });
  if (kind === "decimal") i.step = "any";
  i.onchange = () => onchange(i.value);
  return i;
}
function filtersPanel() {
  const all = report.fields.map(f => ({ table: f.table, column: f.column }));
  const tables = [...new Set([...all.map(f => f.table), ...report.filters.map(f => f.table)])];
  const options = tables.flatMap(t => (table(t)?.columns || []).map(c => [JSON.stringify([t, c.name]), `${t.replace(/^dbo\./, "")}.${c.name}`]));
  const rows = report.filters.map((f, i) => {
    const kind = column(f)?.kind || "text", none = f.operator === "isEmpty" || f.operator === "isNotEmpty";
    const ops = Object.entries(OPERATORS).filter(([k]) => kind === "text" || (k !== "contains" && k !== "startsWith")).filter(([k]) => kind !== "boolean" || !/greater|less/i.test(k));
    const from = select([["", "ערך קבוע"], ...report.parameters.map(p => [p.name, `פרמטר: ${p.label || p.name}`])], f.parameter || "", v => { f.parameter = v || null; changed(); }, "מקור הערך");
    return el("div", { className: "item" }, select(options, JSON.stringify([f.table, f.column]), v => { [f.table, f.column] = JSON.parse(v); f.operator = "equal"; f.value = ""; changed({ replan: true }); }, "שדה"),
      select(ops, f.operator, v => { f.operator = v; changed(); }, "תנאי"), none ? null : from, none || f.parameter ? null : valueInput(kind, f.value, v => { f.value = v; changed(); }, "ערך"),
      button("✕", () => { report.filters.splice(i, 1); changed({ replan: true }); }, { ariaLabel: "הסרת הסינון" }));
  });
  return [hint("כל התנאים צריכים להתקיים יחד. תנאי שהפרמטר שלו נשאר ריק בהרצה לא מופעל."), ...rows,
    button("הוספת תנאי", () => { report.filters.push({ ...all[0], operator: "equal", value: "", parameter: null }); changed(); }, { disabled: !all.length })];
}

// ---- פרמטרים ----
function parametersPanel() {
  return [hint("ערכים שהדוח מבקש בכל הרצה, למשל מתאריך ועד תאריך. משתמשים בהם בסינון, בפרוצדורה וב-API."), ...report.parameters.map((p, i) => el("div", { className: "item" },
    el("span", { className: "grow" }, el("strong", { textContent: p.label || p.name }), " ", el("span", { className: "type", textContent: `${p.name}, ${KINDS[p.kind]}${p.required ? ", חובה" : ""}${p.default ? `, ברירת מחדל: ${p.default}` : ""}` })),
    el("span", { className: "icons" }, button("עריכה", () => parameterDialog(p)), ...arrows(report.parameters, i), button("✕", () => {
      report.parameters.splice(i, 1);
      report.filters.forEach(f => { if (f.parameter === p.name) f.parameter = null; });
      report.procedure?.arguments.forEach(a => { if (a.parameter === p.name) a.parameter = null; });
      changed(); }, { ariaLabel: `הסרת ${p.name}` })))), button("הוספת פרמטר", () => parameterDialog(null))];
}

// ---- פרוצדורה ----
function procedurePanel() {
  const p = schema.procedures.find(x => x.id === report.procedure.id);
  if (!p) return [el("p", { className: "notice error", textContent: `הפרוצדורה ${report.procedure.id} לא נמצאה, או שאין הרשאה להריץ אותה.` })];
  const out = [el("p", { className: "hint" }, "הפרוצדורה ", el("strong", { textContent: p.id }), ". ערך ריק בשדה שאינו טקסט נשלח כ-NULL.")];
  if (!p.parameters.length) out.push(hint("הפרוצדורה לא מקבלת ערכים."));
  for (const a of p.parameters) {
    let arg = report.procedure.arguments.find(x => x.name === a.name);
    if (!arg) report.procedure.arguments.push(arg = { name: a.name, mode: "omit", value: "", parameter: null });
    const mode = arg.mode === "value" && arg.parameter ? "p:" + arg.parameter : arg.mode;
    out.push(el("div", { className: "item" }, el("span", { className: "grow" }, el("strong", { textContent: a.name, dir: "ltr" }), " ", el("span", { className: "type", textContent: a.sqlType + (a.isOutput ? ", פלט" : "") })),
      a.kind ? select([["value", "ערך קבוע"], ...report.parameters.map(q => ["p:" + q.name, `פרמטר: ${q.label || q.name}`]), ["null", "NULL"], ["omit", a.isOutput ? "ללא ערך התחלתי" : "ברירת המחדל של הפרוצדורה"]], mode,
        v => { arg.mode = v.startsWith("p:") ? "value" : v; arg.parameter = v.startsWith("p:") ? v.slice(2) : null; changed(); }, "מקור הערך") : el("span", { className: "type", textContent: "סוג שלא נתמך, נשלחת ברירת המחדל" }),
      mode === "value" ? valueInput(a.kind, arg.value, v => { arg.value = v; changed(); }, a.name) : null));
  }
  const free = p.parameters.filter(a => a.kind && !a.isOutput && !report.procedure.arguments.find(x => x.name === a.name)?.parameter);
  if (free.length) out.push(button("יצירת פרמטרים לדוח מכל הערכים", () => {
    for (const a of free) {
      const n = a.name.replace(/^@/, "").replace(/[^\p{L}\p{N}_]/gu, "_").replace(/^(\p{N})/u, "_$1"), arg = report.procedure.arguments.find(x => x.name === a.name);
      if (!report.parameters.some(q => q.name === n)) report.parameters.push({ name: n, label: "", kind: a.kind, default: arg.value || null, required: false });
      arg.mode = "value"; arg.parameter = n;
    }
    changed();
  }));
  return out;
}

// ---- קבוצות וסיכומים ----
function bandItems(heading, list, first) {
  const fields = report.fields;
  return [el("h3", { textContent: heading }), ...list.map((it, i) => {
    const f = fields.find(x => x.uid === it.uid), k = f ? shown(f) : "text";
    const functions = SUMMARIES.filter(([s]) => numeric(k) || k === "other" || (s !== "sum" && s !== "average"));
    const label = el("input", { value: it.label || "", placeholder: "כיתוב (לא חובה)", ariaLabel: "כיתוב", size: 14 }); label.onchange = () => { it.label = label.value; changed(); };
    return el("div", { className: "item" }, select(fieldOptions(), it.uid, v => { it.uid = v; const n = shown(fields.find(x => x.uid === v)); if (!numeric(n) && (it.fn === "sum" || it.fn === "average")) it.fn = "count"; changed(); }, "שדה"),
      select(functions, it.fn, v => { it.fn = v; changed(); }, "מה להציג"), label, el("span", { className: "icons" }, ...arrows(list, i), button("✕", () => { list.splice(i, 1); changed(); }, { ariaLabel: "הסרה" })));
  }), button("הוספת שדה", () => { const f = first === "sum" ? fields.find(x => numeric(shown(x)) && !column(x)?.isKey) || fields[0] : fields[0]; list.push({ uid: f.uid, fn: first === "sum" && numeric(shown(f)) ? "sum" : first === "sum" ? "count" : "value", label: "" }); changed(); }, { className: "small" })];
}
function groupsPanel() {
  if (!report.fields.length) return [hint("קודם בוחרים שדות לדוח.")];
  const out = [hint("כל קבוצה מתחילה בשורת ראש ומסתיימת בשורות הסיכום שלה. הקבוצה הראשונה היא החיצונית. שדה שמופיע בראש קבוצה לא חוזר בשורות הפירוט.")];
  report.groups.forEach((g, i) => {
    const used = report.groups.filter(x => x !== g).map(x => x.uid);
    const page = el("input", { type: "checkbox", checked: g.pageBreak }); page.onchange = () => { g.pageBreak = page.checked; changed(); };
    out.push(el("div", { className: "band" }, el("div", { className: "row" }, el("strong", { textContent: `קבוצה ${i + 1}` }), "לפי", select(fieldOptions(report.fields.filter(f => !used.includes(f.uid))), g.uid, v => { g.uid = v; changed(); }, "שדה הקיבוץ"),
      select([["", "סדר עולה"], ["1", "סדר יורד"]], g.descending ? "1" : "", v => { g.descending = !!v; changed(); }, "סדר"), el("label", {}, page, " עמוד חדש אחרי כל קבוצה (בהדפסה)"),
      el("span", { className: "icons" }, ...arrows(report.groups, i), button("✕", () => { report.groups.splice(i, 1); changed(); }, { ariaLabel: "הסרת הקבוצה" }))),
      ...bandItems("שדות נוספים בראש הקבוצה", g.header, "value"), ...bandItems("סוף הקבוצה: סיכומי ביניים ושדות", g.footer, "sum")));
  });
  const next = report.fields.find(f => !report.groups.some(g => g.uid === f.uid));
  out.push(el("div", { className: "row" }, button("הוספת קבוצה", () => { report.groups.push({ uid: next.uid, descending: false, pageBreak: false, header: [], footer: [] }); changed(); }, { disabled: !next || report.fields.length < 2 }),
    button("סכום לכל השדות המספריים", () => {
      const sums = report.fields.filter(f => numeric(shown(f)) && !column(f)?.isKey && !schema.foreignKeys.some(k => (k.child === f.table && k.columns.some(c => c.left === f.column))) && !report.groups.some(g => g.uid === f.uid));
      if (!sums.length) return showError("אין בדוח שדות מספריים לסיכום.");
      for (const list of [...report.groups.map(g => g.footer), report.totals]) for (const f of sums) if (!list.some(x => x.uid === f.uid && x.fn === "sum")) list.push({ uid: f.uid, fn: "sum", label: "" });
      changed(); }, { title: "מוסיף סיכומי ביניים לכל קבוצה וסיכום כללי" })),
    el("div", { className: "band" }, ...bandItems("סיכום כללי בסוף הדוח", report.totals, "sum")));
  return out;
}

// ---- דיאלוגים ----
function dialog(heading, ok, body, onOk, cancelText = "ביטול") {
  $("dlgTitle").textContent = heading; $("dlgOk").textContent = ok || ""; $("dlgOk").hidden = !ok; $("dlgCancel").textContent = cancelText;
  $("dlgBody").replaceChildren(el("div", { className: "form" }, ...body.filter(Boolean))); $("dlgError").hidden = true;
  $("dialog").querySelector("form").onsubmit = async e => {
    e.preventDefault(); $("dlgOk").disabled = true;
    try { await onOk?.(); $("dialog").close(); } catch (x) { $("dlgError").textContent = x.message; $("dlgError").hidden = false; }
    finally { $("dlgOk").disabled = false; }
  };
  if (!$("dialog").open) $("dialog").showModal();
}
$("dlgCancel").onclick = () => $("dialog").close();
const labeled = (text, input) => el("label", { className: "f" }, text, input);
const check = (text, input) => el("label", { className: "c" }, input, text);

function fieldDialog(f) {
  const kind = shown(f), base = kindOf(f), m = f.format, x = {};
  x.header = el("input", { value: f.header, placeholder: f.column });
  x.aggregate = select(AGGREGATES.filter(([a]) => a === "none" || a === "count" || (a === "sum" || a === "average" ? numeric(base) : !["boolean", "other"].includes(base))), f.aggregate, () => {});
  x.decimals = el("input", { type: "number", min: 0, max: 10, value: m.decimals ?? "", placeholder: "אוטומטי" });
  x.thousands = select([["", "אוטומטי"], ["1", "כן: 1,234"], ["0", "לא: 1234"]], m.thousands === true ? "1" : m.thousands === false ? "0" : "", () => {});
  x.date = select([["", "אוטומטי"], ...schema.dateFormats.map(d => [d, d])], m.dateFormat || "", () => {});
  x.align = select([["auto", "אוטומטי"], ["right", "ימין"], ["center", "מרכז"], ["left", "שמאל"]], m.align || "auto", () => {});
  x.width = el("input", { type: "number", min: 40, max: 800, value: m.width ?? "", placeholder: "אוטומטי" });
  x.hidden = el("input", { type: "checkbox", checked: !!m.hidden });
  dialog(`מאפייני השדה ${f.column}`, "אישור", [labeled("כותרת", x.header), f.table ? labeled("סיכום במסד (מקבץ את שאר השדות)", x.aggregate) : null, numeric(kind) || numeric(base) || f.aggregate !== "none" ? labeled("ספרות אחרי הנקודה", x.decimals) : null,
    numeric(kind) || numeric(base) ? labeled("הפרדת אלפים", x.thousands) : null, kind === "date" ? labeled("תבנית תאריך", x.date) : null, labeled("יישור", x.align), labeled("רוחב העמודה (פיקסלים)", x.width),
    check("הסתרת השדה בדוח. עדיין אפשר למיין, לקבץ ולסכם לפיו", x.hidden)], () => {
    const int = i => i.value === "" ? null : Number(i.value);
    f.header = x.header.value.trim(); f.aggregate = x.aggregate.value || "none";
    f.format = { decimals: int(x.decimals), thousands: x.thousands.value === "" ? null : x.thousands.value === "1", dateFormat: x.date.value || null, align: x.align.value, width: int(x.width), hidden: x.hidden.checked };
    changed();
  });
}
function parameterDialog(p) {
  const x = { name: el("input", { value: p?.name || "", required: true, pattern: "[\\p{L}_][\\p{L}\\p{N}_]*", title: "אותיות, ספרות וקו תחתון, בלי רווחים" }), label: el("input", { value: p?.label || "" }), required: el("input", { type: "checkbox", checked: !!p?.required }) };
  const holder = el("div"); let def = p?.default || "", kind = p?.kind || "text";
  const drawDefault = () => holder.replaceChildren(labeled("ברירת מחדל", valueInput(kind, def, v => def = v, "ברירת מחדל"))); drawDefault();
  dialog(p ? "עריכת פרמטר" : "פרמטר חדש", "אישור", [labeled("שם (משמש גם ב-API)", x.name), labeled("כיתוב שיוצג בהרצה", x.label),
    labeled("סוג", select(Object.entries(KINDS), kind, v => { kind = v; def = ""; drawDefault(); })), holder, check("חובה להזין ערך", x.required)], () => {
    const n = x.name.value.trim();
    if (report.parameters.some(q => q !== p && q.name === n)) throw new Error("כבר יש פרמטר בשם הזה.");
    const v = { name: n, label: x.label.value.trim() || null, kind, default: def || null, required: x.required.checked };
    if (p) { for (const f of [...report.filters, ...(report.procedure?.arguments || [])]) if (f.parameter === p.name) f.parameter = n; Object.assign(p, v); } else report.parameters.push(v);
    changed();
  });
}

// ---- הרצה ברקע: המסך נשאר פעיל, ואפשר לבטל ----
let running = null;
async function work(text, action) {
  running?.abort();
  const control = running = new AbortController(), start = Date.now();
  const tick = () => { $("statusText").textContent = `${text} ${Math.floor((Date.now() - start) / 1000)} שניות`; };
  tick(); const timer = setInterval(tick, 1000);
  $("status").hidden = false; $("run").disabled = $("export").disabled = true;
  try { return await action(control.signal); }
  finally { clearInterval(timer); if (running === control) { running = null; $("status").hidden = true; $("run").disabled = false; $("export").disabled = !last; } }
}
$("cancel").onclick = () => { if (!report.procedure || confirm("ביטול עלול לעצור את הפרוצדורה באמצע. לבטל?")) running?.abort(); };

function startRun() {
  showError("");
  if (!report.procedure && !report.fields.length) return showError("יש לבחור לפחות שדה אחד.");
  if (!report.parameters.length && !report.procedure) return guard(execute)();
  const inputs = report.parameters.map(p => labeled((p.label || p.name) + (p.required ? " *" : ""), valueInput(p.kind, values[p.name] ?? p.default ?? "", v => values[p.name] = v, p.label || p.name)));
  dialog("הרצת הדוח", report.procedure ? "הרצת הפרוצדורה" : "הרצה", [...inputs, report.procedure ? el("p", { className: "notice", textContent: `תורץ הפרוצדורה ${report.procedure.id}. פרוצדורה יכולה גם לשנות נתונים במסד.` }) : null], () => {
    const missing = report.parameters.find(p => p.required && !(values[p.name] ?? p.default)); if (missing) throw new Error(`יש להזין ערך עבור ${missing.label || missing.name}.`);
    guard(execute)(); // לא ממתינים: הדיאלוג נסגר וההרצה ממשיכה ברקע
  });
}
async function execute() {
  const used = Object.fromEntries(report.parameters.map(p => [p.name, values[p.name] ?? p.default ?? ""])), owner = report;
  const sent = toServer(), r = await work("הדוח רץ,", signal => json("/api/run", { report: sent, values: used }, { signal }));
  if (owner !== report) return; // בינתיים נפתח דוח אחר
  if (report.procedure) {
    for (const c of r.sourceColumns) { const f = report.fields.find(x => x.column === c.header); if (f) f.kind = c.kind; else report.fields.push({ uid: uid(), table: "", column: c.header, header: "", kind: c.kind, aggregate: "none", format: {} }); }
    drawTabs(); drawPanel();
  }
  drawResult(r, used);
  if (JSON.stringify(sent) !== JSON.stringify(toServer())) refreshLayout(); // הדוח נערך בזמן ההרצה
}
function reportTable(r) {
  const cell = (tag, text, c) => {
    const kind = c && (numeric(c.kind) ? "num" : c.kind === "date" ? "date" : "");
    const e = el(tag, { className: kind || "" }, kind ? el("span", { textContent: text }) : text);
    if (c?.align && c.align !== "auto") e.style.textAlign = c.align;
    if (c?.width) e.style.width = e.style.minWidth = c.width + "px";
    return e;
  };
  const body = el("tbody");
  for (const row of r.rows) {
    const tr = el("tr", { className: row.kind + (row.pageBreakAfter ? " break" : "") }), pad = row.kind === "groupHeader" || row.kind === "groupFooter" ? 9 + row.level * 18 : 0;
    if (row.text !== null && row.cells.every(c => c === "")) { const td = el("td", { colSpan: r.columns.length, textContent: row.text }); if (pad) td.style.paddingInlineStart = pad + "px"; tr.append(td); }
    else row.cells.forEach((c, i) => { const td = i === 0 && row.text !== null ? el("td", { textContent: row.text }) : cell("td", c, r.columns[i]); if (i === 0 && pad) td.style.paddingInlineStart = pad + "px"; tr.append(td); });
    body.append(tr);
  }
  return el("table", { className: "report" }, el("thead", {}, el("tr", {}, ...r.columns.map(c => cell("th", c.header, { ...c, kind: "" })))), body);
}
function drawResult(r, used) {
  last = { runId: r.runId, values: used };
  $("stale").hidden = true; $("export").disabled = false;
  const details = r.rows.filter(x => x.kind === "detail").length, notes = [...r.warnings];
  if (r.shortened) notes.push("מוצג רק תחילת הדוח. הסיכומים שמוצגים והייצוא כוללים את כל השורות שהתקבלו.");
  else if (r.truncated) notes.push(`מוצגות ${details} השורות הראשונות, והסיכומים כוללים רק אותן. בייצוא ייכללו עד ${schema.exportRows.toLocaleString("en")} שורות.`);
  const outs = Object.entries(r.outputs);
  if (outs.length) notes.push("ערכים שהפרוצדורה החזירה: " + outs.map(([k, v]) => `\u2066${k} = ${v ?? "NULL"}\u2069`).join(", "));
  $("messages").replaceChildren(...notes.map(textContent => el("p", { className: "notice", textContent })));
  $("output").replaceChildren(!r.columns.length ? hint("הפרוצדורה הסתיימה ולא החזירה טבלה.") : details ? reportTable(r) : hint("לא נמצאו שורות שמתאימות לדוח."));
  $("sql").textContent = r.sql || ""; $("sqlBox").hidden = !r.sql;
}
function clearResult() { last = null; running?.abort(); $("export").disabled = true; $("stale").hidden = $("sqlBox").hidden = true; $("messages").replaceChildren(); $("output").replaceChildren(hint("אחרי ההרצה הדוח יופיע כאן.")); }

// ---- ייצוא ----
function exportDialog() {
  const x = { file: el("input", { value: report.name || "דוח", required: true, maxLength: 100 }), headers: el("input", { type: "checkbox", checked: true }), totals: el("input", { type: "checkbox", checked: true }) };
  let format = "xlsx", scope = "all", separator = ",", orientation = "portrait";
  const extra = el("div", { className: "form" }), limit = el("p", { className: "hint" });
  const draw = () => {
    extra.replaceChildren(...(format === "csv" ? [labeled("מפריד בין השדות", select([[",", "פסיק"], [";", "נקודה-פסיק"], ["tab", "טאב"]], separator, v => separator = v))] : []),
      ...(format === "pdf" ? [labeled("כיוון הדף", select([["portrait", "לאורך"], ["landscape", "לרוחב"]], orientation, v => orientation = v)), hint("ייפתח חלון ההדפסה של הדפדפן. בוחרים בו \"שמירה כ-PDF\".")] : [check("שורת כותרות", x.headers), check("קבוצות, סיכומי ביניים וסיכום כללי", x.totals)]));
    limit.textContent = `עד ${(format === "pdf" ? schema.printRows : schema.exportRows).toLocaleString("en")} שורות.`;
  };
  draw();
  dialog("ייצוא הדוח", "ייצוא", [labeled("סוג הקובץ", select([["xlsx", "Excel (xlsx)"], ["csv", "CSV"], ["pdf", "PDF / הדפסה"]], format, v => { format = v; draw(); })), labeled("שם הקובץ", x.file),
    labeled("אילו שורות", select([["all", "כל הדוח"], ["preview", "רק מה שמוצג על המסך"]], scope, v => scope = v)), limit, extra], () => {
    const body = { report: toServer(), values: last.values, runId: last.runId };
    guard(async () => {
      if (format === "pdf") return printReport(await work("מכין להדפסה,", signal => json("/api/run", { ...body, forPrint: scope === "all", cachedOnly: !!report.procedure || scope !== "all" }, { signal })), x.file.value.trim(), orientation);
      const r = await work("מייצא,", async signal => (await call("/api/export", { ...body, format, fileName: x.file.value.trim(), headers: x.headers.checked, totals: x.totals.checked, separator, previewOnly: scope !== "all" }, { signal })).blob());
      const a = el("a", { href: URL.createObjectURL(r), download: `${x.file.value.trim().replace(/[\\/:*?"<>|]/g, "")}.${format}` }); document.body.append(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(a.href), 60000);
    })();
  });
}
function printReport(r, heading, orientation) {
  const note = r.truncated || r.shortened ? el("p", { textContent: "הדוח ארוך מהמותר בהדפסה ומוצג רק תחילתו. לכל הנתונים יש לייצא ל-Excel." }) : null;
  $("print").replaceChildren(el("style", { textContent: `@page{size:A4 ${orientation};margin:12mm}` }), el("h1", { textContent: heading }), ...(note ? [note] : []), reportTable(r));
  const old = document.title; document.title = heading; document.body.classList.add("printing");
  addEventListener("afterprint", () => { document.title = old; document.body.classList.remove("printing"); $("print").replaceChildren(); }, { once: true });
  window.print();
}

// ---- דוחות שמורים ----
$("save").onclick = guard(async () => {
  report.name = $("name").value.trim();
  if (!report.name) { $("name").focus(); throw new Error("יש לתת שם לדוח לפני השמירה."); }
  const saved = await json(report.id ? `/api/reports/${report.id}` : "/api/reports", toServer(), report.id ? { method: "PUT" } : {});
  report.id = saved.id; $("save").textContent = "נשמר"; setTimeout(() => $("save").textContent = "שמירה", 1800);
});
const load = r => { const other = r.database !== database; report = r; values = {}; $("name").value = r.name; clearResult(); tab = "fields"; source = r.procedure ? "procedures" : "tables"; if (other) useDatabase(r.database); else changed({ replan: true }); };
$("new").onclick = () => { if (!(report.fields.length || report.procedure) || confirm("לפתוח דוח חדש? שינויים שלא נשמרו יאבדו.")) load(empty()); };
$("open").onclick = guard(async () => {
  const list = await json("/api/reports"), body = el("div"), notes = el("div");
  const files = el("input", { type: "file", accept: ".json,application/json", multiple: true, hidden: true });
  files.onchange = async () => {
    const messages = [];
    for (const f of files.files) {
      try {
        let content; try { content = JSON.parse(await f.text()); } catch { throw new Error("הקובץ אינו קובץ דוח תקין."); }
        const s = await json("/api/reports/import", content);
        list.push({ id: s.id, name: s.definition.name, database: s.definition.database }); messages.push([`${f.name}: נשמר בשם "${s.definition.name}".`, ""]);
      } catch (e) { messages.push([`${f.name}: ${e.message}`, " error"]); }
    }
    files.value = ""; notes.replaceChildren(...messages.map(([t, c]) => el("p", { className: "notice" + c, textContent: t }))); draw();
  };
  const draw = () => body.replaceChildren(...(list.length ? list.map(r => el("div", { className: "item" }, el("span", { className: "grow" }, r.name, " ", r.database && databases.length > 1 ? el("span", { className: "badge", textContent: r.database }) : null),
    button("פתיחה", guard(async () => { const s = await json(`/api/reports/${r.id}`); $("dialog").close(); load(fromServer(s.id, s.definition)); })),
    el("a", { className: "button", href: `/api/reports/${r.id}/file`, download: "", textContent: "הורדה" }),
    button("מחיקה", guard(async () => { if (!confirm(`למחוק את הדוח ${r.name}?`)) return; await call(`/api/reports/${r.id}`, undefined, { method: "DELETE" }); if (report.id === r.id) report.id = null; list.splice(list.indexOf(r), 1); draw(); })))) : [hint("עדיין אין דוחות שמורים.")]));
  draw(); dialog("דוחות שמורים", null, [el("div", { className: "row" }, button("העלאת קובצי JSON…", () => files.click()), files), notes, body], null, "סגירה");
});
$("api").onclick = () => {
  if (!report.id) return dialog("הפעלה דרך API", null, [hint("קודם שומרים את הדוח. אחרי השמירה תופיע כאן הכתובת להפעלתו.")], null, "סגירה");
  const url = `${location.origin}/api/v1/reports/${report.id}/run?format=json`, other = databases.length > 1 ? "&database=" + encodeURIComponent(database) : "", params = Object.fromEntries(report.parameters.map(p => [p.name, p.default || ""]));
  dialog("הפעלה דרך API", null, [hint("format יכול להיות json, xlsx או csv. המפתח מוגדר בשרת, תחת Api:Keys. הדוגמה היא של הגרסה השמורה."),
    el("pre", { dir: "ltr", textContent: `curl -X POST "${url}${other}" \\\n  -H "X-Api-Key: YOUR_KEY" \\\n  -H "Content-Type: application/json" \\\n  -d '${JSON.stringify({ parameters: params })}'` })], null, "סגירה");
};

// ---- הפעלה ----
$("run").onclick = $("rerun").onclick = startRun;
$("export").onclick = exportDialog;
$("name").oninput = () => report.name = $("name").value;
$("search").oninput = drawTree;
$("srcTables").onclick = () => { source = "tables"; drawTree(); };
$("srcProcs").onclick = () => { source = "procedures"; drawTree(); };
const loadSchema = guard(async refresh => { $("tree").replaceChildren(hint("קורא את מבנה המסד…")); try { const wanted = database, s = await json(`/api/schema?database=${encodeURIComponent(wanted)}&refresh=${!!refresh}`); if (wanted !== database) return; schema = s; }
  catch (e) { schema = { ...schema, tables: [], foreignKeys: [], procedures: [] }; throw e; } finally { drawTree(); } changed({ replan: true }); });
$("refresh").onclick = () => loadSchema(true);
// החלפת מסד משאירה את הדוח כמו שהוא, כדי שאפשר יהיה להריץ אותו על מסדים שונים
function useDatabase(name) {
  database = report.database = name;
  $("database").replaceChildren(...databases.map(d => el("option", { value: d, textContent: d === "Default" ? "ברירת מחדל" : d })), ...(databases.includes(name) || !name ? [] : [el("option", { value: name, textContent: `${name} (לא מוגדר)` })]));
  $("database").value = name; opened.clear(); clearResult(); drawTabs(); drawPanel(); loadSchema(false);
}
$("database").onchange = () => useDatabase($("database").value);
report = empty(); drawTabs(); drawPanel();
guard(async () => { databases = await json("/api/databases"); useDatabase(databases[0] || ""); })();
