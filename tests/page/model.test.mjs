import { test } from 'node:test';
import assert from 'node:assert/strict';
import { loadCore, plain, fixture } from './load-core.mjs';

const get = loadCore();
const normalizeInput = get('normalizeInput');
const isNeverRead = get('isNeverRead');
const escapeHtml = get('escapeHtml');
const SNAPSHOT = JSON.parse(fixture('snapshot.json'));

const table = (model, key) => model.tables.find(t => t.key === key);

test('only IX_Orders_Date is never read', () => {
  const orders = SNAPSHOT.tables.find(t => t.table === 'Orders');
  assert.deepEqual(orders.indexes.map(i => isNeverRead(i)), [false, true, false, false, false]);
});

test('orders parts and total', () => {
  const orders = table(normalizeInput(SNAPSHOT), 'sales|dbo|orders');
  assert.deepEqual(plain(orders.parts.map(p => p.kind).sort()), ['data', 'empty', 'index', 'index', 'index', 'never']);
  assert.equal(orders.totalKB, 2740000);
});

test('never part carries its index', () => {
  const orders = table(normalizeInput(SNAPSHOT), 'sales|dbo|orders');
  const never = orders.parts.find(p => p.kind === 'never');
  assert.equal(never.name, 'IX_Orders_Date');
  assert.equal(never.kb, 300000);
  assert.equal(never.index.writes, 900);
});

test('slack part is labelled "Reserved, unused"', () => {
  // Not "Empty space": it is allocated to the table, so a file shrink can't free it.
  const orders = table(normalizeInput(SNAPSHOT), 'sales|dbo|orders');
  assert.equal(orders.parts.find(p => p.kind === 'empty').name, 'Reserved, unused');
  const legacy = table(normalizeInput(fixture('legacy.csv')), 'sales|dbo|orders');
  assert.equal(legacy.parts.find(p => p.kind === 'empty').name, 'Reserved, unused');
});

test('reserved-unused is broken down by index, biggest first', () => {
  const orders = table(normalizeInput(SNAPSHOT), 'sales|dbo|orders');
  const slack = orders.parts.find(p => p.kind === 'empty');
  assert.equal(slack.kb, 40000);
  assert.deepEqual(plain(slack.byIndex), [
    { name: 'PK_Orders', kb: 30000 },
    { name: 'IX_Orders_Date', kb: 10000 }
  ]);
});

test('older scans without per-index numbers still load', () => {
  // Scans saved before indexes carried emptyKB: total only, no breakdown.
  const customers = table(normalizeInput(SNAPSHOT), 'sales|dbo|orders');
  const old = JSON.parse(JSON.stringify(SNAPSHOT));
  for (const t of old.tables) for (const i of t.indexes) delete i.emptyKB;
  const slack = table(normalizeInput(old), 'sales|dbo|orders').parts.find(p => p.kind === 'empty');
  assert.equal(slack.kb, customers.parts.find(p => p.kind === 'empty').kb);
  assert.deepEqual(plain(slack.byIndex), []);
});

test('legacy rows have no breakdown', () => {
  const legacy = table(normalizeInput(fixture('legacy.csv')), 'sales|dbo|orders');
  assert.deepEqual(plain(legacy.parts.find(p => p.kind === 'empty').byIndex), []);
});

test('heap data part', () => {
  const customers = table(normalizeInput(SNAPSHOT), 'sales|dbo|customers');
  assert.deepEqual(plain(customers.parts.map(p => [p.kind, p.kb])), [['data', 500000]]);
});

test('model carries snapshot facts', () => {
  const model = normalizeInput(SNAPSHOT);
  assert.equal(model.isLegacy, false);
  assert.equal(model.server, 'TESTSRV\\INST1');
  assert.equal(model.scannedAtUtc, '2026-12-01T12:00:00Z');
  assert.equal(model.sqlServerStartUtc, '2026-10-21T00:00:00Z');
});

test('skipped database kept', () => {
  const edi = normalizeInput(SNAPSHOT).databases.find(d => d.name === 'LegacyEDI');
  assert.equal(edi.skipped, 'Lock wait over 5 s');
});

test('legacy csv with EmptyKB', () => {
  const model = normalizeInput(fixture('legacy.csv'));
  assert.equal(model.isLegacy, true);
  const orders = table(model, 'sales|dbo|orders');
  assert.equal(orders.parts.find(p => p.kind === 'empty').kb, 40000);
  assert.equal(orders.totalKB, 2690000);
  assert.deepEqual(plain(model.files), []);
});

test('legacy row objects (old sample shape)', () => {
  const model = normalizeInput([{ database: 'A', schema: 'dbo', table: 'T', dataKB: 10, indexKB: 5, unusedKB: 1, rows: 2 }]);
  assert.equal(model.isLegacy, true);
  assert.equal(table(model, 'a|dbo|t').totalKB, 16);
});

test('v2 as JSON text', () => {
  const fromText = normalizeInput(JSON.stringify(SNAPSHOT));
  const fromObject = normalizeInput(SNAPSHOT);
  assert.deepEqual(plain(fromText.tables.map(t => t.totalKB)), plain(fromObject.tables.map(t => t.totalKB)));
  assert.equal(fromText.isLegacy, false);
});

test('escapeHtml', () => {
  assert.equal(escapeHtml("<b>x</b>&'"), "&lt;b&gt;x&lt;/b&gt;&amp;'");
});

test('garbage input throws readable error', () => {
  // Errors from the page context are that context's Error type, so check the message.
  assert.throws(() => normalizeInput('{not json'), err => String(err.message).length > 0);
});

test('unknown JSON object is refused', () => {
  assert.throws(() => normalizeInput({ hello: 'world' }));
});
