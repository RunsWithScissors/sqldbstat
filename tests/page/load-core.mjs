// Loads the page's pure logic (the bundled D3 block + <script id="sqldbstat-core">) into a
// separate JS context, so it can be tested without a browser.
// Returns get(name): evaluates a name (function or const) inside that context.
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const PAGE = fileURLToPath(new URL('../../SqlDbStat/Resources/sql-dbstat.html', import.meta.url));

export function loadCore() {
  const html = readFileSync(PAGE, 'utf8');
  const d3Block = html.match(/<script>([\s\S]*?)<\/script>/);
  const coreBlock = html.match(/<script id="sqldbstat-core">([\s\S]*?)<\/script>/);
  if (!d3Block) throw new Error('D3 <script> block not found in the page');
  if (!coreBlock) throw new Error('<script id="sqldbstat-core"> not found in the page');

  const context = vm.createContext({ console });
  vm.runInContext(d3Block[1], context, { filename: 'd3.js' });
  vm.runInContext(coreBlock[1], context, { filename: 'sqldbstat-core.js' });
  return name => vm.runInContext(name, context);
}

// Objects made in the page context have that context's prototypes, which strict deep-equal
// rejects. Compare plain JSON copies instead.
export const plain = value => JSON.parse(JSON.stringify(value));

export const fixture = name =>
  readFileSync(fileURLToPath(new URL(`./fixtures/${name}`, import.meta.url)), 'utf8');
