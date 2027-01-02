"use strict";
/** סרגל הלשוניות, כשהדוח פתוח בתוך לשונית. הדף עובד גם לבד. */
const shell = (() => { try { return parent !== window ? parent.reportTabs : null; } catch { return null; } })();
const $ = id => document.getElementById(id);
const el = (tag, props = {}, ...kids) => { const e = document.createElement(tag); for (const [k, v] of Object.entries(props)) k in e ? e[k] = v : e.setAttribute(k, v); e.append(...kids.filter(k => k !== null && k !== undefined)); return e; };
const uid = (n => () => "f" + ++n)(0);
const select = (options, value, onchange, label) => { const s = el("select", { ariaLabel: label || "" }, ...options.map(([v, t]) => el("option", { value: v, textContent: t }))); s.value = value ?? ""; s.onchange = () => onchange(s.value); return s; };
const button = (textContent, onclick, props = {}) => el("button", { type: "button", textContent, onclick, ...props });

const KINDS = { text: "טקסט", integer: "מספר שלם", decimal: "מספר עשרוני", date: "תאריך מלא", month: "חודש ושנה", boolean: "כן/לא", other: "אחר" };
const AGGREGATES = [["none", "ללא"], ["count", "ספירה"], ["sum", "סכום"], ["average", "ממוצע"], ["min", "מינימום"], ["max", "מקסימום"]];
const SUMMARIES = [["value", "ערך השדה"], ["sum", "סכום"], ["average", "ממוצע"], ["count", "ספירה"], ["min", "מינימום"], ["max", "מקסימום"]];
const OPERATORS = { equal: "שווה ל", notEqual: "שונה מ", contains: "מכיל", startsWith: "מתחיל ב", greater: "גדול מ", greaterOrEqual: "גדול או שווה ל", less: "קטן מ", lessOrEqual: "קטן או שווה ל", isEmpty: "ריק", isNotEmpty: "לא ריק" };
const numeric = kind => kind === "integer" || kind === "decimal";
const name = (list, key) => list.find(x => x[0] === key)?.[1] || "";

/** שאילתות ה-CTE של הדוח מופיעות ברשימת הטבלאות כמו טבלה. הן שייכות לדוח ולא למסד, ולכן מתווספות למבנה בכל מעבר בין דוחות. */
const SQL_KINDS = { tinyint: "integer", smallint: "integer", int: "integer", bigint: "integer", decimal: "decimal", numeric: "decimal", money: "decimal", smallmoney: "decimal", float: "decimal", real: "decimal", date: "date", datetime: "date", datetime2: "date", smalldatetime: "date", bit: "boolean", char: "text", varchar: "text", nchar: "text", nvarchar: "text", sysname: "text" };
function syncCtes(list = report.ctes) {
  const key = JSON.stringify(list.map(c => [c.name, c.columns])); if ((schema.cteKey || "[]") === key) return;
  const own = schema.tables.filter(t => !t.cte), known = new Map(); for (const t of own) for (const c of t.columns) if (c.description && !known.has(c.name.toLowerCase())) known.set(c.name.toLowerCase(), c.description);
  const added = list.filter(c => c.name && c.columns?.length).map(c => ({ id: `CTE.${c.name}`, schema: "CTE", name: c.name, isView: true, cte: true, columns: c.columns.map(x => ({ name: x.name, sqlType: x.sqlType, kind: SQL_KINDS[x.sqlType] || "other", isKey: false, description: known.get(x.name.toLowerCase()) || null, numberDate: "none" })) }));
  schema = { ...schema, cteKey: key, tables: [...added, ...own] };
}
const databaseTables = () => schema.tables.filter(t => !t.cte);
let schema = { tables: [], foreignKeys: [], procedures: [], dateFormats: [], functions: [], formulaFunctions: [] };
let desktop = false, databases = [], database = ""; // המסד הנבחר
let report, plan = null, planError = "", last = null, tab = "fields", source = "tables", values = {};
const PAGE_DEFAULT = { title: "", subtitle: "", footer: "", date: true, user: true, pageNumbers: true };
const NO_SCRIPTS = { parameters: "", rows: "", style: "" };
const empty = () => ({ id: null, name: "", fields: [], links: [], filters: [], filterGroups: [], sorts: [], parameters: [], groups: [], totals: [], gauges: [], procedure: null, sql: null, batch: null, ctes: [], letter: null, combine: null, page: { ...PAGE_DEFAULT }, scripts: { ...NO_SCRIPTS }, view: { ...NO_VIEW }, database });

// ---- תקשורת ----
async function call(url, body, options = {}) {
  let r;
  try { r = await fetch(url, { method: body === undefined ? "GET" : "POST", body: body === undefined ? undefined : JSON.stringify(body), ...options, headers: { ...(body === undefined ? {} : { "Content-Type": "application/json" }), ...options.headers } }); }
  catch (e) { if (e.name === "AbortError") throw e; throw new Error("אין תקשורת עם השרת. בדקו שהתוכנה פועלת."); }
  if (!r.ok) { if (r.status === 401 && url !== "/api/login") loadMe(); const e = new Error((await r.json().catch(() => ({}))).error || `השרת החזיר שגיאה ${r.status}.`); e.status = r.status; throw e; }
  return r;
}
const json = async (...a) => (await call(...a)).json();
const showError = m => { $("error").textContent = m || ""; $("error").hidden = !m; };
const guard = f => async (...a) => { try { showError(""); await f(...a); } catch (e) { if (e.name !== "AbortError") showError(e.message); } };

// ---- מידע על שדות ----
// חיפוש לפי מפתח ולא במעבר על הרשימה, כי במסד גדול יש אלפי טבלאות
let indexed = null, byId = new Map();
const table = id => { if (indexed !== schema) { indexed = schema; byId = new Map(schema.tables.map(t => [t.id, t])); } return byId.get(id); };
const column = f => table(f.table)?.columns.find(c => c.name === f.column);
const fn = n => schema.functions.find(x => x.name === n);
const kindAfter = (kind, functions) => functions.reduce((k, x) => fn(x.name)?.result || k, kind);
const kindOf = f => f.table ? kindAfter(column(f)?.kind || "other", f.functions) : f.formula || f.calc ? kindAfter(f.kind || "decimal", f.functions) : f.kind || "other";
const fromDatabase = f => !!f.table || !!f.formula || !!f.calc; // שדה מטבלה או מחושב, לעומת עמודה של פרוצדורה או שאילתה
// ---- תיאורים מהמילון: של השדה בטבלה, אחר כך של שם השדה בכל מקום, ואחר כך התיאור ששמור ב-SQL Server ----
let words = { tables: new Map(), fields: new Map(), topics: new Map() };
let savedLinks = [], savedCatalog = { onlyTopics: false, hiddenTables: [], hiddenFields: [] }, savedDates = {};
const setWords = d => { codesOf = null; savedLinks = d.links || []; if (d.catalog) savedCatalog = d.catalog; savedDates = d.dates || {}; savedFormulas = d.formulas || []; savedCalcs = d.calcs || []; words = Object.fromEntries(["tables", "fields", "topics"].map(k => [k, new Map(Object.entries(d[k] || {}).map(([n, v]) => [n.toLowerCase(), v]))])); };
const plainWords = () => ({ ...Object.fromEntries(["tables", "fields", "topics"].map(k => [k, Object.fromEntries(words[k])])), links: savedLinks.map(l => ({ ...l })), catalog: savedCatalog, dates: savedDates, formulas: savedFormulas, calcs: savedCalcs });
async function saveWords(d, relink = false) { setWords(await json("/api/dictionary", d, { method: "PUT" })); if (relink) schema = await json(`/api/schema?database=${encodeURIComponent(database)}`); changed({ replan: true }); }
const topicOf = t => words.topics.get(t.id.toLowerCase()) || "";
const describeTable = t => words.tables.get(t.id.toLowerCase()) || t.description || "";
const describe = (tableId, name) => (tableId && words.fields.get(`${tableId}.${name}`.toLowerCase())) || words.fields.get(name.toLowerCase()) || (tableId && column({ table: tableId, column: name })?.description) || "";
const short = id => id.replace(/^(dbo|CTE)\./, "");
const tableName = id => { const t = table(id), d = t && describeTable(t); return d ? `${d} (${short(id)})` : short(id); };
const fieldName = (t, c) => { const d = describe(t, c); return d ? `${d} (${c})` : c; };
const activeFields = () => report.fields.filter(f => !f.disabled);
const title = f => f.header?.trim() || describe(f.table, f.column) || f.column;
const shown = f => f.aggregate === "count" ? "integer" : f.aggregate === "average" ? "decimal" : kindOf(f);
const fieldOptions = (list = report.fields) => list.map(f => [f.uid, title(f) + (f.table ? ` (${short(f.table)}.${f.column})` : "") + (f.disabled ? ", לא פעיל" : "")]);

// ---- הגדרת הדוח בפורמט של השרת: הפניות לפי מיקום השדה ----
/** השאילתות בפורמט של השרת. מה שרק נוסף ועוד ריק לא נשלח. */
const sentCtes = () => report.procedure || report.sql !== null || report.combine ? [] : report.ctes.filter(c => c.sql.trim()).map(c => ({ name: c.name, sql: c.sql, columns: c.columns }));
function toServer() {
  syncCtes();
  const at = u => report.fields.findIndex(f => f.uid === u);
  const items = list => list.filter(i => at(i.uid) >= 0).map(i => ({ field: at(i.uid), function: i.fn, label: i.label || null }));
  const proc = report.procedure;
  return {
    name: report.name || null, database: report.database || null,
    fields: report.fields.map(f => ({ table: f.table, column: f.column, header: f.header || describe(f.table, f.column) || null, aggregate: f.aggregate, format: f.format, functions: f.functions, formula: f.formula || null, script: f.script || null, calc: f.calc || null, disabled: !!f.disabled, via: f.via || null })),
    links: proc || report.sql !== null ? [] : report.links.filter(l => l.type === "cross" || !l.columns || (l.columns.length && l.columns.every(p => p.left && p.right))),
    filters: proc || report.sql !== null ? [] : report.filters.map(f => ({ table: f.table, column: f.column, operator: f.operator, value: f.parameter ? null : f.value, parameter: f.parameter || null, yearColumn: f.yearColumn || null, valueKind: !f.parameter && column(f)?.kind !== "date" && numberDate(f) !== "none" && !["isEmpty", "isNotEmpty"].includes(f.operator) ? inputKind(f) : null, group: f.group || 0, disabled: !!f.disabled })),
    filterGroups: proc || report.sql !== null || !report.filterGroups.length ? null : report.filterGroups,
    sorts: report.sorts.filter(s => at(s.uid) >= 0).map(s => ({ field: at(s.uid), descending: s.descending })),
    parameters: report.parameters, procedure: proc, sql: report.sql, batch: report.sql !== null ? report.batch : null, ctes: sentCtes().length ? sentCtes() : null,
    groups: report.groups.filter(g => at(g.uid) >= 0).map(g => ({ field: at(g.uid), descending: g.descending, pageBreak: g.pageBreak, header: items(g.header), footer: items(g.footer) })),
    totals: items(report.totals),
    gauges: report.gauges.filter(g => at(g.uid) >= 0).map(g => ({ field: at(g.uid), function: g.fn, title: g.title || null, by: at(g.by) >= 0 ? at(g.by) : null, min: Number(g.min) || 0, max: g.scale === "fixed" && g.max !== "" ? Number(g.max) : null, maxField: g.scale === "field" && at(g.maxUid) >= 0 ? at(g.maxUid) : null, kind: g.kind, seriesBy: !single(g.kind) && !needsSecond(g.kind) && at(g.seriesBy) >= 0 ? at(g.seriesBy) : null, second: !single(g.kind) && !g.seriesBy && at(g.second) >= 0 ? at(g.second) : null, byValue: g.byValue,
      low: g.zones ? Number(g.low) : null, high: g.zones ? Number(g.high) : null, lowIsGood: g.lowIsGood })),
    combine: report.combine, view: viewToServer(at), page: Object.keys(PAGE_DEFAULT).every(k => report.page[k] === PAGE_DEFAULT[k]) ? null : report.page,
    scripts: Object.values(report.scripts).some(x => x.trim()) ? Object.fromEntries(Object.entries(report.scripts).map(([k, v]) => [k, v.trim() ? v : null])) : null,
    letter: report.letter ? { ...report.letter, uid: undefined, by: report.letter.by === "field" ? (at(report.letter.uid) >= 0 ? at(report.letter.uid) : null) : report.letter.by === "row" ? -1 : null } : null,
  };
}
function fromServer(id, d) {
  const ctes = (d.ctes || []).map(c => ({ name: c.name, sql: c.sql, columns: c.columns || [] })); syncCtes(ctes);
  const fields = (d.fields || []).map(f => ({ uid: uid(), table: f.table || "", column: f.column, header: f.header || "", aggregate: f.aggregate || "none", format: f.format || {}, functions: f.functions || [], formula: f.formula || null, script: f.script || null, calc: f.calc || null, disabled: !!f.disabled, via: f.via || null }));
  // כותרת שהגיעה מהמילון לא נחשבת כותרת שנכתבה ביד, וכך היא מתעדכנת יחד איתו
  for (const f of fields) if (f.header && f.header === describe(f.table, f.column)) f.header = "";
  const items = list => (list || []).map(i => ({ uid: fields[i.field]?.uid, fn: i.function, label: i.label || "" }));
  return { ...empty(), id, name: d.name || "", database: d.database || databases[0] || "", fields, links: d.links || [], filters: (d.filters || []).map(f => ({ ...f, value: f.value || "", group: f.group || 0 })), filterGroups: (d.filterGroups || []).map(g => ({ id: g.id, parent: g.parent || 0, mode: g.mode || "all" })), parameters: d.parameters || [], procedure: d.procedure || null, sql: d.sql ?? null, batch: d.batch || null, ctes, combine: d.combine || null, scripts: Object.fromEntries(Object.keys(NO_SCRIPTS).map(k => [k, d.scripts?.[k] || ""])), page: { ...PAGE_DEFAULT, ...Object.fromEntries(Object.entries(d.page || {}).filter(([, v]) => v !== null)) },
    view: viewFromServer(d.view, fields), sorts: (d.sorts || []).map(s => ({ uid: fields[s.field]?.uid, descending: s.descending })),
    groups: (d.groups || []).map(g => ({ uid: fields[g.field]?.uid, descending: g.descending, pageBreak: g.pageBreak, header: items(g.header), footer: items(g.footer) })), totals: items(d.totals),
    gauges: (d.gauges || []).map(g => ({ uid: fields[g.field]?.uid, kind: g.kind || "gauge", seriesBy: fields[g.seriesBy]?.uid || "", second: fields[g.second]?.uid || "", byValue: !!g.byValue, fn: g.function || "sum", title: g.title || "", by: fields[g.by]?.uid || "", min: g.min || 0, scale: g.maxField != null ? "field" : g.max != null ? "fixed" : "auto", max: g.max ?? "", maxUid: fields[g.maxField]?.uid || "", zones: g.low != null && g.high != null, low: g.low ?? 50, high: g.high ?? 80, lowIsGood: !!g.lowIsGood })),
    letter: d.letter ? { ...d.letter, by: d.letter.by === null || d.letter.by === undefined ? "all" : d.letter.by < 0 ? "row" : "field", uid: fields[d.letter.by]?.uid } : null };
}

// ---- עדכון אחרי שינוי ----
let planTimer, refreshTimer, planSeq = 0;
function changed({ replan = false } = {}) {
  syncCtes();
  drawTree(); drawTabs(); drawPanel();
  if (replan) { clearTimeout(planTimer); planTimer = setTimeout(updatePlan, 150); }
  if (last) { clearTimeout(refreshTimer); refreshTimer = setTimeout(refreshLayout, 350); }
}
async function updatePlan() {
  const seq = ++planSeq;
  // בדוח שנטען מקובץ עוד לא ידוע הסוג של הנוסחאות
  for (const f of report.fields.filter(f => f.formula && !f.kind)) try { Object.assign(f, await checkFormula(f.formula)); } catch { f.kind = "text"; }
  for (const f of report.fields.filter(f => f.calc && !f.kind)) try { f.kind = (await checkCalc(f.calc)).kind; } catch { f.kind = "decimal"; }
  if (seq !== planSeq) return;
  if (report.procedure || report.sql !== null || report.combine || !activeFields().length) { plan = null; planError = ""; }
  else try { const p = await json("/api/plan", toServer()); if (seq !== planSeq) return; plan = p; planError = ""; }
  catch (e) { if (seq !== planSeq) return; planError = e.message; }
  drawTabs(); if (tab === "links") drawPanel();
}
// שינוי עיצוב מוצג מיד מהתוצאה השמורה. שינוי שדורש נתונים אחרים רק מסומן, כדי לא להריץ בלי שהתבקש.
async function refreshLayout() {
  if (!last || running) return;
  const run = last, asked = activeFields(); drawHeading();
  if (isSeparate()) { if (JSON.stringify(report.combine) !== run.sent) $("stale").hidden = false; return; }
  try { const r = await json("/api/run", { report: toServer(), values: run.values, runId: run.runId, cachedOnly: true, rows: run.rows, batchId }); if (last === run && !running) { scriptKinds(r, asked); drawResult(r, run.values); } }
  catch (e) { if (last !== run) return; if (e.status === 409) $("stale").hidden = false; else showError(e.message); }
}

// ---- רשימת הטבלאות והפרוצדורות ----
const opened = new Set();
function drawTree() {
  syncCtes();
  for (const [id, key] of [["srcTables", "tables"], ["srcProcs", "procedures"]]) $(id).setAttribute("aria-selected", source === key);
  if (report.combine) return $("tree").replaceChildren(hint("הטבלאות מוצגות כאן כשעורכים אחת מהשאילתות שבשילוב."));
  const q = $("search").value.trim().toLowerCase();
  if (source === "procedures") {
    const found = schema.procedures.filter(p => p.id.toLowerCase().includes(q)), list = found.filter(p => !p.blocked), blocked = found.filter(p => p.blocked);
    $("tree").replaceChildren(el("div", { className: "procs" }, ...list.map(p => button(p.id, () => pickProcedure(p), { ariaPressed: String(report.procedure?.id === p.id) }))),
      ...(list.length ? [] : [el("p", { className: "hint", textContent: "לא נמצאו פרוצדורות שמותר להריץ." })]),
      blocked.length ? lazyDetails("keys", [`חסומות (${blocked.length})`], q !== "" && !list.length, () => [hint("אפשר להריץ רק פרוצדורות שקוראות נתונים."), ...blocked.map(p => el("p", { className: "type" }, el("strong", { textContent: p.id, dir: "ltr" }), `: ${p.blocked}.`))], () => {}) : "");
    return;
  }
  const used = new Set(report.fields.map(f => f.table)), near = new Set();
  for (const k of schema.foreignKeys) { if (used.has(k.child)) near.add(k.parent); if (used.has(k.parent)) near.add(k.child); }
  const show = $("show").value, linked = new Set(show === "none" ? schema.foreignKeys.flatMap(k => k.child === k.parent ? [] : [k.child, k.parent]) : []), rows = [];
  for (const t of schema.tables) {
    if (show === "linked" && used.size && !used.has(t.id) && !near.has(t.id)) continue;
    if (show === "none" && linked.has(t.id)) continue;
    const about = describeTable(t), hit = `${t.id} ${about} ${topicOf(t)}`.toLowerCase().includes(q), cols = t.columns.filter(c => hit || `${c.name} ${describe(t.id, c.name)} ${q && codeName(t, c) ? codeTitle(codeName(t, c)) : ""}`.toLowerCase().includes(q));
    if (cols.length) rows.push({ topic: topicOf(t), draw: () => tableItem(t, about, cols, opened.has(t.id) || (q !== "" && (!hit || rows.length <= 3)), used.has(t.id) ? "בדוח" : near.has(t.id) ? "מקושרת" : t.cte ? "CTE" : t.schema === "קובץ" ? "קובץ" : t.isView ? "תצוגה" : ""), used: used.has(t.id) });
  }
  // בלי נושאים הרשימה שטוחה. עם נושאים, טבלאות שלא שויכו מופיעות בסוף.
  const topics = [...new Set(rows.map(r => r.topic))].sort((a, b) => !a - !b || a.localeCompare(b, "he"));
  const saved = formulaSection(q);
  if (!rows.length) return $("tree").replaceChildren(saved || hint("לא נמצאו טבלאות."));
  if (topics.length === 1 && !topics[0]) return $("tree").replaceChildren(saved, ...limited(rows));
  $("tree").replaceChildren(saved, ...topics.map(name => {
    const own = rows.filter(r => r.topic === name), open = topicOpen.get(name) ?? (rows.length <= MANY || own.some(r => r.used));
    return lazyDetails("topic", [name || "ללא נושא", el("span", { className: "type", textContent: ` (${own.length})` })], open || (q !== "" && rows.length <= MANY), () => limited(own), v => { if (!q) topicOpen.set(name, v); });
  }));
}
// במסד עם אלפי טבלאות בונים רק את מה שפתוח, ומציגים את הרשימה במנות
const MANY = 60, PAGE = 200, topicOpen = new Map();
function lazyDetails(className, heading, open, content, onToggle, tip = "") {
  const d = el("details", { className }, el("summary", { title: tip }, ...heading)); let filled = false;
  const fill = () => { if (!filled) { filled = true; d.append(...content()); } };
  if (open) { fill(); d.open = true; }
  let first = open; // הפתיחה הראשונית מפעילה גם היא את האירוע
  d.addEventListener("toggle", () => { if (first) { first = false; return; } if (d.open) fill(); onToggle(d.open); });
  return d;
}
function limited(rows, from = 0) {
  const out = rows.slice(from, from + PAGE).map(r => r.draw());
  if (rows.length > from + PAGE) { const more = button(`הצגת עוד (${rows.length - from - PAGE})`, () => more.replaceWith(...limited(rows, from + PAGE)), { className: "small" }); out.push(more); }
  return out;
}
function tableItem(t, about, cols, open, tag) {
  return lazyDetails("table", [(about || short(t.id)) + " ", el("span", { className: "tag", textContent: tag })], open,
    () => columnList(t, cols), v => v ? opened.add(t.id) : opened.delete(t.id), short(t.id));
}
// שדות מזהים ומפתחות נדרשים בעיקר לקישור, ולכן הם מקופלים בסוף. קוד שיש לו תיאור מוצג עם התיאור שלו. בחיפוש, או כשאין שדות אחרים, הכול מוצג.
const SYMBOLS = { text: "א", integer: "#", decimal: "#", date: "◷", boolean: "✓", other: "•" }, keysOpen = new Set();
function columnList(t, cols) {
  const keys = new Set(schema.foreignKeys.flatMap(k => k.child === t.id ? k.columns.map(p => p.left) : [])), technical = cols.filter(c => (c.isKey || keys.has(c.name)) && !codeName(t, c)), plain = cols.filter(c => !technical.includes(c));
  const list = own => el("div", { className: "columns" }, ...own.flatMap(c => { const n = codeName(t, c); return n ? [columnItem(t, c), columnItem(n.table, n.column, t.id)] : [columnItem(t, c)]; }));
  if ($("search").value.trim() || !plain.length || technical.length < 2) return [list(cols)];
  return [list(plain), lazyDetails("keys", [`מזהים ומפתחות (${technical.length})`], keysOpen.has(t.id) || technical.some(c => report.fields.some(f => f.table === t.id && f.column === c.name)), () => [list(technical)], v => v ? keysOpen.add(t.id) : keysOpen.delete(t.id))];
}
/**
 * התיאור של קוד: שדה השם בטבלה שהקוד מצביע עליה. כשאותה טבלה מקושרת דרך שני קודים, כמו "נוצר על ידי" ו"אושר על ידי", אי אפשר לדעת לאיזה מהם השם שייך, ולכן אין תיאור.
 * החישוב נשמר לכל מבנה, כי הרשימה נבנית מחדש אחרי כל שינוי.
 */
let codesOf = null, codes = new Map();
function codeName(t, c) {
  if (codesOf !== schema) {
    codesOf = schema; codes = new Map();
    const byId = new Map(schema.tables.map(x => [x.id, x])), pairs = new Map(), links = new Map(), keys = schema.foreignKeys.filter(k => k.child !== k.parent), pairOf = k => JSON.stringify([k.child, k.parent]);
    for (const k of keys) {
      pairs.set(pairOf(k), (pairs.get(pairOf(k)) || new Set()).add(JSON.stringify(k.columns.map(p => p.left))));
      if (!links.has(k.child)) links.set(k.child, new Set()); for (const p of k.columns) links.get(k.child).add(p.left);
    }
    for (const k of keys) {
      const code = JSON.stringify([k.child, k.columns[0]?.left]), parent = byId.get(k.parent);
      if (k.columns.length !== 1 || !parent || codes.has(code) || pairs.get(pairOf(k)).size > 1) continue;
      const texts = parent.columns.filter(x => x.kind === "text" && !x.isKey && x.name !== k.columns[0].right && !links.get(parent.id)?.has(x.name) && (x.numberDate || "none") === "none");
      // טבלה קטנה היא טבלת שמות גם כשהשדה לא נקרא "שם". בטבלה גדולה שדה טקסט כלשהו הוא לא בהכרח התיאור.
      const name = texts.find(x => /name|title|desc|shem|teur|שם|תיאור|תאור/i.test(`${x.name} ${describe(parent.id, x.name)}`)) || (parent.columns.length <= 3 ? texts[0] : null); if (name) codes.set(code, { table: parent, column: name });
    }
  }
  return codes.get(JSON.stringify([t.id, c.name]));
}
const codeTitle = n => describe(n.table.id, n.column.name) || `${n.column.name} (${describeTable(n.table) || short(n.table.id)})`;
/** via: הטבלה שהשדה מוצג בה כתיאור של קוד */
function columnItem(t, c, via = null) {
  const d = via ? codeTitle({ table: t, column: c }) : describe(t.id, c.name), text = [el("span", { className: "kind", textContent: SYMBOLS[c.kind], ariaHidden: "true" }), d || c.name];
  let item;
  if (report.sql !== null) item = el("button", { type: "button", className: "add", title: "לחיצה או גרירה מצרפות את השדה לשאילתה", onclick: () => addToQuery(t, c) }, "+ ", ...text);
  else {
    const box = el("input", { type: "checkbox", checked: report.fields.some(f => f.table === t.id && f.column === c.name) });
    box.onchange = () => { if (box.checked) return addField(t.id, c.name, undefined, via); report.fields.filter(f => f.table === t.id && f.column === c.name).forEach(dropField); changed({ replan: true }); };
    item = el("label", {}, box, el("span", {}, ...text));
  }
  item.title = `${c.name}: ${KINDS[c.kind]}${c.isKey ? ", מפתח" : ""}${via ? `, מהטבלה ${short(t.id)}` : ""}`; item.draggable = true; if (via) item.classList.add("codeName");
  item.ondragstart = e => { incoming = { table: t, column: c, via }; e.dataTransfer.effectAllowed = "copy"; e.dataTransfer.setData("text/plain", `${quote(t.schema)}.${quote(t.name)}.${quote(c.name)}`); document.body.classList.add("dragging"); };
  item.ondragend = () => { incoming = null; document.body.classList.remove("dragging"); clearDrop(); };
  return item;
}

// ---- גרירה מהרשימה אל מסך העיצוב: לשדות, לסינון, לקבוצות או לשאילתה, לפי המסך הפתוח ----
let incoming = null;
const clearDrop = () => document.querySelectorAll(".over").forEach(e => e.classList.remove("over"));
$("design").addEventListener("dragover", e => {
  if (!incoming) return;
  e.preventDefault(); e.dataTransfer.dropEffect = "copy"; clearDrop();
  (tab === "fields" && e.target.closest("#panel .item") || $("panel")).classList.add("over");
});
$("design").addEventListener("dragleave", e => { if (incoming && !$("design").contains(e.relatedTarget)) clearDrop(); });
$("design").addEventListener("drop", e => {
  if (!incoming) return;
  e.preventDefault();
  const { table: t, column: c, via } = incoming, row = tab === "fields" && e.target.closest("#panel .item"); incoming = null; document.body.classList.remove("dragging"); clearDrop();
  if (report.sql !== null) return addToQuery(t, c);
  if (tab === "filters" && !report.procedure) { report.filters.push({ table: t.id, column: c.name, operator: "equal", value: "", parameter: null }); return changed({ replan: true }); }
  const at = row ? [...$("panel").querySelectorAll(".item")].indexOf(row) : undefined;
  if (tab === "groups" && !report.procedure) {
    if (!report.fields.some(f => f.table === t.id && f.column === c.name)) addField(t.id, c.name, undefined, via);
    groupBy(report.fields.find(f => f.table === t.id && f.column === c.name).uid);
    return changed({ replan: true });
  }
  addField(t.id, c.name, at, via);
  if (tab !== "fields") { tab = "fields"; drawTabs(); drawPanel(); }
});
/** מוסיף קבוצה לפי השדה, או מזיז קבוצה קיימת למקום אחר בלי לאבד את הסיכומים שלה */
function groupBy(id, at = report.groups.length) {
  const from = report.groups.findIndex(g => g.uid === id), [g] = from < 0 ? [{ uid: id, descending: false, pageBreak: false, header: [], footer: [] }] : report.groups.splice(from, 1);
  report.groups.splice(from >= 0 && from < at ? at - 1 : at, 0, g);
}
let draggedGroup = null;
/** האזור שגוררים אליו שדות כדי לקבץ לפיהם. הסדר מימין לשמאל: הקבוצה החיצונית ראשונה. */
function groupZone() {
  const accepts = () => dragged || draggedGroup || incoming && !report.procedure && !report.combine && report.sql === null;
  const zone = el("div", { className: "groupZone", role: "group", ariaLabel: "קבוצות" }, el("strong", { textContent: "קבוצות" }), ...report.groups.map((g, i) => {
    const f = report.fields.find(x => x.uid === g.uid), chip = el("span", { className: "chip", draggable: true, title: "גרירה משנה את סדר הקבוצות" }, el("span", { className: "grip", textContent: "⠿", ariaHidden: "true" }), title(f), button("✕", () => { report.groups.splice(i, 1); regroup(); }, { className: "quiet", ariaLabel: `ביטול הקיבוץ לפי ${title(f)}` }));
    chip.ondragstart = e => { draggedGroup = g.uid; e.dataTransfer.effectAllowed = "move"; e.dataTransfer.setData("text/plain", title(f)); }; chip.ondragend = () => { draggedGroup = null; clearDrop(); };
    return chip;
  }), el("span", { className: "hint", textContent: report.groups.length ? "אפשר לגרור לכאן עוד שדות" : "גוררים לכאן שדה כדי לקבץ לפיו" }));
  zone.ondragover = e => { if (!accepts()) return; e.preventDefault(); e.stopPropagation(); e.dataTransfer.dropEffect = incoming ? "copy" : "move"; clearDrop(); (e.target.closest(".chip") || zone).classList.add("over"); };
  zone.ondragleave = e => { if (!zone.contains(e.relatedTarget)) clearDrop(); };
  zone.ondrop = e => {
    if (!accepts()) return;
    e.preventDefault(); e.stopPropagation(); const chip = e.target.closest(".chip"), at = chip ? [...zone.querySelectorAll(".chip")].indexOf(chip) : undefined, from = incoming; let id = draggedGroup || dragged?.uid;
    incoming = dragged = draggedGroup = null; document.body.classList.remove("dragging"); clearDrop();
    if (from) { const find = () => report.fields.find(f => f.table === from.table.id && f.column === from.column.name); if (!find()) addField(from.table.id, from.column.name, undefined, from.via); id = find().uid; }
    groupBy(id, at); regroup(!!from);
  };
  return zone;
}
/** שינוי שנעשה מתוך התוצאה מוצג בה מיד, גם כשהסדר החדש דורש פנייה למסד */
function regroup(replan = false) { changed({ replan }); if (tab === "result" && last && !last.parts) guard(relayout)(); }
async function relayout() {
  clearTimeout(refreshTimer); if (running) return void ($("stale").hidden = false);
  const run = last, asked = activeFields();
  try {
    const r = await work("מסדר את הדוח,", (signal, headers) => json("/api/run", { report: toServer(), values: run.values, runId: run.runId, cachedOnly: procedures().length > 0, rows: run.rows }, { signal, headers }), expected(run.counted, run.rows || schema.previewRows));
    if (last === run) { scriptKinds(r, asked); drawResult(r, run.values); }
  } catch (e) { if (last === run) $("stale").hidden = false; throw e; }
}
const drawResultGroups = () => $("resultGroups").replaceChildren(...(tab === "result" && last && !last.parts && report.fields.length ? [groupZone()] : []));
/** כותרת של עמודה בתוצאה: אפשר לגרור אותה לאזור הקבוצות, או למקום של עמודה אחרת. קבוצה שנגררת לטבלה מתבטלת. */
function dragHeader(th, f) {
  th.draggable = true; th.title = "אפשר לגרור לאזור הקבוצות, או לעמודה אחרת כדי לשנות את הסדר";
  th.ondragstart = e => { dragged = f; e.dataTransfer.effectAllowed = "move"; e.dataTransfer.setData("text/plain", title(f)); }; th.ondragend = () => { dragged = null; clearDrop(); };
  th.ondragover = e => { if (!draggedGroup && (!dragged || dragged === f)) return; e.preventDefault(); clearDrop(); th.classList.add("over"); }; th.ondragleave = () => th.classList.remove("over");
  th.ondrop = e => {
    if (!draggedGroup && (!dragged || dragged === f)) return;
    e.preventDefault(); const group = draggedGroup, moved = dragged; draggedGroup = dragged = null; clearDrop();
    if (group) report.groups = report.groups.filter(g => g.uid !== group);
    else { const to = report.fields.indexOf(f); report.fields.splice(report.fields.indexOf(moved), 1); report.fields.splice(to, 0, moved); }
    regroup();
  };
  return th;
}
function addField(tableId, columnName, at = report.fields.length, via = null) {
  if (report.procedure) { if (!confirm("בחירת שדות מהטבלאות תחליף את הדוח שמבוסס על הפרוצדורה. להמשיך?")) return drawTree(); report = { ...empty(), id: null, name: report.name }; clearResult(); }
  report.fields.splice(Math.min(at, report.fields.length), 0, { uid: uid(), table: tableId, column: columnName, header: "", aggregate: "none", format: {}, functions: [], via });
  changed({ replan: true });
}
function removeField(f) { if (f) { dropField(f); changed({ replan: true }); } }
function dropField(f) {
  report.fields = report.fields.filter(x => x !== f);
  const keep = list => list.filter(i => i.uid !== f.uid);
  report.sorts = keep(report.sorts); report.totals = keep(report.totals); report.gauges = keep(report.gauges).filter(g => g.by !== f.uid && !(g.scale === "field" && g.maxUid === f.uid));
  report.groups = keep(report.groups).map(g => ({ ...g, header: keep(g.header), footer: keep(g.footer) }));
}
function pickProcedure(p) {
  if (report.procedure?.id === p.id) return;
  if ((report.fields.length || report.procedure || report.sql !== null) && !confirm("בחירת פרוצדורה תחליף את השדות של הדוח הנוכחי. להמשיך?")) return;
  report = { ...empty(), name: report.name, procedure: { id: p.id, arguments: p.parameters.map(a => ({ name: a.name, mode: a.isOutput || !a.kind ? "omit" : "value", value: "", parameter: null })) } };
  clearResult(); tab = "procedure"; changed({ replan: true });
}

// ---- לשוניות ----
const activeCount = list => { const n = list.filter(x => !x.disabled).length; return n === list.length ? n : `${n}/${list.length}`; };
const activeBox = (x, about, replan) => { const b = el("input", { type: "checkbox", checked: !x.disabled, ariaLabel: about, title: x.disabled ? "לא פעיל. סימון יחזיר אותו לדוח" : "פעיל. הסרת הסימון תוציא אותו מהדוח בלי למחוק אותו" }); b.onchange = () => { x.disabled = !b.checked; changed({ replan }); }; return b; };
/** השדות, התוצאה והגרפים הם שלושה מסכים נפרדים, עם לשוניות למעבר ביניהם. ההגדרות האחרות נפתחות מהשדות, וכפתור החזרה של הדפדפן או הטלפון חוזר מכולם לשדות. */
const HOME_TABS = ["combine", "fields", "procedure"], onHome = () => HOME_TABS.includes(tab), VIEWS = { result: "תוצאה", charts: "גרפים" };
let homeTab = "fields", leaving = false, fromCharts = false;
// בתוך לשונית ההיסטוריה של הדפדפן משותפת לכולן, ולכן סרגל הלשוניות מנהל אותה, וכאן נשמר רק המסך הפתוח
const nav = !shell ? history : {
  state: null, pushState(s) { this.state = s; shell.changed(); }, replaceState(s) { this.state = s; },
  back() { this.state = null; shell.changed(); queueMicrotask(() => dispatchEvent(new PopStateEvent("popstate", { state: null }))); },
};
if (nav.state?.screen) nav.replaceState(null, ""); // אחרי טעינה מחדש של הדף
function drawTabs() {
  const tabs = report.combine ? [["combine", `שאילתות (${report.combine.parts.length})`]] : [], screens = [];
  if (!isSeparate()) tabs.push(["fields", `שדות (${activeCount(report.fields)})`]);
  if (report.procedure) tabs.push(["procedure", "ערכים לפרוצדורה"]);
  else if (report.sql === null && !report.combine) screens.push(["links", "קישורים", plan?.steps.length, plan?.unlinked.length || planError], ["filters", "סינון", activeCount(report.filters)], ...(me.allowSql || report.ctes.length ? [["ctes", "CTE", report.ctes.length]] : []));
  if (!report.procedure && !report.combine) screens.push(["query", "שאילתה", report.sql === null ? 0 : report.batch ? "סקריפט" : "ערוכה"]);
  screens.push(["parameters", "פרמטרים", report.parameters.length]);
  if (!isSeparate()) screens.push(["groups", "קבוצות וסיכומים", report.groups.length + report.totals.length], ["gauges", "הגדרת גרפים", report.gauges.length]);
  if (me.allowScripts || Object.values(report.scripts).some(x => x)) screens.push(["scripts", "סקריפטים", Object.values(report.scripts).filter(x => x.trim()).length]);
  if (!outer) screens.push(["page", "כותרות"]);
  const view = VIEWS[tab]; if (!view && ![...tabs, ...screens].some(t => t[0] === tab)) tab = tabs.some(t => t[0] === homeTab) ? homeTab : tabs[0][0];
  shell?.changed(); const home = onHome(), at = nav.state?.screen; if (home) homeTab = tab;
  if (!home && at !== tab) at ? nav.replaceState({ screen: tab }, "") : nav.pushState({ screen: tab }, "");
  else if (home && at && !leaving) { leaving = true; nav.back(); }
  $("combineBar").hidden = !report.combine || !!outer; $("combineLeave").textContent = beforeCombine ? "ביטול השילוב וחזרה לדוח" : "יציאה מהשילוב";
  $("tabs").hidden = !home && !view; $("screens").hidden = !home; $("design").hidden = !!view; $("screenHead").hidden = home; $("result").hidden = !view;
  document.body.classList.toggle("charts", tab === "charts"); $("resultTitle").textContent = view || ""; $("editCharts").hidden = isSeparate(); $("screenBack").textContent = fromCharts && tab === "gauges" ? "חזרה לגרפים" : "חזרה לדוח"; if (tab === "charts") drawCharts(); drawResultGroups();
  // רשימת הטבלאות נשארת רק במסכים שאפשר לגרור אליהם ממנה שדות
  document.body.classList.toggle("noSource", !home && !(tab === "filters" || tab === "query" || tab === "groups" && !report.procedure && !report.combine));
  $("screenTitle").textContent = screens.find(t => t[0] === tab)?.[1] || "";
  $("tabs").replaceChildren(...[...tabs, ...Object.entries(VIEWS)].map(([k, t]) => { const b = button(t, () => { tab = k; drawTabs(); drawPanel(); scrollTo(0, 0); $("tabs").querySelector("[aria-selected=true]")?.focus({ preventScroll: true }); }, { role: "tab", ariaSelected: String(tab === k) }); b.dataset.tab = k; return b; }));
  $("screens").replaceChildren(...screens.map(([k, t, n, alert]) => { const b = button(t, () => openScreen(k), { title: alert ? "יש טבלה שלא נמצא לה קישור" : "" }); b.dataset.screen = k; if (n) b.append(" ", el("span", { className: "badge", textContent: n })); if (alert) b.append(" ", el("span", { className: "badge alert", textContent: "!" })); return b; }));
}
/** אחרי הרצה עוברים לתוצאה. מי שכבר נמצא בגרפים נשאר בהם. */
function showResult() { if (!VIEWS[tab]) { tab = "result"; drawTabs(); drawPanel(); } scrollTo(0, 0); }
function openScreen(k) { fromCharts = k === "gauges" && tab === "charts"; tab = k; drawTabs(); drawPanel(); scrollTo(0, 0); $("screenTitle").focus({ preventScroll: true }); }
function goHome() { if (onHome()) return; const from = tab; tab = from === "gauges" && fromCharts ? "charts" : homeTab; fromCharts = false; drawTabs(); drawPanel(); scrollTo(0, 0); $("screens").querySelector(`[data-screen=${from}]`)?.focus({ preventScroll: true }); }
$("screenBack").onclick = goHome; $("editCharts").onclick = () => openScreen("gauges");
addEventListener("popstate", e => {
  leaving = false; const to = e.state?.screen;
  if (to ? to === tab : onHome()) return;
  if ($("dialog").open) $("dlgCancel").click();
  if (to) openScreen(to); else goHome();
});
const drawPanel = () => $("panel").replaceChildren(...{ fields: fieldsPanel, links: linksPanel, filters: filtersPanel, parameters: parametersPanel, groups: groupsPanel, gauges: gaugesPanel, query: queryPanel, procedure: procedurePanel, combine: combinePanel, page: pagePanel, scripts: scriptsPanel, ctes: ctesPanel, result: () => [], charts: () => [] }[tab]().filter(Boolean));
const hint = textContent => el("p", { className: "hint", textContent });
const move = (list, i, by) => { const j = i + by; if (j < 0 || j >= list.length) return; [list[i], list[j]] = [list[j], list[i]]; changed(); };
const arrows = (list, i) => [button("↑", () => move(list, i, -1), { disabled: i === 0, ariaLabel: "הזזה למעלה" }), button("↓", () => move(list, i, 1), { disabled: i === list.length - 1, ariaLabel: "הזזה למטה" })];

const aggregatesFor = kind => AGGREGATES.filter(([a]) => a === "none" || a === "count" || (a === "sum" || a === "average" ? numeric(kind) : !["boolean", "other"].includes(kind)));
let dragged = null, expanded = null;
function fieldsPanel() {
  const fixed = report.procedure || report.sql !== null || report.combine, calculated = fixed ? "" : button("שדה מחושב…", () => formulaDialog(null)), chooser = fixed ? "" : button("בחירת שדות מרשימה…", fieldsDialog), summed = fixed || !report.fields.some(f => f.table) ? "" : button("סיכום מטבלה אחרת…", () => calcDialog(null), { title: "למשל: סך התשלומים של כל לקוח מתחילת השנה, בלי להכפיל שורות" }), scripted = me.allowScripts && report.fields.length ? button("שדה JavaScript…", () => scriptFieldDialog(null), { title: "עמודה שהערך שלה מחושב בקוד, אחרי ההרצה" }) : "";
  if (!report.fields.length) return [hint(fixed ? "השדות יופיעו כאן אחרי ההרצה הראשונה." : "מסמנים שדות ברשימת הטבלאות, או גוררים אותם לכאן. הקישורים בין הטבלאות נוצרים לבד לפי המפתחות."), el("div", { className: "row" }, chooser, calculated, fixed || outer ? "" : button("התחלה מדוגמה…", guard(samplesDialog)))];
  const grouped = activeFields().some(f => f.aggregate !== "none" || f.isAggregate);
  return [hint("לחיצה על שדה פותחת את האפשרויות שלו. גרירה משנה את הסדר: השדה הראשון הוא העמודה הימנית. שדה בלי סימון נשאר ברשימה ולא משתתף בדוח."),
    isSeparate() ? "" : groupZone(), grouped ? el("p", { className: "notice good", textContent: "נבחרה פונקציית סיכום, ולכן שאר השדות עברו ל-GROUP BY: שורה אחת לכל צירוף של הערכים שלהם." }) : "", ...report.fields.map((f, i) => {
    const s = report.sorts.findIndex(x => x.uid === f.uid), sort = report.sorts[s];
    const open = expanded === f.uid, badges = [f.disabled && "לא פעיל", f.functions.length && f.functions.map(g => fn(g.name)?.label.replace(/ \(.*/, "")).join(", "), f.aggregate !== "none" && name(AGGREGATES, f.aggregate), f.formula && "מחושב", f.calc && "מטבלה אחרת", f.script && "JavaScript", grouped && !f.disabled && f.aggregate === "none" && !f.isAggregate && !f.script && "GROUP BY",
      sort && `מיון ${sort.descending ? "↓" : "↑"}${report.sorts.length > 1 ? " " + (s + 1) : ""}`, f.format.hidden && "מוסתר", report.groups.some(g => g.uid === f.uid) && "קבוצה"].filter(Boolean);
    const source = f.table ? `${short(f.table)}.${f.column}` : f.formula || f.script || (f.calc ? `${name(CALC_FUNCTIONS, f.calc.function)}, ${tableName(f.calc.table)}` : f.column);
    const row = el("div", { className: "item field" + (open ? " open" : "") + (f.disabled ? " inactive" : ""), draggable: true }, el("span", { className: "grip", textContent: "⠿", ariaHidden: "true" }), activeBox(f, `השדה ${title(f)} פעיל`, true),
      el("button", { type: "button", className: "expand grow", ariaExpanded: String(open), title: `${source}. לחיצה פותחת את האפשרויות של השדה`, onclick: () => { expanded = open ? null : f.uid; drawPanel(); $("panel").querySelector(".field.open .expand")?.focus(); } }, el("strong", { textContent: title(f) }), ...badges.map(b => el("span", { className: "badge", textContent: b }))),
      button("✕", () => removeField(f), { className: "quiet", ariaLabel: `הסרת ${title(f)}`, title: "הסרה" }),
      open ? el("div", { className: "icons options" }, headerInput(f), el("span", { className: "type", textContent: source }),
        fromDatabase(f) && !f.isAggregate ? select(aggregatesFor(kindOf(f)).map(([v, t]) => [v, v === "none" ? "בלי סיכום" : t]), f.aggregate, v => { f.aggregate = v; changed(); }, `פונקציית סיכום ל${title(f)}`) : "",
        select([["", "בלי מיון"], ["asc", "מיון עולה ↑"], ["desc", "מיון יורד ↓"]], sort ? sort.descending ? "desc" : "asc" : "", v => {
          if (!v) report.sorts.splice(s, 1); else if (sort) sort.descending = v === "desc"; else report.sorts.push({ uid: f.uid, descending: v === "desc" });
          changed(); }, `מיון לפי ${title(f)}`),
        sort && report.sorts.length > 1 ? select(report.sorts.map((_, n) => [String(n), `עדיפות ${n + 1}`]), String(s), v => { report.sorts.splice(Number(v), 0, report.sorts.splice(s, 1)[0]); changed(); }, `עדיפות המיון של ${title(f)}`) : "",
        button("מאפיינים", () => fieldDialog(f)), isSeparate() ? "" : report.groups.some(g => g.uid === f.uid) ? button("ביטול הקיבוץ", () => { report.groups = report.groups.filter(g => g.uid !== f.uid); changed(); }) : button("קיבוץ לפי השדה", () => { groupBy(f.uid); changed(); }), f.formula ? button("עריכת הנוסחה", () => formulaDialog(f)) : "", f.calc ? button("עריכת הסיכום", () => calcDialog(f)) : "", f.script && me.allowScripts ? button("עריכת הסקריפט", () => scriptFieldDialog(f)) : "", fromDatabase(f) ? button("שכפול", () => { report.fields.splice(i + 1, 0, { ...structuredClone(f), uid: uid() }); changed(); }, { title: "הצגת אותו שדה פעם נוספת, למשל עם פונקציה אחרת" }) : "",
        ...arrows(report.fields, i)) : null);
    row.ondragstart = e => { dragged = f; e.dataTransfer.effectAllowed = "move"; e.dataTransfer.setData("text/plain", f.uid); row.classList.add("drag"); };
    row.ondragend = () => { dragged = null; row.classList.remove("drag"); };
    row.ondragover = e => { if (dragged && dragged !== f) { e.preventDefault(); row.classList.add("over"); } };
    row.ondragleave = () => row.classList.remove("over");
    row.ondrop = e => { e.preventDefault(); if (!dragged || dragged === f) return; const from = report.fields.indexOf(dragged), to = report.fields.indexOf(f); report.fields.splice(to, 0, report.fields.splice(from, 1)[0]); dragged = null; changed(); };
    return row;
  }), el("div", { className: "row" }, chooser, calculated, summed, scripted)];
}

/** התיאור של השדה, ישירות ברשימה. אפשר לשמור אותו גם במילון, לכל הדוחות. */
function headerInput(f) {
  const i = el("input", { value: f.header, placeholder: describe(f.table, f.column) || f.column, ariaLabel: `תיאור השדה ${f.column}`, title: "התיאור שיופיע בכותרת העמודה", maxLength: 100 });
  const save = button("שמירה במילון", guard(async () => {
    const text = i.value.trim(); if (!text) throw new Error("קודם כותבים תיאור.");
    const d = plainWords(); d.fields[(f.table ? `${f.table}.${f.column}` : f.column).toLowerCase()] = text;
    f.header = ""; await saveWords(d);
  }), { className: "small", title: "התיאור יופיע מעכשיו בכל הדוחות" });
  i.onchange = () => { f.header = i.value.trim(); f.autoHeader = null; changed(); };
  i.onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); i.blur(); } };
  return el("span", { className: "row", style: "margin:0" }, i, me.isAdmin ? save : null);
}

// ---- שדות מחושבים ----
let savedFormulas = [];
const checkFormula = formula => json("/api/formula", { database, formula, ctes: sentCtes() });
function addFormula(name, formula, info, at = report.fields.length) {
  report.fields.splice(at, 0, { uid: uid(), table: "", column: name, header: "", aggregate: "none", format: {}, functions: [], formula, kind: info.kind, isAggregate: info.isAggregate });
}
function formulaDialog(f) {
  const area = el("textarea", { className: "code", dir: "ltr", rows: 4, spellcheck: false, value: f?.formula || "", required: true, maxLength: 2000 }), label = el("input", { value: f ? f.column : "", required: true, maxLength: 100, placeholder: "למשל: רווח ליחידה" });
  const status = el("p", { className: "hint", role: "status" }), keep = el("input", { type: "checkbox" }), q = el("input", { type: "search", placeholder: "חיפוש שדה", ariaLabel: "חיפוש שדה לנוסחה" }), list = el("div", { className: "chips" });
  const insert = text => { const a = area.selectionStart, b = area.selectionEnd; area.setRangeText(text, a, b, "end"); area.focus(); };
  const own = [...new Set(report.fields.map(x => x.table).filter(Boolean))];
  const draw = () => {
    const w = q.value.trim().toLowerCase(), found = [];
    for (const t of w ? schema.tables : schema.tables.filter(t => own.includes(t.id))) { for (const c of t.columns) if (!w || `${t.id}.${c.name} ${describe(t.id, c.name)} ${describeTable(t)}`.toLowerCase().includes(w)) { found.push([t, c]); if (found.length >= 60) break; } if (found.length >= 60) break; }
    list.replaceChildren(...(found.length ? found.map(([t, c]) => button(fieldName(t.id, c.name), () => insert(`[${`${t.id}.${c.name}`.replaceAll("]", "]]")}]`), { className: "small", title: `${tableName(t.id)}, ${KINDS[c.kind]}` })) : [hint(w ? "לא נמצאו שדות." : "כותבים בחיפוש שם של שדה או של טבלה.")]));
  };
  q.oninput = draw; draw();
  dialog(f ? "עריכת שדה מחושב" : "שדה מחושב חדש", "אישור", [labeled("שם השדה", label), labeled("נוסחה", area),
    el("div", { className: "chips" }, ...["+", "-", "*", "/", "(", ")", "&"].map(x => button(x, () => insert(` ${x} `), { className: "small" })), ...schema.formulaFunctions.map(x => button(x.name, () => insert(x.name + "("), { className: "small", title: `${x.description}. לדוגמה: ${x.example}` }))),
    el("div", {}, q, list), el("div", { className: "row" }, button("בדיקת הנוסחה", async () => { try { const r = await checkFormula(area.value); status.textContent = `הנוסחה תקינה. התוצאה: ${KINDS[r.kind]}${r.isAggregate ? ", סיכום. שאר השדות יעברו ל-GROUP BY" : ""}.`; } catch (e) { status.textContent = e.message; } }, { className: "small" }), status),
    me.isAdmin ? check("להוסיף לרשימת השדות, לשימוש בכל הדוחות", keep) : null], async () => {
    const info = await checkFormula(area.value), n = label.value.trim();
    if (report.fields.some(x => x !== f && x.formula && x.column === n)) throw new Error("כבר יש בדוח שדה מחושב בשם הזה.");
    if (f) Object.assign(f, { column: n, formula: area.value, kind: info.kind, isAggregate: info.isAggregate, ...(info.isAggregate ? { aggregate: "none" } : {}) }); else addFormula(n, area.value, info);
    if (keep.checked) { const d = plainWords(); d.formulas = [...d.formulas.filter(x => x.name.toLowerCase() !== n.toLowerCase()), { name: n, formula: area.value }]; await saveWords(d); } else changed({ replan: true });
  });
}
/** השדות המחושבים השמורים, בראש רשימת הטבלאות */
function formulaSection(q) {
  const found = savedFormulas.filter(f => f.name.toLowerCase().includes(q));
  const calcs = savedCalcs.filter(c => c.name.toLowerCase().includes(q));
  if (!found.length && !calcs.length || report.sql !== null) return "";
  return lazyDetails("topic", ["שדות מחושבים", el("span", { className: "type", textContent: ` (${found.length + calcs.length})` })], true, () => [el("div", { className: "columns" }, ...calcs.map(savedCalcRow), ...found.map(f => {
    const box = el("input", { type: "checkbox", checked: report.fields.some(x => x.formula === f.formula && x.column === f.name) });
    box.onchange = guard(async () => {
      const old = report.fields.find(x => x.formula === f.formula && x.column === f.name);
      if (old) return removeField(old);
      try { const info = await checkFormula(f.formula); if (report.procedure) return showError("שדה מחושב מתאים רק לדוח שנבנה מטבלאות."); addFormula(f.name, f.formula, info); changed({ replan: true }); } catch (e) { box.checked = false; throw e; }
    });
    return el("div", { className: "row", style: "margin:0" }, el("label", { title: f.formula }, box, el("span", { className: "kind", textContent: "ƒ", ariaHidden: "true" }), f.name), me.isAdmin ? button("✕", guard(async () => { if (!confirm(`להסיר את ${f.name} מרשימת השדות? דוחות שכבר משתמשים בו לא ישתנו.`)) return; const d = plainWords(); d.formulas = d.formulas.filter(x => x.name !== f.name); await saveWords(d); }), { className: "quiet", ariaLabel: `הסרת ${f.name} מהרשימה` }) : null);
  }))], () => {});
}

// ---- סיכום של טבלה אחרת ----
let savedCalcs = [];
const CALC_FUNCTIONS = [["sum", "סכום"], ["count", "ספירה"], ["countDistinct", "ספירת ערכים שונים"], ["average", "ממוצע"], ["min", "מינימום"], ["max", "מקסימום"], ["monthlyAverage", "ממוצע לחודש"]];
const checkCalc = calc => json("/api/calc", { database, calc, parameters: report.parameters, ctes: sentCtes() });
const bound = b => ({ year: b?.year ?? null, month: b?.month ?? null, yearOffset: b?.yearOffset ?? 0, monthOffset: b?.monthOffset ?? 0 });
const PERIODS = { month: ["חודש הבסיס", {}, {}], previous: ["החודש הקודם", { monthOffset: -1 }, { monthOffset: -1 }], lastYearMonth: ["אותו חודש בשנה שעברה", { yearOffset: -1 }, { yearOffset: -1 }], year: ["מתחילת השנה", { month: 1 }, {}], lastYearToDate: ["התקופה המקבילה בשנה שעברה", { month: 1, yearOffset: -1 }, { yearOffset: -1 }], twelve: ["12 החודשים האחרונים", { monthOffset: -11 }, {}], lastYear: ["השנה הקודמת, כולה", { month: 1, yearOffset: -1 }, { month: 12, yearOffset: -1 }] };
const EXTRAS = [["none", "רק העמודות"], ["sum", "וגם עמודת סיכום"], ["difference", "וגם הפרש: חצי שני פחות חצי ראשון"], ["onlySum", "רק עמודת הסיכום"], ["onlyDifference", "רק עמודת ההפרש"]];
const monthIndex = (b, at) => (b.year ?? Math.floor(at / 12) + b.yearOffset) * 12 + (b.month !== null ? b.month - 1 : at % 12 + b.monthOffset);
/** כמה עמודות יש בפריסה לחודשים. מתחילת השנה מספר החודשים משתנה, ולכן נספר המרבי. */
function monthCount(p) { const [from, to] = [bound(p.from), bound(p.to)]; return Math.max(...Array.from({ length: 12 }, (_, i) => monthIndex(to, 2024 * 12 + i) - monthIndex(from, 2024 * 12 + i) + 1)); }
function monthLabel(p, k) {
  const from = bound(p.from), two = n => String(n).padStart(2, "0");
  if (from.year !== null && from.month !== null) { const n = monthIndex(from, 0) + k; return `${two(n % 12 + 1)}/${Math.floor(n / 12)}`; }
  if (from.month !== null) { const n = from.month - 1 + k, y = from.yearOffset + Math.floor(n / 12); return two(n % 12 + 1) + (y === 0 ? "" : y === -1 ? " (שנה קודמת)" : ` (שנה ${y > 0 ? "+" : ""}${y})`); }
  if (from.year !== null) return `חודש ${k + 1}`;
  const n = from.yearOffset * 12 + from.monthOffset + k; return n === 0 ? "החודש" : n === -1 ? "חודש קודם" : n < 0 ? `לפני ${-n} חודשים` : `בעוד ${n} חודשים`;
}
/** כל עמודה של פריסה היא שדה רגיל בדוח, ולכן אפשר לסדר, לעצב, למיין ולסכם כל אחת לחוד */
function expandCalc(name, calc) {
  const base = { ...calc, pick: null }; if (!calc.spread) return [{ name, calc: base }];
  base.spread = { ...calc.spread, name }; const { column: by, values, extra } = base.spread;
  const count = by ? values.length : monthCount(calc.period); if (!by && (count < 1 || count > 36)) throw new Error("אפשר לפרוס עד 36 חודשים.");
  const parts = Array.from({ length: count }, (_, k) => by ? { id: values[k], name: `${name} ${values[k]}` } : { id: String(k), name: `${name} ${monthLabel(calc.period, k)}` });
  const out = extra.startsWith("only") ? [] : parts.map(p => ({ name: p.name, calc: { ...base, pick: { plus: [p.id], minus: null } } }));
  if (/sum/i.test(extra)) out.push({ name: `${name} ${["sum", "count"].includes(calc.function) ? "סה״כ" : "הכול"}`, calc: base });
  if (/difference/i.test(extra)) {
    if (parts.length < 2) throw new Error("להפרש צריך לפחות שתי עמודות."); const half = Math.ceil(parts.length / 2);
    out.push({ name: `${name} הפרש`, calc: { ...base, pick: { plus: parts.slice(half).map(p => p.id), minus: parts.slice(0, half).map(p => p.id) } } });
  }
  return out;
}
const calcField = (x, kind) => ({ uid: uid(), table: "", column: x.name, header: "", aggregate: "none", format: {}, functions: [], formula: null, calc: x.calc, kind });
const calcBase = f => JSON.stringify({ ...f.calc, pick: null });
/** שדות שיכולים לציין חודש: זוג של שנה וחודש, תאריך, או מספר כמו 202612 */
function periodColumns(t) {
  if (!t) return []; const whole = t.columns.filter(c => ["integer", "decimal"].includes(c.kind)), years = whole.filter(c => /year|shana|שנה/i.test(c.name)), months = whole.filter(c => /month|hodesh|chodesh|חודש/i.test(c.name)), pairs = [];
  for (const y of years) { const near = n => n.name.replace(/month|hodesh|chodesh|חודש/i, "") === y.name.replace(/year|shana|שנה/i, ""), m = months.find(near) || months[0]; if (m) pairs.push([[y.name, m.name], `${fieldName(t.id, y.name)} + ${fieldName(t.id, m.name)}`]); }
  const marked = c => c.numberDate && c.numberDate !== "none";
  return [...pairs, ...t.columns.filter(c => c.kind === "date" || marked(c)).map(c => [[c.name, null], fieldName(t.id, c.name)]), ...whole.filter(c => !marked(c) && (/period|tkufa|תקופה|yyyymm/i.test(c.name) || c.kind === "integer" && !c.isKey && !years.includes(c) && !months.includes(c) && !schema.foreignKeys.some(k => k.child === t.id && k.columns.some(p => p.left === c.name)))).map(c => [[c.name, null], `${fieldName(t.id, c.name)}, כמספר 202612`])];
}
/** איך לקשר: לפי מפתח זר, ואם אין כזה, לפי שדות מפתח באותו שם */
function suggestKeys(id) {
  const own = [...new Set(report.fields.map(f => f.table).filter(Boolean))], pair = (column, t, field) => ({ column, table: t, field });
  const up = schema.foreignKeys.find(k => k.child === id && k.parent !== id && own.includes(k.parent)); if (up) return up.columns.map(p => pair(p.left, up.parent, p.right));
  const down = schema.foreignKeys.find(k => k.parent === id && k.child !== id && own.includes(k.child)); if (down) return down.columns.map(p => pair(p.right, down.child, p.left));
  const t = table(id), dates = new Set(periodColumns(t).slice(0, 1).flatMap(([c]) => c));
  for (const o of own) { const same = (table(o)?.columns || []).filter(c => c.isKey && !dates.has(c.name) && t.columns.some(x => x.name === c.name)); if (same.length) return same.map(c => pair(c.name, o, c.name)); }
  return [];
}
function calcDialog(f, preset = null) {
  const start = f ? { ...f.calc } : preset?.calc || {}, list = x => structuredClone(x || []);
  const d = { name: f ? f.calc.spread?.name || f.column : preset?.name || "", table: start.table || "", function: start.function || "sum", values: list(start.values), keys: list(start.keys), conditions: list(start.conditions).map(c => ({ ...c, value: c.values?.length ? c.values.join(", ") : c.value || "" })), period: start.period ? structuredClone(start.period) : null, spread: start.spread ? structuredClone(start.spread) : null };
  const label = el("input", { value: d.name, required: true, maxLength: 80, placeholder: "למשל: תשלומים מתחילת השנה" }), keep = el("input", { type: "checkbox" }), body = el("div", { className: "form" }), status = el("p", { className: "hint", role: "status" }), preview = el("pre", { dir: "ltr", hidden: true });
  const pick = el("input", { value: d.table ? tableName(d.table) : "", placeholder: "כותבים שם או תיאור ובוחרים", ariaLabel: "הטבלה שמסכמים" }), options = el("datalist", { id: "calcTables" }, ...schema.tables.slice(0, 5000).map(t => el("option", { value: tableName(t.id) }))); pick.setAttribute("list", "calcTables");
  pick.onchange = () => { const v = pick.value.trim().toLowerCase(), t = schema.tables.find(t => [tableName(t.id), t.id, short(t.id)].some(x => x.toLowerCase() === v)); if (!t) { status.textContent = v ? "הטבלה לא נמצאה." : ""; return; } status.textContent = ""; if (t.id === d.table) return; Object.assign(d, { table: t.id, keys: suggestKeys(t.id), conditions: [], values: [], period: null, spread: null }); draw(); };
  const remove = (l, i) => button("✕", () => { l.splice(i, 1); draw(); }, { className: "quiet", ariaLabel: "הסרה" });
  const boundRow = (text, b) => { const y = b.year !== null ? "fixed" : String(b.yearOffset), n = el("input", { type: "number", value: b.year ?? "", min: 1900, max: 2200, ariaLabel: `${text}: שנה`, className: "short" }), o = el("input", { type: "number", value: b.monthOffset, min: -240, max: 240, ariaLabel: `${text}: הזזה בחודשים`, className: "short" }); n.onchange = () => b.year = Number(n.value) || null; o.onchange = () => b.monthOffset = Number(o.value) || 0;
    return el("div", { className: "row" }, text, select([["0", "שנת הבסיס"], ["-1", "השנה הקודמת"], ["-2", "לפני שנתיים"], ...(["0", "-1", "-2", "fixed"].includes(y) ? [] : [[y, `שנה ${y}`]]), ["fixed", "שנה קבועה"]], y, v => { if (v === "fixed") Object.assign(b, { year: new Date().getFullYear(), yearOffset: 0 }); else Object.assign(b, { year: null, yearOffset: Number(v) }); draw(); }, `${text}: שנה`), b.year !== null ? n : null,
      select([["", "חודש הבסיס"], ...Array.from({ length: 12 }, (_, i) => [String(i + 1), `חודש ${i + 1}`])], b.month === null ? "" : String(b.month), v => { Object.assign(b, { month: v ? Number(v) : null, monthOffset: 0 }); draw(); }, `${text}: חודש`), b.month === null ? el("label", { className: "c" }, "בהזזה של", o, "חודשים") : null); };
  const draw = () => {
    const t = table(d.table); if (!t) return body.replaceChildren();
    const columns = t.columns.map(c => [c.name, fieldName(t.id, c.name)]), numbers = t.columns.filter(c => numeric(c.kind)), math = ["sum", "average", "monthlyAverage"].includes(d.function), able = (math || d.values.length > 1 ? numbers : t.columns.filter(c => !["min", "max"].includes(d.function) || !["boolean", "other"].includes(c.kind))).map(c => [c.name, fieldName(t.id, c.name)]);
    if (d.function !== "count" && !d.values.length && able.length) d.values.push({ column: (numbers.find(c => !c.isKey && !d.keys.some(k => k.column === c.name) && !schema.foreignKeys.some(k => k.child === t.id && k.columns.some(p => p.left === c.name)) && c.kind === "decimal") || numbers.find(c => !c.isKey) || { name: able[0][0] }).name, minus: false });
    const terms = d.values.map((v, i) => el("div", { className: "row" }, d.values.length > 1 ? select([["", "+ מוסיפים"], ["1", "− מחסרים"]], v.minus ? "1" : "", x => { v.minus = !!x; }, "חיבור או חיסור") : null, select(able, v.column, x => { v.column = x; }, "השדה שמחשבים"), d.values.length > 1 || d.function === "count" ? remove(d.values, i) : null));
    const outside = [...new Set([...report.fields.map(x => x.table).filter(Boolean), ...d.keys.map(k => k.table)])], fields = outside.flatMap(o => (table(o)?.columns || []).map(c => [JSON.stringify([o, c.name]), `${fieldName(o, c.name)} (${short(o)})`]));
    const keys = d.keys.map((k, i) => el("div", { className: "row" }, select(columns, k.column, v => k.column = v, "שדה בטבלה המסוכמת"), "=", select(fields, JSON.stringify([k.table, k.field]), v => [k.table, k.field] = JSON.parse(v), "שדה בשורת הדוח"), remove(d.keys, i)));
    const conditions = d.conditions.map((c, i) => { const col = t.columns.find(x => x.name === c.column), kind = ({ yearMonth: "month", yearMonthDay: "date" })[col?.numberDate] || col?.kind || "text", none = /empty/i.test(c.operator), several = ["equal", "notEqual"].includes(c.operator) && ["text", "integer", "decimal"].includes(kind);
      const value = several ? el("input", { value: c.value || "", placeholder: "ערך, או כמה עם פסיק", ariaLabel: "ערך" }) : valueInput(kind, c.value, v => c.value = v, "ערך"); if (several) value.onchange = () => c.value = value.value;
      return el("div", { className: "row" }, select(columns, c.column, v => { Object.assign(c, { column: v, operator: "equal", value: "", parameter: null }); draw(); }, "שדה"), select(Object.entries(OPERATORS).filter(([k]) => kind === "text" || !["contains", "startsWith"].includes(k)), c.operator, v => { c.operator = v; draw(); }, "תנאי"),
        none ? null : select([["", "ערך קבוע"], ...report.parameters.map(p => [p.name, `פרמטר: ${p.label || p.name}`])], c.parameter || "", v => { c.parameter = v || null; draw(); }, "מקור הערך"), none || c.parameter ? null : value, remove(d.conditions, i)); });
    // ---- תקופה ----
    const sources = periodColumns(t).map(([v, n]) => [JSON.stringify(v), n]), p = d.period, period = [];
    if (p) { p.from = bound(p.from); p.to = bound(p.to); const same = ([, a, b]) => JSON.stringify([bound(a), bound(b)]) === JSON.stringify([p.from, p.to]), known = p.custom ? "custom" : Object.keys(PERIODS).find(k => same(PERIODS[k])) || "custom";
      const bases = [["", "החודש הנוכחי, לפי תאריך ההרצה"], ...report.parameters.filter(x => ["date", "month"].includes(x.kind) && !x.multiple).map(x => ["p" + JSON.stringify([x.name]), `פרמטר: ${x.label || x.name}`]), ...outside.flatMap(o => periodColumns(table(o)).map(([v, n]) => ["f" + JSON.stringify([o, ...v]), `שדה בשורה: ${n} (${short(o)})`]))];
      const at = p.baseColumn ? "f" + JSON.stringify([p.baseTable, p.baseColumn, p.baseMonthColumn ?? null]) : p.baseParameter ? "p" + JSON.stringify([p.baseParameter]) : "";
      period.push(labeled("שדה התאריך בטבלה", select(sources, JSON.stringify([p.column, p.monthColumn ?? null]), v => [p.column, p.monthColumn] = JSON.parse(v), "שדה התאריך")), labeled("חודש הבסיס", select(bases, at, v => { Object.assign(p, { baseTable: null, baseColumn: null, baseMonthColumn: null, baseParameter: null }); if (v[0] === "p") [p.baseParameter] = JSON.parse(v.slice(1)); if (v[0] === "f") [p.baseTable, p.baseColumn, p.baseMonthColumn] = JSON.parse(v.slice(1)); }, "חודש הבסיס")),
        labeled("התקופה", select([...Object.entries(PERIODS).map(([k, [n]]) => [k, n]), ["custom", "בחירה ידנית…"]], known, v => { p.custom = v === "custom"; if (!p.custom) { p.from = bound(PERIODS[v][1]); p.to = bound(PERIODS[v][2]); } draw(); }, "התקופה")), ...(known === "custom" ? [boundRow("מ", p.from), boundRow("עד", p.to)] : [])); }
    const mode = !d.spread ? "" : d.spread.column ? "values" : "months", spread = [];
    if (d.spread) { if (mode === "values") { const v = el("input", { value: (d.spread.values || []).join(", "), placeholder: "למשל: 1, 2, 7", ariaLabel: "הערכים" }); v.onchange = () => d.spread.values = split(v.value); spread.push(labeled("לפי השדה", select(columns, d.spread.column, x => d.spread.column = x, "שדה הפריסה")), labeled("עמודה לכל אחד מהערכים", v)); }
      spread.push(labeled("סיכום והפרש", select(EXTRAS, d.spread.extra || "none", v => d.spread.extra = v, "סיכום והפרש"))); }
    body.replaceChildren(el("fieldset", {}, el("legend", { textContent: "מה מחשבים" }), select(CALC_FUNCTIONS, d.function, v => { d.function = v; if (v === "count") d.values = []; if (["sum", "average", "monthlyAverage"].includes(v)) d.values = d.values.filter(x => numeric(t.columns.find(c => c.name === x.column)?.kind)); draw(); }, "פונקציה"), ...terms, d.function === "count" && !d.values.length ? hint("נספרות השורות.") : null, numbers.length && !["count", "countDistinct"].includes(d.function) ? el("div", {}, button("חיבור או חיסור של שדה נוסף", () => { d.values.push({ column: numbers[0].name, minus: false }); draw(); }, { className: "small" })) : ""),
      el("fieldset", {}, el("legend", { textContent: "קישור לשורת הדוח" }), ...(keys.length ? keys : [el("p", { className: "notice", textContent: "בלי קישור, אותו סיכום של כל הטבלה יופיע בכל שורה." })]), el("div", {}, button("הוספת שדה קישור", () => { const [o, c] = JSON.parse(fields[0][0]); d.keys.push({ column: columns[0][0], table: o, field: c }); draw(); }, { className: "small", disabled: !fields.length }))),
      el("fieldset", {}, el("legend", { textContent: "תנאים" }), ...conditions, el("div", {}, button("הוספת תנאי", () => { d.conditions.push({ column: columns[0][0], operator: "equal", value: "", parameter: null }); draw(); }, { className: "small" }))),
      el("fieldset", {}, el("legend", { textContent: "תקופה" }), check("לסכם רק תקופה מסוימת", el("input", { type: "checkbox", checked: !!p, disabled: !sources.length, onchange: e => { if (e.target.checked) { const [column, monthColumn] = JSON.parse(sources[0][0]); d.period = { column, monthColumn, ...PERIOD_DEFAULT() }; } else { d.period = null; if (mode === "months") d.spread = null; } draw(); } })), sources.length ? null : hint("אין בטבלה שדה של תאריך או חודש."), ...period),
      el("fieldset", {}, el("legend", { textContent: "פריסה לעמודות" }), select([["", "עמודה אחת"], ["values", "עמודה לכל ערך של שדה"], ...(p ? [["months", "עמודה לכל חודש בתקופה"]] : [])], mode, v => { d.spread = !v ? null : { column: v === "values" ? columns[0][0] : null, values: v === "values" ? [] : null, extra: d.spread?.extra || "none" }; draw(); }, "פריסה"), ...spread));
  };
  const PERIOD_DEFAULT = () => ({ from: bound(PERIODS.month[1]), to: bound(PERIODS.month[2]), baseTable: null, baseColumn: null, baseMonthColumn: null, baseParameter: null });
  const split = text => [...new Set(text.split(",").map(x => x.trim()).filter(Boolean))];
  const build = () => {
    if (!d.table) throw new Error("יש לבחור טבלה."); const t = table(d.table); if (d.spread?.column && !d.spread.values?.length) throw new Error("יש לכתוב את הערכים שלפיהם נפרסות העמודות.");
    const conditions = d.conditions.map(c => { const col = t.columns.find(x => x.name === c.column), nd = col?.numberDate || "none", none = /empty/i.test(c.operator), several = ["equal", "notEqual"].includes(c.operator) && ["text", "integer", "decimal"].includes(col?.kind) && nd === "none" && !c.parameter ? split(String(c.value)) : [];
      if (!none && !c.parameter && !String(c.value).trim()) throw new Error(`חסר ערך בתנאי של ${fieldName(t.id, c.column)}.`);
      return { table: d.table, column: c.column, operator: c.operator, value: none || c.parameter ? null : several.length ? several[0] : c.value, parameter: none ? null : c.parameter || null, valueKind: !none && !c.parameter && nd !== "none" ? nd === "yearMonth" ? "month" : "date" : null, values: several.length > 1 ? several : null }; });
    const { custom, ...period } = d.period || {};
    return { table: d.table, function: d.function, values: d.values.length ? d.values : null, keys: d.keys, conditions, period: d.period ? { ...period, from: bound(period.from), to: bound(period.to) } : null, spread: d.spread ? { extra: "none", ...d.spread } : null, pick: null };
  };
  const verify = button("בדיקה", async () => { try { const parts = expandCalc(label.value.trim() || "שדה", build()), r = await checkCalc(parts[0].calc); status.textContent = `תקין. ${parts.length > 1 ? `ייווצרו ${parts.length} עמודות: ${parts.slice(0, 4).map(x => x.name).join(", ")}${parts.length > 4 ? "…" : ""}` : `התוצאה: ${KINDS[r.kind]}.`}`; preview.textContent = r.sql; preview.hidden = false; } catch (e) { status.textContent = e.message; preview.hidden = true; } }, { className: "small" });
  draw();
  dialog(f ? "עריכת סיכום מטבלה אחרת" : "סיכום מטבלה אחרת", "אישור", [labeled("שם השדה", label), labeled("הטבלה שמסכמים", pick), options, body, el("div", { className: "row" }, verify, status), preview, me.isAdmin ? check("להוסיף לרשימת השדות, לשימוש בכל הדוחות", keep) : null], async () => {
    const n = label.value.trim(), calc = build(), parts = expandCalc(n, calc), kinds = [];
    for (const x of [parts[0], parts.at(-1)]) kinds.push((await checkCalc(x.calc)).kind);
    const old = f ? report.fields.filter(x => x.calc && (x === f || f.calc.spread && calcBase(x) === calcBase(f))) : [];
    for (const x of parts) if (report.fields.some(y => !old.includes(y) && !y.table && y.column === x.name)) throw new Error(`כבר יש בדוח שדה בשם ${x.name}.`);
    const at = old.length ? report.fields.indexOf(old[0]) : report.fields.length;
    // עמודה שנשארה שומרת על העיצוב, המיון והקבוצות שלה
    const next = parts.map(x => { const same = old.find(y => JSON.stringify(y.calc.pick) === JSON.stringify(x.calc.pick)); if (same) old.splice(old.indexOf(same), 1); return same ? Object.assign(same, { column: x.name, calc: x.calc, kind: kinds[0] }) : calcField(x, kinds[0]); });
    old.forEach(dropField); report.fields = report.fields.filter(x => !next.includes(x)); report.fields.splice(Math.min(at, report.fields.length), 0, ...next);
    if (keep.checked) { const w = plainWords(); w.calcs = [...w.calcs.filter(x => x.name.toLowerCase() !== n.toLowerCase()), { name: n, calc }]; await saveWords(w); } else changed({ replan: true });
  });
}
function savedCalcRow(c) {
  const mine = () => report.fields.filter(x => x.calc && (x.calc.spread?.name || x.column) === c.name && x.calc.table === c.calc.table), box = el("input", { type: "checkbox", checked: mine().length > 0 });
  box.onchange = guard(async () => {
    const old = mine(); if (old.length) { old.forEach(dropField); return changed({ replan: true }); }
    try { if (report.procedure || report.combine) throw new Error("סיכום מטבלה אחרת מתאים רק לדוח שנבנה מטבלאות."); const parts = expandCalc(c.name, c.calc), { kind } = await checkCalc(parts[0].calc); report.fields.push(...parts.map(x => calcField(x, kind))); changed({ replan: true }); } catch (e) { box.checked = false; throw e; }
  });
  return el("div", { className: "row", style: "margin:0" }, el("label", { title: tableName(c.calc.table) }, box, el("span", { className: "kind", textContent: "Σ", ariaHidden: "true" }), c.name), me.isAdmin ? button("✕", guard(async () => { if (!confirm(`להסיר את ${c.name} מרשימת השדות? דוחות שכבר משתמשים בו לא ישתנו.`)) return; const d = plainWords(); d.calcs = d.calcs.filter(x => x.name !== c.name); await saveWords(d); }), { className: "quiet", ariaLabel: `הסרת ${c.name} מהרשימה` }) : null);
}

// ---- סקריפטים ב-JavaScript ----
/** השמות של השדות כמו שהסקריפט רואה אותם: הכותרות, וכותרת שחוזרת מקבלת מספר */
function scriptNames() { const used = new Set(); return activeFields().map(f => { let n = title(f); for (let i = 2; used.has(n); i++) n = `${title(f)} (${i})`; used.add(n); return n; }); }
/** הסוג של שדה JavaScript ידוע רק אחרי שהוא חושב */
const scriptKinds = (r, fields) => fields.forEach((f, i) => { if (f.script && r.kinds[i]) f.kind = r.kinds[i]; });
/** בתיבת טקסט, עברית ומספרים בתוך קוד מתערבבים על המסך. כאן כל מחרוזת מבודדת, והקוד מוצג בסדר האמיתי שלו. */
const readable = code => code.split(/("(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*'|`(?:[^`\\]|\\[\s\S])*`)/).map(t => /[\u0590-\u08ff]/.test(t) && /^["'`]/.test(t) ? [t[0], el("bdi", { textContent: t.slice(1, -1) }), t.at(-1)] : [t]).flat();
const mixed = code => /[\u0590-\u08ff]/.test(code);
const codeSample = code => el("pre", { dir: "ltr", className: "sample" }, ...readable(code));
/** תיבת קוד עם בדיקת כתיב ועם כפתורים שמוסיפים שדה או פרמטר */
function codeEditor(kind, value, onchange, { rows = 6, label, own = null }) {
  const area = el("textarea", { className: "code", dir: "ltr", spellcheck: false, rows, value, maxLength: 50000, readOnly: !me.allowScripts, ariaLabel: label }), status = el("p", { className: "hint", role: "status" });
  const view = el("pre", { dir: "ltr", className: "sample" }), shownAs = el("div", {}, hint("כך הקוד נקרא. בתיבה עצמה, עברית ומספרים עשויים להופיע בסדר מבולבל:"), view);
  const show = () => { shownAs.hidden = !mixed(area.value); view.replaceChildren(...readable(area.value)); };
  area.oninput = () => { status.textContent = ""; show(); onchange(area.value); };
  const insert = text => { area.setRangeText(text, area.selectionStart, area.selectionEnd, "end"); area.focus(); area.oninput(); };
  show();
  const verify = button("בדיקת תקינות", async () => { verify.disabled = true; try { await call("/api/script/check", { kind, code: area.value }); status.textContent = "הסקריפט תקין."; } catch (e) { status.textContent = e.message; } finally { verify.disabled = false; } }, { className: "small" });
  const chip = (text, code) => button(text, () => insert(code), { className: "small" }), of = kind === "field" || kind === "style" ? "row" : "r";
  const names = kind === "parameters" ? [] : scriptNames().filter((_, i) => activeFields()[i] !== own);
  return { area, status, box: el("div", {}, area, shownAs, me.allowScripts ? el("div", { className: "chips" }, ...names.map(n => chip(n, `${of}[${JSON.stringify(n)}]`)), ...report.parameters.map(p => chip(`פרמטר: ${p.label || p.name}`, `params[${JSON.stringify(p.name)}]`))) : null, me.allowScripts ? el("div", { className: "row" }, verify, status) : null) };
}
function scriptFieldDialog(f) {
  let code = f?.script || ""; const label = el("input", { value: f ? f.column : "", required: true, maxLength: 100, placeholder: "למשל: רמת סיכון" });
  const editor = codeEditor("field", code, v => code = v, { label: "הסקריפט של השדה", own: f });
  dialog(f ? "עריכת שדה JavaScript" : "שדה JavaScript חדש", "אישור", [labeled("שם השדה", label), hint("כותבים ביטוי, או כמה שורות עם return. row היא הרשומה, params הם הפרמטרים, rows כל הרשומות ו-index המיקום."),
    codeSample('row["סכום"] > 1000 ? "גבוה" : "רגיל"'), editor.box], async () => {
    const n = label.value.trim(); if (!n) throw new Error("חסר שם לשדה.");
    if (report.fields.some(x => x !== f && (title(x) === n || !x.table && x.column === n))) throw new Error("כבר יש בדוח שדה בשם הזה.");
    await call("/api/script/check", { kind: "field", code });
    if (f) Object.assign(f, { column: n, script: code, kind: "other" }); else report.fields.push({ uid: uid(), table: "", column: n, header: "", aggregate: "none", format: {}, functions: [], script: code, kind: "other" });
    changed({ replan: true });
  });
}
const SCRIPTS = {
  parameters: ["לפני ההרצה: ערכי הפרמטרים", "משלים או משנה ערכים, ועוצר את ההרצה עם הודעה. תאריך הוא Date, ופרמטר עם כמה ערכים הוא מערך.", 'params.From ??= new Date(new Date().getFullYear(), 0, 1);\nif (params.To < params.From) throw new Error("תאריך הסיום מוקדם מתאריך ההתחלה");'],
  rows: ["אחרי ההרצה: כל השורות", "משנה את rows, או מחזיר מערך חדש. אפשר לשנות ערכים, לסנן, למיין ולהוסיף שורות. הקבוצות והסיכומים מחושבים אחרי הסקריפט.", 'return rows.filter(r => r["סכום"] > 0);'],
  style: ["עיצוב מותנה", "רץ על כל רשומה ומחזיר color,‏ background,‏ bold ו-italic לכל השורה, ו-cells לתאים מסוימים. העיצוב מופיע במסך, ב-PDF וב-Excel.", 'row["סכום"] < 0 ? { background: "#fdecea", cells: { "סכום": { color: "#c62828", bold: true } } } : null'],
};
let scriptTimer;
function scriptsPanel() {
  const keys = isSeparate() ? ["parameters"] : Object.keys(SCRIPTS);
  return [hint("הסקריפטים רצים בשרת, ולכן הם משפיעים גם על ייצוא, על תזמונים ועל ה-API. אין להם גישה לקבצים, לרשת או למסד."), me.allowScripts ? "" : el("p", { className: "notice", textContent: "אפשר לראות כאן את הסקריפטים של הדוח. כדי לשנות אותם נדרשת הרשאה." }),
    isSeparate() ? hint("כשכל שאילתה מוצגת לחוד, סקריפטים של שורות ועיצוב כותבים בתוך כל שאילתה.") : "", ...keys.map(k => {
      const [heading, about, example] = SCRIPTS[k];
      const set = v => { report.scripts[k] = v; if (use) use.hidden = !!v.trim(); clearTimeout(scriptTimer); scriptTimer = setTimeout(() => { drawTabs(); refreshLayout(); }, 900); };
      const editor = codeEditor(k, report.scripts[k], set, { label: heading, rows: 5 });
      const use = me.allowScripts && !report.scripts[k].trim() ? button("התחלה מהדוגמה", () => { editor.area.value = example; editor.area.oninput(); editor.area.focus(); }, { className: "small" }) : null;
      return el("div", { className: "band" }, el("h3", { textContent: heading }), hint(about), codeSample(example), use, editor.box);
    })];
}

// ---- קישורים ----
/** כרטיס לכל טבלה. גרירה של שדה מכרטיס אחד אל שדה בכרטיס אחר יוצרת ביניהן קישור. */
let linkDrag = null;
const allColumns = new Set();
function linkCanvas() {
  const joined = [plan.root, ...plan.steps.map(s => s.right)], ids = [...joined, ...plan.unlinked];
  const canvas = el("div", { className: "canvas" }), svg = document.createElementNS("http://www.w3.org/2000/svg", "svg"), cells = new Map();
  const keyOf = (t, c) => `${t}\n${c}`, used = new Set(plan.steps.flatMap(s => s.columns.flatMap(p => [keyOf(s.left, p.left), keyOf(s.right, p.right)])));
  const drop = (t, c, from) => {
    if (from.table === t) return;
    const [a, b, pair] = [from.table, t, { left: from.column, right: c }], old = report.links.find(l => samePair(l, a, b));
    const before = (old?.columns || []).filter(p => p.left && p.right).map(p => old.left === a ? p : { left: p.right, right: p.left });
    if (before.some(p => p.left === pair.left && p.right === pair.right)) return;
    setLink(a, b, { foreignKey: null, columns: [...before, pair], ...(old?.type === "cross" ? { type: "left" } : {}) }); // קישור נוסף בין אותן טבלאות מצטרף לקודם
  };
  for (const id of ids) {
    const t = table(id); if (!t) continue;
    const keys = new Set(schema.foreignKeys.flatMap(k => k.child === id ? k.columns.map(p => p.left) : k.parent === id ? k.columns.map(p => p.right) : []));
    const main = t.columns.filter(c => c.isKey || keys.has(c.name) || used.has(keyOf(id, c.name)) || report.fields.some(f => f.table === id && f.column === c.name)), shownColumns = allColumns.has(id) ? t.columns : main;
    const card = el("div", { className: "tcard" + (plan.unlinked.includes(id) ? " alone" : "") }, el("h3", { textContent: tableName(id) }), ...shownColumns.map(c => {
      const cell = el("div", { className: "col", draggable: true, textContent: fieldName(id, c.name), title: "גוררים אל שדה בטבלה אחרת כדי לקשר" });
      cell.ondragstart = e => { linkDrag = { table: id, column: c.name }; e.dataTransfer.effectAllowed = "link"; e.dataTransfer.setData("text/plain", c.name); };
      cell.ondragend = () => { linkDrag = null; clearDrop(); };
      cell.ondragover = e => { if (linkDrag && linkDrag.table !== id) { e.preventDefault(); e.stopPropagation(); e.dataTransfer.dropEffect = "link"; clearDrop(); cell.classList.add("over"); } };
      cell.ondrop = e => { if (!linkDrag) return; e.preventDefault(); e.stopPropagation(); const from = linkDrag; linkDrag = null; clearDrop(); drop(id, c.name, from); };
      cells.set(keyOf(id, c.name), cell); return cell;
    }), main.length < t.columns.length ? button(allColumns.has(id) ? "פחות שדות" : `כל השדות (${t.columns.length})`, () => { allColumns.has(id) ? allColumns.delete(id) : allColumns.add(id); drawPanel(); }, { className: "small" }) : null);
    card.onscroll = () => lines(); canvas.append(card);
  }
  const lines = () => {
    const box = canvas.getBoundingClientRect(); if (!box.width) return;
    svg.replaceChildren(...plan.steps.flatMap(s => s.columns.map(p => {
      const [a, b] = [cells.get(keyOf(s.left, p.left)), cells.get(keyOf(s.right, p.right))]; if (!a || !b) return null;
      // גובה הקו נשאר בתוך הכרטיס גם כששדה נגלל החוצה
      const point = e => { const c = e.closest(".tcard").getBoundingClientRect(), x = e.getBoundingClientRect(); return { l: c.left - box.left, r: c.right - box.left, y: Math.min(Math.max(x.top + x.height / 2, c.top + 10), c.bottom - 6) - box.top }; };
      const m = point(a), n = point(b), left = n.r <= m.l, right = n.l >= m.r, x1 = left ? m.l : m.r, x2 = left ? n.r : right ? n.l : n.r, bend = left ? -35 : 35;
      const path = document.createElementNS("http://www.w3.org/2000/svg", "path"); path.setAttribute("d", `M${x1},${m.y} C${x1 + bend},${m.y} ${x2 + (left || right ? -bend : bend)},${n.y} ${x2},${n.y}`); return path;
    })).filter(Boolean));
  };
  canvas.append(svg); new ResizeObserver(lines).observe(canvas);
  return canvas;
}
const isSaved = key => key?.startsWith("קישור שמור: ");
async function saveLink(s) {
  const d = plainWords(); d.links.push({ left: s.left, right: s.right, columns: s.columns });
  report.links = report.links.map(l => samePair(l, s.left, s.right) ? { ...l, columns: null } : l); // מעכשיו הקישור מגיע מהמבנה
  await saveWords(d, true);
}
async function removeSavedLink(s) {
  const key = schema.foreignKeys.find(k => k.name === s.foreignKey), same = (x, y) => x.length === y.length && x.every(p => y.some(q => p.left === q.left && p.right === q.right)), flip = c => c.map(p => ({ left: p.right, right: p.left }));
  const d = plainWords(); d.links = d.links.filter(l => !((l.left === key.child && l.right === key.parent && same(l.columns, key.columns)) || (l.left === key.parent && l.right === key.child && same(flip(l.columns), key.columns))));
  report.links = report.links.map(l => l.foreignKey === s.foreignKey ? { ...l, foreignKey: null } : l);
  await saveWords(d, true);
}
const samePair = (l, a, b) => (l.left === a && l.right === b) || (l.left === b && l.right === a);
function setLink(a, b, change) {
  const old = report.links.find(l => samePair(l, a, b));
  report.links = report.links.filter(l => l !== old);
  // הזוגות נשמרים לפי הכיוון שמוצג עכשיו
  report.links.push({ foreignKey: null, columns: null, type: "left", ...old, ...(old && old.left !== a && old.columns ? { columns: old.columns.map(p => ({ left: p.right, right: p.left })) } : {}), left: a, right: b, ...change });
  changed({ replan: true });
}
function pairEditor(a, b, pairs) {
  const cols = id => [["", "בחירת שדה"], ...(table(id)?.columns || []).map(c => [c.name, fieldName(id, c.name)])];
  const update = () => setLink(a, b, { foreignKey: null, columns: pairs });
  return el("div", { className: "grow" }, ...pairs.map((p, i) => el("div", { className: "row" }, select(cols(a), p.left, v => { p.left = v; update(); }, `שדה מתוך ${a}`), "=", select(cols(b), p.right, v => { p.right = v; update(); }, `שדה מתוך ${b}`),
    pairs.length > 1 ? button("✕", () => { pairs.splice(i, 1); update(); }, { ariaLabel: "הסרת זוג" }) : null)), button("שדה קישור נוסף", () => { pairs.push({ left: "", right: "" }); update(); }, { className: "small" }));
}
/** ל-CTE אין מפתח זר, אבל בדרך כלל השדות שלו נקראים כמו בטבלה. השדות האלה הם הצעה, ולא נבחרים לבד. */
function sameNames(a, b) {
  const [x, y] = [table(a), table(b)]; if (!x?.cte && !y?.cte) return null;
  const common = x.columns.filter(c => y.columns.some(d => d.name.toLowerCase() === c.name.toLowerCase())).map(c => ({ left: c.name, right: y.columns.find(d => d.name.toLowerCase() === c.name.toLowerCase()).name, key: c.isKey || y.columns.some(d => d.isKey && d.name.toLowerCase() === c.name.toLowerCase()) }));
  const pairs = common.some(p => p.key) ? common.filter(p => p.key) : common; if (!pairs.length || pairs.length > 8) return null;
  return button(`קישור לפי ${pairs.map(p => p.left).join(", ")}`, () => setLink(a, b, { columns: pairs.map(({ left, right }) => ({ left, right })), foreignKey: null }), { className: "small", title: "השדות שיש להם אותו שם בשני הצדדים" });
}
function linksPanel() {
  if (!report.fields.length) return [hint("אחרי שבוחרים שדות משתי טבלאות, הקישור ביניהן יופיע כאן.")];
  const out = [];
  if (planError) out.push(el("p", { className: "notice error", textContent: planError }));
  if (!plan) return out;
  if (!plan.steps.length && !plan.unlinked.length) out.push(hint("כל השדות מאותה טבלה, ולכן אין צורך בקישור."));
  for (const w of plan.warnings) out.push(el("p", { className: "notice", textContent: w }));
  if (plan.steps.length || plan.unlinked.length) out.push(hint("גוררים שדה מטבלה אחת אל שדה בטבלה אחרת כדי לקשר ביניהן. טבלה במסגרת מקווקוות עוד לא מקושרת."), linkCanvas());
  for (const s of plan.steps) {
    const choice = report.links.find(l => samePair(l, s.left, s.right)), manual = !!choice?.columns;
    const pairs = manual ? (choice.left === s.left ? choice.columns : choice.columns.map(p => ({ left: p.right, right: p.left }))) : null;
    const options = [...s.options.map(k => [k.name, isSaved(k.name) ? k.name : `מפתח ${k.name}`]), ["", "שדות קישור שנבחרו ידנית"]], cross = s.type === "cross";
    out.push(el("div", { className: "item" },
      el("span", { className: "grow" }, el("strong", {}, el("bdi", { textContent: tableName(s.left) }), " ↔ ", el("bdi", { textContent: tableName(s.right) })), " ", s.addedAutomatically ? el("span", { className: "badge", textContent: "טבלת ביניים" }) : null, " ",
        el("span", { className: "type", textContent: s.columns.map(p => `${p.left} = ${p.right}`).join(", ") })),
      cross ? null : select(options, manual ? "" : s.foreignKey, v => v ? setLink(s.left, s.right, { foreignKey: v, columns: null }) : setLink(s.left, s.right, { foreignKey: null, columns: s.columns.map(p => ({ ...p })) }), "מפתח הקישור"),
      select([["left", "גם שורות בלי התאמה"], ["inner", "רק שורות עם התאמה"], ["cross", "בלי קישור: כל שורה מול כל השורות"]].filter(([v]) => v !== "left" && v !== "inner" || !cross || s.options.length || choice?.columns), s.type, v => setLink(s.left, s.right, { type: v, ...(v === "cross" ? { columns: null, foreignKey: null } : {}) }), "סוג הקישור"),
      cross ? button("ביטול", () => { report.links = report.links.filter(l => l !== choice); changed({ replan: true }); }, { className: "small" }) : null,
      manual && me.isAdmin && !cross ? button("שמירה לכל הדוחות", guard(() => saveLink(s)), { className: "small", title: "הקישור יופיע מעכשיו כמו מפתח רגיל, בכל הדוחות" }) : null,
      isSaved(s.foreignKey) && me.isAdmin ? button("מחיקת הקישור השמור", guard(() => removeSavedLink(s)), { className: "small" }) : null,
      manual && !cross ? pairEditor(s.left, s.right, pairs) : null));
  }
  const joined = [plan.root, ...plan.steps.map(s => s.right)];
  for (const t of plan.unlinked) {
    const pending = report.links.find(l => l.columns && (l.left === t || l.right === t));
    const other = pending ? (pending.right === t ? pending.left : pending.right) : joined[0];
    out.push(el("div", { className: "item" }, el("span", { className: "grow" }, el("strong", { textContent: tableName(t) }), " אין מפתח שמקשר לשאר הטבלאות. גוררים שדה בין הכרטיסים, או בוחרים שדות קישור:"),
      select(joined.map(j => [j, tableName(j)]), other, v => { report.links = report.links.filter(l => l !== pending); setLink(v, t, { columns: [{ left: "", right: "" }] }); }, "טבלה לקישור"),
      sameNames(other, t), pairEditor(other, t, pending ? (pending.left === other ? pending.columns : pending.columns.map(p => ({ left: p.right, right: p.left }))) : [{ left: "", right: "" }]), button("להשאיר בלי קישור", () => setLink(other, t, { columns: null, foreignKey: null, type: "cross" }), { className: "small", title: "כל שורה מול כל השורות. מתאים לטבלה עם שורה אחת או מעט שורות" })));
  }
  return out;
}

// ---- רשימה דואלית: מעבירים פריטים מצד לצד ----
/** options: [{value, label}]. ordered: אפשר גם לקבוע את הסדר של מה שנבחר. onchange מקבל את הערכים שנבחרו. */
function dualList(options, chosen, onchange, { ordered = false, names = ["לא נבחרו", "נבחרו"], label = "" } = {}) {
  let picked = [...chosen]; const text = new Map(options.map(o => [o.value, o.label || o.value]));
  const q = el("input", { type: "search", placeholder: "חיפוש", ariaLabel: `חיפוש ב${label || "רשימה"}` }), left = el("select", { multiple: true, size: 9, ariaLabel: `${label} ${names[0]}` }), right = el("select", { multiple: true, size: 9, ariaLabel: `${label} ${names[1]}` }), count = [el("span"), el("span")];
  const marked = s => [...s.selectedOptions].map(o => o.value);
  const draw = (keep = []) => {
    const w = q.value.trim().toLowerCase(), has = new Set(picked), rest = options.filter(o => !has.has(o.value)), found = rest.filter(o => `${text.get(o.value)} ${o.value}`.toLowerCase().includes(w));
    left.replaceChildren(...found.map(o => el("option", { value: o.value, textContent: text.get(o.value) }))); right.replaceChildren(...picked.map(v => el("option", { value: v, textContent: text.get(v) || v, selected: keep.includes(v) })));
    count[0].textContent = `${names[0]} (${w ? `${found.length} מתוך ` : ""}${rest.length})`; count[1].textContent = `${names[1]} (${picked.length})`;
  };
  const set = (next, keep) => { picked = next; draw(keep); onchange([...picked]); };
  const add = () => { const m = marked(left); if (m.length) set([...picked, ...m], m); }, remove = () => { const m = new Set(marked(right)); if (m.size) set(picked.filter(v => !m.has(v))); };
  const shift = by => { const m = new Set(marked(right)), next = [...picked], order = by < 0 ? next.keys() : [...next.keys()].reverse(); for (const i of [...order]) { const j = i + by; if (m.has(next[i]) && j >= 0 && j < next.length && !m.has(next[j])) [next[i], next[j]] = [next[j], next[i]]; } set(next, [...m]); };
  left.ondblclick = add; right.ondblclick = remove; left.onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); add(); } }; right.onkeydown = e => { if (e.key === "Delete" || e.key === "Enter") { e.preventDefault(); remove(); } }; q.oninput = () => draw();
  draw();
  return el("div", { className: "dual" }, el("div", {}, count[0], q, left), el("div", { className: "between" }, button("הוספה ←", add, { className: "small", title: "גם בלחיצה כפולה" }), button("→ הסרה", remove, { className: "small" }), button("הכול ←", () => set([...picked, ...[...left.options].map(o => o.value)]), { className: "small", title: "כל מה שמוצג עכשיו" }), button("ניקוי", () => set([]), { className: "small" }), ordered ? button("↑", () => shift(-1), { className: "small", ariaLabel: "הזזה למעלה" }) : null, ordered ? button("↓", () => shift(1), { className: "small", ariaLabel: "הזזה למטה" }) : null), el("div", {}, count[1], right));
}
/** בחירת השדות של הדוח ברשימה דואלית, במקום לסמן אותם אחד אחד */
function fieldsDialog() {
  const own = [...new Set(report.fields.map(f => f.table).filter(Boolean))], near = new Set(schema.foreignKeys.flatMap(k => own.includes(k.child) ? [k.parent] : own.includes(k.parent) ? [k.child] : []));
  const order = t => own.includes(t.id) ? 0 : near.has(t.id) ? 1 : 2, tables = [...schema.tables].sort((a, b) => order(a) - order(b)), key = (t, c) => JSON.stringify([t, c]);
  // שדה מחושב, או שדה שמופיע פעמיים, נשמר לפי המזהה שלו
  const items = new Map(); let picked = report.fields.map(f => { const k = f.table && ![...items.values()].some(x => x.table === f.table && x.column === f.column) ? key(f.table, f.column) : f.uid; items.set(k, f); return k; });
  let current = own[0] || tables[0]?.id || ""; const holder = el("div");
  const via = new Map(); // התיאור של קוד, והטבלה שהוא נבחר ממנה
  const draw = () => { const t = table(current), own = (t?.columns || []).flatMap(c => { const x = { value: key(t.id, c.name), label: fieldName(t.id, c.name) }, n = codeName(t, c); if (!n) return [x]; const k = key(n.table.id, n.column.name); if (!via.has(k)) via.set(k, t.id); return [x, { value: k, label: codeTitle(n) }]; });
    holder.replaceChildren(dualList([...own, ...picked.filter(k => !own.some(o => o.value === k)).map(k => { const f = items.get(k); const [a, b] = f ? [f.table, f.column] : JSON.parse(k); return { value: k, label: f ? title(f) + (f.table ? ` (${short(f.table)})` : "") : `${fieldName(a, b)}, ${short(a)}` }; })], picked, v => {
    // מה שהוסר ושייך לטבלה אחרת לא צריך לחזור לרשימה של הטבלה הזו
    const gone = picked.filter(k => !v.includes(k) && (!t || !k.startsWith(`["${t.id}"`))); for (const k of v) if (!picked.includes(k) && via.has(k) && own.some(o => o.value === k)) via.set(k, t.id === JSON.parse(k)[0] ? null : t.id); picked = v; if (gone.length) draw();
  }, { ordered: true, names: ["שדות בטבלה", "שדות בדוח"], label: "שדות" })); };
  draw();
  dialog("בחירת שדות", "אישור", [labeled("טבלה", select(tables.map(t => [t.id, tableName(t.id) + (order(t) === 1 ? " - מקושרת" : "")]), current, v => { current = v; draw(); })), holder], () => {
    const next = picked.map(k => { if (items.has(k)) return items.get(k); const [t, c] = JSON.parse(k); return { uid: uid(), table: t, column: c, header: "", aggregate: "none", format: {}, functions: [], via: via.get(k) || null }; });
    for (const f of report.fields.filter(f => !next.includes(f))) dropField(f);
    report.fields = next; changed({ replan: true });
  });
}

// ---- סינון ----
const MONTHS = ["ינואר", "פברואר", "מרץ", "אפריל", "מאי", "יוני", "יולי", "אוגוסט", "ספטמבר", "אוקטובר", "נובמבר", "דצמבר"];
/** חודש ושנה בשתי רשימות. הערך נשלח רק כששתיהן נבחרו: בחירת חודש בלי שנה בוחרת את השנה הנוכחית. */
function monthInput(value, onchange, label) {
  let [year, month] = /^\d{4}-\d{2}/.test(value || "") ? value.split("-") : ["", ""]; const now = new Date().getFullYear(), years = Array.from({ length: 33 }, (_, i) => String(now + 2 - i)); if (year && !years.includes(year)) years.push(year);
  const send = () => onchange(month && year ? `${year}-${month}` : "");
  const y = select([["", "שנה"], ...years.map(x => [x, x])], year, v => { year = v; send(); }, `${label}, שנה`);
  const m = select([["", "חודש"], ...MONTHS.map((t, i) => [String(i + 1).padStart(2, "0"), `${String(i + 1).padStart(2, "0")} ${t}`])], (month || "").slice(0, 2), v => { month = v; if (v && !year) y.value = year = String(now); if (!v) y.value = year = ""; send(); }, `${label}, חודש`);
  return el("span", { className: "month" }, m, "/", y);
}
function valueInput(kind, value, onchange, label) {
  if (kind === "month") return monthInput(value, onchange, label);
  if (kind === "boolean") return select([["", "בחירה"], ["true", "כן"], ["false", "לא"]], value, onchange, label);
  const i = el("input", { type: kind === "date" ? "date" : numeric(kind) ? "number" : "text", value: value || "", ariaLabel: label });
  if (kind === "decimal") i.step = "any";
  i.onchange = () => onchange(i.value);
  return i;
}
/** מספר שמייצג תאריך: לפי ההגדרה הכללית, או לפי מאפייני השדה בדוח */
/** שנה וחודש ששמורים בשני שדות של אותה טבלה, כמו year1 ו-month1. מחזיר זוגות [חודש, שנה]. */
function monthPairs(t) {
  const M = /month|hodesh|chodesh|חודש/i, Y = /year|shana|שנה/i, plain = c => ["integer", "decimal", "text"].includes(c.kind) && (c.numberDate || "none") === "none", names = c => [c.name, describe(t.id, c.name)].filter(Boolean), rest = (c, re) => names(c).filter(x => re.test(x)).map(x => x.replace(re, "").toLowerCase());
  return (t?.columns || []).filter(c => plain(c) && rest(c, M).length && !rest(c, Y).length).map(c => [c, t.columns.find(y => y !== c && plain(y) && !rest(y, M).length && rest(y, Y).some(r => rest(c, M).includes(r)))]).filter(([, y]) => y);
}
const pairName = (t, m, y) => `חודש ושנה (${short(t)}.${m}, ${y})`;
const numberDate = f => { if (f.yearColumn) return "yearMonth"; const own = report.fields.find(x => x.table === f.table && x.column === f.column)?.format.numberDate; return (own && own !== "none" ? own : column(f)?.numberDate) || "none"; };
const inputKind = f => ({ yearMonth: "month", yearMonthDay: "date" })[numberDate(f)] || column(f)?.kind || "text";
const GROUP_MODES = [["all", "כל התנאים מתקיימים (וגם)"], ["any", "לפחות אחד מהתנאים מתקיים (או)"], ["none", "אף אחד מהתנאים לא מתקיים"]];
const groupMode = id => report.filterGroups.find(g => g.id === id)?.mode || "all";
function setGroupMode(id, mode) { const g = report.filterGroups.find(g => g.id === id); if (g) g.mode = mode; else report.filterGroups.push({ id, parent: 0, mode }); changed(); }
const childGroups = id => report.filterGroups.filter(g => g.id !== 0 && g.parent === id);
/** כל הקבוצות לפי סדר התצוגה, עם מספר כמו 1.2 ועם העומק שלהן */
const groupList = (id = 0, prefix = "", depth = 1) => childGroups(id).flatMap((g, i) => [{ g, number: `${prefix}${i + 1}`, depth }, ...groupList(g.id, `${prefix}${i + 1}.`, depth + 1)]);
const MAX_GROUP_DEPTH = 10;
function addGroup(parent, filter = null) {
  const id = Math.max(0, ...report.filterGroups.map(g => g.id)) + 1; report.filterGroups.push({ id, parent, mode: groupMode(parent) === "any" ? "all" : "any" });
  if (filter) filter.group = id; changed();
}
function removeGroup(id, keep) {
  const parent = report.filterGroups.find(g => g.id === id).parent;
  if (!keep) for (const g of childGroups(id)) removeGroup(g.id, false);
  if (keep) { for (const g of childGroups(id)) g.parent = parent; for (const f of report.filters) if ((f.group || 0) === id) f.group = parent; }
  else report.filters = report.filters.filter(f => (f.group || 0) !== id);
  report.filterGroups = report.filterGroups.filter(g => g.id !== id);
}
function filtersPanel() {
  const all = report.fields.filter(f => f.table && !f.calc && !f.script && !f.formula).map(f => ({ table: f.table, column: f.column }));
  const tables = [...new Set([...all.map(f => f.table), ...report.filters.map(f => f.table)])];
  const options = tables.flatMap(t => [...monthPairs(table(t)).map(([m, y]) => [JSON.stringify([t, m.name, y.name]), pairName(t, m.name, y.name)]), ...(table(t)?.columns || []).map(c => [JSON.stringify([t, c.name]), describe(t, c.name) ? `${describe(t, c.name)} (${short(t)}.${c.name})` : `${short(t)}.${c.name}`])]);
  const groups = groupList(), places = [["0", "ברמה הראשית"], ...groups.map(x => [String(x.g.id), `בקבוצה ${x.number}`])];
  const row = f => {
    const i = report.filters.indexOf(f), kind = inputKind(f), none = f.operator === "isEmpty" || f.operator === "isNotEmpty";
    const ops = Object.entries(OPERATORS).filter(([k]) => kind === "text" || (k !== "contains" && k !== "startsWith")).filter(([k]) => kind !== "boolean" || !/greater|less/i.test(k));
    const from = select([["", "ערך קבוע"], ...report.parameters.map(p => [p.name, `פרמטר: ${p.label || p.name}`]), ...sharedList.filter(s => !report.parameters.some(p => sameText(p.name, s.name))).map(s => ["s:" + s.name, `פרמטר קבוע: ${s.label || s.name}`]), ["+", "פרמטר חדש…"]], f.parameter || "", v => { f.parameter = v === "+" ? newParameterFor(f) : v.startsWith("s:") ? addShared(v.slice(2)).name : v || null; changed(); }, "מקור הערך");
    // טווח הוא שני תנאים שחייבים להתקיים יחד, ולכן בתוך "או" הם מקבלים קבוצה משלהם
    const range = () => {
      const about = describe(f.table, f.column) || f.column, [a, b] = newRange(plainName(about), about, kind); let group = f.group || 0;
      if (groupMode(group) !== "all") { const id = Math.max(0, ...report.filterGroups.map(g => g.id)) + 1; report.filterGroups.push({ id, parent: group, mode: "all" }); group = id; }
      report.filters.splice(i, 1, { ...f, group, operator: "greaterOrEqual", value: "", parameter: a }, { ...f, group, operator: "lessOrEqual", value: "", parameter: b });
    };
    return el("div", { className: "item" + (f.disabled ? " inactive" : "") }, activeBox(f, "התנאי פעיל", true), select(options, JSON.stringify(f.yearColumn ? [f.table, f.column, f.yearColumn] : [f.table, f.column]), v => { [f.table, f.column, f.yearColumn = null] = JSON.parse(v); f.operator = "equal"; f.value = ""; changed({ replan: true }); }, "שדה"),
      select([...ops, ...(kind === "boolean" || kind === "other" ? [] : [["range", "בטווח מ-עד (פרמטרים)"]])], f.operator, v => { if (v === "range") range(); else f.operator = v; changed(); }, "תנאי"), none ? null : from,
      none || f.parameter ? null : valueInput(kind, ["month", "date"].includes(kind) && column(f)?.kind !== "date" && !/-/.test(f.value || "") ? "" : f.value, v => { f.value = v; changed(); }, "ערך"),
      groups.length ? select(places, String(f.group || 0), v => { f.group = Number(v); changed(); }, "המקום של התנאי") : null,
      button("✕", () => { report.filters.splice(i, 1); changed({ replan: true }); }, { ariaLabel: "הסרת הסינון" }));
  };
  const add = (id, depth) => el("div", { className: "row" }, button("הוספת תנאי", () => { report.filters.push({ ...all[0], operator: "equal", value: "", parameter: null, group: id }); changed(); }, { disabled: !all.length }),
    button("הוספת קבוצה", () => addGroup(id), { disabled: !all.length || depth >= MAX_GROUP_DEPTH, title: "תנאים בתוך סוגריים, עם חיבור משלהם" }));
  const content = (id, depth) => [...report.filters.filter(f => (f.group || 0) === id).map(row), ...childGroups(id).map(g => {
    const number = groups.find(x => x.g === g).number, inside = () => groupList(g.id).map(x => x.g.id).concat(g.id), count = () => report.filters.filter(f => inside().includes(f.group || 0)).length;
    return el("fieldset", { className: "conditions" }, el("legend", { textContent: `קבוצה ${number}` }), el("div", { className: "row" }, select(GROUP_MODES, g.mode, v => setGroupMode(g.id, v), `החיבור בקבוצה ${number}`),
      button("פירוק הקבוצה", () => { removeGroup(g.id, true); changed(); }, { className: "small", title: "התנאים נשארים ועוברים רמה אחת החוצה" }),
      button("✕", () => { if (count() && !confirm("למחוק את הקבוצה עם כל התנאים שבה?")) return; removeGroup(g.id, false); changed({ replan: true }); }, { className: "small", ariaLabel: `מחיקת קבוצה ${number}` })), ...content(g.id, depth + 1));
  }), add(id, depth)];
  return [hint("תנאי בלי סימון, או תנאי שהפרמטר שלו נשאר ריק בהרצה, לא מופעל, וקבוצה שלא נשארו בה תנאים לא מסננת."), report.filters.length + report.filterGroups.length > 1 || groupMode(0) !== "all" ? labeled("איך מחברים את התנאים", select(GROUP_MODES, groupMode(0), v => setGroupMode(0, v))) : "", ...content(0, 0)];
}

// ---- פרמטרים ----
const RELATIVE = [["today", "היום"], ["yesterday", "אתמול"], ["monthStart", "תחילת החודש"], ["monthEnd", "סוף החודש"], ["lastMonthStart", "תחילת החודש הקודם"], ["lastMonthEnd", "סוף החודש הקודם"], ["yearStart", "תחילת השנה"]];
const RELATIVE_MONTHS = [["monthStart", "החודש"], ["lastMonthStart", "החודש הקודם"], ["yearStart", "ינואר השנה"]];
/** ערך ברירת המחדל כמו שהוא יוצג בשדה, אחרי חישוב של תאריך יחסי */
function defaultValue(p) {
  if ((p.kind !== "date" && p.kind !== "month") || !name(RELATIVE, p.default)) return p.default || "";
  const n = new Date(), y = n.getFullYear(), m = n.getMonth(), d = n.getDate();
  const x = { today: [y, m, d], yesterday: [y, m, d - 1], monthStart: [y, m, 1], monthEnd: [y, m + 1, 0], lastMonthStart: [y, m - 1, 1], lastMonthEnd: [y, m, 0], yearStart: [y, 0, 1] }[p.default], r = new Date(...x);
  return p.kind === "month" ? `${r.getFullYear()}-${String(r.getMonth() + 1).padStart(2, "0")}` : `${r.getFullYear()}-${String(r.getMonth() + 1).padStart(2, "0")}-${String(r.getDate()).padStart(2, "0")}`;
}
const valueOf = p => values[p.name] ?? defaultValue(p);
// ---- הערכים מההרצה האחרונה, שנשמרים במסד לכל משתמש ----
/** keep: האם הטבלה קיימת במסד. null: עוד לא ידוע. "failed": השמירה נכשלה, ולא מנסים שוב עד שהדוח נפתח מחדש */
let recalling = null, keep = null, recalledAt = null;
const valuesUrl = r => `/api/values/${r.id}?database=${encodeURIComponent(r.database || "")}`;
function recall(r) {
  keep = recalledAt = null; if (!r.id) return;
  const mine = recalling = json(valuesUrl(r)).then(v => {
    if (report !== r) return; keep = v.enabled; recalledAt = v.at;
    for (const [k, x] of Object.entries(v.values)) { const p = r.parameters.find(p => p.name.toLowerCase() === k.toLowerCase()); if (p && values[p.name] === undefined) values[p.name] = x ?? ""; }
  }, () => {}).finally(() => { if (recalling === mine) recalling = null; }); // בלי מסד אין מה להציע, והשגיאה תופיע בהרצה
}
/** רק מה ששונה מברירת המחדל, כדי ש"החודש" ימשיך להיות החודש הנוכחי גם בהרצה הבאה */
const chosenValues = () => Object.fromEntries(report.parameters.filter(p => values[p.name] !== undefined && values[p.name] !== defaultValue(p)).map(p => [p.name, values[p.name]]));
async function remember() {
  if (!report.id || outer || keep === false || keep === "failed" || !report.parameters.length) return;
  try { keep = (await json(valuesUrl(report), chosenValues(), { method: "PUT" })).saved; } catch (e) { keep = "failed"; showError(e.message); }
}
/** השורה שמתחת לפרמטרים בחלון ההרצה */
function rememberRow(wanted) {
  if (!wanted.length || outer) return null; const parts = [];
  if (Object.keys(chosenValues()).length) parts.push(button("חזרה לערכי ברירת המחדל", () => { for (const p of wanted) delete values[p.name]; $("dialog").close(); startRun(true); }, { className: "small" }));
  if (report.id && keep === false && me.isAdmin) parts.push(button("לזכור ערכים אחרונים במסד…", async () => {
    if (!confirm(`תיווצר במסד ${databaseName(database)} הטבלה dbo.Report_params, ובה יישמרו הערכים האחרונים של כל משתמש בכל דוח. זו הטבלה היחידה שהתוכנה כותבת אליה. ליצור?`)) return;
    try { await call("/api/values", { database }); keep = true; $("dialog").close(); startRun(true); } catch (e) { $("dlgError").textContent = e.message; $("dlgError").hidden = false; }
  }, { className: "small" }));
  return el("div", {}, recalledAt ? hint(`הערכים הם מההרצה האחרונה שלך, ${new Date(recalledAt).toLocaleString("he-IL", { dateStyle: "short", timeStyle: "short" })}.`) : "", el("div", { className: "row" }, ...parts));
}
/** השמות שמופיעים בשאילתה הערוכה אחרי @, בלי אלה שבתוך מחרוזות והערות */
function sqlParameters(sql) {
  const names = [...sql.matchAll(/--[^\n]*|\/\*[\s\S]*?\*\/|'(?:[^']|'')*'|"(?:[^"]|"")*"|\[(?:[^\]]|\]\])*\]|(?<![@\p{L}\p{N}_])@([\p{L}_][\p{L}\p{N}_]*)/gu)].map(m => m[1]).filter(Boolean);
  return names.filter((n, i) => names.findIndex(x => x.toLowerCase() === n.toLowerCase()) === i);
}
/** בסקריפט, מה שהוגדר ב-DECLARE הוא משתנה ולא פרמטר, וגם שם של ארגומנט ב-EXEC */
function scriptParameters(sql) {
  const starts = /^(SELECT|INSERT|UPDATE|DELETE|MERGE|SET|DECLARE|IF|WHILE|BEGIN|END|RETURN|PRINT|RAISERROR|THROW|EXEC|EXECUTE|CREATE|ALTER|DROP|TRUNCATE|OPEN|FETCH|CLOSE|DEALLOCATE|WITH|WAITFOR|GOTO|BREAK|CONTINUE|ELSE|GO|;)$/i;
  const t = [...sql.matchAll(/--[^\n]*|\/\*[\s\S]*?\*\/|'(?:[^']|'')*'|"(?:[^"]|"")*"|\[(?:[^\]]|\]\])*\]|[\p{L}\p{N}_@#$]+|\S/gu)].map(m => m[0]).filter(x => !x.startsWith("--") && !x.startsWith("/*"));
  const declared = new Set(), used = []; let depth = 0, inDeclare = false, inExec = false;
  t.forEach((x, i) => {
    if (x === "(") depth++; else if (x === ")") depth--;
    else if (starts.test(x) && (!depth || !inDeclare)) { inDeclare = /^DECLARE$/i.test(x); inExec = /^EXEC(UTE)?$/i.test(x); }
    else if (/^@[\p{L}_]/u.test(x)) { if (inDeclare && !depth && /^(,|DECLARE)$/i.test(t[i - 1])) declared.add(x.toLowerCase()); else if (!(inExec && t[i + 1] === "=" && !/^EXEC(UTE)?$/i.test(t[i - 1]))) used.push(x.slice(1)); }
  });
  return used.filter((n, i) => !declared.has(`@${n.toLowerCase()}`) && used.findIndex(x => x.toLowerCase() === n.toLowerCase()) === i);
}
const writtenParameters = () => report.sql !== null ? report.batch ? scriptParameters(report.sql) : sqlParameters(report.sql) : sentCtes().flatMap(c => sqlParameters(c.sql)).filter((n, i, all) => all.findIndex(x => x.toLowerCase() === n.toLowerCase()) === i);
const undefinedParameters = () => writtenParameters().filter(n => !report.parameters.some(p => p.name.toLowerCase() === n.toLowerCase()));
const defineParameters = names => { for (const n of names) if (sharedOf(n)) addShared(n); else report.parameters.push({ name: n, label: null, kind: guessKind(n), default: null, required: false }); };
/** ניחוש סוג לפי השם. אפשר לשנות אותו במסך הפרמטרים. */
const guessKind = n => /month|period|חודש|תקופה/i.test(n) ? "month" : /date|from|until|תאריך|^מ?עד|^to$/i.test(n) ? "date" : /(id|count|year|number|qty|quantity)$|^(מספר|שנה|כמות)/i.test(n) ? "integer" : /amount|total|price|sum|סכום|מחיר/i.test(n) ? "decimal" : "text";
function newParameterFor(f) {
  const base = describe(f.table, f.column) || f.column, op = { greater: "מ", greaterOrEqual: "מ", less: "עד ", lessOrEqual: "עד " }[f.operator] || "";
  const plain = (op.trim() + "_" + base).replace(/[^\p{L}\p{N}_]+/gu, "_").replace(/^_+|_+$/g, "").replace(/^(?=\p{N})/u, "_") || "param"; let n = plain;
  for (let i = 2; report.parameters.some(p => p.name.toLowerCase() === n.toLowerCase()); i++) n = `${plain}_${i}`;
  report.parameters.push({ name: n, label: op === "מ" ? `${base} מ-` : op + base, kind: inputKind(f), default: f.value || null, required: false });
  return n;
}
const sameText = (a, b) => a?.toLowerCase() === b?.toLowerCase();

// ---- פרמטרים קבועים: מוגדרים פעם אחת, ומסמנים אותם בכל דוח ----
let sharedList = [];
const sharedOf = name => sharedList.find(p => sameText(p.name, name));
const isShared = p => !!p?.shared && !!sharedOf(p.name);
/** הפרמטר יחד עם הצד השני שלו, אם הוא חלק מטווח */
const withPair = (p, list) => p.rangeStart ? [list.find(q => sameText(q.name, p.rangeStart)), p].filter(Boolean) : [p, ...list.filter(q => sameText(q.rangeStart, p.name))];
function setShared(list) { sharedList = list; for (const p of report?.parameters || []) if (isShared(p)) Object.assign(p, structuredClone(sharedOf(p.name))); }
const saveShared = async list => { setShared(await json("/api/parameters", list.map(p => ({ ...p, shared: true })), { method: "PUT" })); shell?.refreshOthers(window); };
const deleteShared = async name => { setShared(await json(`/api/parameters/${encodeURIComponent(name)}`, undefined, { method: "DELETE" })); shell?.refreshOthers(window); };
/** מסמן פרמטר קבוע בדוח. פרמטר רגיל באותו שם מקבל את ההגדרה הקבועה, והקישורים שלו נשארים. */
function addShared(name) {
  for (const s of withPair(sharedOf(name), sharedList)) { const copy = structuredClone(s), old = report.parameters.find(p => sameText(p.name, s.name)); if (old) Object.assign(old, copy, { name: old.name }); else report.parameters.push(copy); }
  return report.parameters.find(p => sameText(p.name, name));
}
function removeParameter(p) {
  report.parameters = report.parameters.filter(q => q !== p); for (const q of report.parameters) if (q.rangeStart === p.name) q.rangeStart = null;
  report.filters.forEach(f => { if (f.parameter === p.name) f.parameter = null; });
  report.procedure?.arguments.forEach(a => { if (a.parameter === p.name) a.parameter = null; });
}
function sharedSection() {
  if (!sharedList.length) return me.isAdmin ? [hint("פרמטר שמשתמשים בו בהרבה דוחות, למשל חברה או חודש, אפשר לסמן במאפיינים שלו כפרמטר קבוע. הוא יופיע כאן בכל הדוחות.")] : [];
  return [el("h3", { className: "category", textContent: "פרמטרים קבועים" }), hint("קיימים בכל הדוחות. מסמנים את אלה שהדוח הזה צריך."), ...sharedList.filter(s => !s.rangeStart).map(s => {
    const mine = report.parameters.find(p => p.shared && sameText(p.name, s.name)), range = sharedList.some(q => sameText(q.rangeStart, s.name));
    const box = el("input", { type: "checkbox", checked: !!mine }); box.onchange = () => {
      if (box.checked) { const p = addShared(s.name); changed(); return offerLink(p); }
      const pair = withPair(mine, report.parameters);
      if (pair.some(p => linksOf(p).length) && !confirm(`הפרמטר ${s.label || s.name} מקושר. להוריד אותו מהדוח, יחד עם הקישור?`)) { box.checked = true; return; }
      for (const p of pair) { report.filters = report.filters.filter(f => !sameText(f.parameter, p.name)); removeParameter(p); } changed({ replan: true });
    };
    return el("div", { className: "item" }, el("label", { className: "c grow" }, box, el("strong", { textContent: s.label || s.name }), " ", el("span", { className: "type", textContent: [s.label && s.name, KINDS[s.kind], range && "טווח מ-עד", s.multiple && "כמה ערכים"].filter(Boolean).join(", ") })),
      me.isAdmin ? button("✕", guard(async () => { if (!confirm(`למחוק את הפרמטר הקבוע ${s.label || s.name} מהרשימה של כולם? דוחות שכבר משתמשים בו ימשיכו לעבוד, והוא יהיה בהם פרמטר רגיל.`)) return; await deleteShared(s.name); changed(); }), { className: "quiet", ariaLabel: `מחיקת הפרמטר הקבוע ${s.name}` }) : null);
  })];
}

// ---- הקישור בין פרמטר לשאילתה ----
/** איפה הפרמטר משפיע על הדוח. רשימה ריקה: הערך מתבקש בהרצה ולא עושה דבר. */
function linksOf(p) {
  const hit = n => sameText(n, p.name), inScript = new RegExp(`params(\\??\\.${p.name}(?![\\p{L}\\p{N}_])|\\s*(\\?\\.)?\\[\\s*["'\`]${p.name}["'\`])`, "iu"), has = x => inScript.test(x || "");
  const inside = r => [...(r.sql == null && !r.procedure ? r.filters || [] : []).filter(f => hit(f.parameter)).map(f => `${f.yearColumn ? pairName(f.table, f.column, f.yearColumn) : describe(f.table, f.column) || f.column} ${OPERATORS[f.operator]}${f.disabled ? " (תנאי לא פעיל)" : ""}`),
    ...(r.fields || []).filter(f => f.calc && (hit(f.calc.period?.baseParameter) || (f.calc.conditions || []).some(c => hit(c.parameter)))).map(f => `השדה ${title(f)}`),
    ...(r.procedure?.arguments || []).filter(a => hit(a.parameter)).map(a => `הפרוצדורה, ${a.name}`),
    ...(r.sql != null && (r.batch ? scriptParameters(r.sql) : sqlParameters(r.sql)).some(hit) ? ["השאילתה"] : []),
    ...(r.sql == null ? r.ctes || [] : []).filter(c => sqlParameters(c.sql).some(hit)).map(c => `CTE ${c.name}`),
    ...(Object.values(r.scripts || {}).some(has) || (r.fields || []).some(f => has(f.script)) ? ["סקריפט"] : [])];
  return [...inside(report), ...(report.combine?.parts || []).flatMap(q => inside(q.report).map(t => `${q.name}: ${t}`))];
}
/** מוסיף תנאי לשאילתה ערוכה, יחד עם התנאים שכבר בה. null כשהמבנה שלה לא מאפשר לדעת איפה. */
function withCondition(sql, condition) {
  const s = sql.trimEnd().replace(/;$/, "").trimEnd(), at = clauses(s);
  if (at.FROM === undefined || at.UNION !== undefined || Object.entries(at).some(([k, i]) => k !== "SELECT" && i < at.FROM) || /\b(INTERSECT|EXCEPT|OPTION\s*\(|FOR\s+(XML|JSON|BROWSE))/i.test(s)) return null;
  const end = Math.min(...["GROUP", "HAVING", "ORDER"].map(k => at[k] ?? s.length)), rest = end < s.length ? "\n" + s.slice(end) : "";
  if (at.WHERE === undefined) return `${s.slice(0, end).trimEnd()}\nWHERE ${condition}${rest}`;
  const old = s.slice(at.WHERE + 5, end).trim();
  let outside = old.replace(/--[^\n]*|\/\*[\s\S]*?\*\/|'(?:[^']|'')*'|"(?:[^"]|"")*"|\[(?:[^\]]|\]\])*\]/g, " "); for (let before; before !== outside;) { before = outside; outside = outside.replace(/\([^()]*\)/g, " "); } // רק OR שמחוץ לסוגריים משנה את המשמעות
  return `${s.slice(0, at.WHERE)}WHERE ${/\bOR\b/i.test(outside) ? `(${old}\n)` : old}\n  AND ${condition}${rest}`;
}
/** הטבלאות שאפשר לסנן לפיהן: של שדות הדוח, או אלה שכתובות בשאילתה הערוכה, עם הכינוי שלהן */
function linkTables() {
  if (report.sql === null) return [...new Set([...report.fields.filter(f => f.table && !f.calc && !f.script && !f.formula), ...report.filters].map(f => f.table))].map(t => [table(t), null]).filter(([t]) => t);
  const at = clauses(report.sql); if (at.FROM === undefined) return [];
  const from = report.sql.slice(at.FROM, Math.min(...["WHERE", "GROUP", "HAVING", "ORDER"].map(k => at[k] ?? report.sql.length)));
  return databaseTables().map(t => [t, aliasIn(from, t)]).filter(([, a]) => a);
}
const canLink = () => !report.combine && !report.batch && (report.procedure ? report.procedure.arguments.length > 0 : linkTables().length > 0);
/** תנאי חדש שחייב להתקיים. כשהתנאים הקיימים מחוברים ב"או", הם עוברים יחד לקבוצה משלהם. */
function addRequired(conditions) {
  if (groupMode(0) !== "all" && report.filters.length) {
    const id = Math.max(0, ...report.filterGroups.map(g => g.id)) + 1, mode = groupMode(0);
    for (const x of report.filters) x.group ||= id; for (const g of report.filterGroups) if (g.id !== 0 && !g.parent) g.parent = id;
    report.filterGroups = report.filterGroups.filter(g => g.id !== 0); report.filterGroups.push({ id, parent: 0, mode });
  }
  report.filters.push(...conditions.map(c => ({ value: "", group: 0, ...c })));
}
function linkDialog(p) {
  if (p.rangeStart) p = report.parameters.find(q => q.name === p.rangeStart) || p;
  const end = report.parameters.find(q => q.rangeStart === p.name), caption = p.label || p.name, heading = `קישור הפרמטר ${caption}`;
  const dates = k => k === "date" || k === "month", fits = k => k === p.kind || numeric(k) && numeric(p.kind) || dates(k) && dates(p.kind);
  if (report.procedure) {
    const free = report.procedure.arguments; let chosen = free.find(a => sameText(a.name.replace(/^@/, ""), p.name))?.name || free[0].name;
    return dialog(heading, "קישור", [labeled("הערך של הפרוצדורה", select(free.map(a => [a.name, a.name + (a.parameter ? ` (עכשיו: ${a.parameter})` : "")]), chosen, v => chosen = v))], () => { const a = free.find(x => x.name === chosen); a.mode = "value"; a.parameter = p.name; changed(); });
  }
  const wanted = `${p.name} ${caption}`.toLowerCase(), near = (t, c) => [c.name, describe(t.id, c.name)].some(x => x && wanted.includes(x.toLowerCase()));
  const pairs = dates(p.kind) ? linkTables().flatMap(([t, alias]) => monthPairs(t).map(([c, y]) => ({ t, c, y, alias, fit: true, near: p.kind === "month" }))) : [];
  const all = pairs.concat(linkTables().flatMap(([t, alias]) => t.columns.map(c => ({ t, c, alias, kind: inputKind({ table: t.id, column: c.name }) }))).map(x => ({ ...x, fit: fits(x.kind), near: near(x.t, x.c) })));
  const list = (all.some(x => x.fit) ? all.filter(x => x.fit) : all).sort((a, b) => b.near - a.near); let at = 0, operator = "equal";
  const which = el("div", { className: "form" });
  const draw = () => {
    const ops = Object.entries(OPERATORS).filter(([k]) => !/empty/i.test(k) && (p.multiple ? /equal$/i.test(k) && !/less|greater/i.test(k) : (p.kind === "text" || !["contains", "startsWith"].includes(k)) && (p.kind !== "boolean" || !/greater|less/i.test(k))));
    which.replaceChildren(end ? hint("הטווח נבדק משני הצדדים: מהערך הראשון ועד הערך השני, כולל שניהם.") : labeled("התנאי: השדה", select(ops, operator, v => operator = v)));
  };
  draw();
  dialog(heading, "קישור", [labeled("השדה שהפרמטר מסנן", select(list.map((x, i) => [String(i), x.y ? pairName(x.t.id, x.c.name, x.y.name) : `${describe(x.t.id, x.c.name) ? `${describe(x.t.id, x.c.name)} (${short(x.t.id)}.${x.c.name})` : `${short(x.t.id)}.${x.c.name}`}`]), "0", v => at = Number(v))), which, hint("כשהערך ריק בהרצה, התנאי לא מופעל.")], async () => {
    const { t, c, y, alias } = list[at], conditions = (end ? [[p, "greaterOrEqual"], [end, "lessOrEqual"]] : [[p, operator]]).map(([q, op]) => ({ table: t.id, column: c.name, yearColumn: y?.name || null, operator: op, parameter: q.name }));
    if (report.sql === null) { addRequired(conditions); return changed({ replan: true }); }
    // השרת כותב את התנאי, כדי שתאריכים וחודשים ייבדקו בדיוק כמו בסינון הרגיל
    const made = (await json("/api/sql", { database, parameters: report.parameters, fields: [{ table: t.id, column: c.name }], filters: conditions.map(f => ({ ...f, value: null })) })).sql;
    const condition = made.slice(clauses(made).WHERE + 5).trim().replaceAll(`t0.${quote(c.name)}`, () => `${alias}.${quote(c.name)}`).replaceAll(y ? `t0.${quote(y.name)}` : "\0", () => `${alias}.${quote(y.name)}`), sql = withCondition(report.sql, condition);
    if (sql === null) throw new Error(`אי אפשר לדעת איפה להוסיף את התנאי בשאילתה הזו. מוסיפים אותו ידנית ל-WHERE: ${condition}`);
    await call("/api/sql/check", { ...toServer(), sql }); report.sql = sql; if (last) $("stale").hidden = false; changed();
  }, "לא עכשיו");
}
/** אחרי יצירה של פרמטר: מציע מיד לקשר אותו. הדיאלוג הקודם נסגר קודם. */
const offerLink = p => { if (canLink() && !linksOf(p).length) setTimeout(() => linkDialog(p)); };
/** שינוי שם של פרמטר מעדכן גם את מה שכתוב ב-SQL, מחוץ למחרוזות ולהערות */
const renameInSql = (sql, from, to) => sql?.replace(/--[^\n]*|\/\*[\s\S]*?\*\/|'(?:[^']|'')*'|"(?:[^"]|"")*"|\[(?:[^\]]|\]\])*\]|(?<![@\p{L}\p{N}_])@[\p{L}_][\p{L}\p{N}_]*/gu, m => sameText(m, `@${from}`) ? `@${to}` : m);
const NO_CATEGORY = "כללי";
/** מחזיר [קטגוריה, פרמטרים] לפי סדר ההופעה */
function byCategory(list) { const m = new Map(); for (const p of list) { const c = p.category || NO_CATEGORY; m.set(c, [...(m.get(c) || []), p]); } return [...m]; }
const choiceKind = p => p.choice?.options?.length ? "options" : p.choice?.table ? "table" : p.choice?.sql ? "sql" : "";
function parametersPanel() {
  const groups = byCategory(report.parameters);
  return [hint("ערכים שהדוח מבקש בכל הרצה, למשל מתאריך ועד תאריך. הכפתור קישור מחבר פרמטר לשדה, וכך הערך מסנן את הדוח."),
    !report.parameters.length || canLink() || report.combine || report.batch ? "" : hint("כדי לקשר פרמטר צריך קודם לבחור שדות לדוח."),
    ...groups.flatMap(([category, list]) => [groups.length > 1 || category !== NO_CATEGORY ? el("h3", { className: "category", textContent: category }) : "", ...list.map(p => {
      const i = report.parameters.indexOf(p), uses = linksOf(p), about = [KINDS[p.kind], isShared(p) && "קבוע", p.multiple && "כמה ערכים", p.required && "חובה", { options: `רשימה קבועה (${p.choice?.options?.length})`, table: `רשימה מתוך ${p.choice?.table ? tableName(p.choice.table) : ""}`, sql: "רשימה לפי שאילתה" }[choiceKind(p)], p.min && `מ-${name(RELATIVE, p.min) || p.min}`, p.max && `עד ${name(RELATIVE, p.max) || p.max}`, p.rangeStart && "סוף טווח", report.parameters.some(q => q.rangeStart === p.name) && "תחילת טווח", p.default && `ברירת מחדל: ${name(RELATIVE, p.default) || p.default}`].filter(Boolean);
      return el("div", { className: "item" }, el("span", { className: "grow" }, el("strong", { textContent: p.label || p.name }), " ", el("span", { className: "type", textContent: `${p.label ? p.name + ", " : ""}${about.join(", ")}` }),
          uses.length ? el("span", { className: "type uses", textContent: `מקושר: ${uses.join("  |  ")}` }) : el("span", { className: "uses missing", textContent: "לא מקושר לשאילתה. הערך שלו לא ישפיע על הדוח." })),
        el("span", { className: "icons" }, report.batch ? button("קישור…", () => { tab = "query"; changed(); }) : canLink() ? button("קישור…", () => linkDialog(p), uses.length ? {} : { className: "main" }) : null, isShared(p) && !me.isAdmin ? null : button("מאפיינים", () => parameterDialog(p)), ...arrows(report.parameters, i), button("✕", () => { removeParameter(p); changed(); }, { className: "quiet", ariaLabel: `הסרת ${p.name}` })));
    })]), el("div", { className: "row" }, button("הוספת פרמטר", () => parameterDialog(null)), button("הוספת טווח מ-עד", rangeDialog)), ...sharedSection()];
}
/** זוג פרמטרים מ ועד. שניהם מוצגים בהרצה בשורה אחת. */
function newRange(name, label, kind, category = null) {
  const free = n => { let u = n; for (let i = 2; report.parameters.some(p => p.name.toLowerCase() === u.toLowerCase()); i++) u = `${n}_${i}`; return u; };
  const from = free(`מ_${name}`), to = free(`עד_${name}`);
  report.parameters.push({ name: from, label, kind, category, default: null, required: false }, { name: to, label: `${label} עד`, kind, category, default: null, required: false, rangeStart: from });
  return [from, to];
}
const plainName = t => t.replace(/[^\p{L}\p{N}_]+/gu, "_").replace(/^_+|_+$/g, "") || "ערך";
function rangeDialog() {
  const label = el("input", { required: true, placeholder: "למשל: תאריך הזמנה", maxLength: 80 }), category = el("input", { placeholder: NO_CATEGORY, maxLength: 60 }), shared = el("input", { type: "checkbox" }); let kind = "date";
  dialog("טווח מ-עד", "אישור", [labeled("כיתוב", label), labeled("סוג הערך", select([["date", "תאריך מלא"], ["month", "חודש ושנה"], ["integer", "מספר שלם"], ["decimal", "מספר עשרוני"], ["text", "טקסט"]], kind, v => kind = v)), labeled("קטגוריה", category), me.isAdmin ? check("פרמטר קבוע: קיים בכל הדוחות, ומסמנים אותו לפי הצורך", shared) : null, hint("נוצרים שני פרמטרים שמוצגים יחד. אחרי האישור בוחרים את השדה שהם מסננים.")], async () => { const [from, to] = newRange(plainName(label.value.trim()), label.value.trim(), kind, category.value.trim() || null);
    if (shared.checked) { const pair = report.parameters.filter(q => q.name === from || q.name === to); try { if (pair.some(q => sharedOf(q.name))) throw new Error("כבר יש פרמטר קבוע בשם הזה. אפשר לסמן אותו ברשימה, או לבחור כיתוב אחר."); await saveShared(pair); for (const q of pair) q.shared = true; } catch (e) { report.parameters = report.parameters.filter(q => !pair.includes(q)); throw e; } }
    changed(); offerLink(report.parameters.find(q => q.name === from)); });
}
const choiceLabels = new Map(); // התיאורים של הערכים, להצגה מעל הדוח
/** פרמטר עם כמה ערכים נשמר כמערך JSON */
const listOf = v => { if (!v) return []; try { const a = JSON.parse(v); return Array.isArray(a) ? a.map(String) : [v]; } catch { return [v]; } };
const listText = a => a.length ? JSON.stringify(a) : "";
/** שדה להזנת ערך של פרמטר: רשימה, מספר, תאריך או טקסט, עם המגבלות שהוגדרו לו */
function parameterInput(p, value, onchange, base = null) {
  const label = p.label || p.name;
  if (p.multiple && !choiceKind(p)) {
    const t = el("textarea", { rows: 4, value: listOf(value).join("\n"), ariaLabel: label, placeholder: p.kind === "month" ? "2026-12" : p.kind === "date" ? "2026-12-30" : "" });
    t.oninput = () => onchange(listText([...new Set(t.value.split("\n").map(x => x.trim()).filter(Boolean))]));
    return el("div", { className: "choice" }, t, el("span", { className: "type", textContent: "ערך אחד בכל שורה" }));
  }
  if (!choiceKind(p)) {
    const i = valueInput(p.kind, value, onchange, label);
    if (i.tagName === "INPUT") { const limit = v => v ? defaultValue({ kind: p.kind, default: v }) : ""; if (p.kind !== "text" && p.min) i.min = limit(p.min); if (p.kind !== "text" && p.max) i.max = limit(p.max); if (p.kind === "integer") i.step = 1; if (p.maxLength) i.maxLength = p.maxLength; }
    return i;
  }
  const box = el("div", { className: "choice" }, el("span", { className: "type", textContent: "טוען את הרשימה…" }));
  const fill = options => {
    choiceLabels.set(p.name, new Map(options.map(o => [o.value, o.label || o.value])));
    if (p.multiple) return box.replaceChildren(dualList(options, listOf(value), v => onchange(listText(v)), { label }));
    const text = o => o.label ? o.label : o.value, menu = select([], "", onchange, label);
    const draw = q => { const found = options.filter(o => `${text(o)} ${o.value}`.toLowerCase().includes(q)); menu.replaceChildren(el("option", { value: "", textContent: p.required ? "בחירה" : "ללא" }), ...found.map(o => el("option", { value: o.value, textContent: text(o) }))); if (value && !options.some(o => o.value === value)) menu.append(el("option", { value, textContent: value })); menu.value = value || ""; };
    draw(""); const change = menu.onchange; menu.onchange = () => { value = menu.value; change(); };
    const search = options.length > 25 ? el("input", { type: "search", placeholder: `חיפוש ב-${options.length} ערכים`, ariaLabel: `חיפוש ב${label}` }) : null;
    if (search) search.oninput = () => { draw(search.value.trim().toLowerCase()); };
    box.replaceChildren(...[search, menu].filter(Boolean));
  };
  if (p.choice.options?.length) fill(p.choice.options);
  else json("/api/choices", { report: { ...(base || toServer()), parameters: [p] }, parameter: p.name }).then(fill, e => box.replaceChildren(valueInput(p.kind, value, onchange, label), el("span", { className: "type", textContent: `הרשימה לא נטענה: ${e.message}` })));
  return box;
}

// ---- פרוצדורה ----
function procedurePanel() {
  const p = schema.procedures.find(x => x.id === report.procedure.id);
  if (!p) return [el("p", { className: "notice error", textContent: `הפרוצדורה ${report.procedure.id} לא נמצאה, או שאין הרשאה להריץ אותה.` })];
  if (p.blocked) return [el("p", { className: "notice error", textContent: `הפרוצדורה ${p.id} חסומה, כי מהדוח אפשר להריץ רק פרוצדורות שקוראות נתונים. הסיבה: ${p.blocked}.` })];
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

// ---- שאילתה ----
let built = null; // הדוח לפני העריכה, כדי שאפשר יהיה לחזור אליו
function queryPanel() {
  const area = el("textarea", { className: "code", dir: "ltr", spellcheck: false, ariaLabel: "השאילתה", rows: 14 }), message = el("p", { className: "notice", role: "status", hidden: true });
  const say = (text, bad) => { message.textContent = text; message.className = "notice" + (bad ? " error" : " good"); message.hidden = false; };
  if (report.sql === null) {
    area.readOnly = true; const allowed = me.allowSql;
    const edit = button("עריכת השאילתה", () => {
      if (!confirm("אחרי המעבר לעריכה, הקישורים והסינון נקבעים רק בטקסט של השאילתה. אפשר לחזור לבנייה האוטומטית. להמשיך?")) return;
      const { sql, columns } = edit.result; built = structuredClone(report);
      report.fields.filter(f => f.disabled).forEach(dropField); // הם לא בשאילתה. בחזרה לבנייה האוטומטית הם חוזרים
      report.fields.filter(f => !f.script).forEach((f, i) => Object.assign(f, { kind: shown(f), table: "", column: columns[i], header: "", aggregate: "none", functions: [], formula: null, calc: null }));
      Object.assign(report, { sql, links: [], filters: [], filterGroups: [], ctes: [] }); changed({ replan: true });
    }, { disabled: true });
    const blank = button("כתיבת שאילתה מאפס", () => { built = structuredClone(report); report = { ...empty(), id: report.id, name: report.name, parameters: report.parameters, sql: "SELECT " }; clearResult(); changed({ replan: true }); });
    const fromFile = allowed ? button("קובץ SQL…", sqlFilePick, { title: "בניית דוח משאילתה שנמצאת בקובץ" }) : null;
    if (!activeFields().length) return [hint(allowed ? "אחרי שבוחרים שדות, השאילתה מופיעה כאן ואפשר לערוך אותה." : "אחרי שבוחרים שדות, השאילתה מופיעה כאן."), el("div", { className: "row" }, allowed ? blank : null, fromFile)];
    json("/api/sql", toServer()).then(r => { area.value = r.sql; edit.result = r; edit.disabled = false; }, e => say(e.message, true));
    return [hint("זו השאילתה שנבנתה מהשדות, מהקישורים ומהסינון. בהרצה מתווספת מגבלת שורות."), area, el("div", { className: "row" }, allowed ? edit : null, allowed ? blank : null, fromFile), message];
  }
  const say2 = report.batch ? "סקריפט: כמה פקודות שרצות יחד, עם משתנים, טבלאות זמניות (#) וטבלאות משתנה. מותר רק לקרוא מהמסד. הכול רץ בטרנזקציה אחת שמתבטלת בסוף, ולכן דבר לא נשמר. כל SELECT הוא תוצאה, ואחרי ההרצה בוחרים איזו מהן הדוח מציג. פרמטר של הדוח כותבים עם @, בלי DECLARE." : null;
  const kind = select([["one", "שאילתה אחת"], ["batch", "סקריפט: כמה פקודות"]], report.batch ? "batch" : "one", v => { report.batch = v === "batch" ? { resultSet: 0 } : null; if (last) $("stale").hidden = false; changed(); }, "סוג השאילתה");
  area.value = report.sql;
  area.oninput = () => { report.sql = area.value; message.hidden = true; if (last) $("stale").hidden = false; };
  area.onkeydown = e => { if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) { e.preventDefault(); startRun(); } };
  const check = button("בדיקת תקינות", async () => {
    check.disabled = true;
    try { await call("/api/sql/check", toServer()); say(report.batch ? "התחביר תקין, והסקריפט רק קורא נתונים. שמות של טבלאות ושדות נבדקים בהרצה." : "השאילתה תקינה."); } catch (e) { say(e.message, true); } finally { check.disabled = false; }
  });
  const used = undefinedParameters();
  return [el("div", { className: "row" }, kind, button("קובץ SQL…", sqlFilePick)), hint(say2 || "אפשר לכתוב פקודת SELECT אחת. לחיצה על שדה ברשימת הטבלאות, או גרירה שלו לכאן, מצרפת אותו לשאילתה, יחד עם הקישור לטבלה שלו. פרמטרים של הדוח כותבים עם @ לפני השם, ופרמטר עם כמה ערכים כך: IN (SELECT value FROM OPENJSON(@שם)). השאילתה נבדקת מול המסד גם לפני כל הרצה."), area,
    el("div", { className: "row" }, check, button("הרצה", () => startRun(), { className: "main", title: "Ctrl+Enter" }),
      built && built.sql === null ? button("חזרה לבנייה האוטומטית", () => { if (!confirm("השינויים בשאילתה יאבדו. לחזור?")) return; report = { ...built, id: report.id, name: report.name, database: report.database }; built = null; clearResult(); changed({ replan: true }); }) : null,
      ...used.map(n => button(`הגדרת הפרמטר ${n}`, () => { if (sharedOf(n)) { addShared(n); changed(); } else parameterDialog(null, n); }))),
    report.parameters.length ? el("div", { className: "row" }, el("span", { className: "type", textContent: "הוספת פרמטר במקום של הסמן:" }), ...report.parameters.map(p => button(p.label || p.name, () => {
      area.setRangeText(p.multiple ? `(SELECT value FROM OPENJSON(@${p.name}))` : `@${p.name}`, area.selectionStart, area.selectionEnd, "end"); area.oninput(); area.focus();
    }, { className: "small", title: `@${p.name}` }))) : "", message];
}

// מוצא את מילות המפתח של הפקודה הראשית, בלי אלה שבתוך סוגריים, מחרוזות, שמות והערות
function clauses(sql) {
  const found = {}, re = /--[^\n]*|\/\*[\s\S]*?\*\/|'(?:[^']|'')*'|"(?:[^"]|"")*"|\[(?:[^\]]|\]\])*\]|[()]|[\p{L}_@#][\p{L}\p{N}_@#$]*/gu;
  let depth = 0;
  for (const m of sql.matchAll(re)) {
    if (m[0] === "(") depth++; else if (m[0] === ")") depth--;
    else if (depth === 0) { const w = m[0].toUpperCase(); if (["SELECT", "FROM", "WHERE", "GROUP", "HAVING", "ORDER", "UNION"].includes(w) && !(w in found)) found[w] = m.index; }
  }
  return found;
}
const quote = n => `[${n.replaceAll("]", "]]")}]`;
/** הכינוי של טבלה בשאילתה, או null אם הטבלה לא נמצאת בה */
function aliasIn(from, t) {
  const part = n => `(?:${[quote(n), n].map(x => x.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")).join("|")})`;
  const m = new RegExp(`(?<![\\p{L}\\p{N}_\\].])(?:${part(t.schema)}\\s*\\.\\s*)${t.schema === "dbo" ? "?" : ""}${part(t.name)}(?![\\p{L}\\p{N}_])(?:\\s+(?:AS\\s+)?(\\[[^\\]]+\\]|[\\p{L}_][\\p{L}\\p{N}_]*))?`, "iu").exec(from);
  if (!m) return null;
  return m[1] && !/^(ON|LEFT|RIGHT|INNER|FULL|CROSS|OUTER|JOIN|WITH)$/i.test(m[1]) ? m[1] : `${quote(t.schema)}.${quote(t.name)}`;
}
function addToQuery(t, c) {
  showError("");
  let sql = report.sql.trimEnd().replace(/;$/, "");
  const at = clauses(sql);
  const heading = alias => { const base = describe(t.id, c.name) || c.name; let n = base; for (let i = 2; sql.toLowerCase().includes(`as ${quote(n)}`.toLowerCase()); i++) n = `${base} (${i})`; return `${alias}.${quote(c.name)} AS ${quote(n)}`; };
  if (at.FROM === undefined) {
    if (!/^\s*(SELECT)?\s*$/i.test(sql)) return showError("לא נמצא FROM בשאילתה, ולכן אי אפשר לצרף אליה שדה. אפשר להוסיף אותו ידנית.");
    sql = `SELECT\n    ${heading("t0")}\nFROM ${quote(t.schema)}.${quote(t.name)} AS t0`;
  } else {
    if (at.UNION !== undefined) return showError("בשאילתה עם UNION מוסיפים שדות ידנית, כי צריך להוסיף שדה לכל אחד מהחלקים.");
    const end = Math.min(...["WHERE", "GROUP", "HAVING", "ORDER"].map(k => at[k] ?? sql.length)), from = sql.slice(at.FROM, end);
    let alias = aliasIn(from, t), join = "";
    if (!alias) {
      // הטבלה עוד לא בשאילתה: מוסיפים JOIN לפי מפתח לאחת הטבלאות שכבר נמצאות בה
      for (const k of schema.foreignKeys) {
        const other = k.child === t.id ? k.parent : k.parent === t.id ? k.child : null, o = other && other !== t.id && aliasIn(from, table(other));
        if (!o) continue;
        for (let n = 0; new RegExp(`\\bt${n}\\b`, "i").test(sql); n++) alias = `t${n + 1}`;
        alias ||= "t0";
        join = `LEFT JOIN ${quote(t.schema)}.${quote(t.name)} AS ${alias} ON ${k.columns.map(p => k.child === t.id ? `${o}.${quote(p.right)} = ${alias}.${quote(p.left)}` : `${o}.${quote(p.left)} = ${alias}.${quote(p.right)}`).join(" AND ")}`;
        break;
      }
      if (!join) return showError(`אין מפתח שמקשר את ${tableName(t.id)} לטבלאות שבשאילתה. יש להוסיף JOIN ידנית, ואז אפשר לצרף ממנה שדות.`);
    }
    const insert = (pos, text) => sql = sql.slice(0, pos).trimEnd() + text + (pos < sql.length ? "\n" + sql.slice(pos) : "");
    const added = heading(alias);
    // מהסוף להתחלה, כדי שהמיקומים שנמצאו יישארו נכונים
    if (at.GROUP !== undefined) insert(Math.min(at.HAVING ?? sql.length, at.ORDER ?? sql.length), `, ${alias}.${quote(c.name)}`);
    if (join) insert(Math.min(end, sql.length), `\n${join}`);
    insert(at.FROM, `,\n    ${added}`);
  }
  report.sql = sql; tab = "query"; changed(); if (last) $("stale").hidden = false;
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
  const loose = report.fields.filter(f => !report.groups.some(g => g.uid === f.uid)).map(f => {
    const chip = el("span", { className: "chip", draggable: true }, el("span", { className: "grip", textContent: "⠿", ariaHidden: "true" }), title(f));
    chip.ondragstart = e => { dragged = f; e.dataTransfer.effectAllowed = "move"; e.dataTransfer.setData("text/plain", f.uid); }; chip.ondragend = () => { dragged = null; clearDrop(); }; return chip;
  });
  const out = [groupZone(), loose.length ? el("div", { className: "groupZone loose" }, el("strong", { textContent: "שדות בדוח" }), ...loose) : "", hint("כל קבוצה מתחילה בשורת ראש ומסתיימת בשורות הסיכום שלה. הקבוצה הראשונה היא החיצונית. שדה שמופיע בראש קבוצה לא חוזר בשורות הפירוט.")];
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

// ---- גרפים ----
const MAX_GAUGES = 12, CHARTS = [["column", "עמודות"], ["stackedColumn", "עמודות מוערמות"], ["percentColumn", "עמודות מוערמות ל-100%"], ["bar", "שורות"], ["stackedBar", "שורות מוערמות"], ["line", "קו"], ["area", "שטח"], ["combo", "עמודות וקו"], ["pie", "עוגה"], ["doughnut", "טבעת"], ["scatter", "פיזור"], ["radar", "רדאר"], ["gauge", "מד"]];
const isPie = k => k === "pie" || k === "doughnut", isStacked = k => ["stackedColumn", "percentColumn", "stackedBar"].includes(k), needsSecond = k => k === "combo" || k === "scatter", single = k => k === "gauge" || isPie(k);
/** מוערמים וחלקים משלם מתאימים רק לסכום או לספירה */
const additive = g => isPie(g.kind) || isStacked(g.kind) || g.kind === "area" && !!g.seriesBy;
function gaugesPanel() {
  const able = report.fields.filter(f => numeric(shown(f)) || f.script || f.kind === "other"), number = (value, set, label, options = {}) => { const i = el("input", { type: "number", step: "any", value, ariaLabel: label, ...options }); i.onchange = () => { set(i.value); changed(); }; return i; };
  if (!report.fields.length) return [hint("קודם בוחרים שדות לדוח.")];
  const out = [hint("הגרפים מופיעים במסך הגרפים, בהדפסה וב-Excel. הם מחושבים מהשדות שבדוח.")];
  report.gauges.forEach((g, i) => {
    const gauge = g.kind === "gauge", heading = el("input", { value: g.title, maxLength: 100, placeholder: "אוטומטית, לפי השדות" }); heading.onchange = () => { g.title = heading.value.trim(); changed(); };
    const check = (key, text) => { const b = el("input", { type: "checkbox", checked: g[key] }); b.onchange = () => { g[key] = b.checked; changed(); }; return el("label", { className: "check" }, b, ` ${text}`); };
    const others = fieldOptions(report.fields.filter(f => f.uid !== g.uid)), functions = SUMMARIES.filter(([k]) => k !== "value" && (!additive(g) || k === "sum" || k === "count"));
    out.push(el("fieldset", { className: "conditions" }, el("legend", { textContent: `גרף ${i + 1}` }),
      el("div", { className: "row" }, select(CHARTS, g.kind, v => { g.kind = v; if (v !== "gauge" && !g.by) g.by = categoryField(g.uid); if (needsSecond(v)) { g.seriesBy = ""; g.second ||= able.find(f => f.uid !== g.uid && f.uid !== g.by)?.uid || ""; } if (additive(g) && g.fn !== "count") g.fn = "sum"; changed(); }, "סוג הגרף"), select(functions, g.fn, v => { g.fn = v; changed(); }, "איך לחשב"), "של", select(fieldOptions(g.fn === "count" ? report.fields : able.some(f => f.uid === g.uid) ? able : [...able, ...report.fields.filter(f => f.uid === g.uid)]), g.uid, v => { g.uid = v; changed(); }, "השדה שהגרף מציג"),
        el("span", { className: "icons" }, ...arrows(report.gauges, i), button("✕", () => { report.gauges.splice(i, 1); changed(); }, { ariaLabel: `הסרת גרף ${i + 1}` }))),
      el("div", { className: "row" }, gauge ? labeled("כמה מדים", select([["", "מד אחד לכל הדוח"], ...others.map(([k, t]) => [k, `מד לכל ${t}`])], g.by, v => { g.by = v; changed(); }))
        : labeled("לפי", select([...(g.by ? [] : [["", "יש לבחור שדה"]]), ...fieldOptions()], g.by, v => { g.by = v; changed(); }, "לפי איזה שדה")), labeled("כותרת", heading)),
      ...(gauge ? [
        el("div", { className: "row" }, labeled("תחילת הסקלה", number(g.min, v => g.min = v || 0, "תחילת הסקלה")), labeled("סוף הסקלה", select([["auto", "אוטומטי"], ["fixed", "מספר קבוע"], ["field", "מתוך שדה, למשל יעד"]], g.scale, v => { g.scale = v; if (v === "field" && !g.maxUid) g.maxUid = (able.find(f => f.uid !== g.uid) || able[0])?.uid || ""; changed(); })),
          g.scale === "fixed" ? labeled("המספר", number(g.max, v => g.max = v, "סוף הסקלה")) : g.scale === "field" ? labeled("השדה", select(fieldOptions(able), g.maxUid, v => { g.maxUid = v; changed(); })) : null),
        check("zones", "להציג אזורי צבע"), g.zones ? el("div", { className: "row" }, labeled("אזור ראשון עד (% מהסקלה)", number(g.low, v => g.low = v || 0, "סוף האזור הראשון", { min: 0, max: 100, step: 1 })), labeled("אזור אחרון החל מ (% מהסקלה)", number(g.high, v => g.high = v || 0, "תחילת האזור האחרון", { min: 0, max: 100, step: 1 })), check("lowIsGood", "ערך נמוך הוא הטוב")) : null
      ] : isPie(g.kind) ? [] : [
        el("div", { className: "row" }, labeled(g.kind === "combo" ? "השדה שמוצג כקו" : g.kind === "scatter" ? "הציר השני" : isStacked(g.kind) ? "ממה מורכב" : "השוואה", select([["", needsSecond(g.kind) ? "יש לבחור שדה" : "בלי"], ...(needsSecond(g.kind) ? [] : others.filter(([k]) => k !== g.by).map(([k, t]) => [`by:${k}`, `סדרה לכל ${t}`])), ...others.filter(([k]) => able.some(f => f.uid === k)).map(([k, t]) => [`and:${k}`, `לצד השדה ${t}`])], g.seriesBy ? `by:${g.seriesBy}` : g.second ? `and:${g.second}` : "", v => { g.seriesBy = v.startsWith("by:") ? v.slice(3) : ""; g.second = v.startsWith("and:") ? v.slice(4) : ""; if (additive(g) && g.fn !== "count") g.fn = "sum"; changed(); })), ["line", "area", "scatter"].includes(g.kind) ? null : check("byValue", "לסדר מהגדול לקטן")) ])));
  });
  out.push(el("div", { className: "row" }, button("הוספת גרף", () => {
    const f = able.find(x => !x.disabled && !column(x)?.isKey && !report.gauges.some(g => g.uid === x.uid) && !schema.foreignKeys.some(k => k.child === x.table && k.columns.some(c => c.left === x.column))) || able[0], uid = (f || report.fields[0]).uid;
    report.gauges.push({ kind: "column", uid, fn: f ? "sum" : "count", title: "", by: categoryField(uid), seriesBy: "", second: "", byValue: false, min: 0, scale: "auto", max: "", maxUid: "", zones: true, low: 50, high: 80, lowIsGood: false }); changed();
  }, { disabled: report.gauges.length >= MAX_GAUGES })));
  return out;
}
/** השדה שכדאי לחלק לפיו: טקסט או תאריך, ואם אין, שדה אחר כלשהו */
const categoryField = uid => { const list = activeFields().filter(f => f.uid !== uid); return (list.find(f => !numeric(shown(f))) || list[0] || report.fields[0]).uid; };
const svg = (tag, attributes, ...children) => { const e = document.createElementNS("http://www.w3.org/2000/svg", tag); for (const [k, v] of Object.entries(attributes)) e.setAttribute(k, v); e.append(...children); return e; };
/** סימונים עגולים לציר: 0, 500, 1,000. הבסיס הוא תמיד 0, כי אורך של עמודה מושווה ממנו. */
function axisOf(values, zero = [0]) {
  const low = Math.min(...zero, ...values), high = Math.max(...zero, ...values), span = high - low || 1, raw = span / 4, unit = 10 ** Math.floor(Math.log10(raw)), step = [1, 2, 2.5, 5, 10].map(x => x * unit).find(x => x >= raw - unit * 1e-9);
  const base = Math.floor(low / step) * step, from = !zero.length && low && base === low ? base - step : base, // נקודה לא יושבת על הציר עצמו
    to = Math.max(Math.ceil(high / step) * step, from + step), ticks = []; for (let i = 0; from + i * step <= to + step / 2; i++) ticks.push(from + i * step);
  return { from, to, ticks };
}
const axisText = (v, top) => !v ? "0" : top >= 1e9 ? `${+(v / 1e9).toFixed(2)}B` : top >= 1e6 ? `${+(v / 1e6).toFixed(2)}M` : top >= 1e4 ? `${+(v / 1e3).toFixed(1)}K` : (+v.toFixed(4)).toLocaleString("en");
/** הציור משמאל לימין, ולכן כל שם מבודד וכיוונו נקבע לפי האות הראשונה שלו */
const cut = (t, n) => `\u2068${t.length > n ? `${t.slice(0, n - 1).trimEnd()}…` : t}\u2069`;
/** גרף אחד. הטבלה שמתחתיו והחלונית שליד העכבר מראות את הערכים המדויקים. */
function chartView(c) {
  const fig = el("figure", { className: `chart chart-${c.kind}` }, el("figcaption", { textContent: c.title })), n = c.categories.length, several = c.series.length > 1;
  const values = c.series.flatMap(s => s.values).filter(v => v !== null);
  if (!n || !values.length) { fig.append(hint(c.notes[0] || "אין נתונים לגרף.")); return fig; }
  const key = i => el("span", { className: "key", style: `background:var(--s${i + 1})` }), text = (x, y, content, anchor = "middle", extra = {}) => svg("text", { x, y, "text-anchor": anchor, ...extra }, content);
  const pie = isPie(c.kind), scatter = c.kind === "scatter", percent = c.kind === "percentColumn", area = c.kind === "area", S = c.series.length;
  const round = (v, d = 2) => (v || 0).toLocaleString("en", { maximumFractionDigits: d }), sumAt = i => c.series.reduce((a, s) => a + (s.values[i] || 0), 0);
  // בגרף מוערם כל ערך הוא קטע [מ, עד]. שליליים נערמים מתחת לאפס.
  const stacks = (isStacked(c.kind) || area) && c.categories.map((_, i) => { let up = 0, down = 0; const all = sumAt(i); return c.series.map(s => { let v = s.values[i]; if (v === null) return area && several ? [up, up] : null; if (percent) v = all ? v / all * 100 : 0; return v >= 0 ? [up, up += v] : [down, down += v]; }); });
  const tip = el("div", { className: "tip", hidden: true }), box = el("div", { className: "plot" }); let shape;
  const showTip = (e, i) => {
    if (i < 0 || i >= n) return void (tip.hidden = true);
    tip.replaceChildren(el("b", { textContent: c.categories[i] }), ...c.series.map((s, k) => s.values[i] === null ? "" : el("div", {}, !scatter && (several || pie) ? key(pie ? i : k) : "", several ? `${s.name}: ` : "", el("bdi", { textContent: s.texts[i] }), pie ? ` (${share(i)})` : percent ? ` (${round(s.values[i] / sumAt(i) * 100, 1)}%)` : "")), stacks && several && !percent ? el("div", {}, "סה״כ: ", el("bdi", { textContent: round(sumAt(i)) })) : "");
    tip.hidden = false; const r = fig.getBoundingClientRect(); tip.style.left = `${Math.min(Math.max(4, e.clientX - r.left - tip.offsetWidth / 2), r.width - tip.offsetWidth - 4)}px`; tip.style.top = `${Math.max(4, e.clientY - r.top - tip.offsetHeight - 14)}px`;
  };
  const W = 640, total = values.reduce((a, b) => a + b, 0), share = i => `${(c.series[0].values[i] / total * 100).toLocaleString("en", { maximumFractionDigits: 1 })}%`;
  let indexAt = null, H;
  if (pie) {
    H = 220; shape = svg("svg", { viewBox: `0 0 220 ${H}` }); let a = -Math.PI / 2;
    c.series[0].values.forEach((v, i) => {
      const b = a + v / total * Math.PI * 2, p = t => `${(110 + 100 * Math.cos(t)).toFixed(2)} ${(110 + 100 * Math.sin(t)).toFixed(2)}`;
      const e = n === 1 ? svg("circle", { cx: 110, cy: 110, r: 100 }) : svg("path", { d: `M 110 110 L ${p(a)} A 100 100 0 ${b - a > Math.PI ? 1 : 0} 1 ${p(b)} Z` });
      e.setAttribute("class", "slice"); e.style.fill = `var(--s${i + 1})`; e.onpointermove = e.onpointerdown = x => showTip(x, i); e.onpointerleave = () => tip.hidden = true; shape.append(e); a = b;
    });
    if (c.kind === "doughnut") shape.append(svg("circle", { cx: 110, cy: 110, r: 60, class: "hole" }), text(110, 106, "סה״כ"), text(110, 126, round(total), "middle", { class: "value big" }));
    box.append(shape, el("table", { className: "legendTable" }, el("tbody", {}, ...c.categories.map((t, i) => el("tr", {}, el("td", {}, key(i), t), el("td", {}, el("bdi", { textContent: c.series[0].texts[i] })), el("td", {}, el("bdi", { textContent: share(i) })))))));
  } else {
    const axis = percent ? { from: 0, to: 100, ticks: [0, 25, 50, 75, 100] } : axisOf(stacks ? stacks.flat().filter(Boolean).flat() : scatter ? c.series[1].values.filter(v => v !== null) : values, scatter ? [] : [0]), top = Math.max(Math.abs(axis.from), Math.abs(axis.to)), tick = t => percent ? `${t}%` : axisText(t, top), rect = (x, y, w, h, k) => svg("rect", { x, y, width: Math.max(.5, w), height: Math.max(.5, h), style: `fill:var(--s${k + 1})` });
    /** קו של סדרה אחת, עם נקודות כשיש להן מקום. ערך חסר קוטע את הקו. */
    const stroke = (s, k, x, y) => {
      let d = "", open = false; s.values.forEach((v, i) => { if (v === null) { open = false; return; } d += `${open ? "L" : "M"} ${x(i).toFixed(1)} ${y(v).toFixed(1)} `; open = true; });
      shape.append(svg("path", { d, class: "stroke", style: `stroke:var(--s${k + 1})` })); const last = s.values.findLastIndex(v => v !== null);
      s.values.forEach((v, i) => { if (v !== null && (n <= 24 || i === last)) shape.append(svg("circle", { cx: x(i), cy: y(v), r: 4, class: "dot", style: `fill:var(--s${k + 1})` })); });
    };
    if (c.kind === "radar") {
      H = 340; shape = svg("svg", { viewBox: `0 0 ${W} ${H}` }); const X = W / 2, Y = 172, R = 130, at = (i, v) => { const a = i / n * Math.PI * 2 - Math.PI / 2, r = v / axis.to * R; return [X + r * Math.cos(a), Y + r * Math.sin(a)]; }, ring = f => c.categories.map((_, i) => at(i, f(i)).map(q => q.toFixed(1)).join(",")).join(" ");
      for (const t of axis.ticks) if (t) shape.append(svg("polygon", { points: ring(() => t), class: "grid ring" }));
      c.categories.forEach((name, i) => { const [x, y] = at(i, axis.to), [u, v] = at(i, axis.to * 1.09); shape.append(svg("line", { x1: X, y1: Y, x2: x, y2: y, class: "grid" }), text(u, v + 4, cut(name, 18), Math.abs(u - X) < 8 ? "middle" : u > X ? "start" : "end", { class: "name" })); });
      c.series.forEach((s, k) => { shape.append(svg("polygon", { points: ring(i => s.values[i] || 0), class: "web", style: `fill:var(--s${k + 1});stroke:var(--s${k + 1})` })); s.values.forEach((v, i) => { if (v === null) return; const [cx, cy] = at(i, v); shape.append(svg("circle", { cx, cy, r: 4, class: "dot", style: `fill:var(--s${k + 1})` })); }); });
      for (const t of axis.ticks) if (t) shape.append(text(X - 5, at(0, t)[1] + 12, tick(t), "end"));
      indexAt = (px, py) => Math.hypot(px - X, py - Y) > R + 30 ? -1 : Math.round(((Math.atan2(py - Y, px - X) + Math.PI / 2) / (Math.PI * 2) + 1) * n) % n;
    } else if (scatter) {
      const [xs, ys] = c.series.map(s => s.values), wide = axisOf(xs.filter(v => v !== null), []), far = Math.max(Math.abs(wide.from), Math.abs(wide.to)), L = 64, R = W - 20, T = 30; H = 340; const B = H - 50; shape = svg("svg", { viewBox: `0 0 ${W} ${H}` });
      const x = v => L + (v - wide.from) / (wide.to - wide.from) * (R - L), y = v => B - (v - axis.from) / (axis.to - axis.from) * (B - T), points = c.categories.map((_, i) => xs[i] === null || ys[i] === null ? null : [x(xs[i]), y(ys[i])]);
      for (const t of axis.ticks) shape.append(svg("line", { x1: L, x2: R, y1: y(t), y2: y(t), class: t === axis.from ? "base" : "grid" }), text(L - 6, y(t) + 4, tick(t), "end"));
      for (const t of wide.ticks) shape.append(svg("line", { x1: x(t), x2: x(t), y1: T, y2: B, class: "grid" }), text(x(t), B + 18, axisText(t, far)));
      shape.append(text((L + R) / 2, H - 8, cut(c.series[0].name, 50), "middle", { class: "name" }), text(8, 16, cut(c.series[1].name, 50), "start", { class: "name" }));
      points.forEach((q, i) => { if (q) { shape.append(svg("circle", { cx: q[0], cy: q[1], r: 5, class: "dot", style: "fill:var(--s1)" })); if (n <= 12) shape.append(text(q[0], q[1] - 9, cut(c.categories[i], 14))); } });
      indexAt = (px, py) => { let best = -1, near = 28; points.forEach((q, i) => { const d = q ? Math.hypot(q[0] - px, q[1] - py) : 99; if (d < near) { near = d; best = i; } }); return best; };
    } else if (c.kind === "bar" || c.kind === "stackedBar") {
      // השמות מימין והשורות צומחות שמאלה, כמו כיוון הקריאה
      const thick = S === 1 || stacks ? 20 : 14, row = (stacks ? 1 : S) * (thick + 2) + 10, L = 70, R = W - 170; H = n * row + 30; shape = svg("svg", { viewBox: `0 0 ${W} ${H}` });
      const x = v => R - (v - axis.from) / (axis.to - axis.from) * (R - L);
      for (const t of axis.ticks) shape.append(svg("line", { x1: x(t), x2: x(t), y1: 4, y2: H - 24, class: t === 0 ? "base" : "grid" }), text(x(t), H - 8, tick(t)));
      c.categories.forEach((name, i) => {
        shape.append(text(W - 2, 4 + i * row + row / 2 + 4, cut(name, 24), "end", { class: "name" }));
        if (stacks) return stacks[i].forEach((q, k) => { if (!q || q[0] === q[1]) return; const [a, b] = [x(q[0]), x(q[1])].sort((m, o) => m - o), gap = b - a > 4 ? 2 : 0; shape.append(rect(a, 4 + i * row + 5, b - a - gap, thick, k)); });
        c.series.forEach((s, k) => { const v = s.values[i]; if (v === null) return; const y = 4 + i * row + 5 + k * (thick + 2), a = x(0), b = x(v), r = Math.min(4, Math.abs(a - b)), d = b < a ? 1 : -1;
          shape.append(svg("path", { d: `M ${a} ${y} H ${b + d * r} Q ${b} ${y} ${b} ${y + r} V ${y + thick - r} Q ${b} ${y + thick} ${b + d * r} ${y + thick} H ${a} Z`, style: `fill:var(--s${k + 1})` }));
          if (n * S <= 30) shape.append(text(b - d * 5, y + thick / 2 + 4, s.texts[i], d > 0 ? "end" : "start", { class: "value" })); });
      });
      indexAt = (px, py) => Math.floor((py - 4) / row);
    } else {
      const longest = Math.max(...c.categories.map(t => t.length)), L = 54, R = W - 14, band = (R - L) / n, line = c.kind === "line" || area, slant = !line && longest * 6.6 > band, bottom = slant ? 78 : 30, T = 20; H = 300; shape = svg("svg", { viewBox: `0 0 ${W} ${H}` });
      const B = H - bottom, y = v => B - (v - axis.from) / (axis.to - axis.from) * (B - T), x = i => line ? n === 1 ? (L + R) / 2 : L + 30 + i / (n - 1) * (R - L - 60) : L + band * (i + .5);
      for (const t of axis.ticks) shape.append(svg("line", { x1: L, x2: R, y1: y(t), y2: y(t), class: t === 0 ? "base" : "grid" }), text(L - 6, y(t) + 4, tick(t), "end"));
      const every = line ? Math.max(1, Math.ceil(n * (Math.min(longest, 14) * 6.6 + 12) / (R - L))) : slant ? Math.max(1, Math.ceil(22 / band)) : 1;
      c.categories.forEach((t, i) => { if (i % every) return; shape.append(slant ? text(x(i) + 4, B + 14, cut(t, 15), "end", { transform: `rotate(-38 ${x(i) + 4} ${B + 14})` }) : text(x(i), B + 18, cut(t, 14))); });
      if (area) c.series.forEach((s, k) => {
        // קטע לכל רצף של ערכים: הלוך על הקצה העליון וחזור על התחתון
        let run = []; const flush = () => { if (run.length) shape.append(svg("path", { d: `M ${run.map(i => `${x(i).toFixed(1)} ${y(stacks[i][k][1]).toFixed(1)}`).join(" L ")} L ${run.toReversed().map(i => `${x(i).toFixed(1)} ${y(stacks[i][k][0]).toFixed(1)}`).join(" L ")} Z`, class: several ? "layer" : "layer pale", style: `fill:var(--s${k + 1})` })); run = []; };
        for (let i = 0; i < n; i++) if (stacks[i][k]) run.push(i); else flush(); flush(); if (!several) stroke(s, k, x, y);
      });
      else if (line) c.series.forEach((s, k) => stroke(s, k, x, y));
      else if (stacks) { const w = Math.max(1.5, Math.min(36, band * .7)); stacks.forEach((q, i) => { q.forEach((z, k) => { if (!z || z[0] === z[1]) return; const [a, b] = [y(z[0]), y(z[1])].sort((m, o) => m - o), gap = b - a > 4 ? 2 : 0; shape.append(rect(x(i) - w / 2, a + gap, w, b - a - gap, k)); });
        const t = round(sumAt(i)); if (!percent && n <= 15 && t.length * 6.6 < band && q.every(z => !z || z[1] >= 0)) shape.append(text(x(i), y(Math.max(0, ...q.filter(Boolean).map(z => z[1]))) - 5, t, "middle", { class: "value" })); }); }
      else { const bars = c.kind === "combo" ? 1 : S, w = Math.max(1.5, Math.min(24, (band * .82 - 2 * (bars - 1)) / bars)), all = bars * w + 2 * (bars - 1);
        c.categories.forEach((_, i) => c.series.slice(0, bars).forEach((s, k) => { const v = s.values[i]; if (v === null) return; const a = x(i) - all / 2 + k * (w + 2), b = y(0), e = y(v), r = Math.min(4, w / 2, Math.abs(b - e)), d = e < b ? 1 : -1;
          shape.append(svg("path", { d: `M ${a} ${b} V ${e + d * r} Q ${a} ${e} ${a + r} ${e} H ${a + w - r} Q ${a + w} ${e} ${a + w} ${e + d * r} V ${b} Z`, style: `fill:var(--s${k + 1})` }));
          if (S === 1 && n <= 15 && s.texts[i].length * 6.6 < band) shape.append(text(x(i), d > 0 ? e - 5 : e + 13, s.texts[i], "middle", { class: "value" })); })); if (c.kind === "combo") stroke(c.series[1], 1, x, y); }
      indexAt = px => line ? n === 1 ? 0 : Math.round((px - L - 30) / (R - L - 60) * (n - 1)) : Math.floor((px - L) / band);
    }
    if (several && !scatter) fig.append(el("div", { className: "legend" }, ...c.series.map((s, i) => el("span", {}, key(i), s.name))));
    shape.onpointermove = shape.onpointerdown = e => { const r = shape.getBoundingClientRect(); showTip(e, indexAt((e.clientX - r.left) / r.width * W, (e.clientY - r.top) / r.height * H)); }; shape.onpointerleave = () => tip.hidden = true;
    box.append(shape);
  }
  shape.setAttribute("role", "img"); shape.setAttribute("aria-label", c.title);
  fig.append(box, tip, ...c.notes.map(hint), pie ? "" : el("details", { className: "data" }, el("summary", { textContent: "הנתונים של הגרף" }), el("table", {}, el("thead", {}, el("tr", {}, el("th"), ...c.series.map(s => el("th", { textContent: s.name })))), el("tbody", {}, ...c.categories.map((t, i) => el("tr", {}, el("th", { textContent: t }), ...c.series.map(s => el("td", {}, el("bdi", { textContent: s.texts[i] })))))))));
  return fig;
}
const LEVELS = { none: "", bad: "חלש", middle: "בינוני", good: "טוב" };
/** חצי עיגול, מ-0 בצד שמאל עד סוף הסקלה בצד ימין, כמו בשעון של מכונית */
function gaugeView(g) {
  const point = (t, r) => { const a = Math.PI * (1 - t); return `${(100 + r * Math.cos(a)).toFixed(2)} ${(96 - r * Math.sin(a)).toFixed(2)}`; }, arc = (from, to, level) => svg("path", { d: `M ${point(from, 76)} A 76 76 0 0 1 ${point(to, 76)}`, class: `zone ${level}` });
  const shape = svg("svg", { viewBox: "0 0 200 108", "aria-hidden": "true" }, arc(0, 1, "back"), ...g.zones.map(z => arc(z.from, z.to, z.level)), ...(!g.zones.length && g.position ? [arc(0, g.position, "plain")] : []));
  if (g.position !== null) shape.append(svg("path", { d: `M ${point(g.position, 62)} L 100 96`, class: "needle" }), svg("circle", { cx: 100, cy: 96, r: 6, class: "hub" }));
  return el("figure", { className: `gauge ${g.level}` }, el("figcaption", {}, g.title, g.group !== null ? el("strong", { textContent: g.group }) : ""), shape, el("div", { className: "scale", dir: "ltr" }, el("bdi", { textContent: g.minText }), el("bdi", { textContent: g.maxText })),
    el("div", { className: "value" }, el("bdi", { textContent: g.text })), el("div", { className: "type" }, g.percent === null ? "" : el("bdi", { textContent: `${g.percent.toLocaleString("en")}%` }), LEVELS[g.level] ? ` ${LEVELS[g.level]}` : ""));
}
const gaugesBlock = r => (r.gauges || []).map(s => el("div", { className: "gaugeSet" }, s.chart ? chartView(s.chart) : el("div", { className: "gauges" }, ...s.gauges.map(gaugeView)), s.more ? hint(`יש עוד ${s.more.toLocaleString("he")} ערכים שלא מוצגים. כדאי לסנן את הדוח.`) : "", s.partial ? hint("הגרף חלקי: הוא מחושב רק מהשורות שהובאו. סינון או סיכום של השדות יקטינו את הדוח.") : ""));

// ---- דיאלוגים ----
function dialog(heading, ok, body, onOk, cancelText = "ביטול") {
  $("dlgTitle").textContent = heading; $("dlgHelp").hidden = !helpFor(heading); $("dlgOk").textContent = ok || ""; $("dlgOk").hidden = !ok; $("dlgCancel").textContent = cancelText;
  $("dlgBody").replaceChildren(el("div", { className: "form" }, ...body.filter(Boolean))); $("dlgError").hidden = true;
  $("dialog").querySelector("form").onsubmit = async e => {
    e.preventDefault(); $("dlgOk").disabled = true;
    try { await onOk?.(); $("dialog").close(); } catch (x) { $("dlgError").textContent = x.message; $("dlgError").hidden = false; }
    finally { $("dlgOk").disabled = false; }
  };
  if (!$("dialog").open) $("dialog").showModal();
}
$("dlgCancel").onclick = () => $("dialog").close();
/** שאלה של כן או לא, בלי לעצור את שאר המסך כמו חלון של הדפדפן */
const ask = (heading, text, yes) => new Promise(done => {
  let answer = false; dialog(heading, yes, text.split("\n").map(textContent => el("p", { textContent, style: "margin:0" })), () => { answer = true; });
  $("dialog").addEventListener("close", () => done(answer), { once: true });
});
const labeled = (text, input) => el("label", { className: "f" }, text, input);
const check = (text, input) => el("label", { className: "c" }, input, text);

function fieldDialog(original, target = original) {
  const f = { ...original, functions: structuredClone(original.functions) };
  // כשהפונקציות משתנות, הסוג של השדה משתנה, והדיאלוג נבנה מחדש עם האפשרויות המתאימות לו
  const kind = shown(f), base = kindOf(f), m = f.format, x = {}, source = f.formula || f.calc ? f.kind || "decimal" : column(f)?.kind;
  const redraw = change => { const y = read(); change(y.functions); fieldDialog({ ...f, ...y }, target); };
  const functionRows = fromDatabase(f) ? el("div", {}, "פונקציות SQL", ...f.functions.map((g, i) => {
    const before = kindAfter(source, f.functions.slice(0, i)), info = fn(g.name);
    const arg = info?.argument === "none" || !info ? null : el("input", { value: g.argument || "", placeholder: info.argumentLabel, ariaLabel: info.argumentLabel, size: 14, type: info.argument === "number" || numeric(before) ? "number" : "text", step: "any" });
    if (arg) arg.oninput = () => g.argument = arg.value;
    const options = schema.functions.filter(s => s.accepts.includes(before)).map(s => [s.name, s.label]);
    if (!options.some(o => o[0] === g.name)) options.unshift([g.name, (info?.label || g.name) + " (לא מתאימה לסוג השדה)"]);
    return el("div", { className: "row" }, select(options, g.name, v => redraw(list => list[i] = { name: v, argument: null }), "פונקציה"), arg, button("✕", () => redraw(list => list.splice(i, 1)), { ariaLabel: "הסרת הפונקציה" }));
  }), schema.functions.some(s => s.accepts.includes(base)) ? el("div", {}, button("הוספת פונקציה", () => redraw(list => list.push({ name: schema.functions.find(s => s.accepts.includes(base)).name, argument: null })), { className: "small" })) : null) : null;
  x.header = el("input", { value: f.header, placeholder: describe(f.table, f.column) || f.column });
  x.aggregate = select(aggregatesFor(base), f.aggregate, () => {});
  x.decimals = el("input", { type: "number", min: 0, max: 10, value: m.decimals ?? "", placeholder: "אוטומטי" });
  x.thousands = select([["", "אוטומטי"], ["1", "כן: 1,234"], ["0", "לא: 1234"]], m.thousands === true ? "1" : m.thousands === false ? "0" : "", () => {});
  if (["integer", "decimal", "text"].includes(source || f.kind) && !f.functions.length && ["none", "min", "max"].includes(f.aggregate)) x.nd = select([["", column(f)?.numberDate && column(f).numberDate !== "none" ? "לפי ההגדרה הכללית" : "לא"], ["yearMonth", "חודש ושנה: 202612 ← 12/2026"], ["yearMonthDay", "תאריך מלא: 20261230 ← 30/12/2026"], ...(column(f)?.numberDate && column(f).numberDate !== "none" ? [["none", "להציג כמספר"]] : [])], m.numberDate || "", () => {});
  x.date = select([["", "אוטומטי"], ...schema.dateFormats.map(d => [d, d])], m.dateFormat || "", () => {});
  x.align = select([["auto", "אוטומטי"], ["right", "ימין"], ["center", "מרכז"], ["left", "שמאל"]], m.align || "auto", () => {});
  x.width = el("input", { type: "number", min: 40, max: 800, value: m.width ?? "", placeholder: "אוטומטי" });
  x.hidden = el("input", { type: "checkbox", checked: !!m.hidden });
  const int = i => i.value === "" ? null : Number(i.value);
  const read = () => ({ header: x.header.value.trim(), aggregate: x.aggregate.value || "none", functions: f.functions,
    format: { decimals: int(x.decimals), thousands: x.thousands.value === "" ? null : x.thousands.value === "1", dateFormat: x.date.value || null, align: x.align.value, width: int(x.width), hidden: x.hidden.checked, numberDate: x.nd ? x.nd.value || null : null } });
  dialog(`מאפייני השדה ${f.column}`, "אישור", [labeled("כותרת", x.header), functionRows, fromDatabase(f) && !f.isAggregate ? labeled("פונקציית סיכום (שאר השדות עוברים ל-GROUP BY)", x.aggregate) : null, numeric(kind) || numeric(base) || f.aggregate !== "none" ? labeled("ספרות אחרי הנקודה", x.decimals) : null,
    numeric(kind) || numeric(base) ? labeled("הפרדת אלפים", x.thousands) : null, x.nd ? labeled("הערך מייצג תאריך", x.nd) : null, kind === "date" || x.nd ? labeled("תבנית תאריך", x.date) : null, labeled("יישור", x.align), labeled("רוחב העמודה (פיקסלים)", x.width),
    check("הסתרת השדה בדוח. עדיין אפשר למיין, לקבץ ולסכם לפיו", x.hidden)], () => {
    const y = read(), labels = y.functions.map(g => fn(g.name)?.label.replace(/ \(.*/, "")).join(", ");
    const automatic = !y.header || y.header === target.autoHeader; // כותרת שנכתבה ביד לא מוחלפת
    Object.assign(target, y, automatic ? { header: labels ? `${describe(f.table, f.column) || f.column} (${labels})` : "" } : {});
    target.autoHeader = automatic ? target.header : null;
    if ((target.aggregate === "sum" || target.aggregate === "average") && !numeric(kindOf(target))) target.aggregate = "none";
    changed();
  });
}
function parameterDialog(p, suggested = "") {
  const x = { name: el("input", { value: p?.name || suggested, required: true, readOnly: !!p && (!!report.combine || isShared(p)), pattern: "[\\p{L}_][\\p{L}\\p{N}_]*", title: "אותיות, ספרות וקו תחתון, בלי רווחים" }), label: el("input", { value: p?.label || "", maxLength: 100 }), category: el("input", { value: p?.category || "", placeholder: NO_CATEGORY, maxLength: 60 }), hint: el("input", { value: p?.hint || "", maxLength: 200 }), required: el("input", { type: "checkbox", checked: !!p?.required }), multiple: el("input", { type: "checkbox", checked: !!p?.multiple }), shared: el("input", { type: "checkbox", checked: isShared(p) }) };
  x.multiple.onchange = () => { drawLimits(); };
  x.category.setAttribute("list", "categories");
  const categories = el("datalist", { id: "categories" }, ...[...new Set(report.parameters.map(q => q.category).filter(Boolean))].map(value => el("option", { value })));
  const d = { default: p?.default || "", min: p?.min || "", max: p?.max || "", maxLength: p?.maxLength ?? "" }, limits = el("div", { className: "form" }), source = el("div", { className: "form" });
  let kind = p?.kind || (suggested ? guessKind(suggested) : "text"), mode = p ? choiceKind(p) : "";
  const choice = { options: (p?.choice?.options || []).map(o => o.label ? `${o.value} = ${o.label}` : o.value).join("\n"), table: p?.choice?.table || "", valueColumn: p?.choice?.valueColumn || "", labelColumn: p?.choice?.labelColumn || "", sql: p?.choice?.sql || "" };
  /** ערך קבוע, ובתאריך גם ערך יחסי */
  const valueRow = (key, text) => {
    const relative = kind === "date" || kind === "month" ? select([["", kind === "month" ? "חודש קבוע" : "תאריך קבוע"], ...(kind === "month" ? RELATIVE_MONTHS : RELATIVE)], name(RELATIVE, d[key]) ? d[key] : "", v => { d[key] = v; drawLimits(); }, text) : null;
    return el("div", {}, text, el("div", { className: "row" }, relative, relative?.value ? null : valueInput(kind, d[key], v => d[key] = v, text)));
  };
  const drawLimits = () => limits.replaceChildren(x.multiple.checked ? "" : valueRow("default", "ברירת מחדל"), ...(numeric(kind) || kind === "date" || kind === "month" ? [valueRow("min", "הערך הנמוך ביותר"), valueRow("max", "הערך הגבוה ביותר")] : []),
    ...(kind === "text" ? [labeled("אורך מרבי", (() => { const i = el("input", { type: "number", min: 1, max: 4000, value: d.maxLength, placeholder: "ללא הגבלה" }); i.onchange = () => d.maxLength = i.value; return i; })())] : []));
  const build = () => {
    if (mode === "options") {
      const options = choice.options.split("\n").map(l => l.trim()).filter(Boolean).map(l => { const [, v, t] = /^(.*?)(?:\s*=\s*(.*))?$/.exec(l); return { value: v.trim(), label: t || null }; });
      if (!options.length) throw new Error("הרשימה ריקה. כותבים ערך בכל שורה."); return { options };
    }
    if (mode === "table") { if (!choice.table || !choice.valueColumn) throw new Error("יש לבחור טבלה ושדה ערך."); return { table: choice.table, valueColumn: choice.valueColumn, labelColumn: choice.labelColumn || null }; }
    if (mode === "sql") { if (!choice.sql.trim()) throw new Error("השאילתה של הרשימה ריקה."); return { sql: choice.sql }; }
    return null;
  };
  const drawSource = () => {
    const parts = [labeled("איך בוחרים ערך", select([["", "הקלדה חופשית"], ["options", "רשימה קבועה"], ["table", "רשימה מתוך טבלה"], ...(me.allowSql || mode === "sql" ? [["sql", "רשימה לפי שאילתה"]] : [])], mode, v => { mode = v; drawSource(); }))], preview = el("p", { className: "hint", role: "status" });
    if (mode === "options") { const t = el("textarea", { rows: 5, value: choice.options, placeholder: "1 = פעיל\n2 = סגור" }); t.oninput = () => choice.options = t.value; parts.push(labeled("ערך בכל שורה. אפשר להוסיף תיאור אחרי סימן =", t)); }
    if (mode === "table") {
      const own = new Set([...report.fields, ...report.filters].map(f => f.table).filter(Boolean)), all = databaseTables().sort((a, b) => own.has(b.id) - own.has(a.id));
      const columns = (table(choice.table)?.columns || []).map(c => [c.name, fieldName(choice.table, c.name)]);
      parts.push(labeled("טבלה", select([["", "בחירת טבלה"], ...all.map(t => [t.id, tableName(t.id)])], choice.table, v => { choice.table = v; const t = table(v); choice.valueColumn = t?.columns.find(c => c.isKey)?.name || t?.columns[0]?.name || ""; choice.labelColumn = t?.columns.find(c => c.kind === "text")?.name || ""; drawSource(); })),
        labeled("הערך שיישלח", select([["", "בחירת שדה"], ...columns], choice.valueColumn, v => choice.valueColumn = v)), labeled("התיאור שיוצג", select([["", "כמו הערך"], ...columns], choice.labelColumn, v => choice.labelColumn = v)));
    }
    if (mode === "sql") { const t = el("textarea", { className: "code", dir: "ltr", rows: 4, value: choice.sql, placeholder: "SELECT Id, Name FROM dbo.Table ORDER BY Name", spellcheck: false }); t.oninput = () => choice.sql = t.value; parts.push(labeled("העמודה הראשונה היא הערך, השנייה התיאור", t)); }
    if (mode === "table" || mode === "sql") parts.push(el("div", { className: "row" }, button("בדיקת הרשימה", async () => {
      preview.textContent = "טוען…";
      try { const o = await json("/api/choices", { report: { ...toServer(), parameters: [{ name: "x", kind, choice: build() }] }, parameter: "x" }); preview.textContent = o.length ? `${o.length} ערכים: ${o.slice(0, 5).map(v => v.label || v.value).join(", ")}${o.length > 5 ? "…" : ""}` : "הרשימה ריקה."; } catch (e) { preview.textContent = e.message; }
    }, { className: "small" }), preview));
    source.replaceChildren(...parts);
  };
  drawLimits(); drawSource();
  dialog(p ? `מאפייני הפרמטר ${p.name}` : "פרמטר חדש", "אישור", [labeled("שם (משמש גם בשאילתה וב-API)", x.name), labeled("כיתוב שיוצג בהרצה", x.label), labeled("קטגוריה", x.category), categories,
    labeled("סוג הערך", select(Object.entries(KINDS), kind, v => { kind = v; Object.assign(d, { default: "", min: "", max: "", maxLength: "" }); drawLimits(); })), source, p?.rangeStart ? null : check("אפשר לבחור כמה ערכים, ברשימה דואלית. בסינון משתמשים ב\"שווה\" או ב\"שונה\"", x.multiple), limits, labeled("הסבר למי שמריץ", x.hint), check("חובה להזין ערך", x.required), me.isAdmin ? check("פרמטר קבוע: קיים בכל הדוחות, ומסמנים אותו לפי הצורך", x.shared) : null, isShared(p) ? hint("שינוי כאן חל על כל הדוחות שמשתמשים בפרמטר.") : null], async () => {
    const n = x.name.value.trim();
    if (report.parameters.some(q => q !== p && q.name.toLowerCase() === n.toLowerCase())) throw new Error("כבר יש פרמטר בשם הזה.");
    const v = { name: n, label: x.label.value.trim() || null, category: x.category.value.trim() || null, hint: x.hint.value.trim() || null, kind, default: x.multiple.checked ? null : d.default || null, min: d.min || null, max: d.max || null, maxLength: kind === "text" && d.maxLength ? Number(d.maxLength) : null, choice: build(), required: x.required.checked, multiple: x.multiple.checked, rangeStart: p?.rangeStart || null, shared: me.isAdmin ? x.shared.checked : !!p?.shared };
    if (!isShared(p) && sharedOf(n) && (!p || v.shared)) throw new Error("כבר יש פרמטר קבוע בשם הזה. אפשר לסמן אותו ברשימת הפרמטרים הקבועים, או לבחור שם אחר.");
    const reset = p && (p.default !== v.default || p.multiple !== v.multiple), others = p ? withPair(p, report.parameters).filter(q => q !== p) : [];
    if (me.isAdmin && v.shared) { await saveShared(others.map(q => q.rangeStart ? { ...q, rangeStart: n } : q).concat(v)); for (const q of others) q.shared = true; }
    else if (me.isAdmin && isShared(p)) { await deleteShared(p.name); for (const q of others) q.shared = false; }
    if (p) for (const q of report.parameters) if (q.rangeStart === p.name) q.rangeStart = n;
    if (p) { for (const f of [...report.filters, ...(report.procedure?.arguments || [])]) if (f.parameter === p.name) f.parameter = n; for (const { calc: c } of report.fields.filter(f => f.calc)) { if (c.period?.baseParameter === p.name) c.period.baseParameter = n; for (const x of c.conditions || []) if (x.parameter === p.name) x.parameter = n; } if (p.name !== n) { values[n] = values[p.name]; report.sql = renameInSql(report.sql, p.name, n) ?? null; for (const c of report.ctes) c.sql = renameInSql(c.sql, p.name, n); } if (reset) delete values[n]; Object.assign(p, v); } else report.parameters.push(v);
    changed(); if (!p && !suggested) offerLink(v);
  });
}

// ---- הרצה ברקע: המסך נשאר פעיל, ואפשר לבטל ----
let running = null;
const newId = () => crypto.randomUUID?.() || "10000000-1000-4000-8000-100000000000".replace(/[018]/g, c => (c ^ crypto.getRandomValues(new Uint8Array(1))[0] & 15 >> c / 4).toString(16));
/** total: כמה שורות צפויות, אם ידוע. action מקבל את האות לביטול ואת הכותרת שלפיה השרת מדווח על ההתקדמות. */
async function work(text, action, total = 0) {
  running?.abort();
  const control = running = new AbortController(), start = Date.now(), id = newId();
  let state = null, asking = false;
  const tick = () => { if (running === control) { const [percent, about] = progressOf(state, total); $("bar").hidden = false; if (percent === null) $("bar").removeAttribute("value"); else $("bar").value = percent; $("statusText").textContent = [`${text} ${Math.floor((Date.now() - start) / 1000)} שניות`, about, percent !== null && `${percent}%`].filter(Boolean).join("  |  "); } };
  const poll = async () => { if (asking || control.parts) return tick(); asking = true; try { const r = await fetch(`/api/progress/${id}`, { signal: control.signal }); if (r.status === 200) state = await r.json(); } catch { } finally { asking = false; } tick(); };
  control.progress = s => { control.parts = true; state = s; tick(); };
  tick(); const timer = setInterval(poll, 400);
  shell?.changed(); $("status").hidden = false; $("run").disabled = $("runTo").disabled = $("export").disabled = $("printReport").disabled = $("letters").disabled = true;
  try { return await action(control.signal, { "X-Progress-Id": id }, control.progress); }
  finally { clearInterval(timer); if (running === control) { running = null; shell?.changed(); $("status").hidden = true; $("run").disabled = $("runTo").disabled = false; $("export").disabled = $("printReport").disabled = $("letters").disabled = !last; if (isSeparate()) $("letters").disabled = true; } }
}
$("cancel").onclick = () => running?.abort();

/** פרמטר שרק תנאים או שדות לא פעילים משתמשים בו. לא מבקשים לו ערך. */
function idleParameter(p, base = report) {
  const list = [base, ...(base.combine?.parts || []).map(q => q.report)], same = n => n?.toLowerCase() === p.name.toLowerCase();
  const by = (r, off) => (r.filters || []).some(f => !!f.disabled === off && same(f.parameter)) || (r.fields || []).some(f => !!f.disabled === off && f.calc && (same(f.calc.period?.baseParameter) || (f.calc.conditions || []).some(c => same(c.parameter))));
  const elsewhere = r => (r.procedure?.arguments || []).some(a => same(a.parameter)) || [r.sql, ...Object.values(r.scripts || {}), ...(r.fields || []).map(f => f.script)].some(t => t?.toLowerCase().includes(p.name.toLowerCase()));
  return list.some(r => by(r, true)) && !list.some(r => by(r, false) || elsewhere(r));
}
const askedParameters = () => report.parameters.filter(p => !idleParameter(p));
const OUTPUTS = [["screen", "הצגה על המסך"], ["xlsx", "Excel (xlsx)"], ["pdf", "PDF"], ["print", "הדפסה"]];
/** choose: לפתוח את הדיאלוג גם כשאין ערכים להזין, כדי לבחור פלט */
function startRun(choose = false) {
  if (recalling) return void recalling.then(() => startRun(choose));
  showError("");
  if (report.combine) { const n = report.combine.parts.length; if (n < (isSeparate() ? 1 : 2)) return showError(n ? "כדי לאחד צריך לפחות שתי שאילתות." : "עוד לא נוספו שאילתות לשילוב."); }
  else if (!report.procedure && report.sql === null && !activeFields().length) return showError(report.fields.length ? "כל השדות מסומנים כלא פעילים. יש להפעיל לפחות שדה אחד." : "יש לבחור לפחות שדה אחד.");
  // פרמטר שנכתב בשאילתה ועוד לא הוגדר נוסף לבד, והערך שלו מתבקש עכשיו
  const found = undefinedParameters();
  if (found.length) { defineParameters(found); changed(); }
  const procs = procedures();
  const wanted = askedParameters();
  if (!choose && !wanted.length && !procs.length) return guard(execute)();
  const output = { format: "screen", orientation: "portrait" }, page = labeled("כיוון הדף", select([["portrait", "לאורך"], ["landscape", "לרוחב"]], output.orientation, v => output.orientation = v)); page.hidden = true;
  const outputs = [labeled("פלט", select(OUTPUTS, output.format, v => { output.format = v; page.hidden = v !== "pdf" && v !== "print"; })), page];
  const groups = byCategory(wanted), range = p => wanted.find(q => q.rangeStart === p.name && (q.category || "") === (p.category || "")), one = p => {
    if (p.rangeStart && wanted.some(q => q.name === p.rangeStart && range(q) === p)) return null; // מוצג יחד עם ההתחלה
    const end = range(p); if (!end) return single(p);
    return el("div", { className: "f" }, el("span", { textContent: `${p.label || p.name}${p.required || end.required ? " *" : ""}` }), el("div", { className: "row range" }, "מ", parameterInput({ ...p, label: `${p.label || p.name} מ` }, valueOf(p), v => values[p.name] = v), "עד", parameterInput(end, valueOf(end), v => values[end.name] = v)), p.hint ? el("span", { className: "type", textContent: p.hint }) : null);
  }, single = p => el("div", { className: "f" }, el("span", { textContent: `${p.label || p.name}${p.required ? " *" : ""}${found.includes(p.name) ? ` (פרמטר חדש, ${KINDS[p.kind]})` : ""}` }), parameterInput(p, valueOf(p), v => values[p.name] = v), linksOf(p).length ? null : el("span", { className: "uses missing", textContent: "לא מקושר לשאילתה. הערך לא ישפיע." }), p.hint ? el("span", { className: "type", textContent: p.hint }) : null);
  const inputs = groups.map(([category, list]) => groups.length > 1 || category !== NO_CATEGORY ? el("fieldset", {}, el("legend", { textContent: category }), ...list.map(one).filter(Boolean)) : el("div", { className: "form" }, ...list.map(one).filter(Boolean)));
  dialog("הרצת הדוח", report.procedure ? "הרצת הפרוצדורה" : "הרצה", [wanted.length && !procs.length ? hint("ערך ריק: התנאי שלו לא מופעל.") : null, ...inputs, rememberRow(wanted), ...outputs, procs.length ? el("p", { className: "notice", textContent: `${procs.length > 1 ? "ירוצו הפרוצדורות" : "תורץ הפרוצדורה"} ${procs.join(", ")}. רצות רק פרוצדורות שקוראות נתונים.` }) : null], () => {
    const missing = wanted.find(p => p.required && !valueOf(p)); if (missing && !report.scripts.parameters.trim()) throw new Error(`יש להזין ערך עבור ${missing.label || missing.name}.`);
    guard(execute)(output); // לא ממתינים: הדיאלוג נסגר וההרצה ממשיכה ברקע
  });
}
/** מזהה של הרצה אחת. כל התוצאות של אותו סקריפט מגיעות מאותה הרצה, גם כשעוברים ביניהן. */
let batchId = null; const nextBatch = () => batchId = Array.from(crypto.getRandomValues(new Uint8Array(12)), b => b.toString(16).padStart(2, "0")).join("");
async function execute(output = null) {
  const used = Object.fromEntries(askedParameters().map(p => [p.name, valueOf(p)])), owner = report;
  const sent = toServer(), asked = activeFields(); let counted = null;
  if (!report.procedure) {
    try { counted = await work("בודק כמה רשומות יחזרו,", (signal, headers) => json("/api/count", { report: sent, values: used }, { signal, headers })); }
    catch (e) { if (isSeparate() && e.status) counted = null; // השגיאה תוצג ליד השאילתה שלה, והאחרות ירוצו
      else if (e.status !== 502 || !await ask("ספירת הרשומות נכשלה", `${e.message}\nלהריץ את הדוח בלי לדעת כמה רשומות יחזרו?`, "הרצה")) throw e; }
    if (owner !== report) return;
    if (counted?.confirm && !await ask("הדוח גדול", `הדוח יחזיר ${counted.exact ? "" : "יותר מ-"}${(counted.exact ? counted.rows : counted.limit).toLocaleString("en")} רשומות. להריץ אותו? אפשר גם לבטל ולהוסיף סינון.`, "הרצה")) return;
  }
  if (isSeparate()) return executeSeparate(used, counted, owner, output);
  const r = await work("הדוח רץ,", (signal, headers) => json("/api/run", { report: sent, values: used, rows: wantedRows(), batchId: nextBatch() }, { signal, headers }), expected(counted, wantedRows() || schema.previewRows));
  if (owner !== report) return; // בינתיים נפתח דוח אחר
  scriptKinds(r, asked);
  if (report.procedure || report.sql !== null || report.combine) {
    // שדה שהוסר מהשאילתה מוסר גם מהדוח
    takeColumns(r);
    drawTabs(); drawPanel();
  }
  drawResult(r, used, counted, wantedRows()); showResult(); remember();
  if (JSON.stringify(sent) !== JSON.stringify(toServer())) return refreshLayout(); // הדוח נערך בזמן ההרצה
  if (output && output.format !== "screen") await exportFile(output);
}
/** מתאים את השדות של הדוח לעמודות שהשאילתה, הסקריפט או הפרוצדורה החזירו */
function takeColumns(r) {
  if (!report.procedure) for (const f of report.fields.filter(f => !f.script && !r.sourceColumns.some(c => c.header === f.column))) dropField(f);
  for (const [i, c] of r.sourceColumns.entries()) { const f = report.fields.find(x => !x.script && x.column === c.header); if (f) f.kind = c.kind; else report.fields.splice(report.combine ? i : report.fields.length, 0, { uid: uid(), table: "", column: c.header, header: "", kind: c.kind, aggregate: "none", format: report.combine ? c.format : {}, functions: [] }); }
}
/** lazy: בדוח ארוך נבנות רק השורות שקרובות למה שרואים. בהדפסה נבנות כולן. */
function reportTable(r, lazy = false, color = null) {
  const active = activeFields();
  const cell = (tag, text, c) => {
    const kind = c && (numeric(c.kind) ? "num" : c.kind === "date" ? "date" : "");
    const e = el(tag, { className: kind || "" }, kind ? el("span", { textContent: text }) : text);
    if (c?.align && c.align !== "auto") e.style.textAlign = c.align;
    if (c?.width) e.style.width = e.style.minWidth = c.width + "px";
    return e;
  };
  // רקע בלי צבע טקסט מקבל טקסט כהה או לבן, לפי מה שקריא עליו. בלי זה, רקע בהיר במראה כהה היה מסתיר את הטקסט.
  const readableOn = hex => { const [r, g, b] = [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16)); return r * .299 + g * .587 + b * .114 > 140 ? "#1c2b33" : "#fff"; };
  const paint = (td, s) => { if (!s) return; if (s.color && !s.background) { td.classList.add("toned"); td.style.setProperty("--tone", s.color); } Object.assign(td.style, { color: s.background ? s.color || readableOn(s.background) : "", background: s.background || "", fontWeight: s.bold ? "700" : "", fontStyle: s.italic ? "italic" : "" }); };
  const rowOf = row => {
    const tr = el("tr", { className: row.kind + (row.pageBreakAfter ? " break" : "") }), pad = row.kind === "groupHeader" || row.kind === "groupFooter" ? 9 + row.level * 18 : 0;
    if (row.text !== null && row.cells.every(c => c === "")) { const td = el("td", { colSpan: r.columns.length, textContent: row.text }); if (pad) td.style.paddingInlineStart = pad + "px"; tr.append(td); }
    else row.cells.forEach((c, i) => { const td = i === 0 && row.text !== null ? el("td", { textContent: row.text }) : cell("td", c, r.columns[i]); if (color && row.kind === "detail") color(td, c, i); paint(td, row.styles?.[i]); if (i === 0 && pad) td.style.paddingInlineStart = pad + "px"; tr.append(td); });
    return tr;
  }, head = el("thead", {}, el("tr", {}, ...r.columns.map(c => { const th = cell("th", c.header, { ...c, kind: "" }), f = lazy && !isSeparate() && active[c.field]; return f ? dragHeader(th, f) : th; }))), SIZE = 200;
  if (!lazy || r.rows.length <= SIZE * 3) return el("table", { className: "report" }, head, el("tbody", {}, ...r.rows.map(rowOf)));
  // שורה מוסתרת עם הטקסט הארוך בכל עמודה קובעת את הרוחב, כדי שהעמודות לא יזוזו בזמן הגלילה
  const longest = r.columns.map(() => ""); for (const row of r.rows) if (row.text === null) row.cells.forEach((c, i) => { if (c && c.length > longest[i].length) longest[i] = c; });
  const sizer = el("tr", { className: "sizer", ariaHidden: "true" }, ...longest.map((t, i) => cell("td", t, r.columns[i])));
  let height = 31; const parts = []; for (let i = 0; i < r.rows.length; i += SIZE) { const b = el("tbody"); b.from = i; b.count = Math.min(SIZE, r.rows.length - i); parts.push(b); }
  const empty = (b, h) => { b.filled = false; b.replaceChildren(el("tr", {}, el("td", { className: "gap", colSpan: r.columns.length, style: `height:${h}px` }))); };
  const fill = b => { b.filled = true; b.replaceChildren(...r.rows.slice(b.from, b.from + b.count).map(rowOf)); };
  const watch = new IntersectionObserver(list => { for (const { target: b, isIntersecting } of list) { if (isIntersecting && !b.filled) fill(b); else if (!isIntersecting && b.filled && b.offsetHeight) empty(b, b.offsetHeight); } }, { root: $("output"), rootMargin: "1200px 0px" });
  for (const [i, b] of parts.entries()) { if (i) empty(b, b.count * height); else fill(b); watch.observe(b); }
  return el("table", { className: "report", ariaRowCount: r.rows.length + 1 }, head, el("tbody", {}, sizer), ...parts);
}
/** ההערות שמעל תוצאה אחת */
function notesOf(r) {
  const notes = [...r.warnings], outs = Object.entries(r.outputs), details = r.rows.filter(x => x.kind === "detail").length;
  if (r.shortened) notes.push("מוצגת רק תחילת הדוח. הסיכומים שמוצגים והייצוא כוללים את כל השורות שהתקבלו.");
  else if (r.truncated) notes.push(`מוצגות ${details.toLocaleString("en")} השורות הראשונות, והסיכומים כוללים רק אותן. ${details < schema.screenRows ? "כדי לראות הכול מסמנים \"כל השורות\". " : ""}בייצוא ייכללו כל השורות, עד ${schema.exportRows.toLocaleString("en")}.`);
  if (outs.length) notes.push("ערכים שהפרוצדורה החזירה: " + outs.map(([k, v]) => `\u2066${k} = ${v ?? "NULL"}\u2069`).join(", "));
  return notes.map(textContent => el("p", { className: "notice", textContent }));
}
const resultBody = (r, lazy = true) => lookBody(r, reportLook(), { lazy, keys: codeFields() });
/** כפתור שמביא עוד שורות למסך, כשלא הכול מוצג */
const hasMore = (r, rows) => (r.truncated || r.shortened) && (rows || schema.previewRows) < schema.screenRows, moreButton = (x, counted) => x.more ? button(counted?.exact && counted.rows <= schema.screenRows && !report.scripts.rows.trim() ? `הצגת כל ${counted.rows.toLocaleString("en")} השורות` : "הצגת כל השורות", guard(x.more), { className: "main" }) : "";
/** הבחירה "כל השורות" נשארת גם להרצות הבאות של הדוח, עד שפותחים דוח אחר */
const wantedRows = () => $("allRows").checked ? schema.screenRows : null;
// הסרת הסימון חלה מההרצה הבאה. אין טעם להסתיר שורות שכבר הגיעו.
$("allRows").onchange = guard(async () => { if (last && !running && $("allRows").checked) for (const x of last.parts || [last]) await x.more?.(); });
/** הכותרות של הדוח, על המסך ובהדפסה */
function headingOf(at, by) {
  const p = report.page, about = [p.date && at && `בתאריך ${at}`, p.user && by && `על ידי \u2068${by}\u2069`].filter(Boolean);
  return { title: p.title.trim() || report.name, subtitle: p.subtitle.trim(), produced: about.length ? "הופק " + about.join(" ") : "", footer: p.footer.trim(), pageNumbers: p.pageNumbers };
}
const headingBlock = (h, fallback = "") => el("div", { className: "heading" }, h.title || fallback ? el("h1", { textContent: h.title || fallback }) : null, h.subtitle ? el("p", { className: "subtitle", textContent: h.subtitle }) : null, h.produced ? el("p", { className: "produced", textContent: h.produced }) : null);
/** התוצאות של סקריפט. המעבר ביניהן לא מריץ אותו שוב. השדות של הדוח מתחלפים, כי לכל תוצאה עמודות אחרות. */
function drawSets(r) {
  const many = report.batch && r.sets?.length > 1; $("views").hidden = !many; if (!many) return;
  $("views").replaceChildren(...r.sets.map((n, i) => button(`תוצאה ${i + 1} (${n.toLocaleString("en")})`, guard(async () => {
    if (i === report.batch.resultSet) return; if ((report.groups.length || report.totals.length || report.gauges.length || report.sorts.length) && !confirm("לתוצאה אחרת יש עמודות אחרות, ולכן הקבוצות, הסיכומים והגרפים של הדוח יימחקו. להמשיך?")) return;
    const run = last, asked = []; report.batch = { resultSet: i }; for (const f of [...report.fields]) dropField(f);
    const next = await work("מביא את התוצאה,", (signal, headers) => json("/api/run", { report: toServer(), values: run.values, rows: run.rows, batchId }, { signal, headers })); if (last !== run) return;
    takeColumns(next); scriptKinds(next, asked); changed(); clearTimeout(refreshTimer); drawResult(next, run.values, null, run.rows);
  }), { role: "tab", ariaSelected: String(i === report.batch.resultSet) })), button("כל התוצאות יחד", guard(() => {
    const d = toServer(), parts = r.sets.map((_, i) => ({ name: `תוצאה ${i + 1}`, report: { ...d, name: null, fields: i === report.batch.resultSet ? d.fields : [], groups: i === report.batch.resultSet ? d.groups : [], totals: i === report.batch.resultSet ? d.totals : [], gauges: i === report.batch.resultSet ? d.gauges : [], sorts: [], parameters: d.parameters, batch: { resultSet: i } } }));
    const whole = { name: d.name ? `${d.name}, כל התוצאות` : null, database: d.database, fields: [], parameters: d.parameters, combine: { mode: "separate", parts } };
    if (shell) shell.open({ definition: whole }); else if (!unsaved() || confirm("הדוח הנוכחי יוחלף, ושינויים שלא נשמרו יאבדו. להמשיך?")) load(fromServer(null, whole));
  }), { title: "דוח חדש שמציג טבלה לכל תוצאה של הסקריפט" }));
}
let chartRuns = [];
/** הגרפים של ההרצה האחרונה, במסך משלהם */
function drawCharts() {
  const runs = chartRuns.filter(x => x.r?.gauges?.length), none = !isSeparate() && !report.gauges.length;
  $("charts").replaceChildren(...(runs.length && !none ? runs.flatMap(x => [x.name ? el("h2", { textContent: x.name }) : "", ...gaugesBlock(x.r)])
    : none ? [hint("עדיין אין גרפים בדוח. אפשר להוסיף גרף מכל שדה שנמצא בו."), el("div", {}, button("הוספת גרף", () => openScreen("gauges"), { className: "main" }))]
      : [hint(!last ? "אחרי ההרצה הגרפים יופיעו כאן." : isSeparate() ? "אין גרפים בשאילתות שהורצו. את הגרפים מגדירים בכל דוח בנפרד, לפני השילוב." : "אחרי הרצה מחדש הגרפים יופיעו כאן.")]));
}
function drawHeading() { if (last?.at) $("output").querySelector(".heading")?.replaceWith(headingBlock(headingOf(last.at, last.by))); }
function drawResult(r, used, counted = last?.counted, rows = last?.rows) {
  last = { r, runId: r.runId, values: used, counted, rows, at: r.at, by: r.by };
  // הערכים שמוצגים הם אלה שהדוח רץ איתם. בהרצה חוזרת נשלחים הערכים שהוזנו, והסקריפט רץ עליהם שוב.
  drawUsed({ ...used, ...Object.fromEntries(Object.entries(r.values || {}).map(([k, v]) => [k, v ?? ""])) }, counted); $("views").hidden = true;
  drawSets(r);
  const run = last; run.more = !hasMore(r, rows) ? null : async () => {
    const more = await work("מביא עוד שורות,", (signal, headers) => json("/api/run", { report: toServer(), values: run.values, runId: run.runId, cachedOnly: procedures().length > 0, rows: schema.screenRows }, { signal, headers }), expected(counted, schema.screenRows));
    if (last === run) { $("allRows").checked = true; drawResult(more, run.values, counted, schema.screenRows); }
  };
  $("messages").replaceChildren(...notesOf(r), moreButton(run, counted));
  $("output").replaceChildren(headingBlock(headingOf(r.at, r.by)), resultBody(r)); chartRuns = [{ name: "", r }]; drawCharts(); drawResultGroups();
  $("sql").textContent = r.sql || ""; $("sqlBox").hidden = !r.sql; applyView();
}
/** שורת הסיכום שמעל התוצאה: כמה רשומות, ועם אילו ערכים הדוח רץ */
function drawUsed(used, counted) {
  const total = counted?.rows == null ? "" : `${counted.exact ? "" : "יותר מ-"}${(counted.exact ? counted.rows : counted.limit).toLocaleString("en")} רשומות${report.scripts.rows.trim() ? " מהמסד, לפני הסקריפט" : ""}`;
  $("stale").hidden = true; $("export").disabled = $("printReport").disabled = false; $("letters").disabled = isSeparate();
  const title2 = p => report.parameters.some(q => q.rangeStart === p.name) ? `${p.label || p.name} מ` : p.label || p.name;
  const show = (p, v) => p.multiple ? (a => a.length ? a.slice(0, 4).map(x => one(p, x)).join(", ") + (a.length > 4 ? ` ועוד ${a.length - 4}` : "") : "ללא")(listOf(v)) : one(p, v), one = (p, v) => choiceKind(p) && choiceLabels.get(p.name)?.get(v) ? choiceLabels.get(p.name).get(v) : p.choice?.options?.find(o => o.value === v)?.label ? p.choice.options.find(o => o.value === v).label : v === "" || v === undefined ? "ללא" : p.kind === "date" || p.kind === "month" ? v.slice(0, 10).split("-").reverse().join("/") : p.kind === "boolean" ? (v === "true" ? "כן" : "לא") : v;
  last.summary = report.parameters.filter(p => p.name in used).map(p => `${title2(p)}: \u2068${show(p, used[p.name])}\u2069`).join("  |  ");
  $("used").hidden = !last.summary && !total; $("usedText").textContent = [total, last.summary].filter(Boolean).join("  |  "); $("changeValues").hidden = !askedParameters().length;
}
function clearResult() { last = null; $("allRows").checked = false; running?.abort(); $("export").disabled = $("printReport").disabled = $("letters").disabled = true; $("used").hidden = $("stale").hidden = $("sqlBox").hidden = $("views").hidden = true; $("messages").replaceChildren(); $("output").replaceChildren(hint("אחרי ההרצה הדוח יופיע כאן.")); chartRuns = []; drawCharts(); drawResultGroups(); if (!RAW_LOOKS.some(([k]) => k === $("viewAs").value)) $("viewAs").value = currentLook(); applyView(); }

// ---- התוצאה כ-JSON או כ-XML ----
let rawSeq = 0;
/** כל שם וערך בעברית מוצג בכיוון שלו, אחרת הסדר על המסך של שם, נקודתיים ותאריך מתבלבל */
const isolated = (text, as) => text.split(as === "json" ? /("(?:[^"\\]|\\.)*")/ : /([^<>\/="\n]+)/).map(t => /[\u0590-\u08ff]/.test(t) ? el("bdi", { textContent: t }) : t);
/** מציג את מה שמופיע בטבלה כטקסט. הטקסט נוצר בשרת מהתוצאה ששמורה שם, באותו קוד של הייצוא. */
async function applyView() {
  const as = $("viewAs").value, seq = ++rawSeq, run = last, raw = RAW_LOOKS.some(([k]) => k === as); $("output").hidden = raw && !!last; $("rawOutput").hidden = !raw || !last; drawLookBar();
  if (!raw || !last || last.parts?.some(p => !p.result && !p.error)) return;
  $("rawOutput").textContent = "טוען…";
  try { const text = await (await call("/api/export", { report: toServer(), format: as, values: run.values, runId: run.runId, runIds: run.parts?.map(p => p.result?.runId || null), rows: Math.min(run.rows || schema.previewRows, schema.printRows), previewOnly: true })).text(); if (seq === rawSeq && last === run) $("rawOutput").replaceChildren(...isolated(text, as)); }
  catch (e) { if (seq === rawSeq) $("rawOutput").textContent = e.message; }
}
$("viewAs").replaceChildren(...[...LOOKS, ...RAW_LOOKS].map(([value, textContent]) => el("option", { value, textContent })));
$("viewAs").onchange = guard(async () => { const as = $("viewAs").value; if (!RAW_LOOKS.some(([k]) => k === as)) { report.view.kind = as; await lookChanged(); } applyView(); });

// ---- התקדמות ----
/** כמה שורות צפויות: לא יותר ממה שמותר להביא */
const expected = (counted, limit) => counted?.rows != null && counted.exact ? Math.min(counted.rows, limit) : 0;
const SCHEMA_STAGES = { "schema-connect": "מתחבר לשרת", "schema-tables": "קורא טבלאות ושדות", "schema-links": "קורא קישורים בין הטבלאות", "schema-procedures": "קורא פרוצדורות" };
/** מחזיר [אחוז או null אם אי אפשר לדעת, תיאור] */
function progressOf(s, total) {
  if (!s) return [null, ""];
  const n = x => x.toLocaleString("en"), percent = (a, b) => Math.min(100, Math.floor(a * 100 / b));
  const reading = SCHEMA_STAGES[s.stage];
  if (reading) return [s.total ? percent(s.done, s.total) : null, `${reading}${s.done ? `: ${n(s.done)}${s.total ? ` מתוך ${n(s.total)}` : ""}` : ""}`];
  if (s.stage === "parts") return [percent(s.done, s.total), `הסתיימו ${s.done} מתוך ${s.total} שאילתות`];
  if (s.stage === "file") return [null, `נקראו ${n(s.rows)} שורות, כותב את הקובץ`];
  if (s.stage === "letters") return [percent(s.done, s.total), `נוצרו ${n(s.done)} מתוך ${n(s.total)} מכתבים`];
  if (s.stage === "convert") return [null, `ממיר ${n(s.total)} מכתבים ל-PDF`];
  if (!s.rows) return [null, "מחכה לתשובה מהמסד"];
  return total && s.rows <= total + 1 ? [percent(s.rows, total), `נקראו ${n(Math.min(s.rows, total))} מתוך ${n(total)} שורות`] : [null, `נקראו ${n(s.rows)} שורות`];
}

// ---- שילוב שאילתות ----
const databaseName = d => d === "Default" ? "ברירת מחדל" : d;
const MODES = [["separate", "כל שאילתה לחוד"], ["unionAll", "UNION ALL: כל השורות מכולן"], ["union", "UNION: כל השורות, בלי כפילויות"], ["intersect", "INTERSECT: רק שורות שנמצאות בכולן"], ["except", "EXCEPT: שורות מהראשונה שלא נמצאות באחרות"]];
const MODE_HELP = { separate: "כל השאילתות רצות במקביל, ולכל אחת טבלה משלה. הקבוצות והסיכומים נקבעים בתוך כל שאילתה.", unionAll: "השורות של כל השאילתות בטבלה אחת, זו אחרי זו.", union: "כמו UNION ALL, אבל שורה שחוזרת מופיעה פעם אחת.", intersect: "רק שורות שמופיעות, עם אותם ערכים בדיוק, בכל השאילתות.", except: "שורות מהשאילתה הראשונה שלא מופיעות באף אחת מהאחרות. הסדר ברשימה משנה את התוצאה." };
let beforeCombine = null; // הדוח שהיה פתוח לפני שהתחילו שילוב, כדי שאפשר יהיה לחזור אליו
let outer = null; // השילוב שממנו נכנסו לעריכה של אחת השאילתות
const isSeparate = () => report?.combine?.mode === "separate";
const procedures = () => (report.combine ? report.combine.parts.map(p => p.report.procedure) : [report.procedure]).filter(Boolean).map(p => p.id);
const sameName = (a, b) => a.name.toLowerCase() === b.name.toLowerCase();
/** החלק עם ההגדרות של הפרמטרים מהשילוב, כי פרמטר משותף מוגדר פעם אחת */
const partReport = p => ({ ...p.report, name: p.name, parameters: (p.report.parameters || []).map(x => ({ ...(report.parameters.find(y => sameName(x, y)) || x), name: x.name, rangeStart: x.rangeStart })) });
const partBody = () => { const { name, page, letter, combine, ...d } = toServer(); return d; };
const freeName = (n, parts) => { let u = n; for (let i = 2; parts.some(p => p.name === u); i++) u = `${n} (${i})`; return u; };
function addPart(name, d) {
  if (d.combine) { for (const p of d.combine.parts) addPart(p.name, p.report); return; }
  if (report.combine.parts.length >= 20) throw new Error("אפשר לשלב עד 20 שאילתות.");
  const { name: _, page, letter, combine, ...body } = structuredClone(d);
  report.combine.parts.push({ name: freeName(name || `שאילתה ${report.combine.parts.length + 1}`, report.combine.parts), report: body });
  for (const p of body.parameters || []) if (!report.parameters.some(x => sameName(x, p))) report.parameters.push(structuredClone(p));
}
/** פרמטר שאף שאילתה כבר לא משתמשת בו יורד מהשילוב */
const dropUnusedParameters = () => { report.parameters = report.parameters.filter(p => report.combine.parts.some(q => (q.report.parameters || []).some(x => sameName(x, p)))); };

async function savedChooser() {
  const list = (await json("/api/reports")).filter(r => r.id !== report.id), chosen = [];
  return { chosen, box: list.length ? dualList(list.map(r => ({ value: r.id, label: r.name + (r.database && databases.length > 1 ? ` (${r.database})` : "") })), [], v => chosen.splice(0, chosen.length, ...v), { ordered: true, names: ["דוחות שמורים", "בשילוב"], label: "דוחות" }) : hint("עדיין אין דוחות שמורים. אפשר להוסיף שאילתות חדשות גם בלעדיהם."),
    add: async () => { for (const id of chosen) { const s = await json(`/api/reports/${id}`); addPart(s.definition.name, { ...s.definition, database: s.definition.database || databases[0] || null }); } } };
}
async function combineDialog() {
  if (outer) return showError("קודם מסיימים את עריכת השאילתה הנוכחית.");
  if (report.combine) { tab = "combine"; drawTabs(); return drawPanel(); }
  const has = report.fields.length || report.procedure || report.sql !== null, mine = el("input", { type: "checkbox", checked: !!has }), saved = await savedChooser(); let mode = "separate"; const help = hint(MODE_HELP[mode]);
  dialog("שילוב שאילתות", "המשך", [hint("מריצים כמה דוחות או שאילתות בלחיצה אחת. בוחרים דוחות שמורים, ובמסך הבא אפשר להוסיף גם שאילתות חדשות."), saved.box, has ? check(`לכלול את הדוח הפתוח (${report.name || "בלי שם"})`, mine) : null, labeled("איך להציג", select(MODES, mode, v => { mode = v; help.textContent = MODE_HELP[v]; })), help], async () => {
    const current = report, body = has && mine.checked ? toServer() : null;
    if (has && !mine.checked && unsaved() && !confirm("בדוח הפתוח יש שינויים שלא נשמרו, והם יאבדו. להמשיך?")) throw new Error("אפשר לסמן שהדוח הפתוח ייכלל, או לשמור אותו קודם.");
    const next = { ...empty(), combine: { mode, source: false, parts: [] } }; report = next;
    try { if (body) addPart(current.name, body); await saved.add(); } catch (e) { report = current; throw e; }
    beforeCombine = { report: current, name: $("name").value, built, savedState, database, made: JSON.stringify(toServer()) };
    built = null; $("name").value = ""; clearResult(); tab = "combine"; changed({ replan: true }); setTitle();
  });
}
/** יציאה מהשילוב: חזרה לדוח שהיה פתוח לפניו, או דוח ריק כשהשילוב נפתח מדוח שמור */
function leaveCombine() {
  const back = beforeCombine, touched = back ? JSON.stringify(toServer()) !== back.made || $("name").value.trim() !== "" : true;
  if (touched && unsaved() && !confirm("בשילוב יש שינויים שלא נשמרו, והם יאבדו. לצאת?")) return;
  if (!back) return load(empty());
  load(back.report); $("name").value = back.name; built = back.built; savedState = back.savedState; if (report.database !== database) useDatabase(report.database); drawPanel();
}
$("combineLeave").onclick = leaveCombine;
function combinePanel() {
  const c = report.combine, source = el("input", { type: "checkbox", checked: c.source }); source.onchange = () => { c.source = source.checked; changed(); };
  const about = d => d.procedure ? "פרוצדורה" : d.sql !== null && d.sql !== undefined ? "שאילתת SQL" : d.fields.length === 1 ? "שדה אחד" : `${d.fields.length} שדות`;
  return [el("div", { className: "row" }, labeled("איך להציג", select(MODES, c.mode, v => { c.mode = v; clearResult(); changed(); }, "איך להציג"))), hint(MODE_HELP[c.mode] + (c.mode === "separate" ? "" : " בכל השאילתות צריך להיות אותו מספר שדות, באותו סדר ומאותו סוג. הכותרות מגיעות מהשאילתה הראשונה.")),
    c.mode === "union" || c.mode === "unionAll" ? check("להוסיף עמודה עם שם השאילתה שממנה הגיעה כל שורה" + (c.mode === "union" ? " (ואז כפילויות יורדות רק בתוך אותה שאילתה)" : ""), source) : "",
    ...c.parts.map((p, i) => {
      const n = el("input", { value: p.name, ariaLabel: `שם השאילתה ${i + 1}`, maxLength: 60 }); n.onchange = () => { const v = n.value.trim(); if (v && !c.parts.some(q => q !== p && q.name === v)) p.name = v; changed(); };
      return el("div", { className: "item" }, el("span", { className: "type", textContent: `${i + 1}.` }), n, el("span", { className: "grow" }, el("span", { className: "badge", textContent: about(p.report) }), " ", databases.length > 1 ? el("span", { className: "badge", textContent: databaseName(p.report.database || databases[0]) }) : null),
        el("span", { className: "icons" }, button("עריכה", () => editPart(i)), button("שכפול", guard(() => { addPart(p.name, p.report); c.parts.splice(i + 1, 0, c.parts.pop()); changed(); })), ...arrows(c.parts, i), button("✕", () => { c.parts.splice(i, 1); dropUnusedParameters(); changed(); }, { className: "quiet", ariaLabel: `הסרת ${p.name}` })));
    }), c.parts.length ? "" : hint("עוד לא נוספו שאילתות."),
    el("div", { className: "row" }, button("הוספת דוחות שמורים…", guard(async () => { const saved = await savedChooser(); dialog("הוספת דוחות לשילוב", "הוספה", [hint("נשמר עותק של הדוח. שינוי מאוחר יותר בדוח המקורי לא משנה את השילוב."), saved.box], async () => { await saved.add(); changed(); }); })),
      button("שאילתה חדשה מטבלאות", guard(() => newPart(null))), me.allowSql ? button("שאילתת SQL חדשה", guard(() => newPart("SELECT "))) : null)];
}
function newPart(sql) { const at = report.combine.parts.length; addPart("", { fields: [], parameters: [], sql, database }); editPart(at, true); }
function editPart(i, fresh = false) {
  const p = report.combine.parts[i], home = report, d = partReport(p);
  outer = { report: home, index: i, fresh, before: "", database };
  built = null; report = { ...fromServer(null, d), name: p.name }; $("name").value = p.name; clearResult(); tab = report.sql !== null ? "query" : report.procedure ? "procedure" : "fields"; source = report.procedure ? "procedures" : "tables";
  outer.parameters = structuredClone(report.parameters); drawPart();
  if (report.database !== database) useDatabase(report.database); else changed({ replan: true });
  outer.before = JSON.stringify(partBody());
}
function finishPart() {
  defineParameters(undefinedParameters());
  const { report: home, index, parameters: before } = outer, body = partBody(), name = $("name").value.trim();
  if (!body.fields.length && !body.procedure && !body.sql?.trim()) throw new Error("עוד אין כאן שאילתה. בוחרים שדות, או מבטלים.");
  const edited = report.parameters; home.combine.parts[index] = { name: freeName(name || home.combine.parts[index].name, home.combine.parts.filter((_, j) => j !== index)), report: body };
  // פרמטר שנערך כאן מתעדכן לכל השאילתות. פרמטר שלא נגעו בו נשאר כמו שהיה.
  for (const p of edited) { const at = home.parameters.findIndex(x => sameName(x, p)), old = before.find(x => sameName(x, p)); if (at < 0) home.parameters.push(structuredClone(p)); else if (JSON.stringify(old) !== JSON.stringify(p)) home.parameters[at] = structuredClone(p); }
  outer.fresh = false; leavePart();
}
function leavePart() {
  const { report: home, index, fresh, database: old } = outer; outer = null; built = null; if (fresh) home.combine.parts.splice(index, 1);
  report = home; dropUnusedParameters(); $("name").value = report.name; tab = "combine"; clearResult(); drawPart();
  if (old !== database) useDatabase(old); else changed({ replan: true });
}
function drawPart() { $("partBar").hidden = !outer; $("combine").disabled = !!outer; if (outer) $("partText").textContent = `עריכה של שאילתה ${outer.index + 1} בשילוב${outer.report.name ? ` "${outer.report.name}"` : ""}. ההרצה כאן מריצה רק אותה.`; }

/** כל השאילתות במקביל. כל תוצאה מוצגת ברגע שהיא מגיעה, ושגיאה באחת לא עוצרת את האחרות. */
async function executeSeparate(used, counted, owner, output) {
  const parts = report.combine.parts.map(p => ({ name: p.name, body: partReport(p), result: null, error: "" }));
  const run = last = { values: used, counted, parts, view: -1, sent: JSON.stringify(report.combine) }; drawSeparate(); showResult();
  await work("השאילתות רצות,", async (signal, _, progress) => {
    let done = 0; progress({ stage: "parts", done, total: parts.length }); const batchId = nextBatch();
    await Promise.all(parts.map(async p => {
      try { p.rows = wantedRows(); p.result = await json("/api/run", { report: p.body, values: used, rows: p.rows, batchId }, { signal }); } catch (e) { p.error = e.name === "AbortError" ? "ההרצה בוטלה." : e.message; }
      if (owner !== report || last !== run) return;
      progress({ stage: "parts", done: ++done, total: parts.length }); drawSeparate();
    }));
  });
  if (last !== run) return;
  const some = parts.some(p => p.result); $("export").disabled = $("printReport").disabled = !some;
  if (some) remember();
  if (some && output && output.format !== "screen") await exportFile(output);
}
function drawSeparate() {
  const { parts, values: used, counted } = last, stop = $("export").disabled, first = parts.find(p => p.result)?.result; Object.assign(last, { at: first?.at, by: first?.by });
  drawUsed(used, counted); $("export").disabled = $("printReport").disabled = stop;
  const state = p => p.error ? " !" : p.result ? ` (${p.result.rows.filter(x => x.kind === "detail").length.toLocaleString("en")}${p.result.truncated || p.result.shortened ? "+" : ""})` : " …";
  $("views").hidden = false; $("views").replaceChildren(...[["הכול", -1], ...parts.map((p, i) => [p.name + state(p), i])].map(([t, i]) => button(t, () => { last.view = i; drawSeparate(); }, { role: "tab", ariaSelected: String(last.view === i), className: parts[i]?.error ? "failed" : "" })));
  for (const p of parts) p.more = !p.result || !hasMore(p.result, p.rows) ? null : async () => {
    const run = last, r = await work("מביא עוד שורות,", (signal, headers) => json("/api/run", { report: p.body, values: run.values, runId: p.result.runId, cachedOnly: !!p.body.procedure, rows: schema.screenRows }, { signal, headers }));
    if (last === run) { p.result = r; p.rows = schema.screenRows; drawSeparate(); }
  };
  $("messages").replaceChildren(); const shownParts = last.view < 0 ? parts : [parts[last.view]];
  $("output").replaceChildren(headingBlock(headingOf(last.at, last.by)), ...shownParts.flatMap(p => [el("h2", { textContent: p.name }), ...(p.error ? [el("p", { className: "notice error", textContent: p.error })] : !p.result ? [hint("עדיין רצה…")] : [...notesOf(p.result), moreButton(p), resultBody(p.result)])]));
  chartRuns = shownParts.map(p => ({ name: p.name, r: p.result })); drawCharts();
  const sql = shownParts.filter(p => p.result?.sql).map(p => `-- ${p.name}\n${p.result.sql}`).join("\n\n"); $("sql").textContent = sql; $("sqlBox").hidden = !sql; applyView();
}

// ---- תזמון ----
const WEEK = ["א", "ב", "ג", "ד", "ה", "ו", "ש"];
let scheduleTimer, canMail = false;
async function schedulesDialog() {
  let data = await json("/api/schedules"); const body = el("div"), failed = el("p", { className: "notice error", hidden: true });
  canMail = data.canMail; const act = f => async () => { failed.hidden = true; try { await f(); } catch (e) { failed.textContent = e.message; failed.hidden = false; } };
  const reload = async () => { data = await json("/api/schedules"); draw(); };
  const draw = () => {
    body.replaceChildren(...(data.items.length ? data.items.map(x => el("div", { className: "item schedule" }, el("div", { className: "grow" }, el("strong", { textContent: x.schedule.name }), x.schedule.enabled ? null : el("span", { className: "badge", textContent: "מושהה" }), x.running ? el("span", { className: "badge", textContent: "רץ עכשיו…" }) : null,
        el("div", { className: "type", textContent: [x.report === null ? "הדוח נמחק" : `הדוח: ${x.report}`, x.text, me.isAdmin && x.schedule.owner].filter(Boolean).join("  |  ") }),
        el("div", { className: "type", textContent: [x.next && `הריצה הבאה: ${x.next}`, x.last && !x.error && `הריצה האחרונה: ${x.last}, ${x.rows.toLocaleString("en")} שורות${x.sent ? `, נשלח ל-${x.sent} נמענים` : ""}`].filter(Boolean).join("  |  ") }),
        x.error ? el("p", { className: "notice error", textContent: `הריצה ב-${x.last}: ${x.error}` }) : null, x.note ? el("p", { className: "notice", textContent: x.note }) : null,
        x.files.length ? lazyDetails("keys", [`קבצים (${x.files.length})`], false, () => x.files.map(f => el("div", {}, el("a", { href: `/api/schedules/${x.schedule.id}/files/${encodeURIComponent(f)}`, download: f, textContent: f }))), () => {}) : null),
      el("span", { className: "icons" }, button("הרצה עכשיו", act(async () => { await call(`/api/schedules/${x.schedule.id}/run`, {}); await reload(); }), { disabled: x.running }), button("עריכה", act(() => scheduleDialog(x.schedule))),
        button(x.schedule.enabled ? "השהיה" : "הפעלה", act(async () => { await call("/api/schedules", { ...x.schedule, enabled: !x.schedule.enabled }); await reload(); })),
        button("✕", act(async () => { if (!confirm(`למחוק את התזמון ${x.schedule.name}? הקבצים שכבר נוצרו יישארו בתיקייה.`)) return; await call(`/api/schedules/${x.schedule.id}`, undefined, { method: "DELETE" }); await reload(); }), { className: "quiet", ariaLabel: `מחיקת ${x.schedule.name}` })))) : [hint("עדיין אין תזמונים.")]));
    clearTimeout(scheduleTimer); if (data.items.some(x => x.running)) scheduleTimer = setTimeout(async () => { if ($("dialog").open && body.isConnected) try { await reload(); } catch { } }, 1000);
  };
  draw();
  dialog("דוחות מתוזמנים", null, [data.enabled ? null : el("p", { className: "notice", textContent: "התזמון כבוי בהגדרות השרת, ולכן הדוחות לא ירוצו לבד." }), hint(`הדוחות רצים לבד בזמן שנקבע, והקבצים נשמרים ${desktop ? "במחשב הזה. התוכנה צריכה להיות פתוחה; ריצה שהוחמצה מתבצעת כשפותחים אותה" : "בשרת"}. השעה ${desktop ? "במחשב" : "בשרת"}: ${data.now}.`), failed, body, el("div", { className: "row" }, button("תזמון חדש", act(() => scheduleDialog(null))))], null, "סגירה");
}
async function scheduleDialog(s) {
  const list = await json("/api/reports"); if (!list.length) throw new Error("קודם שומרים דוח, ואז אפשר לתזמן אותו.");
  const x = s ? structuredClone(s) : { reportId: list.some(r => r.id === report.id) ? report.id : list[0].id, name: "", format: "xlsx", keep: 30, enabled: true, values: {}, when: { frequency: "daily", time: "08:00" } };
  x.values ||= {}; x.when = { days: [0, 1, 2, 3, 4], day: 1, every: 1, ...Object.fromEntries(Object.entries(x.when).filter(([, v]) => v !== null)) };
  const title = el("input", { value: x.name, maxLength: 80, required: true }), time = el("input", { type: "time", value: x.when.time, required: true }), keep = el("input", { type: "number", min: 1, max: 1000, value: x.keep }), day = el("input", { type: "number", min: 1, max: 31, value: x.when.day }), every = el("input", { type: "number", min: 1, max: 23, value: x.when.every });
  const when = el("div", { className: "form" }), params = el("div", { className: "form" }), kind = el("div"); const mail = { to: el("textarea", { rows: 2, dir: "ltr", value: (x.mail?.to || []).join("\n"), placeholder: "name@example.com" }), subject: el("input", { value: x.mail?.subject || "", placeholder: "כשהשדה ריק, מופיע שם התזמון", maxLength: 150 }), text: el("textarea", { rows: 2, value: x.mail?.text || "", maxLength: 2000 }), only: el("input", { type: "checkbox", checked: !!x.mail?.onlyWithRows }) }; let named = !!s; title.oninput = () => named = true;
  const drawWhen = () => { const f = x.when.frequency; when.replaceChildren(...[
    f === "weekly" ? el("div", { className: "row" }, "בימים", ...WEEK.map((d, i) => { const c = el("input", { type: "checkbox", checked: x.when.days.includes(i) }); c.onchange = () => x.when.days = c.checked ? [...x.when.days, i] : x.when.days.filter(v => v !== i); return el("label", {}, c, ` ${d}`); })) : null,
    f === "monthly" ? labeled("היום בחודש (31 הוא היום האחרון בכל חודש)", day) : null, f === "hourly" ? labeled("כל כמה שעות", every) : null, labeled(f === "hourly" ? "החל מהשעה" : "בשעה", time)].filter(Boolean)); };
  const relative = p => p.multiple ? [] : p.kind === "date" ? RELATIVE : p.kind === "month" ? RELATIVE_MONTHS : [];
  let definition;
  const loadReport = async () => {
    const d = definition = (await json(`/api/reports/${x.reportId}`)).definition, all = [...(d.parameters || [])];
    for (const p of (d.combine?.parts || []).flatMap(q => q.report.parameters || [])) if (!all.some(y => sameName(y, p))) all.push(p);
    x.values = Object.fromEntries(Object.entries(x.values).filter(([k]) => all.some(p => p.name.toLowerCase() === k.toLowerCase())));
    if (!named) title.value = d.name;
    if (x.format === "letters" && !d.letter) x.format = "xlsx";
    kind.replaceChildren(labeled("סוג הקובץ", select([["xlsx", "Excel (xlsx)"], ["csv", d.combine?.mode === "separate" ? "CSV, קובץ לכל שאילתה בתוך ZIP" : "CSV"], ["json", "JSON"], ["xml", "XML"], ...(d.letter ? [["letters", "מכתבים, לפי ההגדרות ששמורות בדוח"]] : [])], x.format, v => x.format = v)));
    params.replaceChildren(...(all.length ? [el("strong", { textContent: "ערכים לפרמטרים" })] : []), ...all.map(p => {
      const box = el("div", { className: "f" }), choices = relative(p);
      const draw = () => {
        const v = x.values[p.name], mode = v === undefined ? "default" : choices.some(c => c[0] === v) ? v : "value", preset = name(RELATIVE, p.default) || p.default;
        box.replaceChildren(el("span", { textContent: `${p.label || p.name}${p.rangeStart ? "" : all.some(q => q.rangeStart === p.name) ? " מ" : ""}${p.required ? " *" : ""}` }), el("div", { className: "row" }, select([["default", preset ? `ברירת המחדל: ${preset}` : p.required ? "בחירה" : "ריק"], ...choices.map(([k, t]) => [k, `${t} (לפי יום הריצה)`]), ["value", "ערך קבוע"]], mode, m => { if (m === "default") delete x.values[p.name]; else x.values[p.name] = m === "value" ? "" : m; draw(); }, p.label || p.name)),
          mode === "value" ? parameterInput(p, v, n => x.values[p.name] = n, { ...d, combine: null }) : "");
      };
      draw(); return box;
    }));
  };
  await loadReport(); drawWhen();
  dialog(s ? "עריכת תזמון" : "תזמון חדש", "שמירה", [labeled("הדוח", select(list.map(r => [r.id, r.name]), x.reportId, async v => { x.reportId = v; try { await loadReport(); } catch (e) { params.replaceChildren(el("p", { className: "notice error", textContent: e.message })); } })), labeled("שם התזמון, וגם שם הקובץ", title),
    labeled("תדירות", select([["daily", "כל יום"], ["weekly", "ימים בשבוע"], ["monthly", "פעם בחודש"], ["hourly", "כל כמה שעות"]], x.when.frequency, v => { x.when.frequency = v; drawWhen(); })), when, kind, labeled("כמה קבצים לשמור (הישנים נמחקים)", keep), params, ...(canMail || x.mail ? [el("fieldset", {}, el("legend", { textContent: "שליחה במייל" }), labeled("אל, כתובת בכל שורה. ריק: לא נשלח מייל", mail.to), labeled("נושא", mail.subject), labeled("טקסט", mail.text), check("לא לשלוח כשהדוח ריק", mail.only))] : [hint("אפשר גם לשלוח את הקובץ במייל, אחרי שמנהל מגדיר שרת מייל תחת Smtp בקובץ ההגדרות.")]), hint("הדוח רץ בגרסה השמורה שלו, ובהרשאות של מי שיצר את התזמון.")], async () => {
    const to = mail.to.value.split(/[\s,;]+/).filter(Boolean);
    await call("/api/schedules", { ...x, mail: to.length ? { to, subject: mail.subject.value.trim() || null, text: mail.text.value.trim() || null, onlyWithRows: mail.only.checked } : null, name: title.value.trim(), keep: Number(keep.value), when: { frequency: x.when.frequency, time: time.value.slice(0, 5), days: x.when.frequency === "weekly" ? x.when.days : null, day: Number(day.value) || 1, every: Number(every.value) || 1 } });
    setTimeout(guard(schedulesDialog)); // אחרי שהדיאלוג נסגר חוזרים לרשימה
  });
}

// ---- כותרות הדוח ----
function pagePanel() {
  const p = report.page, text = (key, label, placeholder = "") => { const i = el("input", { value: p[key], placeholder, maxLength: 200 }); i.oninput = () => { p[key] = i.value; drawHeading(); }; return labeled(label, i); };
  const flag = (key, label) => { const i = el("input", { type: "checkbox", checked: p[key] }); i.onchange = () => { p[key] = i.checked; drawHeading(); }; return check(label, i); };
  return [hint("הכותרות מופיעות על המסך, בהדפסה, ב-PDF ובקובץ Excel. בקובץ CSV נשמרים רק הנתונים."), el("div", { className: "form" }, text("title", "כותרת", report.name || "כשהשדה ריק, מופיע שם הדוח"), text("subtitle", "כותרת משנה"), text("footer", "כיתוב בתחתית כל דף"),
    flag("date", "תאריך ושעת ההפקה"), flag("user", me.name || desktop ? "שם המשתמש שהפיק" : "שם המשתמש שהפיק (מופיע רק כשמוגדרים משתמשים והכניסה היא עם סיסמה)"), flag("pageNumbers", "מספר דף, למשל: עמוד 2 מתוך 5 (בהדפסה)"))];
}

// ---- ייצוא ----
function exportDialog() {
  const x = { file: el("input", { value: report.name || "דוח", required: true, maxLength: 100 }), headers: el("input", { type: "checkbox", checked: true }), totals: el("input", { type: "checkbox", checked: true }), heading: el("input", { type: "checkbox", checked: true }), charts: el("input", { type: "checkbox", checked: true }) };
  let format = "xlsx", scope = "all", separator = ",", orientation = "portrait";
  const extra = el("div", { className: "form" }), limit = el("p", { className: "hint" });
  const draw = () => {
    if (format === "json" || format === "xml") extra.replaceChildren(hint("כל שורות הנתונים, בלי קבוצות, סיכומים ועיצוב." + (isSeparate() ? " כל השאילתות בקובץ אחד." : "")));
    else extra.replaceChildren(...(format === "csv" ? [labeled("מפריד בין השדות", select([[",", "פסיק"], [";", "נקודה-פסיק"], ["tab", "טאב"]], separator, v => separator = v))] : []),
      ...(format === "pdf" ? [labeled("כיוון הדף", select([["portrait", "לאורך"], ["landscape", "לרוחב"]], orientation, v => orientation = v)), hint("ייפתח חלון ההדפסה של הדפדפן. בוחרים בו \"שמירה כ-PDF\".")] : [check("שורת כותרות", x.headers), check("קבוצות, סיכומי ביניים וסיכום כללי", x.totals), format === "xlsx" ? check("כותרת הדוח, תאריך ההפקה ושם המשתמש, ומספרי דפים בהדפסה", x.heading) : null, format === "xlsx" && (report.gauges.length || isSeparate()) ? check("גרפים, בגיליון נפרד", x.charts) : null, isSeparate() ? hint(format === "xlsx" ? "כל שאילתה בגיליון נפרד." : "כל שאילתה בקובץ נפרד, בתוך קובץ ZIP אחד.") : null].filter(Boolean)));
    limit.textContent = `עד ${(format === "pdf" ? schema.printRows : schema.exportRows).toLocaleString("en")} שורות.`;
  };
  draw();
  dialog("ייצוא הדוח", "ייצוא", [labeled("סוג הקובץ", select([["xlsx", "Excel (xlsx)"], ["csv", "CSV"], ["json", "JSON"], ["xml", "XML"], ["pdf", "PDF"]], format, v => { format = v; draw(); })), labeled("שם הקובץ", x.file),
    labeled("אילו שורות", select([["all", "כל הדוח"], ["preview", "רק מה שמוצג על המסך"]], scope, v => scope = v)), limit, extra], () => {
    guard(exportFile)({ format, scope, separator, orientation, file: x.file.value.trim(), titles: x.headers.checked, totals: x.totals.checked, heading: x.heading.checked, charts: x.charts.checked });
  });
}
function printDialog() {
  let scope = "all", orientation = "portrait";
  dialog("הדפסת הדוח", "הדפסה", [labeled("כיוון הדף", select([["portrait", "לאורך"], ["landscape", "לרוחב"]], orientation, v => orientation = v)), labeled("אילו שורות", select([["all", "כל הדוח"], ["preview", "רק מה שמוצג על המסך"]], scope, v => scope = v)),
    hint(`עד ${schema.printRows.toLocaleString("en")} שורות. את המדפסת ואת מספר העותקים בוחרים בחלון הבא.`)], () => { guard(exportFile)({ format: "print", scope, orientation }); });
}
/** שומר את ההרצה האחרונה לקובץ, או פותח את חלון ההדפסה שלה */
async function exportFile({ format, file = report.name || "דוח", scope = "all", separator = ",", orientation = "portrait", titles = true, totals = true, heading = true, charts = true }) {
  const body = { report: toServer(), values: last.values, runId: last.runId, runIds: last.parts?.map(p => p.result?.runId || null), rows: last.rows };
  if (format === "pdf" || format === "print") {
    const get = (b, name, options) => json("/api/run", { ...b, forPrint: scope === "all", cachedOnly: scope !== "all" || !!b.report.procedure || procedures().length > 0 && !isSeparate() }, options).then(r => ({ name, r }));
    const all = await work("מכין להדפסה,", (signal, headers) => isSeparate() ? Promise.all(last.parts.filter(p => p.result).map(p => get({ report: p.body, values: last.values, runId: p.result?.runId, rows: p.rows }, p.name, { signal }))) : get(body, "", { signal, headers }).then(r => [r]), isSeparate() ? 0 : expected(last.counted, schema.printRows));
    return printReport(all, file, orientation);
  }
  const r = await work("מייצא,", async (signal, headers) => (await call("/api/export", { ...body, format, fileName: file, headers: titles, totals, separator, previewOnly: scope !== "all", heading, charts }, { signal, headers })).blob(), expected(last.counted, schema.exportRows));
  const a = el("a", { href: URL.createObjectURL(r), download: `${file.replace(/[\\/:*?"<>|]/g, "")}.${r.type === "application/zip" ? "zip" : format}` }); document.body.append(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(a.href), 60000);
}
const cssText = s => `"${s.replace(/["\\]/g, "\\$&").replace(/\s+/g, " ")}"`;
/** results: [{ name, r }], אחת או יותר. מספרי הדפים והכיתוב התחתון נכתבים בשולי הדף, ולכן הם חוזרים בכל דף. */
function printReport(results, heading, orientation) {
  const h = headingOf(results[0].r.at, results[0].r.by), font = `font:9pt "Segoe UI",Arial,sans-serif;color:#5b6b74`;
  const margins = (h.pageNumbers ? `@bottom-center{content:"עמוד " counter(page) " מתוך " counter(pages);${font}}` : "") + (h.footer ? `@bottom-right{content:${cssText(h.footer)};${font};direction:rtl}` : "");
  const note = r => r.truncated || r.shortened ? el("p", { textContent: "הדוח ארוך מהמותר בהדפסה ומוצגת רק תחילתו. לכל הנתונים יש לייצא ל-Excel." }) : null;
  $("print").replaceChildren(el("style", { textContent: `@page{size:A4 ${orientation};margin:12mm 12mm ${margins ? 16 : 12}mm;${margins}}` }), headingBlock(h, heading), ...(last?.summary ? [el("p", { textContent: last.summary })] : []),
    ...results.flatMap(({ name, r }) => [name ? el("h2", { textContent: name }) : null, note(r), ...gaugesBlock(r), r.columns.length ? resultBody(r, false) : null].filter(Boolean)));
  // הכותרת היא שם הקובץ של ה-PDF
  const old = document.title; document.title = heading; shell?.changed(true); document.body.classList.add("printing");
  addEventListener("afterprint", () => { document.title = old; shell?.changed(); document.body.classList.remove("printing"); $("print").replaceChildren(); }, { once: true });
  window.print();
}

// ---- מילון ----
/** מציע נושא לטבלאות בלי נושא: לפי הסכמה, אחר כך לפי המילה הראשונה בשם, ואחר כך לפי הטבלאות שמקושרות אליהן */
function suggestTopics(known, schema) {
  const result = new Map(), key = t => t.id.toLowerCase(), free = () => databaseTables().filter(t => !known.has(key(t)) && !result.has(key(t)));
  const group = (list, nameOf, least) => { const m = new Map(); for (const t of list) { const n = nameOf(t); if (n) m.set(n, [...(m.get(n) || []), t]); } for (const [n, own] of m) if (own.length >= least) for (const t of own) result.set(key(t), n); };
  const count = new Map(); for (const t of databaseTables()) count.set(t.schema, (count.get(t.schema) || 0) + 1);
  const main = [...count].sort((a, b) => b[1] - a[1])[0]?.[0];
  group(free(), t => t.schema !== main && t.schema !== "dbo" ? t.schema : "", 2);
  const word = t => { const parts = t.name.replace(/^(tbl|vw|tb|dim|fact|view)(?=[_A-Z])_?/i, "").split(/_|(?<=[a-z\d])(?=[A-Z])/).filter(Boolean); const w = parts[0] || ""; return w.length < 2 ? "" : w[0].toUpperCase() + w.slice(1).toLowerCase().replace(/(?<=..)s$/, ""); };
  group(free(), word, 3);
  const links = new Map(); const link = (a, b) => links.set(a, [...(links.get(a) || []), b]);
  for (const k of schema.foreignKeys) if (k.child !== k.parent) { link(k.child.toLowerCase(), k.parent.toLowerCase()); link(k.parent.toLowerCase(), k.child.toLowerCase()); }
  for (let pass = 0; pass < 3; pass++) {
    const found = new Map(); // נקבע בסוף הסיבוב, כדי שהסדר של הטבלאות לא ישפיע
    for (const t of free()) {
      const votes = new Map(); for (const o of links.get(key(t)) || []) { const n = known.get(o) || result.get(o); if (n) votes.set(n, (votes.get(n) || 0) + 1); }
      const best = [...votes].sort((a, b) => b[1] - a[1])[0]; if (best) found.set(key(t), best[0]);
    }
    for (const [k, v] of found) result.set(k, v);
  }
  return result;
}
async function dictionaryDialog() {
  // כאן רואים גם את מה שהוצא מהמחולל, כדי שאפשר יהיה להחזיר אותו
  const full = await json(`/api/schema?database=${encodeURIComponent(database)}&all=true`), byName = new Map(full.tables.map(t => [t.id, t]));
  const dates = new Map(Object.entries(savedDates).map(([k, v]) => [k.toLowerCase(), v]));
  const catalog = { onlyTopics: savedCatalog.onlyTopics, tables: new Set(savedCatalog.hiddenTables.map(x => x.toLowerCase())), fields: new Set(savedCatalog.hiddenFields.map(x => x.toLowerCase())) };
  const included = (set, id, title) => { const c = el("input", { type: "checkbox", checked: !set.has(id.toLowerCase()), title, ariaLabel: title }); c.onchange = () => c.checked ? set.delete(id.toLowerCase()) : set.add(id.toLowerCase()); return c; };
  /** שדה מספרי שמייצג תאריך, לכל הדוחות */
  const dateSelect = (own, c) => { const k = own.toLowerCase(), n = c.name.toLowerCase(); return select([["none", "ערך רגיל"], ["yearMonth", "חודש: 202612"], ["yearMonthDay", "תאריך: 20261230"]], dates.get(k) || dates.get(n) || "none", v => { if (v === "none" && !dates.has(n)) dates.delete(k); else dates.set(k, v); }, `${c.name} מייצג תאריך`); };
  const labelOf = t => { const a = draft.tables.get(t.id.toLowerCase()) || t.description; return a ? `${a} (${short(t.id)})` : short(t.id); };
  const draft = { tables: new Map(words.tables), fields: new Map(words.fields), topics: new Map(words.topics) }, links = savedLinks.map(l => ({ ...l })), formulas = [...savedFormulas], calcs = [...savedCalcs], rows = el("div", { className: "words" }), search = el("input", { type: "search", placeholder: "חיפוש", ariaLabel: "חיפוש במילון" }), notes = el("div");
  let current = "";
  const topicNames = el("datalist", { id: "topicNames" });
  const topicInput = t => {
    const i = el("input", { value: draft.topics.get(t.id.toLowerCase()) || "", placeholder: "נושא", ariaLabel: `הנושא של ${t.id}`, maxLength: 100 }); i.setAttribute("list", "topicNames");
    i.onchange = () => { put(draft.topics, t.id, i.value); fillTopics(); }; return i;
  };
  const fillTopics = () => topicNames.replaceChildren(...[...new Set(draft.topics.values())].sort().map(value => el("option", { value })));
  const put = (map, key, value) => value.trim() ? map.set(key.toLowerCase(), value.trim()) : map.delete(key.toLowerCase());
  const draw = () => {
    const q = search.value.trim().toLowerCase(), t = byName.get(current);
    bulk.hidden = current !== "";
    if (current === "") {
      const found = full.tables.filter(x => (!unassigned.checked || !draft.topics.has(x.id.toLowerCase())) && `${x.id} ${describeTable(x)} ${draft.topics.get(x.id.toLowerCase()) || ""}`.toLowerCase().includes(q));
      assign.textContent = `שיוך כל המוצגות (${found.length})`; assign.disabled = !found.length;
      assign.onclick = () => { for (const x of found) put(draft.topics, x.id, bulkName.value); say(bulkName.value.trim() ? `${found.length} טבלאות שויכו לנושא ${bulkName.value.trim()}.` : `השיוך של ${found.length} טבלאות הוסר.`); fillTopics(); draw(); };
      return rows.replaceChildren(...(found.length ? limited(found.map(x => ({ draw: () => el("div", { className: "row" }, el("label", { className: "in" }, included(catalog.tables, x.id, `${x.id} נכללת במחולל`), " במחולל"), inTopic(x), el("code", { textContent: labelOf(x) }), topicInput(x)) }))) : [hint("אין טבלאות שמתאימות.")]));
    }
    if (!t) return rows.replaceChildren(hint("אין טבלאות להצגה."));
    const about = el("input", { value: draft.tables.get(t.id.toLowerCase()) || "", placeholder: t.description || "תיאור הטבלה", ariaLabel: `תיאור הטבלה ${t.id}`, maxLength: 100 });
    about.onchange = () => put(draft.tables, t.id, about.value);
    rows.replaceChildren(el("div", { className: "row" }, el("code", { textContent: short(t.id) }), about), el("div", { className: "row" }, el("code", { textContent: "נושא" }), topicInput(t)),
      ...t.columns.filter(c => `${c.name} ${draft.fields.get(`${t.id}.${c.name}`.toLowerCase()) || draft.fields.get(c.name.toLowerCase()) || ""}`.toLowerCase().includes(q)).map(c => {
        const own = `${t.id}.${c.name}`, special = draft.fields.has(own.toLowerCase());
        const text = el("input", { value: draft.fields.get(own.toLowerCase()) || draft.fields.get(c.name.toLowerCase()) || "", placeholder: c.description || "תיאור", ariaLabel: `תיאור השדה ${c.name}`, maxLength: 100 });
        const scope = select([["", "בכל הטבלאות"], ["1", "רק בטבלה הזו"]], special ? "1" : "", v => { if (v) put(draft.fields, own, text.value); else { draft.fields.delete(own.toLowerCase()); if (text.value.trim()) put(draft.fields, c.name, text.value); } }, `היכן תקף התיאור של ${c.name}`);
        text.onchange = () => put(draft.fields, scope.value ? own : c.name, text.value);
        return el("div", { className: "row" }, included(catalog.fields, own, `${c.name} נכלל במחולל`), el("code", { textContent: c.name }), text, scope, ["integer", "decimal", "text"].includes(c.kind) ? dateSelect(own, c) : null);
      }));
  };
  search.oninput = draw;
  /** כשכתוב שם של נושא, תיבת סימון לכל טבלה: בקבוצה או לא */
  const inTopic = t => {
    const n = bulkName.value.trim(); if (!n) return null;
    const c = el("input", { type: "checkbox", checked: draft.topics.get(t.id.toLowerCase()) === n }); c.onchange = () => { put(draft.topics, t.id, c.checked ? n : ""); fillTopics(); draw(); };
    return el("label", { className: "in" }, c, ` ${n}`);
  };
  const only = el("input", { type: "checkbox", checked: catalog.onlyTopics }); only.onchange = () => catalog.onlyTopics = only.checked;
  const visibleNow = () => full.tables.filter(x => (!unassigned.checked || !draft.topics.has(x.id.toLowerCase())) && `${x.id} ${labelOf(x)} ${draft.topics.get(x.id.toLowerCase()) || ""}`.toLowerCase().includes(search.value.trim().toLowerCase()));
  const say = text => notes.replaceChildren(el("p", { className: "notice good", textContent: text }));
  const bulkName = el("input", { placeholder: "שם הנושא", ariaLabel: "שם הנושא לשיוך", maxLength: 100, title: "כותבים שם של נושא חדש או קיים, ומסמנים ברשימה את הטבלאות של הקבוצה" }), assign = button("", null, { className: "small" }), unassigned = el("input", { type: "checkbox", onchange: draw }); bulkName.setAttribute("list", "topicNames"); bulkName.onchange = draw;
  const bulk = el("div", {}, el("div", { className: "row" }, bulkName, assign, el("label", {}, unassigned, " רק טבלאות בלי נושא")), el("div", { className: "row" },
    button("הוצאת כל המוצגות מהמחולל", () => { const l = visibleNow(); l.forEach(t => catalog.tables.add(t.id.toLowerCase())); say(`${l.length} טבלאות לא ייכללו במחולל.`); draw(); }, { className: "small" }), button("הכללת כל המוצגות", () => { const l = visibleNow(); l.forEach(t => catalog.tables.delete(t.id.toLowerCase())); say(`${l.length} טבלאות ייכללו במחולל.`); draw(); }, { className: "small" })), el("label", {}, only, " להציג במחולל רק טבלאות ששויכו לנושא"), el("div", { className: "row", style: "margin-top:8px" },
    button("חלוקה אוטומטית", () => {
      const added = suggestTopics(draft.topics, full); for (const [id, name] of added) draft.topics.set(id, name);
      say(added.size ? `${added.size} טבלאות חולקו ל-${new Set(added.values()).size} נושאים, לפי הסכמה, תחילת השם והמפתחות. אפשר לתקן, ושום דבר לא נשמר עד הלחיצה על שמירה.` : "לא נמצאה חלוקה לטבלאות שנותרו."); fillTopics(); draw();
    }, { className: "small", title: "מחלק רק טבלאות שעוד אין להן נושא" }),
    button("שינוי שם של נושא", () => {
      const from = bulkName.value.trim(), size = [...draft.topics.values()].filter(v => v === from).length;
      if (!size) return say("כותבים בשדה את שם הנושא הקיים, ואז לוחצים שוב.");
      const to = prompt(`שם חדש לנושא ${from}:`, from)?.trim(); if (!to) return;
      for (const [k, v] of draft.topics) if (v === from) draft.topics.set(k, to);
      bulkName.value = to; say(`השם שונה ב-${size} טבלאות.`); fillTopics(); draw();
    }, { className: "small" })));
  const picker = select([["", "כל הטבלאות: שיוך לנושאים"], ...full.tables.map(t => [t.id, labelOf(t)])], current, v => { current = v; draw(); }, "טבלה");
  const plain = () => ({ tables: Object.fromEntries(draft.tables), fields: Object.fromEntries(draft.fields), topics: Object.fromEntries(draft.topics), links, catalog: { onlyTopics: catalog.onlyTopics, hiddenTables: [...catalog.tables], hiddenFields: [...catalog.fields] }, dates: Object.fromEntries(dates), formulas, calcs });
  const file = el("input", { type: "file", accept: ".json,application/json", hidden: true });
  file.onchange = async () => {
    try {
      const d = JSON.parse(await file.files[0].text()), ok = x => x === undefined || (x && typeof x === "object" && !Array.isArray(x) && Object.values(x).every(v => typeof v === "string"));
      if (!d || typeof d !== "object" || !(d.tables || d.fields || d.topics || d.catalog || d.dates || d.formulas || d.calcs) || !ok(d.tables) || !ok(d.fields) || !ok(d.topics)) throw 0;
      for (const k of ["tables", "fields", "topics"]) for (const [n, v] of Object.entries(d[k] || {})) put(draft[k], n, v);
      for (const x of Array.isArray(d.formulas) ? d.formulas : []) if (x?.name && x.formula && !formulas.some(y => y.name === x.name)) formulas.push(x);
      for (const x of Array.isArray(d.calcs) ? d.calcs : []) if (x?.name && x.calc && !calcs.some(y => y.name === x.name)) calcs.push(x);
      for (const [k, v] of Object.entries(d.dates || {})) if (["yearMonth", "yearMonthDay"].includes(v)) dates.set(k.toLowerCase(), v);
      if (d.catalog) { only.checked = catalog.onlyTopics = !!d.catalog.onlyTopics; for (const x of d.catalog.hiddenTables || []) catalog.tables.add(String(x).toLowerCase()); for (const x of d.catalog.hiddenFields || []) catalog.fields.add(String(x).toLowerCase()); }
      if (Array.isArray(d.links)) for (const l of d.links) if (!links.some(x => JSON.stringify([x.left, x.right, x.columns]) === JSON.stringify([l.left, l.right, l.columns]))) links.push(l);
      notes.replaceChildren(el("p", { className: "notice good", textContent: "הקובץ נטען. לחיצה על שמירה תשמור אותו." })); draw();
    } catch { notes.replaceChildren(el("p", { className: "notice error", textContent: "הקובץ אינו קובץ מילון תקין." })); }
    file.value = ""; fillTopics();
  };
  fillTopics(); draw();
  dialog("ניהול טבלאות ושדות", "שמירה", [hint("מה נכלל במחולל, תיאורים בעברית וחלוקה לנושאים. הסימון שליד טבלה או שדה קובע אם הם נכללים. כדי ליצור קבוצה: כותבים שם של נושא ומסמנים את הטבלאות שלו."), el("div", { className: "row" }, picker, search), topicNames, bulk, rows, notes,
    el("div", { className: "row" }, button("טעינה מקובץ…", () => file.click(), { className: "small" }), file, button("הורדה כקובץ", () => { const a = el("a", { href: URL.createObjectURL(new Blob([JSON.stringify(plain(), null, 2)], { type: "application/json" })), download: "dictionary.json" }); document.body.append(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(a.href), 60000); }, { className: "small" }))],
    () => saveWords(plain(), true));
}

// ---- משתמשים ----
let me = { usersEnabled: false, loggedIn: true, isAdmin: true, allowSql: true, allowScripts: false };
async function loadMe() {
  me = await json("/api/me");
  document.body.classList.toggle("locked", !me.loggedIn); $("login").hidden = me.loggedIn;
  $("account").hidden = !me.name; $("userName").textContent = me.name || "";
  $("users").hidden = !me.isAdmin || !me.canHaveUsers; $("dictionary").hidden = !me.isAdmin;
  shell?.changed(); if (!me.loggedIn) $("loginName").focus();
  return me.loggedIn;
}
$("login").onsubmit = async e => {
  e.preventDefault(); $("loginError").hidden = true;
  try { await call("/api/login", { name: $("loginName").value, password: $("loginPassword").value }); location.reload(); }
  catch (x) { $("loginError").textContent = x.message; $("loginError").hidden = false; $("loginPassword").select(); }
};
$("logout").onclick = guard(async () => { if ((shell ? shell.closingState() : unsaved()) && !confirm("יש שינויים שלא נשמרו. לצאת?")) return; report = empty(); await call("/api/logout", {}); if (shell) shell.restart(); else location.reload(); });
$("users").onclick = guard(async () => {
  const data = await json("/api/users"), list = data.users.map(u => ({ ...u, oldName: u.name, password: "" })), profiles = data.profiles.map(p => ({ topics: [], tables: [], hiddenFields: [], procedures: [], allowSql: false, allowScripts: false, ...Object.fromEntries(Object.entries(p).filter(([, v]) => v !== null)) }));
  if (!list.length) list.push({ name: "", isAdmin: true, profile: null, password: "" });
  const userRows = el("div"), profileBox = el("div"); let current = profiles[0] || null;
  const topics = [...new Set(words.topics.values())].sort((a, b) => a.localeCompare(b, "he")), has = (l, v) => l.some(x => x.toLowerCase() === v.toLowerCase());
  const toggle = (l, v, on) => { const i = l.findIndex(x => x.toLowerCase() === v.toLowerCase()); if (on && i < 0) l.push(v); if (!on && i >= 0) l.splice(i, 1); };
  const checks = (values, l, label = v => v, invert = false) => el("div", { className: "checks" }, ...values.map(v => { const c = el("input", { type: "checkbox", checked: has(l, v) !== invert }); c.onchange = () => toggle(l, v, c.checked !== invert); return el("label", {}, c, " " + label(v)); }));
  const drawUsers = () => userRows.replaceChildren(...list.map((u, i) => {
    const n = el("input", { value: u.name, placeholder: "שם משתמש", ariaLabel: "שם משתמש", size: 14 }), w = el("input", { type: "password", value: u.password, placeholder: u.oldName ? "סיסמה חדשה (לא חובה)" : "סיסמה, 8 תווים לפחות", ariaLabel: "סיסמה", autocomplete: "new-password", size: 20 });
    n.oninput = () => u.name = n.value; w.oninput = () => u.password = w.value;
    return el("div", { className: "row" }, n, w, select([["*", "מנהל: רואה הכול"], ...(!u.isAdmin && !u.profile ? [["", "בחירת פרופיל"]] : []), ...profiles.map(p => [p.name, `פרופיל: ${p.name}`])], u.isAdmin ? "*" : u.profile || "", v => { u.isAdmin = v === "*"; u.profile = u.isAdmin ? null : v; }, "הרשאה"), button("✕", () => { list.splice(i, 1); drawUsers(); }, { className: "quiet", ariaLabel: `מחיקת ${u.name}` }));
  }), button("הוספת משתמש", () => { list.push({ name: "", isAdmin: false, profile: profiles[0]?.name || null, password: "" }); drawUsers(); }, { className: "small" }));
  const drawProfile = () => {
    const head = el("div", { className: "row" }, profiles.length ? select(profiles.map((p, i) => [String(i), p.name]), String(profiles.indexOf(current)), v => { current = profiles[v]; drawProfile(); }, "פרופיל") : null,
      button("פרופיל חדש", () => { const n = prompt("שם הפרופיל:")?.trim(); if (!n || has(profiles.map(p => p.name), n)) return; profiles.push(current = { name: n, topics: [], tables: [], hiddenFields: [], procedures: [], allowSql: false, allowScripts: false }); drawProfile(); drawUsers(); }, { className: "small" }),
      current ? button("מחיקת הפרופיל", () => { if (list.some(u => u.profile === current.name)) return alert("יש משתמשים בפרופיל הזה. קודם מעבירים אותם לפרופיל אחר."); profiles.splice(profiles.indexOf(current), 1); current = profiles[0] || null; drawProfile(); drawUsers(); }, { className: "small" }) : null);
    if (!current) return profileBox.replaceChildren(head, hint("פרופיל קובע אילו טבלאות ושדות המשתמשים שלו רואים."));
    const p = current, fields = el("div"), q = el("input", { type: "search", placeholder: "חיפוש טבלה להוספה", ariaLabel: "חיפוש טבלה" }), extra = el("div");
    const drawExtra = () => { const w = q.value.trim().toLowerCase(), found = databaseTables().filter(t => has(p.tables, t.id) || (w && `${t.id} ${describeTable(t)}`.toLowerCase().includes(w))).slice(0, 60); extra.replaceChildren(found.length ? checks(found.map(t => t.id), p.tables, tableName) : hint("לא נוספו טבלאות בודדות.")); };
    q.oninput = drawExtra; drawExtra();
    const drawFields = id => { const t = table(id); fields.replaceChildren(t ? checks(t.columns.map(c => `${t.id}.${c.name}`), p.hiddenFields, v => fieldName(t.id, v.slice(t.id.length + 1)), true) : ""); };
    const sql = el("input", { type: "checkbox", checked: p.allowSql }), rows = el("input", { type: "checkbox", checked: !!p.allRows }), code = el("input", { type: "checkbox", checked: !!p.allowScripts }); code.onchange = () => p.allowScripts = code.checked; sql.onchange = () => p.allowSql = sql.checked; rows.onchange = () => p.allRows = rows.checked;
    const visible = () => databaseTables().filter(t => has(p.tables, t.id) || has(p.topics, topicOf(t))), pick = el("div");
    const drawPick = () => pick.replaceChildren(select([["", "בחירת טבלה"], ...visible().map(t => [t.id, tableName(t.id) + (p.hiddenFields.some(h => h.toLowerCase().startsWith(t.id.toLowerCase() + ".")) ? " *" : "")])], "", drawFields, "טבלה לבחירת שדות")); pick.onfocusin = null; drawPick();
    profileBox.replaceChildren(head, el("strong", { textContent: "נושאים מותרים" }), topics.length ? checks(topics, p.topics) : hint("עוד אין נושאים. מגדירים אותם במילון."), el("div", { className: "row", style: "margin-top:8px" }, el("strong", { textContent: "טבלאות נוספות" }), q), extra,
      el("div", { className: "row", style: "margin-top:8px" }, el("strong", { textContent: "שדות מותרים בטבלה" }), pick, button("עדכון הרשימה", () => { drawPick(); fields.replaceChildren(); }, { className: "small", title: "אחרי שינוי בנושאים או בטבלאות" })), fields,
      ...(schema.procedures.length ? [el("strong", { textContent: "פרוצדורות מותרות" }), checks(schema.procedures.filter(x => !x.blocked).map(x => x.id), p.procedures)] : []), check("לאפשר שאילתות חופשיות (עוקף את כל ההגבלות שלמעלה)", sql), check("לאפשר כתיבה ושינוי של סקריפטים ב-JavaScript. סקריפטים שכבר נמצאים בדוחות שמורים רצים אצל כולם", code), check("לראות נתונים של כל העובדים (בלי הרשאות הרוחב)", rows));
  };
  // ---- הרשאות רוחב ----
  const rowsBox = el("div", { className: "form" }), full = await json(`/api/schema?database=${encodeURIComponent(database)}&all=true`); let rule = data.rows ? structuredClone(data.rows) : null;
  const findField = path => { for (const t of full.tables) if (path.toLowerCase().startsWith(t.id.toLowerCase() + ".")) { const c = t.columns.find(c => `${t.id}.${c.name}`.toLowerCase() === path.toLowerCase()); if (c) return { t, c, path: `${t.id}.${c.name}` }; } return null; };
  /** השדה עצמו, שדות שמצביעים אליו במפתח זר, ושדות באותו שם. בטבלה עם כמה שדות עובד המנהל בוחר. */
  const candidates = key => {
    const f = findField(key); if (!f) return [];
    const linked = full.foreignKeys.filter(k => k.parent === f.t.id && k.child !== f.t.id).flatMap(k => k.columns.filter(p => p.right === f.c.name).map(p => `${k.child}.${p.left}`)), same = full.tables.filter(t => t.id !== f.t.id).flatMap(t => t.columns.filter(c => c.name.toLowerCase() === f.c.name.toLowerCase()).map(c => `${t.id}.${c.name}`));
    return [...new Set([f.path, ...linked, ...same])].map(path => ({ path, table: findField(path).t.id, same: same.includes(path) }));
  };
  const drawRows = () => {
    if (!rule) return rowsBox.replaceChildren(hint("שאילתה חיצונית קובעת לכל משתמש רשימה של עובדים, וכל דוח שלו מציג רק שורות ששייכות להם."), el("div", { className: "row" }, button("הגדרת הרשאות רוחב", () => { rule = { key: "", columns: [], sql: "SELECT EmployeeId FROM dbo.UserEmployees WHERE UserName = @user", database: null }; drawRows(); }, { className: "small" })));
    const key = el("input", { value: rule.key, placeholder: "למשל dbo.Employees.EmployeeId", dir: "ltr" }), options = el("datalist", { id: "keyFields" }, ...full.tables.flatMap(t => t.columns.filter(c => c.isKey && t.columns.filter(x => x.isKey).length === 1).map(c => el("option", { value: `${t.id}.${c.name}` })))), fields = el("div"), sql = el("textarea", { className: "code", dir: "ltr", rows: 4, value: rule.sql, spellcheck: false }), who = el("input", { placeholder: "שם משתמש", ariaLabel: "משתמש לבדיקה", size: 14 }), result = el("div");
    key.setAttribute("list", "keyFields"); sql.oninput = () => rule.sql = sql.value;
    const drawFields = () => { const all = candidates(rule.key), known = new Set(all.map(c => c.path)), extra = rule.columns.filter(c => !known.has(c)); fields.replaceChildren(all.length ? checks([...all.map(c => c.path), ...extra], rule.columns) : hint(rule.key ? "השדה לא נמצא במסד שנבחר." : "בוחרים שדה, ואז מוצגים כל השדות שקשורים אליו."));
      const open = [...new Set(all.map(c => c.table))].filter(t => !rule.columns.some(c => all.some(a => a.table === t && a.path === c))); if (open.length) fields.append(el("p", { className: "notice", textContent: `בטבלאות האלה יש שדה עובד שלא סומן, ולכן הן לא מסוננות: ${open.map(short).join(", ")}.` })); };
    fields.onchange = drawFields;
    key.onchange = () => { const f = findField(key.value.trim()); rule.key = f?.path || key.value.trim(); const all = candidates(rule.key); rule.columns = all.filter(c => { const own = all.filter(x => x.table === c.table); return own.length === 1 || c.same || c.path === rule.key; }).map(c => c.path); drawFields(); };
    const test = button("בדיקה", async () => { test.disabled = true; try {
      const r = await json("/api/rows/check", { rule, user: who.value.trim(), database });
      const part = (heading, list) => list.length ? lazyDetails("keys", [`${heading} (${list.length})`], false, () => [hint(list.map(short).join(", "))], () => {}) : null;
      result.replaceChildren(...[el("p", { className: "notice good", textContent: r.count ? `${who.value.trim() || "משתמש בלי שם"} רואה ${r.count.toLocaleString("en")} עובדים: ${r.sample.join(", ")}${r.count > r.sample.length ? " ועוד" : ""}.` : "השאילתה לא החזירה עובדים, ולכן המשתמש הזה לא יראה אף שורה בטבלאות המסוננות." }), part("מסוננות לפי שדה עובד", r.direct), part("מסוננות דרך טבלה אחרת", r.inherited), part("לא מסוננות", r.open)].filter(Boolean));
    } catch (e) { result.replaceChildren(el("p", { className: "notice error", textContent: e.message })); } finally { test.disabled = false; } }, { className: "small" });
    drawFields();
    rowsBox.replaceChildren(...[labeled("שדה העובד הראשי", key), options, el("div", { className: "f" }, el("span", { textContent: "השדות שלפיהם מסננים. בטבלה עם כמה שדות מסומנים, שורה מוצגת רק אם כולם מותרים." }), fields), labeled("השאילתה שמחזירה את מספרי העובדים. @user הוא שם המשתמש במחולל.", sql),
      databases.length > 1 ? labeled("באיזה מסד השאילתה רצה", select(databases.map(d => [d, databaseName(d)]), rule.database || databases[0], v => rule.database = v)) : null, el("div", { className: "row" }, "בדיקה עבור", who, test, button("ביטול הרשאות הרוחב", () => { if (confirm("כל המשתמשים יראו את כל השורות בטבלאות שמותרות להם. להמשיך?")) { rule = null; drawRows(); } }, { className: "small" })), result,
      hint("מנהלים לא מסוננים. משתמש מסונן לא יכול להריץ פרוצדורות ושאילתות שנכתבו ביד, כי אי אפשר לסנן אותן.")].filter(Boolean));
  };
  drawUsers(); drawProfile(); drawRows();
  dialog("משתמשים והרשאות", "שמירה", [me.usersEnabled ? null : hint("כרגע אין כניסה עם סיסמה. אחרי שמירת המנהל הראשון, כל מי שפותח את האתר יצטרך להיכנס."), el("strong", { textContent: "משתמשים" }), userRows, el("strong", { textContent: "פרופילים" }), profileBox, el("strong", { textContent: "הרשאות רוחב: אילו עובדים כל משתמש רואה" }), rowsBox], async () => {
    if (!list.length && !confirm("בלי משתמשים האתר יהיה פתוח בלי כניסה. להמשיך?")) throw new Error("השמירה בוטלה.");
    await call("/api/users", { users: list.map(({ name, isAdmin, profile, password, oldName }) => ({ name, isAdmin, profile, password: password || null, oldName: oldName || null })), profiles, rows: rule }, { method: "PUT" }); await loadMe();
  });
});

// ---- מכתבים וטפסים: מיזוג דואר ----
const plainKey = n => n.replaceAll("_", " ").split(/\s+/).filter(Boolean).join(" ").toLowerCase().replaceAll(" :", ":").replaceAll(": ", ":");
const PREFIX = /^(שורה|row|סכום|sum|ממוצע|average|ספירה|count|מינימום|min|מקסימום|max)(\s+\d+)?\s*:\s*/i, CONSTANTS = ["היום", "מספר מכתב"];
/** מה שהשרת ימצא לבד לפי השם. בטופס PDF גם qty_2 מתאים לשורה 2 של qty. */
function autoSource(field, kind, columns) {
  const name = plainKey(field), bare = name.replace(PREFIX, "");
  if (CONSTANTS.includes(name) || columns.some(c => plainKey(c) === bare)) return field;
  const m = kind === "pdf" && /^(.*?)[ .]*(\d+)$/.exec(name), c = m && columns.find(c => plainKey(c) === m[1].trim());
  return c ? `שורה ${m[2]}:${c}` : null;
}
async function lettersDialog(message = "") {
  const { templates, canConvert } = await json("/api/templates"), columns = [...new Set(activeFields().map(title))];
  const L = { templateId: templates[0]?.id || "", by: "all", uid: activeFields()[0]?.uid, mapping: {}, output: canConvert ? "pdf" : "docx", combine: null, fileName: "", ...structuredClone(report.letter || {}) };
  if (!report.letter && report.groups[0]) Object.assign(L, { by: "field", uid: report.groups[0].uid });
  if (!templates.some(t => t.id === L.templateId)) L.templateId = templates[0]?.id || "";
  const body = el("div", { className: "form" }), notes = el("p", { className: "notice good", textContent: message, hidden: !message }), file = el("input", { type: "file", accept: ".docx,.pdf", hidden: true }); let replace = null;
  const save = () => { report.letter = structuredClone(L); };
  const again = text => { save(); return lettersDialog(text); };
  file.onchange = async () => {
    const f = file.files[0]; file.value = ""; if (!f) return;
    try {
      const r = await call(`/api/templates?name=${encodeURIComponent(f.name.replace(/\.[^.]+$/, ""))}${replace ? `&replace=${replace}` : ""}`, undefined, { method: "POST", headers: { "Content-Type": "application/octet-stream" }, body: f }), t = await r.json();
      L.templateId = t.id; await again(`התבנית ${t.name} נשמרה, עם ${t.fields.length} שדות.`);
    } catch (e) { notes.textContent = e.message; notes.className = "notice error"; notes.hidden = false; }
  };
  const draw = () => {
    const t = templates.find(x => x.id === L.templateId), parts = [];
    parts.push(el("div", { className: "row" }, templates.length ? select(templates.map(x => [x.id, `${x.name} (${x.kind === "pdf" ? "טופס PDF" : "Word"})`]), L.templateId, v => { L.templateId = v; L.mapping = {}; draw(); }, "תבנית") : null, button("העלאת קובץ Word או PDF…", () => { replace = null; file.click(); }, { className: "small" }), button("בניית מכתב חדש…", () => { save(); letterBuilder(); }, { className: "small" })));
    if (!t) { parts.push(hint("מעלים מסמך Word שיש בו שדות כמו {{שם הלקוח}}, או טופס PDF עם שדות למילוי. אפשר גם לבנות כאן מכתב ראשון.")); return body.replaceChildren(...parts); }
    parts.push(el("div", { className: "row" }, el("a", { className: "button", href: `/api/templates/${t.id}/file`, download: "", textContent: t.kind === "pdf" ? "הורדת הטופס" : "הורדה לעריכה ב-Word" }), button("החלפת הקובץ…", () => { replace = t.id; file.click(); }, { className: "small", title: "מעלים את הקובץ אחרי העריכה" }), button("מחיקת התבנית", async () => { if (!confirm(`למחוק את התבנית ${t.name}? דוחות שמשתמשים בה לא יוכלו להפיק מכתבים.`)) return; try { await call(`/api/templates/${t.id}`, undefined, { method: "DELETE" }); await again("התבנית נמחקה."); } catch (e) { notes.textContent = e.message; notes.className = "notice error"; notes.hidden = false; } }, { className: "small" })));
    parts.push(labeled("מכתב נפרד לכל", select([["field", "ערך של שדה, עם כל השורות שלו בטבלה"], ["row", "שורה בדוח"], ["all", "מכתב אחד לכל הדוח"]], L.by, v => { L.by = v; draw(); })), L.by === "field" ? labeled("השדה", select(report.fields.map(f => [f.uid, title(f)]), L.uid, v => L.uid = v)) : "");
    const list = t.fields.map(f => ({ ...f, auto: autoSource(f.name, t.kind, columns), row: /^(שורה|row)(\s+\d+)?\s*:/i.test(f.name) }));
    const mapOf = f => { const k = Object.keys(L.mapping).find(k => plainKey(k) === plainKey(f.name)); return k === undefined ? undefined : L.mapping[k]; };
    for (const f of list) if (f.auto && f.auto !== f.name && mapOf(f) === undefined) L.mapping[f.name] = f.auto;
    const unmatched = list.filter(f => !f.auto), rowsBox = fs => fs.map(f => {
      const options = [...(f.auto === f.name ? [["\0", `לפי השם: ${f.name.replace(PREFIX, "")}`]] : [["\0", "בחירת מקור"]]), ["", "להשאיר ריק"], ...columns.map(c => [c, c])];
      if (!f.row) options.push(...CONSTANTS.map(c => [c, c]), ...activeFields().filter(x => numeric(shown(x))).map(x => [`סכום:${title(x)}`, `סכום של ${title(x)}`]), ...columns.map(c => [`ספירה:${c}`, `ספירה של ${c}`]));
      if (t.kind === "pdf") for (let i = 1; i <= 12; i++) options.push(...columns.map(c => [`שורה ${i}:${c}`, `שורה ${i}: ${c}`]));
      const v = mapOf(f); if (v !== undefined && !options.some(o => o[0] === v)) options.push([v, v]);
      return el("div", { className: "row" }, el("code", { className: "grow", textContent: f.name, title: f.options.length ? `ערכים: ${f.options.join(", ")}` : "" }), select(options, v === undefined ? "\0" : v, n => { for (const k of Object.keys(L.mapping)) if (plainKey(k) === plainKey(f.name)) delete L.mapping[k]; if (n !== "\0") L.mapping[f.name] = n; }, `המקור של ${f.name}`));
    });
    if (unmatched.length) parts.push(el("strong", { textContent: `שדות בתבנית שצריך לבחור להם מקור (${unmatched.length})` }), ...rowsBox(unmatched));
    const known = list.filter(f => f.auto); if (known.length) parts.push(el("details", {}, el("summary", { textContent: `שדות שזוהו לבד (${known.length})` }), ...rowsBox(known)));
    if (t.kind === "docx") parts.push(labeled("סוג הקובץ", select([["pdf", canConvert ? "PDF" : "PDF (דורש התקנה של LibreOffice)"], ["docx", "Word (docx)"]], L.output, v => L.output = v)));
    // השאלה מוצגת בכל פעם, והתשובה הקודמת מסומנת מראש
    if (L.by !== "all") parts.push(el("fieldset", { className: "ask" }, el("legend", { textContent: "לחבר את כל המכתבים לקובץ אחד?" }), ...[[true, "כן, קובץ אחד עם כל המכתבים"], [false, "לא, קובץ נפרד לכל מכתב (בקובץ ZIP)"]].map(([v, text]) => { const i = el("input", { type: "radio", name: "combine", checked: L.combine === v }); i.onchange = () => L.combine = v; return el("label", {}, i, " " + text); })));
    const n = el("input", { value: L.fileName || "", placeholder: t.name, maxLength: 150 }); n.oninput = () => L.fileName = n.value; parts.push(labeled("שם הקובץ. אפשר לשלב שדה, למשל: חשבון {{" + (columns[0] || "לקוח") + "}}", n));
    parts.push(el("div", { className: "row" }, button("תצוגה של המכתב הראשון", () => { $("dialog").close(); guard(make)(true); }, { className: "small" })), el("details", {}, el("summary", { textContent: "איך כותבים שדות בתבנית Word" }), hint(`בטקסט: {{${columns[0] || "לקוח"}}}. בשורה של טבלה, כדי שתחזור לכל רשומה: {{שורה:${columns[1] || columns[0] || "כמות"}}}. סיכום: {{סכום:${columns.at(-1) || "כמות"}}}, {{ספירה:${columns[0] || "לקוח"}}}. וגם {{היום}} ו-{{מספר מכתב}}. שדות מיזוג רגילים של Word עובדים גם הם.`), el("div", { className: "chips" }, ...columns.map(c => el("code", { textContent: `{{${c}}}` })))));
    body.replaceChildren(...parts);
  };
  const make = async first => {
    save(); const wanted = toServer(); wanted.letter.combine = L.by === "all" ? true : first ? true : L.combine;
    const r = await work(first ? "מכין מכתב לדוגמה," : "מפיק מכתבים,", (signal, headers) => call("/api/letters", { report: wanted, values: last.values, runId: last.runId, firstOnly: first }, { signal, headers }));
    const disposition = r.headers.get("Content-Disposition") || "", name = decodeURIComponent(/filename\*=UTF-8''([^;]+)/.exec(disposition)?.[1] || "letters");
    const a = el("a", { href: URL.createObjectURL(await r.blob()), download: name }); document.body.append(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(a.href), 60000);
  };
  draw();
  dialog("מכתבים וטפסים", "הפקה", [notes, body, file], () => {
    if (!L.templateId) throw new Error("קודם מעלים תבנית או בונים מכתב.");
    if (L.by !== "all" && L.combine === null) throw new Error("יש לבחור אם לחבר את כל המכתבים לקובץ אחד.");
    guard(make)(false);
  });
}
/** בניית מכתב ראשון: טקסט עם שדות וטבלה. התוצאה היא קובץ Word רגיל שאפשר לעצב. */
function letterBuilder() {
  const columns = [...new Set(activeFields().map(title))], x = { name: el("input", { required: true, value: report.name ? `מכתב - ${report.name}` : "", maxLength: 80 }), title: el("input", { maxLength: 150 }), opening: el("textarea", { rows: 5, value: `לכבוד {{${columns[0] || "לקוח"}}},\n\n` }), closing: el("textarea", { rows: 3, value: "בברכה,\n" }) };
  let target = x.opening, tableFields = []; for (const k of ["title", "opening", "closing"]) x[k].onfocus = () => target = x[k];
  const insert = t => { target.setRangeText(t, target.selectionStart, target.selectionEnd, "end"); target.focus(); };
  dialog("בניית מכתב", "שמירת התבנית", [labeled("שם התבנית", x.name), labeled("כותרת", x.title), labeled("טקסט פתיחה", x.opening),
    el("div", {}, "הוספת שדה במקום של הסמן", el("div", { className: "chips" }, ...[...columns, ...CONSTANTS].map(c => button(c, () => insert(`{{${c}}}`), { className: "small" })))),
    el("div", {}, "טבלה: שורה לכל רשומה, וסיכום לשדות המספריים", dualList(columns.map(value => ({ value })), [], v => tableFields = v, { ordered: true, names: ["שדות בדוח", "עמודות בטבלה"], label: "עמודות" })), labeled("טקסט סיום", x.closing)], async () => {
    const totals = tableFields.filter(c => report.fields.some(f => title(f) === c && numeric(shown(f)) && !column(f)?.isKey && (f.format.numberDate || column(f)?.numberDate || "none") === "none" && !schema.foreignKeys.some(k => k.child === f.table && k.columns.some(p => p.left === f.column))));
    const t = await json("/api/templates/build", { name: x.name.value.trim(), draft: { title: x.title.value, opening: x.opening.value, tableFields, totals, closing: x.closing.value } });
    report.letter = { ...(report.letter || { by: report.groups[0] ? "field" : "row", uid: report.groups[0]?.uid || report.fields[0]?.uid, output: "pdf", combine: null, fileName: "" }), templateId: t.id, mapping: {} };
    setTimeout(guard(() => lettersDialog("המכתב נשמר. אפשר להפיק אותו כמו שהוא, או להוריד ולעצב ב-Word.")));
  });
}

// ---- דוחות שמורים ----
$("save").onclick = guard(async () => {
  if (outer) finishPart();
  report.name = $("name").value.trim();
  if (!report.name) { $("name").focus(); throw new Error("יש לתת שם לדוח לפני השמירה."); }
  const saved = await json(report.id ? `/api/reports/${report.id}` : "/api/reports", toServer(), report.id ? { method: "PUT" } : {});
  report.id = saved.id; markSaved(); setTitle(); $("save").textContent = $("savedNote").textContent = "נשמר"; setTimeout(() => { $("save").textContent = "שמירה"; $("savedNote").textContent = ""; }, 1800);
});
const setTitle = () => { document.title = (report.name ? report.name + " - " : "") + "מחולל דוחות"; shell?.changed(); };
const load = (r, fresh = true) => { built = null; outer = null; beforeCombine = null; drawPart(); const other = r.database !== database; report = r; values = {}; if (fresh) recall(r); else keep = recalledAt = null; $("name").value = r.name; clearResult(); tab = r.combine ? "combine" : "fields"; source = r.procedure ? "procedures" : "tables"; if (other) useDatabase(r.database); else changed({ replan: true }); setTitle(); markSaved(); };
$("new").onclick = guard(() => { if (shell && !blank()) return shell.open({ database }); if (!unsaved() || confirm("לפתוח דוח חדש? שינויים שלא נשמרו יאבדו.")) load(empty()); });
$("open").onclick = guard(async () => {
  const list = await json("/api/reports"), body = el("div"), notes = el("div");
  const files = el("input", { type: "file", accept: ".rson,.json,application/json", multiple: true, hidden: true });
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
  const chosen = new Set(), many = button("", guard(async () => { $("dialog").close(); await openReports(list.filter(r => chosen.has(r.id)).map(r => r.id)); }), { className: "main" }), count = () => { many.hidden = !chosen.size; many.textContent = "פתיחת המסומנים" + ` (${chosen.size})`; };
  const pickBox = r => { const b = el("input", { type: "checkbox", checked: chosen.has(r.id), ariaLabel: `סימון ${r.name}` }); b.onchange = () => { if (b.checked) chosen.add(r.id); else chosen.delete(r.id); count(); }; return b; };
  const draw = () => body.replaceChildren(...(list.length ? list.map(r => el("div", { className: "item" }, shell ? pickBox(r) : "", el("span", { className: "grow" }, r.name, " ", r.database && databases.length > 1 ? el("span", { className: "badge", textContent: r.database }) : null),
    button("פתיחה", guard(async () => { $("dialog").close(); await openReports([r.id]); })),
    el("a", { className: "button", href: `/api/reports/${r.id}/file`, download: "", textContent: "הורדה" }),
    button("מחיקה", guard(async () => { if (!confirm(`למחוק את הדוח ${r.name}?`)) return; await call(`/api/reports/${r.id}`, undefined, { method: "DELETE" }); if (report.id === r.id) report.id = null; list.splice(list.indexOf(r), 1); chosen.delete(r.id); count(); draw(); })))) : [hint("עדיין אין דוחות שמורים.")]));
  draw(); count(); dialog("דוחות שמורים", null, [shell && list.length > 1 ? hint("כל דוח נפתח בלשונית משלו. כדי לפתוח כמה יחד, מסמנים אותם.") : null, el("div", { className: "row" }, many, me.allowSql ? button("קובץ SQL…", () => { $("dialog").close(); sqlFilePick(); }) : "", button("דוגמאות…", guard(samplesDialog)), button("העלאת קובצי דוח…", () => files.click()), files), notes, body], null, "סגירה");
});
// ---- CTE ----
/** בודק את השאילתה מול המסד ומקבל את העמודות שלה. לא מצייר את המסך מחדש, כדי לא להפריע למי שכבר כותב בשדה אחר. */
async function checkCte(c, show) {
  const sql = c.sql, missing = undefinedParameters(); if (missing.length) defineParameters(missing);
  if (!sql.trim()) return show("", "");
  show("בודק…", "");
  try {
    const r = await json("/api/cte", { report: { ...toServer(), fields: [], links: [], filters: [], filterGroups: null, groups: [], sorts: [], totals: [], gauges: [] }, name: c.name }); if (c.sql !== sql || !report.ctes.includes(c)) return;
    c.columns = r.columns; c.checked = sql; opened.add(`CTE.${c.name}`);
    show(`תקין. ${r.columns.length} עמודות: ${r.columns.map(x => x.name).join(", ")}.${r.skipped.length ? ` לא מוצגות, כי אי אפשר להציג את הסוג שלהן: ${r.skipped.join(", ")}.` : ""} הן מופיעות ברשימת הטבלאות, תחת ${c.name}.`, "good");
  } catch (e) { if (c.sql === sql) show(e.message, "error"); }
  syncCtes(); drawTree(); drawTabs(); clearTimeout(planTimer); planTimer = setTimeout(updatePlan, 150); if (last) { clearTimeout(refreshTimer); refreshTimer = setTimeout(refreshLayout, 350); }
}
function renameCte(c, name) {
  const from = `CTE.${c.name}`, to = `CTE.${name}`, swap = o => { for (const k of ["table", "via", "left", "right"]) if (o[k] === from) o[k] = to; };
  for (const f of report.fields) { swap(f); if (f.formula) f.formula = f.formula.replaceAll(`[${from}.`, `[${to}.`); if (f.calc) f.calc = JSON.parse(JSON.stringify(f.calc).replaceAll(JSON.stringify(from), JSON.stringify(to))); }
  report.links.forEach(swap); report.filters.forEach(swap); if (opened.delete(from)) opened.add(to); c.name = name;
}
function ctesPanel() {
  const out = [hint("CTE הוא שאילתה עם שם, שהדוח משתמש בה כמו בטבלה: גוררים ממנה שדות, מקשרים ומסננים. בשאילתה הסופית היא נכתבת ב-WITH. שאילתה יכולה לפנות בשם לאלה שלפניה. פרמטר של הדוח כותבים עם @.")];
  report.ctes.forEach((c, i) => {
    const status = el("p", { className: "notice", role: "status", hidden: true }), show = (text, kind) => { status.textContent = text; status.className = `notice ${kind}`; status.hidden = !text; };
    const name = el("input", { value: c.name, maxLength: 100, ariaLabel: `השם של CTE ${i + 1}` }), area = el("textarea", { className: "code", dir: "ltr", spellcheck: false, rows: 8, value: c.sql, disabled: !me.allowSql, ariaLabel: `השאילתה ${c.name}`, placeholder: "SELECT OrderId, SUM(Amount) AS Total\nFROM dbo.Payments\nGROUP BY OrderId" });
    name.onchange = () => { const n = name.value.trim(); if (!/^[\p{L}_][\p{L}\p{M}\p{N}_ ]*$/u.test(n) || report.ctes.some(x => x !== c && x.name.toLowerCase() === n.toLowerCase())) { show("השם צריך להתחיל באות, להכיל רק אותיות, ספרות, רווח וקו תחתון, ולהיות שונה מהאחרים.", "error"); name.value = c.name; return; } renameCte(c, n); changed({ replan: true }); };
    area.oninput = () => { c.sql = area.value; status.hidden = true; }; area.onchange = () => checkCte(c, show);
    area.onkeydown = e => { if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) { e.preventDefault(); checkCte(c, show); } };
    const used = () => report.fields.some(f => f.table === `CTE.${c.name}`) || report.filters.some(f => f.table === `CTE.${c.name}`);
    if (c.columns.length) show(`${c.columns.length} עמודות: ${c.columns.map(x => x.name).join(", ")}.`, "");
    out.push(el("fieldset", { className: "conditions" }, el("legend", { textContent: c.name }), el("div", { className: "row" }, labeled("שם", name), el("span", { className: "icons" }, ...arrows(report.ctes, i), button("✕", () => {
      if (used() && !confirm(`השדות והסינון של ${c.name} יוסרו מהדוח. למחוק?`)) return; const id = `CTE.${c.name}`;
      for (const f of report.fields.filter(f => f.table === id || f.via === id || f.calc?.table === id || f.formula?.includes(`[${id}.`))) dropField(f);
      report.filters = report.filters.filter(f => f.table !== id); report.links = report.links.filter(l => l.left !== id && l.right !== id); report.ctes.splice(report.ctes.indexOf(c), 1); changed({ replan: true });
    }, { className: "quiet", ariaLabel: `מחיקת ${c.name}` }))), area, el("div", { className: "row" }, button("בדיקה", () => checkCte(c, show), { title: "Ctrl+Enter", disabled: !me.allowSql })), status));
  });
  const add = sql => { let n = 1; while (report.ctes.some(c => c.name === `שאילתה_${n}`)) n++; const c = { name: `שאילתה_${n}`, sql, columns: [] }; report.ctes.push(c); changed(); const areas = $("panel").querySelectorAll("textarea"); areas[areas.length - 1].focus(); if (sql) areas[areas.length - 1].onchange(); };
  if (me.allowSql) out.push(el("div", { className: "row" }, button("הוספת CTE", () => add(""), { className: "main" }), activeFields().length && !report.ctes.length ? button("CTE מהשדות שבדוח", guard(async () => add((await json("/api/sql", { ...toServer(), sorts: [], groups: [], totals: [], gauges: [] })).sql)), { title: "השאילתה של הדוח הנוכחי הופכת ל-CTE, ואפשר לבנות עליה דוח" }) : null));
  return out;
}

// ---- קובץ SQL ----
/** קורא קובץ .sql ומציע את הדוחות שאפשר לבנות ממנו */
function sqlFilePick() { const input = el("input", { type: "file", accept: ".sql,.txt", hidden: true }); input.onchange = guard(async () => { const f = input.files[0]; input.remove(); if (f) await sqlFileDialog(f); }); document.body.append(input); input.click(); }
async function sqlFileDialog(file) {
  const r = await sendFile("/api/sql/import", file, { database }), many = r.reports.length > 1, bad = r.database && !databases.some(d => d.toLowerCase() === r.database.toLowerCase());
  const size = (n, one, more) => n === 1 ? one : `${n} ${more}`, about = x => x.why === null ? `נבנה כדוח: ${size(x.report.fields.length, "שדה אחד", "שדות")}${x.report.ctes?.length ? `, ${size(x.report.ctes.length, "CTE אחד", "שאילתות CTE")}` : ""}. אפשר לשנות בו שדות, קישורים וסינון.` : r.batch ? `${x.why}.` : `ייפתח כשאילתה ערוכה, כי ${x.why}.`;
  let mode = many ? "tabs" : "report"; const boxes = r.reports.map(x => el("input", { type: "checkbox", checked: !x.error, ariaLabel: x.report.name }));
  const open = d => { if (shell && !blank()) shell.open({ definition: d }); else load(fromServer(null, d)); };
  const modes = [...(many ? [["tabs", "דוח לכל שאילתה"], ["combine", "דוח אחד עם טבלה לכל שאילתה"]] : [["report", "דוח מהשאילתה"]]), ...(r.batch ? [] : [["script", "להריץ את כל הקובץ כסקריפט"]])];
  dialog(`הקובץ ${file.name}`, "פתיחה", [
    bad ? el("p", { className: "notice", textContent: `הקובץ נכתב למסד ${r.database}, שלא מוגדר בתוכנה. הדוח ייפתח על המסד הנוכחי.` }) : null,
    ...r.reports.map((x, i) => el("label", { className: "item" }, many ? boxes[i] : "", el("span", { className: "grow" }, el("b", { textContent: x.report.name }), el("br"), el("span", { className: "type", textContent: about(x) }), x.error ? el("span", { className: "notice error", style: "display:block", textContent: x.error }) : ""))),
    modes.length > 1 ? labeled("איך לפתוח", select(modes, mode, v => { mode = v; })) : null].filter(Boolean), async () => {
    const chosen = r.reports.filter((_, i) => !many || boxes[i].checked).map(x => x.report); if (mode !== "script" && !chosen.length) throw new Error("לא סומנה אף שאילתה.");
    if (!shell && unsaved() && !confirm("יש בדוח הנוכחי שינויים שלא נשמרו. לפתוח דוח אחר?")) return;
    if (mode === "script") return open(r.script);
    if (mode !== "combine" || chosen.length < 2) { for (const d of shell ? chosen : chosen.slice(0, 1)) open(d); return; }
    const parameters = []; for (const p of chosen.flatMap(d => d.parameters || [])) { const old = parameters.find(x => x.name.toLowerCase() === p.name.toLowerCase()); if (!old) parameters.push(p); else if (old.kind === "text") Object.assign(old, p); }
    open({ name: file.name.replace(/\.[^.]+$/, ""), database: chosen[0].database, fields: [], parameters, combine: { mode: "separate", parts: chosen.map(d => ({ name: d.name, report: { ...d, parameters } })) } });
  });
}

// ---- קבצים שנטענו כטבלאות ----
const FILE_KINDS = [["t", "טקסט"], ["i", "מספר שלם"], ["n", "מספר עשרוני"], ["d", "תאריך"], ["b", "כן/לא"], ["-", "לא לטעון"]];
const sendFile = async (url, file, values) => (await call(`${url}?${new URLSearchParams(Object.entries({ file: file.name, ...values }).filter(([, v]) => v !== null && v !== undefined && v !== ""))}`, undefined, { method: "POST", headers: { "Content-Type": "application/octet-stream" }, body: file })).json();
async function filesDialog(message = "") {
  const list = await json("api/files"), input = el("input", { type: "file", accept: ".xlsx,.xlsm,.csv,.txt,.tsv,.xml,.json", hidden: true }); let replace = null;
  const notes = el("p", { className: "notice good", textContent: message, hidden: !message }), fail = e => { notes.textContent = e.message; notes.className = "notice error"; notes.hidden = false; };
  input.onchange = async () => { const f = input.files[0]; input.value = ""; if (f) try { await fileDialog(f, replace); } catch (e) { fail(e); } };
  dialog("קבצים כטבלאות", null, [hint("קובץ Excel, טקסט, XML או JSON מופיע ברשימת הטבלאות, ואפשר לקשר אותו לטבלאות של המסד. דבר לא נכתב למסד."),
    el("div", { className: "row" }, button("טעינת קובץ…", () => { replace = null; input.click(); }, { className: "main" }), input), notes,
    ...list.map(t => el("div", { className: "item" }, el("span", { className: "grow" }, el("b", { textContent: t.name }), el("br"), el("span", { className: "type", textContent: [t.fileName, t.part, `${t.rows.toLocaleString("he")} שורות`, `${t.columns} עמודות`, new Date(t.loadedAt).toLocaleString("he-IL", { dateStyle: "short", timeStyle: "short" }), t.owner && `נטען על ידי ${t.owner}`, t.shared && "לכל המשתמשים"].filter(Boolean).join(", ") })),
      t.canChange ? button("החלפה…", () => { replace = t; input.click(); }, { title: "טעינת גרסה חדשה של הקובץ. הדוחות ממשיכים לעבוד.", ariaLabel: `החלפת הקובץ ${t.name}` }) : null,
      t.canChange ? button("מחיקה", async () => { if (!confirm(`למחוק את הטבלה ${t.name}? דוחות שמשתמשים בה יפסיקו לעבוד.`)) return; try { await call(`api/files/${t.id}`, undefined, { method: "DELETE" }); await loadSchema(false); shell?.refreshOthers(window); await filesDialog(`הטבלה ${t.name} נמחקה.`); } catch (e) { fail(e); } }, { ariaLabel: `מחיקת הקובץ ${t.name}` }) : null))], null, "סגירה");
}
async function fileDialog(file, old) {
  let p = await sendFile("api/files/read", file, { replace: old?.id }), seq = 0;
  const name = el("input", { value: p.name, maxLength: 100 }), shared = el("input", { type: "checkbox", checked: !!old?.shared }), body = el("div", { className: "form" });
  const again = async values => { const mine = ++seq; try { const next = await sendFile("api/files/read", file, { replace: old?.id, part: p.part, ...values }); if (mine !== seq) return; p = next; $("dlgError").hidden = true; draw(); } catch (e) { if (mine === seq) { $("dlgError").textContent = e.message; $("dlgError").hidden = false; } } };
  const draw = () => {
    const header = p.header === null ? null : el("input", { type: "number", min: 0, max: 1000, value: p.header }); if (header) header.onchange = () => again({ header: Math.max(0, Number(header.value) || 0) });
    body.replaceChildren(...[p.parts.length > 1 ? labeled(p.header === null ? "הרשימה בתוך הקובץ" : "הגיליון", select(p.parts.map(x => [x, x]), p.part, v => again({ part: v, header: null }))) : null,
      header ? labeled("מספר השורה של הכותרות (0: אין כותרות)", header) : null,
      p.missing.length ? el("p", { className: "notice", textContent: `בקובץ החדש אין את העמודות: ${p.missing.join(", ")}. דוחות שמשתמשים בהן לא יעבדו.` }) : null,
      el("div", { className: "filePreview" }, el("table", {}, el("thead", {}, el("tr", {}, ...p.columns.map(c => el("th", {}, el("div", { textContent: c.name }), select(FILE_KINDS, c.kind, v => c.kind = v, `הסוג של ${c.name}`))))), el("tbody", {}, ...p.rows.map(r => el("tr", {}, ...r.map(v => el("td", { textContent: v ?? "" }))))))),
      hint(`${p.total.toLocaleString("he")} שורות בקובץ. מוצגות הראשונות.`)].filter(Boolean));
  };
  draw();
  dialog(old ? `החלפת הקובץ ${old.name}` : "טעינת קובץ", old ? "החלפה" : "טעינה", [labeled("שם הטבלה", name), body, el("label", { className: "check" }, shared, " להציג לכל המשתמשים")], async () => {
    const t = await sendFile("api/files", file, { name: name.value.trim(), part: p.part, header: p.header, kinds: p.columns.map(c => c.kind).join(""), shared: shared.checked, replace: old?.id });
    source = "tables"; opened.add(`קובץ.${t.name}`); await loadSchema(false); shell?.refreshOthers(window);
    if (t.bad) setTimeout(() => showError(`הטבלה ${t.name} נטענה, אבל ${t.bad.toLocaleString("he")} ערכים לא התאימו לסוג שנבחר לעמודה שלהם ונשארו ריקים.`));
  });
}
/** דוחות מוכנים על מסד הדוגמה. נפתחים כדוח חדש שלא נשמר, ולכן אפשר לשנות אותם בלי לקלקל כלום. */
async function samplesDialog() {
  const list = await json("samples.json"), allowed = { scripts: me.allowScripts, sql: me.allowSql };
  const ready = s => s.uses.every(t => table(t)) && (!s.report.procedure || schema.procedures.some(p => p.id === s.report.procedure.id)), shownList = list.filter(s => allowed[s.needs] !== false), missing = !shownList.some(ready);
  const pick = guard(async s => {
    if (!shell && unsaved() && !confirm("יש בדוח הנוכחי שינויים שלא נשמרו. לפתוח דוגמה?")) return;
    const d = structuredClone(s.report); d.database = database; for (const p of d.combine?.parts || []) p.report.database = database;
    $("dialog").close(); if (shell && !blank()) shell.open({ definition: d }); else load(fromServer(null, d));
  });
  dialog("דוחות לדוגמה", null, [hint("כל דוגמה נפתחת כדוח חדש. אפשר להריץ אותה, לשנות אותה, ולשמור עותק."),
    el("p", { className: "hint" }, "לבדיקה עם יותר נתונים: ", el("a", { href: "api/demo.sql?large=true", download: "demo-large.sql", textContent: "מסד עם 10 טבלאות, ו-1,000 רשומות בכל אחת" })),
    missing ? el("div", { className: "notice" }, el("p", { textContent: "הדוגמאות עובדות על מסד בשם ReportDemo, והוא לא נמצא במסד שנבחר. כדי ליצור אותו מורידים את הקובץ ומריצים אותו ב-SQL Server Management Studio, בשרת בדיקות. אחר כך מוסיפים חיבור למסד החדש ובוחרים בו בראש המסך.", style: "margin:0 0 8px" }), el("a", { className: "button", href: "api/demo.sql", download: "demo.sql", textContent: "הורדת מסד הדוגמה" })) : null,
    ...shownList.map(s => el("div", { className: "item" }, el("span", { className: "grow" }, el("b", { textContent: s.report.name }), el("br"), el("span", { className: "type", textContent: s.about })), button("פתיחה", () => pick(s), { disabled: !ready(s), ariaLabel: `פתיחת הדוגמה ${s.report.name}` })))], null, "סגירה");
}
$("api").onclick = () => {
  if (!report.id) return dialog("הפעלה מבחוץ", null, [hint("קודם שומרים את הדוח. אחרי השמירה תופיע כאן הפקודה שמפעילה אותו מתוכנה אחרת.")], null, "סגירה");
  const list = report.parameters, other = databases.length > 1 ? database : "", one = p => list.length ? valueOf(p) || "ערך" : "", quoted = t => `"${t.replaceAll('"', '\\"')}"`;
  const several = p => { if (!p.multiple) return [one(p)]; try { const v = JSON.parse(valueOf(p)); return Array.isArray(v) && v.length ? v : ["ערך"]; } catch { return [one(p)]; } };
  const command = (...more) => ["ReportGenerator.exe", "--report", quoted(report.name), ...list.flatMap(p => several(p).flatMap(v => ["--param", quoted(`${p.name}=${v}`)])), ...(other ? ["--database", quoted(other)] : []), ...more].join(" ");
  const copy = text => { const b = button("העתקה", async () => { try { await navigator.clipboard.writeText(text); b.textContent = "הועתק"; } catch { getSelection().selectAllChildren(box.firstChild); } }, { className: "small" }), box = el("div", { className: "copy" }, el("pre", { dir: "ltr", textContent: text }), b); return box; };
  const link = `${location.origin}/?${new URLSearchParams([["report", report.id], ...(other ? [["database", other]] : []), ...list.flatMap(p => several(p).map(v => [`p.${p.name}`, v]))])}`;
  const url = `${location.origin}/api/v1/reports/${report.id}/run?format=json${other ? "&database=" + encodeURIComponent(other) : ""}`;
  const section = (heading, ...rest) => el("fieldset", {}, el("legend", { textContent: heading }), ...rest);
  dialog("הפעלה מבחוץ", null, [hint(`${list.length ? "בדוגמאות מופיעים הערכים הנוכחיים של הפרמטרים. " : ""}תמיד רצה הגרסה השמורה של הדוח.`),
    desktop ? section("שמירה לקובץ, בלי לפתוח חלון", copy(command("--output", '"C:\\Reports\\report.xlsx"')), hint("סוג הקובץ נקבע לפי הסיומת: xlsx, csv, xml או json. קוד היציאה הוא 0 כשהצליח. עם --log ושם קובץ, השגיאה נכתבת אליו.")) : null,
    desktop ? section("פתיחה בחלון והרצה", copy(command()), hint("עם --no-run הדוח נפתח בלי לרוץ. עם --last, פרמטר שלא נשלח מקבל את הערך מההרצה האחרונה.")) : null,
    desktop ? null : section("קישור שפותח את הדוח ומריץ אותו", copy(link), hint("&run=0 פותח בלי להריץ. &last=1 משלים ערכים מההרצה האחרונה.")),
    desktop ? null : section("API", copy(`curl -X POST "${url}" \\\n  -H "X-Api-Key: YOUR_KEY" \\\n  -H "Content-Type: application/json" \\\n  -d '${JSON.stringify({ parameters: Object.fromEntries(list.map(p => [p.name, valueOf(p)])) })}'`), hint("format יכול להיות json (עם קבוצות וסיכומים), rows (JSON של השורות בלבד), xml, xlsx או csv. המפתח מוגדר בשרת, תחת Api:Keys."))].filter(Boolean), null, "סגירה");
};

// ---- שינויים שלא נשמרו וקיצורי מקלדת ----
let savedState = "";
const markSaved = () => { savedState = JSON.stringify(toServer()); shell?.changed(); };
const unsaved = () => !!outer || (report.fields.length > 0 || !!report.combine || !!report.procedure || !!report.sql) && JSON.stringify(toServer()) !== savedState;
// תוכנת Windows שואלת את זה לפני שהיא נסגרת
function closingState() { return running ? "running" : unsaved() ? "unsaved" : ""; }
addEventListener("beforeunload", e => { if (!shell && closingState()) e.preventDefault(); });
/** מה שסרגל הלשוניות צריך לדעת על הדוח, ומה שהוא מבקש ממנו */
window.reportTab = {
  info: () => board ? boardInfo() : ({ name: (outer ? outer.report.name : $("name").value.trim()) || (report.combine || outer ? "שילוב חדש" : "דוח חדש"), state: closingState(), login: !me.loggedIn, screen: !!nav.state?.screen, id: outer ? outer.report.id : report.id, database }),
  back: () => { nav.state = null; dispatchEvent(new PopStateEvent("popstate", { state: null })); },
  refresh: () => { if (me.loggedIn && !board) loadSchema(false); }, stop: () => { running?.abort(); board?.control?.abort(); clearInterval(board?.timer); },
};
const blank = () => !board && !outer && !report.id && !report.fields.length && !report.combine && !report.procedure && report.sql === null;
/** פותח דוחות שמורים. דוח שכבר פתוח רק מוצג, ולשונית ריקה משמשת לראשון מהם. */
async function openReports(ids) {
  for (const id of ids) {
    if (shell?.show(id)) continue;
    if (shell && !blank()) { shell.open({ id }); continue; }
    if (!shell && unsaved() && !confirm("יש בדוח הנוכחי שינויים שלא נשמרו. לפתוח דוח אחר?")) return;
    const s = await json(`/api/reports/${id}`); load(fromServer(s.id, s.definition));
  }
}
addEventListener("keydown", e => {
  if ($("dialog").open || $("help").open || e.repeat) return;
  if (e.key === "Escape" && document.body.classList.contains("wide")) return setWide(false);
  const key = e.key === "F5" ? desktop && "run" : (e.ctrlKey || e.metaKey) && (e.altKey ? e.code === "KeyN" && "new" : !e.shiftKey && { KeyS: "save", KeyO: "open", KeyE: "export", KeyP: last && "printReport" }[e.code]);
  if (!key) return;
  e.preventDefault(); document.activeElement?.dispatchEvent(new Event("change")); $(key).click();
});

// ---- הפעלה ----
$("run").onclick = $("rerun").onclick = $("changeValues").onclick = () => startRun();
$("runTo").onclick = () => startRun(true);
$("export").onclick = exportDialog;
$("printReport").onclick = printDialog;
const setWide = on => { document.body.classList.toggle("wide", on); $("wide").textContent = on ? "יציאה ממסך מלא" : "מסך מלא"; $("wide").setAttribute("aria-pressed", String(on)); };
$("wide").onclick = () => setWide(!document.body.classList.contains("wide"));
$("combine").onclick = guard(combineDialog);
$("schedules").onclick = guard(() => schedulesDialog());
$("dashboards").onclick = guard(boardsDialog); $("dashboards").hidden = !shell;
$("partDone").onclick = guard(() => finishPart());
$("partCancel").onclick = () => { if (JSON.stringify(partBody()) === outer.before || confirm("השינויים בשאילתה הזאת יאבדו. לחזור לשילוב?")) leavePart(); };
$("letters").onclick = guard(() => lettersDialog());
$("name").oninput = () => { report.name = $("name").value; shell?.changed(); };
let searchTimer;
$("search").oninput = () => { clearTimeout(searchTimer); searchTimer = setTimeout(drawTree, schema.tables.length > 300 ? 200 : 0); };
$("show").onchange = drawTree;
$("dictionary").onclick = guard(dictionaryDialog);
$("srcTables").onclick = () => { source = "tables"; drawTree(); };
$("files").onclick = guard(() => filesDialog());
$("srcProcs").onclick = () => { source = "procedures"; drawTree(); };
/** ההתקדמות של קריאת המבנה, במקום שבו תופיע רשימת הטבלאות. מחזיר פונקציה שעוצרת את המעקב. */
function schemaProgress(id) {
  const bar = el("progress", { max: 100 }), text = el("p", { className: "hint" }), start = Date.now(); let asking = false, stopped = false;
  bar.setAttribute("aria-label", "התקדמות קריאת המבנה"); $("tree").replaceChildren(el("div", { className: "reading" }, el("b", { textContent: "קורא את מבנה המסד" }), bar, text));
  const draw = s => { const [percent, about] = s && SCHEMA_STAGES[s.stage] ? progressOf(s, 0) : [null, "מחכה לשרת"]; if (percent === null) bar.removeAttribute("value"); else bar.value = percent; text.textContent = [about, `${Math.floor((Date.now() - start) / 1000)} שניות`].join("  |  "); };
  draw(null);
  const timer = setInterval(async () => { if (asking) return; asking = true; try { const r = await fetch(`/api/progress/${id}`); if (!stopped && r.status === 200) draw(await r.json()); } catch { } finally { asking = false; } }, 300);
  return () => { stopped = true; clearInterval(timer); };
}
const loadSchema = guard(async refresh => { const id = newId(), stop = schemaProgress(id), wanted = database; try { setShared(await json("/api/parameters")); const s = await json(`/api/schema?database=${encodeURIComponent(wanted)}&refresh=${!!refresh}`, undefined, { headers: { "X-Progress-Id": id } }); if (wanted !== database) return; schema = s; setWords(await json(`/api/dictionary?database=${encodeURIComponent(wanted)}`)); }
  catch (e) { schema = { ...schema, tables: [], foreignKeys: [], procedures: [] }; throw e; } finally { stop(); if (wanted === database) drawTree(); } changed({ replan: true }); });
// גם רשימת המסדים נקראת מחדש, אחרי שינוי בקובץ ההגדרות
$("refresh").onclick = guard(async () => { const before = databases.join("\n"); await loadDatabases(); if (databases.join("\n") !== before) useDatabase(databases.includes(database) ? database : databases[0] || ""); else await loadSchema(true); });
// החלפת מסד משאירה את הדוח כמו שהוא, כדי שאפשר יהיה להריץ אותו על מסדים שונים
function useDatabase(name) {
  database = report.database = name;
  $("database").replaceChildren(...databases.map(d => el("option", { value: d, textContent: databaseName(d) })), ...(databases.includes(name) || !name ? [] : [el("option", { value: name, textContent: `${name} (לא מוגדר)` })]));
  $("database").value = name; opened.clear(); clearResult(); drawTabs(); drawPanel(); return loadSchema(false);
}
$("database").onchange = () => useDatabase($("database").value);
/** דוח שנפתח מבחוץ, בשם או במזהה, עם הערכים שנשלחו. מה שלא נשלח מקבל את ברירת המחדל. */
async function openExternal(start) {
  shell.started(window); const same = (a, b) => a.toLowerCase() === b.toLowerCase();
  const found = (await json("/api/reports")).filter(r => same(r.id, start.report) || same(r.name, start.report));
  if (found.length !== 1) { await useDatabase(databases[0] || ""); throw new Error(found.length ? `יש ${found.length} דוחות בשם ${start.report}. יש לשלוח את המזהה של הדוח.` : `אין דוח שמור בשם ${start.report}.`); }
  const s = await json(`/api/reports/${found[0].id}`), d = { ...s.definition, database: start.database || s.definition.database };
  await useDatabase(d.database || databases[0] || ""); load(fromServer(s.id, d), start.last); if (recalling) await recalling;
  const names = Object.keys(start.values), unknown = names.find(n => !report.parameters.some(p => same(p.name, n)));
  if (unknown) throw new Error(`לדוח אין פרמטר בשם ${unknown}.`);
  for (const n of names) values[report.parameters.find(p => same(p.name, n)).name] = start.values[n];
  if (!start.run) return;
  // פרוצדורה לא רצה רק מפתיחה של קישור, וערך חובה שחסר מתבקש
  if (procedures().length || askedParameters().some(p => p.required && !valueOf(p))) startRun(true); else await execute();
}
report = empty(); drawTabs(); drawPanel();
async function loadDatabases() {
  const r = await json("/api/databases"); databases = r.names; desktop = r.desktop; 
}
guard(async () => { if (!await loadMe()) return; await loadDatabases(); const start = shell?.start(window);
  if (!start) return useDatabase(databases[0] || "");
  if (start.dashboard) { shell.started(window); return openBoard(start.dashboard); }
  if (start.report) return openExternal(start);
  const s = start.id ? await json(`/api/reports/${start.id}`) : null, d = s?.definition || start.definition;
  // קודם המבנה והמילון, כי הכותרות של הדוח מושוות אליהם
  await useDatabase(d?.database || start.database || databases[0] || ""); if (d) load(fromServer(s?.id || null, d)); shell.started(window); })();
