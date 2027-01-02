"use strict";
// נטען לפני שהדף מצויר, כדי שמסך כהה לא יהבהב בלבן.
// הבחירה נשמרת בעוגייה ולא ב-localStorage, כי תוכנת Windows נפתחת בכל פעם בפורט אחר, ועוגייה לא תלויה בפורט.
const systemDark = matchMedia("(prefers-color-scheme: dark)");
/** שם המראה: [כיתוב, כהה, ערכה מוכרת]. הצבעים עצמם ב-app.css. */
const THEMES = { light: ["בהיר", false], sky: ["תכלת", false], forest: ["ירוק", false], sand: ["חול", false], lilac: ["סגול", false], carmine: ["אדום כרמין", false], mist: ["ירוק ערפל", false], win: ["סגנון Windows 11", false], dark: ["כהה", true], night: ["כחול לילה", true], coffee: ["חום כהה", true], moon: ["ירח כהה", true], violet: ["סגול כהה", true], windark: ["סגנון Windows 11 כהה", true], contrast: ["ניגודיות גבוהה", true],
  solarlight: ["Solarized Light", false, true], latte: ["Catppuccin Latte", false, true], dawn: ["Rosé Pine Dawn", false, true], grovelight: ["Gruvbox Light", false, true], dracula: ["Dracula", true, true], nord: ["Nord", true, true], solardark: ["Solarized Dark", true, true], grovedark: ["Gruvbox Dark", true, true], mocha: ["Catppuccin Mocha", true, true], tokyo: ["Tokyo Night", true, true], onedark: ["One Dark", true, true] };
const themeChoice = () => { const c = /(?:^|; )theme=(\w+)/.exec(document.cookie)?.[1]; return Object.hasOwn(THEMES, c || "") ? c : "system"; };
const applyTheme = () => {
  const choice = themeChoice(), root = document.documentElement.dataset; root.theme = (choice === "system" ? systemDark.matches : THEMES[choice][1]) ? "dark" : "light"; root.palette = choice;
  const s = document.getElementById("theme"); if (s) s.value = choice;
  if (window === top) window.chrome?.webview?.postMessage?.("theme"); // תוכנת Windows קוראת את הצבעים של הדף ומחילה אותם על החלון
};
function setTheme(choice) { document.cookie = `theme=${choice}; path=/; max-age=31536000; samesite=lax`; applyTheme(); try { parent.reportTabs?.theme(); } catch { } }
window.applyTheme = applyTheme; // הבחירה חלה על כל הלשוניות
systemDark.addEventListener("change", applyTheme);
applyTheme();
addEventListener("DOMContentLoaded", () => {
  const s = document.getElementById("theme"); if (s) { 
    const part = (label, test) => { const g = document.createElement("optgroup"); g.label = label; g.append(...Object.entries(THEMES).filter(([, t]) => test(t)).map(([k, [t]]) => new Option(`מראה: ${t}`, k))); return g; };
    s.append(new Option("מראה: לפי המערכת", "system"), part("בהירים", t => !t[1] && !t[2]), part("כהים", t => t[1] && !t[2]), part("ערכות מוכרות, בהירות", t => !t[1] && t[2]), part("ערכות מוכרות, כהות", t => t[1] && t[2]));
    s.onchange = e => setTheme(e.target.value); }
  applyTheme();
});
// בתוכנת Windows הפקודות והמראה נמצאים בתפריט של החלון
try { if (window.windowsMenu || parent.windowsMenu) document.documentElement.classList.add("windowsMenu"); } catch { }
