// Renders the dashboard on a synthetic leak scenario in headless Chrome / Edge and checks the analyses.
// Usage: node tests/dashboard-scenario.mjs [path-to-chrome-or-edge]
import { readFileSync, writeFileSync, mkdtempSync, existsSync } from 'node:fs';
import { execFileSync } from 'node:child_process';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';

const browsers = [process.argv[2], process.env.CHROME,
  'C:/Program Files/Google/Chrome/Application/chrome.exe', 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
  '/usr/bin/google-chrome', '/usr/bin/chromium', '/usr/bin/chromium-browser'].filter(Boolean);
const browser = browsers.find(b => existsSync(b));
if (!browser) { console.log('dashboard scenario SKIPPED: no Chrome or Edge found'); process.exit(0); }

function run(opts) {
  // ---------------------------------------------------------------- synthetic data (local time strings)
  const pad = n => String(n).padStart(2, '0');
  const ts = d => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}:00`;
  const boot = new Date(2026, 11, 6, 20, 28, 0);
  const bt = ts(boot);
  // opts.fixedAt: a restart at that hour after which the leak is gone (before / after test).
  const fixAt = opts.fixedAt, bt2 = fixAt ? ts(new Date(boot.getTime() + 20 * 60e3 + fixAt * 3600e3 - 5 * 60e3)) : null;
  const btOf = h => (fixAt && h >= fixAt ? bt2 : bt), fixed = h => fixAt && h >= fixAt;
  const start = new Date(boot.getTime() + 20 * 60e3);
  const minutes = opts.hours * 60;
  let seed = 7; const rnd = () => (seed = (seed * 16807) % 2147483647) / 2147483647;
  const wakes = [8, 15, 22, 30, 36].map(h => new Date(start.getTime() + h * 3600e3));
  const stepAt = t => wakes.filter(w => w <= t).length * 350; // +350 MB per wake: graphics driver
  const min = [], ev = [];
  ev.push({ t: bt, k: 'boot_cold', d: '', src: 'os', rid: 1 });
  wakes.forEach((w, i) => ev.push({ t: ts(w), k: 'standby_out', d: '', src: 'os', rid: 10 + i }));
  let acc = 0, naFix = 0;
  for (let i = 0; i < minutes; i++) {
    const t = new Date(start.getTime() + i * 60e3);
    const steam = opts.procLeak && (Math.floor(i / 60) % 5) < 2;           // a game launcher open 2 hours out of 5
    if (steam) acc += 6000 / 24 / 60 * 2.5;
    const h = i / 60;
    const appsOpen = (h % 24) > 2 && (h % 24) < 14;               // programs opened during the day
    const leak = opts.procLeak ? acc : opts.ben ? 2700 * h / 24 : 1500 * h / 24 + stepAt(t); // continuous leak (+ steps at wake-ups)
    const na = fixed(i / 60) ? naFix : 3800 + leak + (appsOpen ? 900 : 0) + rnd() * 120;
    const priv = (appsOpen ? 9000 : 2500) + rnd() * 300;
    const np = fixed(h) ? 640 + rnd() * 5 : 650 + 130 * h / 24 + rnd() * 5, pp = fixed(h) ? 880 + rnd() * 10 : 900 + 300 * h / 24 + rnd() * 10;
    const used = priv + na + np + pp + 400 + 300 + 200 + 700 + 100;
    if (fixed(h)) { naFix = 2900 + ((h % 6) < 3 ? 700 : 0) + rnd() * 120; }
    min.push({ t: ts(t), bt: btOf(h), tot: 31948, used, avail: 31948 - used, com: used * 1.4, lim: 72900, pp, ppv: pp + 50, np, drv: 80, code: 20,
      fc: 400, mod: 200, sb: 9000, free: 31948 - used - 9000, priv, pcom: priv * 1.3, na, h: 150000 + i * 30, n: 280, mc: 700, vbs: 110, hv: 900 + h * 2,
      p: [['svchost', 240, 450, 81, 27000], ['Memory Compression', 700, 5, 1, 0], ['explorer', 160, 500, 1, 11000 + i]].concat(opts.ben ? [['dwm', 999, 2400, 1, 3172], ['vivaldi', 500 + 140 * h, 900 + 200 * h, 50, 20000]] : []).concat(steam ? [['steam', 450, 600, 3, 2000]] : []), tp: [], ac: 1,
      gpu: (fixed(h) ? [] : [['AMD Radeon(TM) Graphics', 600 + (opts.gpuLeak ? 2500 * h / 24 : 0) + rnd() * 30, 0]]).concat([['NVIDIA GeForce RTX 4060 Laptop GPU', 150, 1200]]),
      gp: [['dwm', 400 + (opts.gpuLeak ? 2500 * h / 24 : 0), 300], ['vivaldi', 250, 100]],
      gsh: 750 + (opts.gpuLeak ? 2500 * h / 24 : 0) + rnd() * 30, gde: 1200 });
  }
  // pool tags every 15 minutes: "NvXx" grows (graphics), "Ntff" stays flat
  const ptl = [];
  for (let i = 0; i < minutes; i += 15) {
    const t = new Date(start.getTime() + i * 60e3); const h = i / 60;
    const grow = opts.ben ? ['Proc', 30000 + 15 * 1024 * h / 24, 0, 1000 + i, 0] : opts.fm ? ['FMfn', 0, 100000 + 1400 * 1024 * h / 24, 0, 1000 + i] : ['NvXx', 80000 + 120 * 1024 * h / 24, 0, 1000 + i, 0];
    ptl.push({ t: ts(t), bt: btOf(h), np: 700, pp: 900, tags: [grow, ['Ntff', 0, 150000, 0, 3000], ['File', 20000, 0, 500, 0], ['smNp', 0, 50000 + (i % 120) * 900, 0, 10]] });
  }
  // advanced measurements every 15 minutes from hour 2: page tables grow
  const pg = [];
  for (let i = 120; i < minutes; i += 15) {
    const t = new Date(start.getTime() + i * 60e3); const h = i / 60;
    if (opts.ben) { pg.push({ t: ts(t), bt: btOf(h), priv: 9000 + 2000 * h / 24, file: 2000, pfm: 300, pt: fixed(h) ? 300 : 350 + 200 * h / 24, pp: 700, np: 900, pte: 540, sess: 0, meta: 300, awe: 0, lock: 400, kstk: 100, other: fixed(h) ? 20 + h / 10 : 300 + 2200 * h / 24, zero: 100, free: 2000, sb: 5000, mod: 90, bad: 0, tot: 31948, sec: 2.1 }); continue; }
    pg.push({ t: ts(t), bt, priv: 5000, file: 1500, pfm: 800, pt: 300 + 900 * h / 24, pp: 900, np: 700, pte: 50, sess: 20, meta: 300, awe: 0, lock: 200, kstk: 60, other: 4000 + 600 * h / 24, zero: 100, free: 4000, sb: 9000, mod: 200, bad: 0, tot: 31948, sec: 2.1 });
  }
  const last = min[min.length - 1];
  const data = { ver: '1.1.0', gen: last.t, lang: opts.lang, host: 'TEST-PC', repo: 'https://github.com/BinaryRulez/MemWatch', sampleSec: 60, aggMin: 15, retention: 90, minuteHours: 48,
    dataDir: 'C:\\data', upd: '', advOn: true, adv: { t: last.t, ok: true, err: '', sec: 2.1 }, ptStatus: 'ok',
    tagmap: { NvXx: [['nvlddmkm.sys', 'NVIDIA Corporation', 'NVIDIA Windows Kernel Mode Driver', '32.0.15.6094']], Ntff: [['*', '40']] },
    sys: { fastStartup: opts.fast ? 1 : 0, vbs: 2, manufacturer: opts.ben ? 'LENOVO' : 'Contoso', model: opts.ben ? '83DF' : 'Tower', chassis: opts.ben ? [10] : opts.legacy ? undefined : [3], battery: opts.ben ? 1 : 0,
      gpus: (fixAt ? [] : [{ name: 'AMD Radeon(TM) Graphics', error: 0, driver: '32.0.11016.14003', driverDate: '2025-02-18' }]).concat([{ name: 'NVIDIA GeForce RTX 4060 Laptop GPU', error: 0, driver: '32.0.15.6094', driverDate: '2024-08-01' }]),
      drivers: [['NVIDIA', 'NVIDIA GeForce RTX 4060 Laptop GPU', '32.0.15.6094', '2024-08-01'], ['Realtek', 'Realtek Audio', '6.0.9000.1', '2021-03-01']] },
    names: ['svchost', 'NVDisplay.Container', 'RtkAudUService64', 'explorer'], min: opts.legacy ? min.map(({ mc, vbs, hv, ...rest }) => rest) : min, agg: [], ev, pt: opts.legacy ? [] : ptl, pg: opts.legacy ? [] : pg };
    if (opts.fm) {
      data.tagmap.FMfn = [['fltmgr.sys', 'Microsoft Corporation', 'Microsoft Filesystem Filter Manager', '10.0.26100.1']];
      data.mf = { t: last.t, filters: [
        { name: 'WdFilter', altitude: '328010', instances: 5, legacy: false, file: 'WdFilter.sys', company: 'Microsoft Corporation', description: 'Microsoft antimalware file system filter driver', version: '4.18' },
        { name: 'bindflt', altitude: '409800', instances: 1, legacy: false, file: 'bindflt.sys', company: 'Microsoft Corporation', description: 'Windows Bind Filter Driver', version: '10.0' },
        { name: 'AcmeGuard', altitude: '385100', instances: 4, legacy: false, file: 'acmeguard.sys', company: 'Acme Software', description: 'Acme real-time file protection', version: '2.1.0' }] };
    }
    if (opts.proof) data.ptr = { t: last.t, tag: 'FMfn', sec: 900, err: '', allocs: 52000, frees: 50100, stacks: 51800, outN: 1900, outKb: 9800,
      owners: [{ m: 'wdfilter.sys', company: 'Microsoft Corporation', desc: 'Microsoft antimalware file system filter driver', ver: '4.18', n: 1700, kb: 8900, allocs: 30000 },
               { m: 'cldflt.sys', company: 'Microsoft Corporation', desc: 'Cloud Files Mini Filter Driver', ver: '10.0', n: 200, kb: 900, allocs: 21800 }],
      procs: [{ m: 'MsMpEng', n: 1500, kb: 7000 }] };
    if (opts.legacy) { data.advOn = false; data.adv = {}; data.ptStatus = ''; data.tagmap = {}; }

  const dir = mkdtempSync(join(tmpdir(), 'mw-dash-'));
  // The page under test also prints the markdown report, to check that it builds.
  const page = readFileSync(new URL('../src/MemWatch/Resources/dashboard.html', import.meta.url), 'utf8')
    .replace('</body>', `<pre id="mdOut"></pre><script>try{ document.getElementById('mdOut').textContent=buildMarkdown(); }catch(e){ document.getElementById('jsErrors').textContent+='[markdown] '+e.message; }</script></body>`);
  writeFileSync(join(dir, 'dashboard.html'), page);
  writeFileSync(join(dir, 'data.js'), 'window.MW=' + JSON.stringify(data) + ';\n');
  const dom = execFileSync(browser, ['--headless=new', '--disable-gpu', '--no-sandbox', '--allow-file-access-from-files', '--virtual-time-budget=5000',
    '--dump-dom', pathToFileURL(join(dir, 'dashboard.html')).href], { encoding: 'utf8', maxBuffer: 64 << 20, stdio: ['ignore', 'pipe', 'ignore'] });
  writeFileSync(join(dir, 'dom.html'), dom);

  const errors = /<div id="jsErrors"[^>]*>([^<]*)<\/div>/.exec(dom);
  if (errors && errors[1].trim()) throw new Error('dashboard script errors:\n' + errors[1]);
  const expect = opts.expect || [];
  const reject = (opts.reject || []).concat(['class="find', 'Hypothèse', 'Hypothesis</div>', 'id="verdict"', 'Laisser tourner', 'Leave MemWatch running']);
  if (process.env.DUMP) return;
  const missing = expect.filter(e => !dom.includes(e));
  if (missing.length) throw new Error('missing in the report: ' + missing.join(' | '));
  const unexpected = reject.filter(e => dom.includes(e));
  if (unexpected.length) throw new Error('unexpected in the report: ' + unexpected.join(' | '));
  console.log(`dashboard scenario "${opts.name}" OK (${browser}): ${expect.length} expected items found, no script error`);
}

run({ name: 'desktop, pool tag and steps, fast startup on, 40 h, French', hours: 40, lang: 'fr', fast: true,
  expect: ['Règles déclenchées (4)', '<td>R1</td>', 'PC fixe · AMD Radeon(TM) Graphics (intégrée)', 'désactiver la puce graphique intégrée dans le BIOS', '<td>R3</td>', '“NvXx” (nvlddmkm.sys (NVIDIA Corporation)) +120 Mo/j, R² 1,00', 'Mettre à jour, puis désactiver ou désinstaller nvlddmkm.sys',
    '<td>R6</td>', 'Démarrage rapide activé · Non attribuée +2,6 Go/j', 'href="https://learn.microsoft.com/en-us/windows/win32/Power/system-power-states"',
    '<td>R10</td>', '5 × sortie de veille : +386 Mo à chaque fois',
    'Ce qui grossit — session noyau en cours', '<tr class="leak"><td>Pages (avancé)</td><td>Tables de pages</td>', 'Fuite = pente ≥ 50 Mo/jour',
    'fixe (châssis SMBIOS 3, 0 batterie)', '## État actuel', '| Pages (avancé) | Tables de pages | 1,7 Go | +1,3 Go | +900 Mo | +234,1 % | 1,00 | 38,0 h | **oui** |', '## Sessions noyau', '## Configuration'] });
run({ name: 'file-system filter leak (FMfn), 40 h, French', hours: 40, lang: 'fr', fm: true,
  expect: ['<td>R3</td>', 'Filtres de fichiers tiers chargés : AcmeGuard (Acme Software)', '“FMfn” · fltmgr.sys : noms de fichiers pour un filtre de fichiers', '## Filtres de fichiers chargés (fltmc filters)'] });
run({ name: 'file-system filter leak with call-stack proof, 40 h, English', hours: 40, lang: 'en', fm: true, proof: true,
  expect: ['91% of the memory not given back was requested by wdfilter.sys (Microsoft Corporation)', 'Update Defender',
    '## Call-stack trace of “FMfn”', '| wdfilter.sys — Microsoft antimalware file system filter driver | Microsoft Corporation | 30000 | 1700 (9 MB) | 91% |', 'MsMpEng'] });
run({ name: 'Ben 12/12: leak in “other active” on a hybrid laptop, French', hours: 40, lang: 'fr', ben: true,
  expect: ['<td>R1</td>', 'Portable · AMD Radeon(TM) Graphics (intégrée) et NVIDIA GeForce RTX 4060 Laptop GPU actives toutes les deux · Autre active',
    'Lenovo Vantage › Mode hybride : désactivé', 'pilote 32.0.11016.14003 du 2025-02-18', 'href="https://devblogs.microsoft.com/directx/gpus-in-the-task-manager/"',
    '<td>R4</td>', 'vivaldi (×50) +3,3 Go/j', 'Maj+Échap', 'portable (châssis SMBIOS 10, 1 batterie)', 'hybride (intégrée + dédiée actives)', '## Mémoire GPU par processus'],
  reject: ['<td>R3</td>'] });
run({ name: 'graphics driver keeps shared GPU memory, English', hours: 40, lang: 'en', ben: true, gpuLeak: true,
  expect: ['<td>R2</td>', 'Update the AMD Radeon(TM) Graphics driver (installed: driver 32.0.11016.14003 of 2025-02-18)', '| GPU | AMD Radeon(TM) Graphics · shared |'] });
run({ name: 'leak only while a program runs, French', hours: 40, lang: 'fr', ben: true, procLeak: true,
  expect: ['<td>R9</td>', 'quand steam tourne contre', 'Fermer steam quand il ne sert pas'] });
run({ name: 'Ben 14/12: restart in dedicated-GPU mode, leak gone', hours: 64, lang: 'fr', ben: true, fixedAt: 44,
  expect: ['<td>R7</td>', 'Garder le changement fait avant le redémarrage du', 'dédiée seule', '**+2,6 Go/j · R² 0,91** (fuite)', '| Non attribuée | 2,9 Go |'],
  reject: ['<td>R1</td>', '<td>R3</td>', '<td>R8</td>'] });
run({ name: 'young session, 19 h, English, data from 1.0', hours: 19, lang: 'en', legacy: true,
  expect: ['<td>R8</td>', 'Turn on advanced measurements (right-click the icon)', '## Current state', 'Advanced measurements</td><td>off'],
  reject: ['<td>R1</td>'] });
