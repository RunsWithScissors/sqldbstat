import { test } from 'node:test';
import assert from 'node:assert/strict';
import { loadCore, plain, fixture } from './load-core.mjs';

const get = loadCore();
const normalizeInput = get('normalizeInput');
const compareModels = get('compareModels');
const checkBaseline = get('checkBaseline');
const growthBand = get('growthBand');
const summarizeCompare = get('summarizeCompare');
const earlierScans = get('earlierScans');

const SNAPSHOT = JSON.parse(fixture('snapshot.json'));
const BASELINE = JSON.parse(fixture('baseline.json'));
const current = normalizeInput(SNAPSHOT);
const baseline = normalizeInput(BASELINE);
const result = compareModels(current, baseline);
const entry = key => result.byKey.get(key);

test('days', () => assert.equal(result.days, 30));

test('grew and shrank', () => {
  assert.ok(entry('sales|dbo|orders').change > 0);
  assert.ok(entry('sales|dbo|customers').change < 0);
  assert.equal(entry('sales|dbo|orders').wasKB, 2000000);
  assert.equal(entry('sales|dbo|orders').nowKB, 2740000);
});

test('rows carried', () => {
  assert.equal(entry('sales|dbo|orders').wasRows, 1000000);
  assert.equal(entry('sales|dbo|orders').nowRows, 1200000);
});

test('new table', () => {
  assert.equal(entry('sales|dbo|newthing').isNew, true);
  assert.equal(result.newCount, 1);
});

test('dropped', () => {
  assert.equal(result.dropped.count, 1);
  assert.equal(result.dropped.kb, 120000);
});

test('was empty', () => {
  const jobs = entry('ops|dbo|jobs');
  assert.equal(jobs.fromEmpty, true);
  assert.equal(jobs.change, null);
  const band = growthBand(jobs);
  assert.equal(band.band, 'grew');
  assert.equal(band.t, 1);
});

test('database not in baseline', () => {
  assert.equal(entry("ben's <db>|dbo|<b>x</b>"), undefined);
  assert.equal(result.newCount, 1);   // only NewThing
});

test('flat band', () => {
  assert.equal(growthBand({ change: 0.04 }).band, 'flat');
  assert.equal(growthBand({ change: -0.06 }).band, 'shrank');
  assert.equal(growthBand({ change: 0.06 }).band, 'grew');
  assert.equal(growthBand({ isNew: true }).band, 'new');
});

test('total change', () => {
  // Orders +740000, Customers -300000, NewThing +10000, Jobs +80000, OldStuff dropped -120000
  assert.equal(result.changeKB, 410000);
});

test('summary for the whole scan matches the totals', () => {
  const s = plain(summarizeCompare(result, null, null));
  assert.deepEqual(s, { changeKB: 410000, newCount: 1, dropped: { count: 1, kb: 120000 } });
});

test('summary for one database only counts its tables', () => {
  const salesKeys = new Set(current.tables.filter(t => t.database === 'Sales').map(t => t.key));
  // Orders +740000, Customers -300000, NewThing +10000, OldStuff dropped -120000
  assert.deepEqual(plain(summarizeCompare(result, salesKeys, new Set(['sales']))),
    { changeKB: 330000, newCount: 1, dropped: { count: 1, kb: 120000 } });
  assert.deepEqual(plain(summarizeCompare(result, new Set(['ops|dbo|jobs']), new Set(['ops']))),
    { changeKB: 80000, newCount: 0, dropped: { count: 0, kb: 0 } });
});

test('summary for one table never counts dropped tables', () => {
  assert.deepEqual(plain(summarizeCompare(result, new Set(['sales|dbo|orders']), new Set())),
    { changeKB: 740000, newCount: 0, dropped: { count: 0, kb: 0 } });
});

test('baseline accepted', () => {
  const ok = checkBaseline(current, BASELINE);
  assert.equal(ok.error, undefined);
  assert.equal(ok.model.scannedAtUtc, '2026-11-01T12:00:00Z');
});

test('baseline newer is refused', () => {
  assert.ok(checkBaseline(current, { ...BASELINE, scannedAtUtc: '2027-01-01T00:00:00Z' }).error);
});

test('legacy rows refused', () => {
  assert.ok(checkBaseline(current, fixture('legacy.csv')).error);
});

test('malformed refused', () => {
  assert.ok(checkBaseline(current, '{oops').error);
});

test('baseline without a scan time is refused', () => {
  const { scannedAtUtc, ...noTime } = BASELINE;
  assert.ok(checkBaseline(current, noTime).error);
  assert.ok(checkBaseline(current, { ...BASELINE, scannedAtUtc: 'not a date' }).error);
});

test('current scan without a scan time cannot be compared', () => {
  const { scannedAtUtc, ...noTime } = SNAPSHOT;
  assert.ok(checkBaseline(normalizeInput(noTime), BASELINE).error);
});

test('7-digit fractional seconds (what C# writes) compare fine', () => {
  const now = normalizeInput({ ...SNAPSHOT, scannedAtUtc: '2026-12-01T12:00:00.1234567Z' });
  const ok = checkBaseline(now, { ...BASELINE, scannedAtUtc: '2026-11-01T12:00:00.7654321Z' });
  assert.equal(ok.error, undefined);
  assert.equal(compareModels(now, ok.model).days, 30);
});

test('history list only offers scans older than the one on screen', () => {
  const list = [
    { id: 'a', scannedAtUtc: '2026-12-02T08:00:00Z' },        // newer: would be refused
    { id: 'b', scannedAtUtc: '2026-12-01T12:00:00Z' },        // the scan on screen
    { id: 'c', scannedAtUtc: '2026-11-01T12:00:00.5Z' },
    { id: 'd', scannedAtUtc: null }
  ];
  assert.deepEqual(plain(earlierScans(list, current).map(e => e.id)), ['c']);
});

test('no NaN anywhere', () => {
  const numbers = [result.days, result.changeKB, result.dropped.kb, result.dropped.count, result.newCount];
  for (const e of result.byKey.values()) numbers.push(e.wasKB, e.nowKB, e.change, e.wasRows, e.nowRows);
  for (const n of numbers) assert.ok(n === null || Number.isFinite(n), `not finite: ${n}`);
});
