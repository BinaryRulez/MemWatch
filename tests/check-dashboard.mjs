// Checks that the embedded dashboard script parses and that both languages define every UI string.
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const html = readFileSync(new URL('../src/MemWatch/Resources/dashboard.html', import.meta.url), 'utf8');
const scripts = [...html.matchAll(/<script>([\s\S]*?)<\/script>/g)].map(m => m[1]).sort((a, b) => b.length - a.length);
if (scripts.length < 1) throw new Error('no inline script found');
scripts.forEach((s, i) => new vm.Script(s, { filename: `dashboard-${i}.js` })); // throws on syntax errors

const keys = [...html.matchAll(/data-i18n(?:-html|-title)?="([^"]+)"/g)].map(m => m[1]);
const ui = scripts[0].slice(scripts[0].indexOf('const UI = {'), scripts[0].indexOf('};', scripts[0].indexOf('const UI = {')) + 2);
const UI = vm.runInNewContext(ui.replace('const UI =', '(') .replace(/};$/, '})'));
for (const k of keys) {
  if (!UI[k] || UI[k].length !== 2 || !UI[k][0] || !UI[k][1]) throw new Error(`missing EN/FR text for "${k}"`);
}
console.log(`dashboard OK: script parses, ${new Set(keys).size} static texts translated in EN and FR`);
