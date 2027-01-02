"use strict";
// לוחות: מסך אחד עם אריחים מכמה דוחות שמורים. הלוח נפתח בלשונית משלו, ובה העורך של הדוח מוסתר.
/** d: הלוח עצמו. canEdit: מותר לשמור אותו. edit: מצב עריכה. reports: ההגדרות של הדוחות שבו. results: תוצאה לכל אריח. */
let board = null;
const MAX_TILES = 24, WIDTHS = [[1, "רבע"], [2, "חצי"], [3, "שלושה רבעים"], [4, "כל הרוחב"]], REFRESH = [[0, "בלי רענון אוטומטי"], [1, "רענון כל דקה"], [5, "רענון כל 5 דקות"], [15, "רענון כל 15 דקות"], [60, "רענון כל שעה"]];
const boardBody = () => JSON.stringify({ name: board.d.name, tiles: board.d.tiles, database: board.d.database, refresh: board.d.refresh });
const boardInfo = () => ({ name: board.d.name || "לוח חדש", state: board.canEdit && board.d.tiles.length && boardBody() !== board.saved ? "unsaved" : "", login: !me.loggedIn, screen: false, id: board.d.id || null, database });

/** רשימת הלוחות */
async function boardsDialog() {
  let list = await json("/api/dashboards"); const body = el("div");
  const open = d => { $("dialog").close(); if (!shell.show(d.id)) shell.open({ dashboard: { id: d.id } }); };
  const draw = () => body.replaceChildren(...(list.length ? list.map(d => el("div", { className: "item" }, el("span", { className: "grow" }, d.name, " ", el("span", { className: "type", textContent: [`${d.tiles} אריחים`, d.owner].filter(Boolean).join("  |  ") })), button("פתיחה", () => open(d), { ariaLabel: `פתיחת הלוח ${d.name}` }),
    d.canEdit ? button("מחיקה", guard(async () => { if (!confirm(`למחוק את הלוח ${d.name}? הדוחות שמופיעים בו לא יימחקו.`)) return; await call(`/api/dashboards/${d.id}`, undefined, { method: "DELETE" }); list = list.filter(x => x !== d); draw(); })) : "")) : [hint("עדיין אין לוחות.")]));
  draw(); dialog("לוחות", null, [hint("לוח מציג במסך אחד גרפים, מספרים וטבלאות מכמה דוחות שמורים."), button("לוח חדש", guard(() => { $("dialog").close(); shell.open({ dashboard: { id: "" } }); }), { className: "main" }), body], null, "סגירה");
}

async function openBoard({ id }) {
  // בקישור אפשר לכתוב גם את השם של הלוח
  const fresh = { id: null, name: "", tiles: [], database: null, values: {}, refresh: 0 }; board = { d: fresh, canEdit: true, edit: !id, saved: "", reports: new Map(), results: [], control: null, timer: 0, at: "" };
  database = report.database = databases[0] || ""; document.body.classList.add("boardMode"); $("board").hidden = false; for (const b of ["combine", "api", "export", "runTo", "letters", "refresh"]) $(b).disabled = true; $("run").disabled = $("printReport").disabled = false;
  if (id) { const found = (await json("/api/dashboards")).find(d => [d.id, d.name].some(x => x.toLowerCase() === id.toLowerCase())); if (!found) { drawBoard(); throw new Error(`אין לוח בשם ${id}.`); } const r = await json(`/api/dashboards/${found.id}`); board.d = r.dashboard; board.canEdit = r.canEdit; values = { ...r.dashboard.values }; }
  board.saved = boardBody(); shell?.changed(); await loadBoardReports(); drawBoard(); setBoardTimer();
  if (board.d.tiles.length) await runBoard(); else if (board.edit) await tilesDialog();
}
/** דוח שנמחק לא עוצר את שאר הלוח */
async function loadBoardReports() {
  for (const id of new Set(board.d.tiles.map(t => t.report))) if (!board.reports.has(id)) try { board.reports.set(id, (await json(`/api/reports/${id}`)).definition); } catch (e) { board.reports.set(id, { name: "", missing: e.status === 404 ? "הדוח נמחק." : e.message, fields: [], parameters: [] }); }
}
const boardReport = t => board.reports.get(t.report), databaseOf = d => board.d.database || d?.database || databases[0];
/** הפרמטרים של כל הדוחות. פרמטר שמופיע בכמה דוחות באותו שם מתבקש פעם אחת וחל על כולם. */
function boardParameters() {
  const all = new Map();
  for (const t of board.d.tiles) { const d = boardReport(t); for (const q of d?.combine ? [d, ...d.combine.parts.map(x => x.report)] : [d || {}]) for (const p of q.parameters || []) { const k = p.name.toLowerCase(), old = all.get(k); if (idleParameter(p, d)) continue; if (!old) all.set(k, { ...p, from: d }); else if (p.required) old.required = true; } }
  return [...all.values()];
}

