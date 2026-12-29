import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { stripTypeScriptTypes } from "node:module";
import { runInNewContext } from "node:vm";
import test from "node:test";

const read = file => readFileSync(new URL(file, import.meta.url), "utf8");
const source = read("./useClawControls.ts");
const helpers = source.slice(source.indexOf("export function validPowerWatts"), source.indexOf("function applications")).replaceAll("export ", "");
const { validPowerWatts, editablePower, powerMode, watts, duty, multipliers, editableFans, customFans, automaticFans } = runInNewContext(
  stripTypeScriptTypes(helpers) + "\n({ validPowerWatts, editablePower, powerMode, watts, duty, multipliers, editableFans, customFans, automaticFans })");

test("independent limits preserve headroom and select Manual", () => {
  for (let a = 8; a <= 35; a++) for (let b = a + 2; b <= 45; b++) {
    for (let v = 8; v <= 35; v++) assert.deepEqual([...watts([1, a, b], 1, v)], [6, v, Math.max(v + 2, b)]);
    for (let v = 10; v <= 45; v++) assert.deepEqual([...watts([2, a, b], 2, v)], [6, Math.min(v - 2, a), v]);
  }
  assert.ok(editablePower([1, 0, 0]) && editablePower([2, 0, 0]) && !editablePower([6, 0, 0]) && !editablePower([1, 0, 10]));
  assert.ok(!validPowerWatts([1, 0, 0]) && validPowerWatts([6, 8, 10]));
  assert.deepEqual([...powerMode([1, 0, 0], 2)], [2, 0, 0]);
  assert.deepEqual([...powerMode([1, 0, 0], 6)], [6, 8, 10]);
  assert.deepEqual([...powerMode([6, 8, 10], 1, [1, 0, 0])], [1, 0, 0]);
  assert.deepEqual([...powerMode([6, 14, 16], 1, [6, 14, 16])], [1, 14, 16]);
  assert.deepEqual([...watts([1, 0, 0], 1, 20)], [6, 20, 22]);
  assert.deepEqual([...watts([1, 0, 0], 2, 25)], [6, 8, 25]);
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

test("only the effective IGCL choices with application default", () => {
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

// Exercise the actual choice handlers with a snapshot from the bridge. No
// hardware, Aster instance, driver or real settings file is touched.
function controlsFor(ec, gpu, executable = "", clawButton, clawMouse, powerOverride) {
  const calls = [], settings = [], powerUpdates = [];
  const snapshot = [ec, gpu, executable, powerOverride ?? ec?.power];
  const setters = [() => {}, () => {}, () => {}, value => powerUpdates.push(value)];
  const hook = runInNewContext(stripTypeScriptTypes(source.slice(source.indexOf("type Group")).replaceAll("export ", "")) +
    "\nuseClawControls", {
      useStore: get => get({ games: [], settings: { aster: { clawButton, clawMouse } } }),
      useEffect() {}, useRef: current => ({ current }),
      useState: initial => [snapshot.length ? snapshot.shift() : initial, setters.length ? setters.shift() : () => {}],
      t: text => text, toast() {},
      patchAster: async patch => { settings.push(patch.clawButton ?? patch.clawMouse); },
      invoke: async (_, { request }) => { calls.push(request); return {}; },
    });
  const items = hook(true);
  return { item: id => items.find(c => c.id === "handheld:claw:" + id), calls, settings, powerUpdates };
}

test("AI Engine with 0/0 watts keeps the profile selector visible to enter Manual", () => {
  const ec = { model: "Cg3em", writable: true, power: [1, 0, 0] };
  const { item, powerUpdates } = controlsFor(ec);
  assert.equal(item("mode").value, "1");
  assert.equal(item("pl1"), undefined);
  assert.equal(item("pl2"), undefined);
  assert.ok(item("power-apply"));
  item("mode").select("6");
  assert.deepEqual(JSON.parse(JSON.stringify(powerUpdates)), [[6, 8, 10]]);
  const manual = controlsFor(ec, undefined, "", undefined, undefined, [6, 8, 10]);
  assert.equal(manual.item("mode").value, "6");
  assert.ok(manual.item("pl1") && manual.item("pl2"));
  assert.equal(controlsFor({ model: "Cg3em", writable: true, power: [6, 0, 0] }).item("mode"), undefined);
});

test("Quick Settings is selectable without EC access and never triggers a write", () => {
  const { item, calls, settings } = controlsFor({ model: "Cg3em", buttonsReady: false, error: "rights" });
  assert.equal(item("button").value, "quick");
  assert.ok(item("button-status"));
  for (const id of ["center", "bad", "off"]) item("button").select(id);
  assert.deepEqual(settings, ["center", "off"]);
  assert.deepEqual(calls, []);
  assert.equal(controlsFor({ model: "A2vm" }).item("button"), undefined);
  assert.equal(controlsFor({ model: "Cg3em", buttonsReady: false }, undefined, "", "off").item("button-status"), undefined);
});

test("MSI toggles software mouse only while Quick Settings owns the panel", () => {
  const ec = { model: "Cg3em", buttonsReady: true };
  const { item, calls, settings } = controlsFor(ec);
  assert.equal(item("button").value, "quick");
  assert.equal(item("mouse").value, "mouse");
  for (const id of ["off", "invalid", "mouse"]) item("mouse").select(id);
  assert.deepEqual(settings, [false, true]);
  assert.deepEqual(calls, []);
  assert.equal(controlsFor(ec, undefined, "", "quick", false).item("mouse").value, "off");
  for (const key of ["off", "center"]) assert.equal(controlsFor(ec, undefined, "", key).item("mouse"), undefined);
});

test("XeSS compatibility requires explicit choice and preserves the exact scope", () => {
  const ec = { model: "Cg3em" };
  const gpu = { compatibility: true, mask: 15, value: 1, perApp: true, live: true };
  for (const exe of ["", "Sample.exe"]) {
    const { item, calls } = controlsFor(ec, gpu, exe);
    assert.equal(item("intel").label, "XeSS FG (compatibility)");
    assert.deepEqual(Array.from(item("intel").options, option => option.label), ["Automatic", "2×", "3×", "4×"]);
    item("intel").select("1");
    assert.equal(calls.length, 0);
    item("intel").select("2");
    assert.equal(calls.length, 1);
    assert.deepEqual(JSON.parse(JSON.stringify(calls[0])), { restore: false, group: "intel", expected: [1], target: [2], executable: exe });
  }
  const missing = controlsFor(ec, { mask: 0, error: "get" }, "Unknown.exe");
  assert.ok(!missing.item("intel") && missing.item("intel-status"));
  assert.equal(missing.calls.length, 0);
});
