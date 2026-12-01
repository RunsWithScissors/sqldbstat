import { test } from 'node:test';
import assert from 'node:assert/strict';
import { loadCore, plain, fixture } from './load-core.mjs';

const get = loadCore();
const fileFlags = get('fileFlags');
const nextGrowthKB = get('nextGrowthKB');
const driveLevel = get('driveLevel');
const SNAPSHOT = JSON.parse(fixture('snapshot.json'));

const file = name => SNAPSHOT.files.find(f => f.file === name);
const volume = drive => SNAPSHOT.volumes.find(v => v.drive === drive) ?? null;
const flagsOf = name => { const f = file(name); return plain(fileFlags(f, volume(f.drive))); };

test("Sales_data: percent growth + won't fit", () => {
  assert.equal(nextGrowthKB(file('Sales_data')), 400000);
  assert.deepEqual(flagsOf('Sales_data'), [
    { text: 'Percent growth', level: 'warning' },
    { text: "Next growth won't fit on the drive", level: 'problem' }
  ]);
});

test('Sales_log: log mostly empty', () => {
  assert.deepEqual(flagsOf('Sales_log'), [{ text: 'Log mostly empty', level: 'warning' }]);
});

test('Ops_data: tiny growth + near max', () => {
  assert.deepEqual(flagsOf('Ops_data'), [
    { text: 'Tiny growth', level: 'warning' },
    { text: 'Near max size', level: 'problem' }
  ]);
});

test('Ops_log: log nearly full (64 MB growth is not tiny)', () => {
  assert.deepEqual(flagsOf('Ops_log'), [{ text: 'Log nearly full', level: 'problem' }]);
});

test('EDI_data: no volume, used unknown', () => {
  assert.deepEqual(flagsOf('EDI_data'), []);
});

test('file that cannot grow has no growth flags', () => {
  const f = { ...file('Ops_data'), growthKB: null, growthPercent: null };
  assert.equal(nextGrowthKB(f), null);
  assert.deepEqual(plain(fileFlags(f, volume('D:\\')).map(x => x.text)), ['Near max size']);
});

test("a file that can't grow but is mostly empty is not near max", () => {
  // max_size = 0 makes MaxSizeKB = SizeKB; what matters is how full the file is.
  const f = { database: 'X', file: 'x', type: 'DATA', drive: null, sizeKB: 1000000, usedKB: 100000,
              growthKB: null, growthPercent: null, maxSizeKB: 1000000 };
  assert.deepEqual(plain(fileFlags(f, null)), []);
});

test("a file that can't grow and is nearly full is near max", () => {
  const f = { database: 'X', file: 'x', type: 'DATA', drive: null, sizeKB: 1000000, usedKB: 960000,
              growthKB: null, growthPercent: null, maxSizeKB: 1000000 };
  assert.deepEqual(plain(fileFlags(f, null).map(x => x.text)), ['Near max size']);
});

test('used space unknown falls back to file size for near max', () => {
  const f = { database: 'X', file: 'x', type: 'DATA', drive: null, sizeKB: 1000000, usedKB: null,
              growthKB: null, growthPercent: null, maxSizeKB: 1000000 };
  assert.deepEqual(plain(fileFlags(f, null).map(x => x.text)), ['Near max size']);
});

test('drive levels', () => {
  assert.equal(driveLevel(volume('D:\\')), 'problem');   // 97% used
  assert.equal(driveLevel(volume('L:\\')), 'ok');        // 40% used
  assert.equal(driveLevel({ totalKB: 100, freeKB: 25 }), 'warning');   // 75% used
  assert.equal(driveLevel({ totalKB: 0, freeKB: 0 }), 'ok');
});