// ---- המסך ----
function drawBoard() {
  const { d, edit, canEdit } = board, tools = [], text = el("input", { value: d.name, maxLength: 100, placeholder: "שם הלוח", ariaLabel: "שם הלוח", className: "name" }); text.oninput = () => { d.name = text.value; shell?.changed(); };
  const act = (t, f, props) => button(t, guard(f), props);
  if (edit) {
    tools.push(act("הוספת אריח", tilesDialog, { disabled: d.tiles.length >= MAX_TILES }), select(REFRESH, d.refresh, v => { d.refresh = Number(v); setBoardTimer(); shell?.changed(); }, "רענון אוטומטי"));
    if (databases.length > 1) tools.push(labeled("מסד", select([["", "לפי כל דוח"], ...databases.map(x => [x, databaseName(x)])], d.database || "", v => { d.database = v || null; shell?.changed(); guard(runBoard)(); })));
    tools.push(act("שמירה", saveBoard, { className: "main" })); if (d.id) tools.push(act("סיום עריכה", () => { board.edit = false; drawBoard(); }));
  } else tools.push(el("span", { id: "boardAt", className: "type", role: "status" }), act("רענון", runBoard, { className: "main" }), act("הדפסה…", printBoard, { className: "inMenu" }), $("board").requestFullscreen ? act("מסך מלא", () => document.fullscreenElement ? document.exitFullscreen() : $("board").requestFullscreen()) : "",
    act(canEdit ? "עריכה" : "עריכת עותק", () => { if (!canEdit) { board.canEdit = true; d.id = null; d.name = `${d.name} (עותק)`; } board.edit = true; drawBoard(); }));
  const params = boardParameters(), form = el("form", { className: "row boardParams" }); form.onsubmit = e => { e.preventDefault(); document.activeElement?.dispatchEvent(new Event("change")); guard(runBoard)(); };
  const input = p => parameterInput(p, valueOf(p), v => values[p.name] = v, { ...p.from, database: databaseOf(p.from) }), star = p => `${p.label || p.name}${p.required ? " *" : ""}`;
  for (const p of params) { const end = params.find(q => q.rangeStart === p.name); if (p.rangeStart && params.some(q => q.name === p.rangeStart)) continue; form.append(end ? el("div", { className: "f" }, el("span", { textContent: star(p) }), el("div", { className: "row range" }, "מ", input(p), "עד", input(end))) : el("div", { className: "f" }, el("span", { textContent: star(p) }), input(p))); }
  if (params.length) form.append(el("button", { type: "submit", textContent: "הצגה" }), edit ? el("span", { className: "type", textContent: "הערכים נשמרים יחד עם הלוח." }) : "");
  const grid = el("div", { id: "tiles", className: "tiles" });
  $("board").replaceChildren(el("div", { className: "row boardTools" }, edit ? text : el("h1", { textContent: d.name || "לוח חדש" }), el("span", { className: "row end" }, ...tools)), params.length ? form : "", grid);
  document.title = `${d.name || "לוח חדש"} - מחולל דוחות`; drawTiles(); drawBoardTime(); shell?.changed();
}
const drawBoardTime = () => { if ($("boardAt")) $("boardAt").textContent = board.at ? `עודכן ב-${board.at}` : ""; };
function setBoardTimer() { clearInterval(board.timer); if (board.d.refresh) board.timer = setInterval(() => { if (!board.edit && !$("dialog").open && !board.control) guard(runBoard)(); }, board.d.refresh * 60000); }

