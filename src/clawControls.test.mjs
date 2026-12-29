import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { stripTypeScriptTypes } from "node:module";
import { runInNewContext } from "node:vm";
import test from "node:test";

const read = file => readFileSync(new URL(file, import.meta.url), "utf8");
const source = read("./useClawControls.ts");
const helpers = source.slice(source.indexOf("export function watts"), source.indexOf("function applications")).replaceAll("export ", "");
const { watts, duty, multipliers, editableFans, customFans, automaticFans } = runInNewContext(
  stripTypeScriptTypes(helpers) + "\n({ watts, duty, multipliers, editableFans, customFans, automaticFans })");

test("independent limits preserve headroom and select Manual", () => {
  for (let a = 8; a <= 35; a++) for (let b = a + 2; b <= 45; b++) {
    for (let v = 8; v <= 35; v++) assert.deepEqual([...watts([1, a, b], 1, v)], [6, v, Math.max(v + 2, b)]);
    for (let v = 10; v <= 45; v++) assert.deepEqual([...watts([2, a, b], 2, v)], [6, Math.min(v - 2, a), v]);
  }
});

test("CG3EM preserves automatic tables and previews positive duties for both fans", () => {
  const auto = [0, 0, 60, 64, 68, 74, 80, 84, 0, 60, 64, 68, 74, 80, 84];
  assert.ok(editableFans(auto));
  assert.ok(!editableFans([1, ...auto.slice(1)]));
  assert.ok(!editableFans([0, 0, 0, ...auto.slice(3)]));
  const custom = customFans(auto);
  assert.ok(editableFans(custom));
  assert.deepEqual([...custom], [1, 60, 60, 64, 68, 74, 80, 84, 60, 60, 64, 68, 74, 80, 84]);
  assert.deepEqual([...automaticFans(custom, auto)], auto);
  assert.deepEqual([...automaticFans(auto)], auto);
  assert.deepEqual([...automaticFans(custom)], [0, ...custom.slice(1)]);
  assert.equal(auto[1], 0);
  assert.equal(auto[8], 0);
});

test("one curve at a time, no descending duties or low hot points", () => {
  const factory = [58, 70, 74, 76, 78, 80, 84];
  for (let i = 1; i <= 14; i++) for (let v = 1; v <= 100; v++) {
    const next = duty([0, ...factory, ...factory], i, v);
    assert.equal(next[0], 1);
    const first = i < 8 ? 1 : 8;
    const curve = next.slice(first, first + 7);
    assert.deepEqual([...(i < 8 ? next.slice(8) : next.slice(1, 8))], factory);
    assert.ok(curve.every((n, j) => n > 0 && n <= 100 && (!j || n >= curve[j - 1])));
    assert.ok(curve[5] >= 80 && curve[6] >= 84);
  }
});

test("only advertised IGCL overrides with application default", () => {
  assert.deepEqual([...multipliers(0)], []);
  assert.deepEqual([...multipliers(14)], []);
  assert.deepEqual([...multipliers(5)], [0, 2]);
  assert.deepEqual([...multipliers(15)], [0, 1, 2, 3]);
});

test("the Claw controls are registered and do not start Lossless Scaling", () => {
  assert.ok(read("../src-tauri/src/lib.rs").includes("handheld_msi::claw_control,"));
  assert.ok(read("./components/QuickSettingsControls.tsx").includes("...claw,"));
  assert.ok(source.includes('"claw_control"') && !source.includes("lossless_scaling_scale"));
});
