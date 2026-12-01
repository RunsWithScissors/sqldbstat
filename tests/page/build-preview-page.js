// Builds tests/page/out/preview.html: the real page with the test fixture already loaded,
// so the views can be checked by eye in any browser. No packages needed.
//   node tests/page/build-preview-page.js
// Optional: pass "baseline" to also load fixtures/baseline.json for the growth view.
const fs = require('fs');
const path = require('path');

const ROOT = path.join(__dirname, '..', '..');
const PAGE = path.join(ROOT, 'SqlDbStat', 'Resources', 'sql-dbstat.html');
const FIXTURES = path.join(__dirname, 'fixtures');
const OUT_DIR = path.join(__dirname, 'out');

const snapshot = fs.readFileSync(path.join(FIXTURES, 'snapshot.json'), 'utf8');
const baselinePath = path.join(FIXTURES, 'baseline.json');
const withBaseline = process.argv.includes('baseline') && fs.existsSync(baselinePath);

// JSON is valid JS; "</" is escaped so a name like "</script>" can't end the block early.
const asScript = json => json.replace(/<\//g, '<\\/');
let loader = `window.loadFromHost(${asScript(snapshot)});`;
if (withBaseline) {
  loader += `\nif (window.onHostBaseline) window.onHostBaseline(${asScript(fs.readFileSync(baselinePath, 'utf8'))});`;
}

const html = fs.readFileSync(PAGE, 'utf8')
  .replace(/<\/body>/i, `<script>\nsetTimeout(function(){\n${loader}\n}, 50);\n</script>\n</body>`);

fs.mkdirSync(OUT_DIR, { recursive: true });
const out = path.join(OUT_DIR, 'preview.html');
fs.writeFileSync(out, html);
console.log(out);