let draggedTile = null;
function drawTiles() {
  const { d, edit, results } = board;
  if (!d.tiles.length) return $("tiles").replaceChildren(el("div", { className: "empty" }, hint("הלוח ריק."), board.canEdit ? button("הוספת אריח", guard(() => { board.edit = true; drawBoard(); return tilesDialog(); }), { className: "main" }) : ""));
  const moveTo = (t, to) => { const from = d.tiles.indexOf(t); if (from < 0 || to < 0 || to >= d.tiles.length || from === to) return; d.tiles.splice(to, 0, d.tiles.splice(from, 1)[0]); results.splice(to, 0, results.splice(from, 1)[0]); drawTiles(); shell?.changed(); };
  $("tiles").replaceChildren(...d.tiles.map((t, i) => {
    const r = results[i], report_ = boardReport(t), named = t.title || r?.title || tileName(t, report_), box = el("article", { className: `tile tile-${t.show}${r?.busy ? " busy" : ""}` }, el("header", {}, el("h2", { textContent: named, title: report_?.name ? `מתוך הדוח ${report_.name}` : "" }),
      edit ? el("span", { className: "icons" }, button("→", () => moveTo(t, i - 1), { disabled: !i, ariaLabel: `הזזת ${named} אחורה` }), button("←", () => moveTo(t, i + 1), { disabled: i === d.tiles.length - 1, ariaLabel: `הזזת ${named} קדימה` }), select(WIDTHS, t.width, v => { t.width = Number(v); drawTiles(); shell?.changed(); }, `הרוחב של ${named}`), button("מאפיינים", () => tileDialog(t)), button("✕", () => { d.tiles.splice(i, 1); results.splice(i, 1); drawBoard(); }, { ariaLabel: `הסרת ${named}` }))
        : report_?.missing ? "" : button("לדוח", guard(() => openTileReport(t)), { className: "small quiet", ariaLabel: `פתיחת הדוח של ${named}`, title: `פתיחת הדוח ${report_?.name || ""}` })), tileBody(t, r, report_));
    box.style.setProperty("--wide", t.width);
    if (edit) { box.draggable = true; box.ondragstart = e => { draggedTile = t; e.dataTransfer.effectAllowed = "move"; e.dataTransfer.setData("text/plain", named); }; box.ondragend = () => draggedTile = null; box.ondragover = e => { if (draggedTile && draggedTile !== t) { e.preventDefault(); box.classList.add("over"); } }; box.ondragleave = () => box.classList.remove("over"); box.ondrop = e => { e.preventDefault(); if (draggedTile) moveTo(draggedTile, d.tiles.indexOf(t)); }; }
    return box;
  }));
}
function tileBody(t, r, d) {
  if (d?.missing) return el("p", { className: "notice error", textContent: d.missing });
  if (!r) return hint(""); if (r.error) return el("p", { className: "notice error", textContent: r.error }); if (!r.run) return hint("טוען…");
  const partial = r.run.truncated && t.show !== "table" ? hint("הנתונים חלקיים: הדוח ארוך מהמותר על המסך.") : null, all = (...x) => el("div", { className: "tileBody" }, ...x, partial);
  if (t.show === "chart") return all(...gaugesBlock({ gauges: [r.tile.chart] }));
  if (t.show === "number") return all(el("div", { className: "bigNumber" }, el("bdi", { dir: "ltr", textContent: r.tile.text || "—" })));
  const rows = r.run.rows.filter(x => x.kind === "detail").length, more = r.run.shortened || r.run.truncated;
  const active = (d.fields || []).map((f, i) => f.disabled ? -1 : i).filter(i => i >= 0), v = d.view || {}, view = t.show === "view" ? { kind: v.kind, heat: v.heat !== false, bars: v.bars ? v.bars.map(i => active.indexOf(i)).filter(i => i >= 0) : null } : { kind: "table" };
  return all(el("div", { className: "scroll" }, lookBody(r.run, view)), more && !["pivot", "fields"].includes(view.kind) ? hint(`מוצגות ${rows.toLocaleString("en")} השורות הראשונות. הדוח המלא נפתח בלחיצה על "לדוח".`) : "");
}
const fieldTitle = f => f ? f.header || f.column : "";
function gaugeName(g, d) { const at = i => fieldTitle(d.fields[i]); return g.title || `${name(SUMMARIES, g.function || "sum")} ${at(g.field)}${g.by != null ? ` לפי ${at(g.by)}` : ""}`; }
function tileName(t, d) {
  if (!d || d.missing) return "אריח";
  if (t.show === "chart") return d.gauges?.[t.chart] ? gaugeName(d.gauges[t.chart], d) : d.name;
  if (t.show === "number") return `${name(SUMMARIES, t.function)} ${fieldTitle(d.fields.find(f => f.column === t.column) || d.fields[t.field])}`;
  return d.name;
}

