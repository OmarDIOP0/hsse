// Copie les librairies front de node_modules vers wwwroot (aucun CDN : la PWA doit fonctionner hors ligne).
// Usage : npm install puis npm run vendor. Le résultat (wwwroot/lib, wwwroot/fonts, wwwroot/icons) est versionné.
import { cpSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { build } from "esbuild";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const nm = (p) => join(root, "node_modules", p);
const www = (p) => join(root, "wwwroot", p);

function copy(from, to) {
  mkdirSync(dirname(www(to)), { recursive: true });
  cpSync(nm(from), www(to));
  console.log(`  ${from} -> wwwroot/${to}`);
}

copy("htmx.org/dist/htmx.min.js", "lib/htmx/htmx.min.js");
copy("@alpinejs/csp/dist/cdn.min.js", "lib/alpine/alpine-csp.min.js");
copy("chart.js/dist/chart.umd.min.js", "lib/chartjs/chart.umd.min.js");

for (const w of [400, 500, 600, 700, 800]) {
  copy(`@fontsource/plus-jakarta-sans/files/plus-jakarta-sans-latin-${w}-normal.woff2`,
       `fonts/plus-jakarta-sans-${w}.woff2`);
}

// Sprite Lucide réduit aux icônes utilisées (liste dans wwwroot/icons/icons.json) : quelques Ko au lieu de ~1 Mo.
const wanted = JSON.parse(readFileSync(www("icons/icons.json"), "utf8"));
const symbols = wanted.map((name) => {
  const svg = readFileSync(nm(`lucide-static/icons/${name}.svg`), "utf8");
  const body = svg.replace(/^[\s\S]*?<svg[^>]*>/, "").replace(/<\/svg>\s*$/, "").trim();
  return `<symbol id="${name}" viewBox="0 0 24 24">${body}</symbol>`;
});
writeFileSync(www("icons/sprite.svg"),
  `<svg xmlns="http://www.w3.org/2000/svg" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${symbols.join("")}</svg>\n`);
console.log(`  sprite Lucide : ${wanted.length} icônes -> wwwroot/icons/sprite.svg`);

// Éditeur riche TipTap (chargé uniquement sur l'écran d'édition).
await build({
  entryPoints: [join(root, "scripts", "editor.entry.mjs")],
  outfile: www("lib/tiptap/editor.bundle.js"),
  bundle: true,
  minify: true,
  format: "iife",
  target: ["es2020"],
  legalComments: "none",
});
console.log("  TipTap -> wwwroot/lib/tiptap/editor.bundle.js");
