import { readFile } from 'node:fs/promises';
import assert from 'node:assert/strict';

const sample = JSON.parse(await readFile(new URL('./fixtures/live-catalog.json', import.meta.url)));
const {targets} = sample;
assert.equal(sample.connected, true);
assert.equal(sample.lan, false);
assert.deepEqual(sample.shared, []);
assert.equal(sample.known, 160);
assert.equal(sample.recent, 72);
assert.equal(targets.length, sample.recent);
assert.equal(new Set(targets.map(t => t.id)).size, targets.length);
for (const t of targets) {
  assert.equal(t.format, t.flags & 255);
  assert.equal(t.levels, (t.flags >> 8) & 255);
  assert.equal(t.display, Boolean(t.flags & 65536));
}
const displays = targets.filter(t => t.display);
assert.equal(displays.length, 12);
assert(displays.every(t => t.flags === 66844));
const square = t => t.width === 768 && t.height === 768;
assert.equal(targets.filter(square).length, 11);
assert.deepEqual(displays.filter(square).map(t => t.id).sort((a,b) => a-b), [585,587,590,592,597,862]);
assert.equal(displays.filter(t => t.width === 512 && t.height === 432).length, 2);
assert.equal(targets.filter(t => !t.display && t.levels === 5).length, 3);
console.log('Live export verified: 72 recent, 12 display matches, six indistinguishable by size/flags. No seat inferred.');