// ---- הרצה ----
async function runBoard() {
  const b = board, { d } = b; await loadBoardReports(); if (!d.tiles.length) return;
  const params = boardParameters(), missing = params.find(p => p.required && !valueOf(p));
  if (missing) { b.results = d.tiles.map(() => null); drawTiles(); throw new Error(`יש להזין ערך עבור ${missing.label || missing.name}.`); }
  b.control?.abort(); const control = b.control = new AbortController(), used = Object.fromEntries(params.map(p => [p.name, valueOf(p)]));
  b.results = d.tiles.map((t, i) => ({ ...b.results[i], busy: true })); drawTiles();
  const groups = new Map(); for (const t of d.tiles) if (!boardReport(t)?.missing) groups.set(t.report, [...(groups.get(t.report) || []), t]);
  const put = (t, r) => { const i = d.tiles.indexOf(t); if (i >= 0 && b.control === control) b.results[i] = r; };
  await Promise.all([...groups].map(async ([id, tiles]) => {
    try {
      const r = await json("/api/dashboards/run", { report: id, database: d.database, values: used, tiles }, { signal: control.signal });
      tiles.forEach((t, i) => put(t, { run: r.run, tile: r.tiles[i], error: r.tiles[i].error, title: t.show === "chart" ? r.tiles[i].chart?.chart?.title : r.tiles[i].label }));
    } catch (e) { if (e.name !== "AbortError") for (const t of tiles) put(t, { error: e.message }); }
    if (b.control === control) drawTiles();
  }));
  if (b.control !== control) return;
  b.control = null; b.at = new Date().toLocaleTimeString("he", { hour: "2-digit", minute: "2-digit" }); drawBoardTime();
}
async function saveBoard() {
  const { d } = board; if (!d.name.trim()) { $("board").querySelector("input.name")?.focus(); throw new Error("יש לתת שם ללוח לפני השמירה."); }
  const params = boardParameters(), kept = Object.fromEntries(params.filter(p => p.name in values && values[p.name] !== defaultValue(p)).map(p => [p.name, values[p.name]]));
  board.d = await json("/api/dashboards", { ...d, id: d.id || "00000000-0000-0000-0000-000000000000", values: kept }); board.saved = boardBody(); board.edit = false; drawBoard();
}
function openTileReport(t) {
  if (shell.show(t.report)) return;
  const d = boardReport(t), known = (d.combine ? [d, ...d.combine.parts.map(p => p.report)] : [d]).flatMap(q => q.parameters || []);
  shell.open({ report: t.report, database: board.d.database, run: true, last: false, values: Object.fromEntries(boardParameters().filter(p => known.some(k => k.name.toLowerCase() === p.name.toLowerCase())).map(p => [p.name, valueOf(p)])) });
}
function printBoard() { const old = document.title; document.title = board.d.name; shell?.changed(true); addEventListener("afterprint", () => { document.title = old; shell?.changed(); }, { once: true }); window.print(); }

