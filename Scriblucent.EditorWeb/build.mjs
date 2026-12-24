// Bundles the editor page into Scriblucent/EditorWeb, which the app ships and serves to WebView2,
// with the license texts of exactly the packages that end up in the bundle.
import { build } from 'esbuild';
import { createHash } from 'node:crypto';
import { copyFile, cp, mkdir, readdir, readFile, writeFile } from 'node:fs/promises';

const out = new URL('../Scriblucent/EditorWeb/', import.meta.url);
const path = url => decodeURIComponent(url.pathname).replace(/^\/([A-Za-z]:)/, '$1');
await mkdir(out, { recursive: true });
const result = await build({
  entryPoints: ['src/editor.ts'],
  bundle: true,
  // SCRIBLUCENT_DEV_BUILD=1 keeps names readable for CPU profiles; never ship it.
  minify: process.env.SCRIBLUCENT_DEV_BUILD !== '1',
  format: 'iife',
  target: 'chrome120',
  legalComments: 'none',
  metafile: true,
  outfile: path(new URL('editor.js', out)),
});
for (const file of ['editor.css', 'preview.html', 'preview.css'])
  await copyFile(new URL(`src/${file}`, import.meta.url), new URL(file, out));
// The browser keeps files between runs: a changed file has another address, so an updated app
// never shows the old page's looks with the new page's script.
const stamp = async file => createHash('sha256').update(await readFile(new URL(file, out))).digest('hex').slice(0, 10);
const page = await readFile(new URL('src/index.html', import.meta.url), 'utf8');
await writeFile(new URL('index.html', out), page
  .replace('"editor.css"', `"editor.css?${await stamp('editor.css')}"`)
  .replace('"editor.js"', `"editor.js?${await stamp('editor.js')}"`));
// The PDF engine is a separate entry point. Ordinary note views never parse or load it.
await build({ entryPoints: ['src/preview.ts'], bundle: true, minify: true, format: 'esm', target: 'chrome120', legalComments: 'none', outfile: path(new URL('preview.js', out)) });
const pdf = new URL('node_modules/pdfjs-dist/', import.meta.url);
await mkdir(new URL('pdfjs/', out), { recursive: true });
await copyFile(new URL('build/pdf.worker.min.mjs', pdf), new URL('pdfjs/pdf.worker.min.mjs', out));
for (const folder of ['cmaps', 'standard_fonts', 'wasm']) await cp(new URL(folder, pdf), new URL(`pdfjs/${folder}`, out), { recursive: true });

// KaTeX loads beside the page the first time a note shows a formula (math.ts): its script, its
// stylesheet and the woff2 fonts the stylesheet names first (Chromium never asks for the others).
const katex = new URL('node_modules/katex/dist/', import.meta.url);
await mkdir(new URL('katex/fonts/', out), { recursive: true });
for (const file of ['katex.min.js', 'katex.min.css'])
  await copyFile(new URL(file, katex), new URL(`katex/${file}`, out));
for (const font of (await readdir(new URL('fonts/', katex))).filter(name => name.endsWith('.woff2')))
  await copyFile(new URL(`fonts/${font}`, katex), new URL(`katex/fonts/${font}`, out));

const packages = new Set(['katex', 'pdfjs-dist']);
for (const input of Object.keys(result.metafile.inputs)) {
  const match = input.match(/node_modules\/((?:@[^/]+\/)?[^/]+)/);
  if (match) packages.add(match[1]);
}
const sections = [];
for (const name of [...packages].sort()) {
  const folder = new URL(`node_modules/${name}/`, import.meta.url);
  const manifest = JSON.parse(await readFile(new URL('package.json', folder), 'utf8'));
  const licenseFile = (await readdir(folder)).find(file => /^licen[cs]e/i.test(file));
  const text = licenseFile ? (await readFile(new URL(licenseFile, folder), 'utf8')).trim() : `License: ${manifest.license}`;
  sections.push(`${name} ${manifest.version} (${manifest.license})\n\n${text}`);
}
await writeFile(new URL('THIRD-PARTY-LICENSES.txt', out),
  `Third-party software bundled in the Scriblucent note editor and attachment previews\n\n${sections.join('\n\n' + '-'.repeat(72) + '\n\n')}\n`);
