// Bundles the editor page into Scriblucent/EditorWeb, which the app ships and serves to WebView2,
// with the license texts of exactly the packages that end up in the bundle.
import { build } from 'esbuild';
import { copyFile, mkdir, readdir, readFile, writeFile } from 'node:fs/promises';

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
for (const file of ['index.html', 'editor.css'])
  await copyFile(new URL(`src/${file}`, import.meta.url), new URL(file, out));

const packages = new Set();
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
  `Third-party software bundled in the Scriblucent note editor page (editor.js)\n\n${sections.join('\n\n' + '-'.repeat(72) + '\n\n')}\n`);