// ---- הוספה ועריכה של אריחים ----
const numberFields = d => (d.fields || []).map((f, i) => [f, i]).filter(([f]) => !f.disabled);
const columnKind = (d, f) => f.aggregate === "count" ? "integer" : f.table ? table(f.table)?.columns.find(c => c.name === f.column)?.kind || "other" : f.kind || "decimal";
/** בחירת שדה וחישוב לאריח מספר */
function numberPicker(d, x) {
  const list = numberFields(d); return el("div", { className: "row" }, select(SUMMARIES.filter(([k]) => k !== "value"), x.function, v => x.function = v, "איך לחשב"), "של", select(list.map(([f, i]) => [i, fieldTitle(f)]), x.field, v => { x.field = Number(v); x.column = d.fields[x.field].column; }, "שדה"));
}
async function tilesDialog() {
  const list = await json("/api/reports"); if (!list.length) return dialog("הוספת אריח", null, [hint("אריח מציג חלק מדוח שמור, ועדיין אין דוחות שמורים. קודם שומרים דוח, ואחר כך חוזרים ללוח.")], null, "סגירה");
  const body = el("div", { className: "form" }); let d = null, picks = [], id = "", number = null;
  const draw = () => {
    if (!d) return body.replaceChildren();
    if (d.combine?.mode === "separate") { picks = []; return body.replaceChildren(hint("בדוח הזה כל שאילתה מוצגת לחוד, ולכן מוסיפים ללוח כל אחד מהדוחות שלו בנפרד.")); }
    const box = (x, text) => { const b = el("input", { type: "checkbox", checked: picks.includes(x) }); b.onchange = () => { picks = b.checked ? [...picks, x] : picks.filter(y => y !== x); }; return check(text, b); }, options = [];
    (d.gauges || []).forEach((g, i) => options.push([{ show: "chart", chart: i, width: g.kind && g.kind !== "gauge" || g.by != null ? 2 : 1 }, `${name(CHARTS, g.kind || "gauge")}: ${gaugeName(g, d)}`]));
    if (d.view && d.view.kind !== "table") options.push([{ show: "view", width: 4 }, `${name(LOOKS, d.view.kind)}, כמו שנשמר בדוח`]); options.push([{ show: "table", width: 2 }, "טבלה"]);
    const fields = numberFields(d), sum = fields.find(([f]) => numeric(columnKind(d, f)) && !/^(year|month)\d*$/i.test(f.column) && !(f.table && table(f.table)?.columns.find(c => c.name === f.column)?.isKey)) || fields[0];
    number = sum ? { show: "number", field: sum[1], column: sum[0].column, function: numeric(columnKind(d, sum[0])) ? "sum" : "count", width: 1 } : null;
    if (options[0][0].show !== "table") picks = [options[0][0]]; else picks = [options[0][0]];
    body.replaceChildren(el("fieldset", {}, el("legend", { textContent: "מה להציג" }), ...options.map(([x, t]) => box(x, t)), ...(number ? [box(number, "מספר אחד גדול:"), numberPicker(d, number)] : [])), d.gauges?.length ? "" : hint("בדוח הזה אין גרפים. כדי להציג גרף, מוסיפים אותו בדוח ושומרים."));
  };
  const choose = guard(async v => { id = v; d = null; draw(); if (!v) return; const s = await json(`/api/reports/${v}`); if (id !== v) return; d = s.definition; board.reports.set(v, d); if (databaseOf(d) === database && !schema.tables.length) await loadSchema(false); draw(); });
  dialog("הוספת אריח", "הוספה", [hint("אפשר לסמן כמה דברים מאותו דוח. כולם מחושבים בהרצה אחת."), labeled("דוח", select([["", "בחירה"], ...list.map(r => [r.id, r.name])], "", choose)), body], () => {
    if (!picks.length) throw new Error(d ? "יש לסמן לפחות דבר אחד להצגה." : "יש לבחור דוח."); if (board.d.tiles.length + picks.length > MAX_TILES) throw new Error(`אפשר להציג עד ${MAX_TILES} אריחים בלוח.`);
    for (const x of picks) { board.d.tiles.push({ report: id, title: null, ...x }); board.results.push(null); } setTimeout(guard(async () => { drawBoard(); await runBoard(); }));
  });
}
function tileDialog(t) {
  const d = boardReport(t), x = { ...t }, text = el("input", { value: t.title || "", maxLength: 100, placeholder: tileName(t, d) });
  dialog("מאפייני האריח", "אישור", [el("p", { className: "hint", textContent: d?.missing ? d.missing : `מתוך הדוח ${d?.name}` }), labeled("כותרת", text), labeled("רוחב", select(WIDTHS, x.width, v => x.width = Number(v))), t.show === "number" && !d?.missing ? numberPicker(d, x) : null], () => {
    x.title = text.value.trim() || null; const rerun = x.field !== t.field || x.function !== t.function; Object.assign(t, x); setTimeout(guard(async () => { drawBoard(); if (rerun) await runBoard(); }));
  });
}

// הכפתורים של הדוח, והתפריט של תוכנת Windows, פועלים על הלוח כשהוא הלשונית הפתוחה
document.addEventListener("click", e => {
  const run = board && { save: () => { if (board.edit) return saveBoard(); }, run: runBoard, printReport: printBoard }[e.target.id]; if (!run) return;
  e.stopImmediatePropagation(); e.preventDefault(); guard(run)();
}, true);
