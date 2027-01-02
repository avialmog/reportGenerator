"use strict";
// נטען לפני שהדף מצויר, כדי שמסך כהה לא יהבהב בלבן.
// הבחירה נשמרת בעוגייה ולא ב-localStorage, כי תוכנת Windows נפתחת בכל פעם בפורט אחר, ועוגייה לא תלויה בפורט.
const systemDark = matchMedia("(prefers-color-scheme: dark)");
const themeChoice = () => /(?:^|; )theme=(light|dark)(?:;|$)/.exec(document.cookie)?.[1] || "system";
const applyTheme = () => { const choice = themeChoice(); document.documentElement.dataset.theme = choice === "system" ? systemDark.matches ? "dark" : "light" : choice; const s = document.getElementById("theme"); if (s) s.value = choice; if (window === top) window.chrome?.webview?.postMessage?.(`theme:${document.documentElement.dataset.theme}`); };
function setTheme(choice) { document.cookie = `theme=${choice}; path=/; max-age=31536000; samesite=lax`; applyTheme(); try { parent.reportTabs?.theme(); } catch { } }
window.applyTheme = applyTheme; // הבחירה חלה על כל הלשוניות
systemDark.addEventListener("change", applyTheme);
applyTheme();
addEventListener("DOMContentLoaded", () => { applyTheme(); const s = document.getElementById("theme"); if (s) s.onchange = e => setTheme(e.target.value); });
// בתוכנת Windows הפקודות והמראה נמצאים בתפריט של החלון
try { if (window.windowsMenu || parent.windowsMenu) document.documentElement.classList.add("windowsMenu"); } catch { }
