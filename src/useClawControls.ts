import { invoke } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";
import { useEffect, useRef, useState } from "react";
import { isTauri } from "./api";
import { patchAster } from "./aster";
import type { Control } from "./components/QuickSettingsControls";
import { t } from "./i18n";
import { toast, useStore } from "./store";
import type { Game } from "./types";

type Group = "power" | "fans" | "intel";
type Reading = {
  model: string; error?: string; buttonsReady?: boolean; writable?: boolean; power?: number[]; fans?: number[]; autoFans?: number[];
  undo?: Record<string, boolean>; saved?: Record<string, boolean>; game?: string;
};
type Intel = Reading & { compatibility?: boolean; driver?: string; value?: number; mask?: number; perApp?: boolean; live?: boolean };
type Request = { group: Group; expected?: number[]; target?: number[]; game?: string; executable?: string; restore?: boolean };
const send = <T>(request: Request) => invoke<T>("claw_control", { request: { restore: false, ...request } });
const prefix = "handheld:claw:";
const bands = ["<47", "47", "50", "57", "64", "71", "78"];

export function validPowerWatts(pair: number[]) {
  return pair.length === 3 && pair[1] >= 8 && pair[1] <= 35 && pair[2] >= pair[1] + 2 && pair[2] <= 45;
}

export function editablePower(pair: number[]) {
  return pair.length === 3 && [1, 2, 6].includes(pair[0])
    && (validPowerWatts(pair) || ((pair[0] === 1 || pair[0] === 2) && pair[1] === 0 && pair[2] === 0));
}

export function powerMode(pair: number[], mode: number, current?: number[]) {
  if (mode === 6) return validPowerWatts(pair) ? [6, pair[1], pair[2]] : [6, 8, 10];
  if (current && current.length === 3 && current[1] === 0 && current[2] === 0) return [mode, 0, 0];
  return [mode, pair[1], pair[2]];
}

export function watts(pair: number[], index: number, value: number) {
  const next = powerMode(pair, 6);
  next[index] = value;
  if (index === 1) next[2] = Math.max(value + 2, next[2]);
  else next[1] = Math.min(value - 2, next[1]);
  return next;
}

export function editableFans(curve: number[]) {
  if (curve.length !== 15 || (curve[0] !== 0 && curve[0] !== 1)) return false;
  return curve.slice(1).every((n, i) => {
    const band = i % 7;
    const minimum = band === 0 && curve[0] === 0 ? 0 : band === 6 ? 84 : band === 5 ? 80 : 1;
    return n >= minimum && n <= 100 && (band === 0 || n >= curve[i]);
  });
}

export function customFans(curve: number[]) {
  const next = [...curve];
  next[0] = 1;
  // Both fans share one custom flag. Preview each zero-idle slot at that fan's
  // first nonzero temperature point before the player confirms the change.
  for (const idle of [1, 8]) if (next[idle] === 0) next[idle] = next[idle + 1];
  return next;
}

export function automaticFans(current: number[], saved?: number[]) {
  if (current[0] === 0) return [...current];
  if (saved && saved[0] === 0 && editableFans(saved)) return [...saved];
  return [0, ...current.slice(1)];
}

export function duty(curve: number[], index: number, value: number) {
  const next = customFans(curve);
  const start = index <= 7 ? 1 : 8;
  value = Math.max(value, index === start + 6 ? 84 : index === start + 5 ? 80 : 1);
  for (let i = start; i < start + 7; i++) {
    next[i] = i === index ? value : i < index ? Math.min(value, next[i]) : Math.max(value, next[i]);
  }
  return next;
}

export function multipliers(mask: number) {
  return (mask & 1) === 0 ? [] : [0, 1, 2, 3].filter((v) => mask & (1 << v));
}

function applications(games: Game[]) {
  const files = new Set<string>();
  for (const game of games) {
    if (!game.installed || game.hidden || game.kind === "app") continue;
    const source = game as Game & { exeNames?: string[]; launch?: { path?: string } };
    for (const path of [...(source.exeNames ?? []), source.launch?.path ?? ""]) {
      const file = path.split(/[\\/]/).pop() ?? "";
      if (file.length <= 127 && /^[a-z0-9_][a-z0-9 ._()+-]*\.exe$/i.test(file)) files.add(file);
    }
  }
  return [...files].sort();
}

function problem(code?: string) {
  switch (code) {
    case "intelRejected": return t("The Intel driver kept the previous XeSS FG setting");
    case "intelUnconfirmed": return t("Check XeSS FG in Intel Graphics Software");
    case "model": return t("Unverified Claw model");
    case "busy": return t("Close other Claw utilities");
    case "rights": return t("Read only");
    case "denied": return t("MSI access denied");
    case "ManagementException": return t("Check MSI_ACPI and Aster permissions");
    case "partial": return t("Check the device and restore the original settings");
    case "reverted": return t("Change failed and was rolled back");
    case "stale": return t("Settings changed. Refresh and retry.");
    default: return t("Unavailable");
  }
}

let absent = false;

// Edits stay local until Apply. Only the exact values read before editing can be replaced.
export function useClawControls(active: boolean): Control[] {
  const games = useStore((state) => state.games);
  const binding = useStore((state) => state.settings?.aster?.clawButton ?? "quick");
  const mouse = useStore((state) => state.settings?.aster?.clawMouse ?? true);
  const [ec, setEc] = useState<Reading>();
  const [gpu, setGpu] = useState<Intel>();
  const [executable, setExecutable] = useState("");
  const [power, setPower] = useState<number[]>();
  const [fans, setFans] = useState<number[]>();
  const [point, setPoint] = useState(1);
  const [revision, setRevision] = useState(0);
  const device = useRef<Reading | undefined>(undefined);
  const writing = useRef(false);
  const [pending, setPending] = useState<Group>();
  const reload = () => setRevision((n) => n + 1);

  useEffect(() => {
    if (!active || !isTauri || absent) return;
    let live = true;
    const off = listen("aster:claw", () => { if (!writing.current) reload(); });
    void send<Reading | null>({ group: "power" }).then((state) => {
      if (!live) return;
      if (!state) { absent = true; return; }
      // Applying one group should not discard an edit to the other.
      const previous = device.current;
      if (state.game !== previous?.game || String(previous?.power) !== String(state.power)) setPower(state.power);
      if (state.game !== previous?.game || String(previous?.fans) !== String(state.fans)) setFans(state.fans);
      device.current = state;
      setEc(state);
    }, () => { if (live) setEc({ model: "Cg3em", error: "bridge" }); });
    return () => { live = false; void off.then((stop) => stop(), () => {}); };
  }, [active, revision]);

  useEffect(() => {
    if (!active || ec?.model !== "Cg3em") return;
    let live = true;
    setGpu(undefined);
    void send<Intel>({ group: "intel", executable }).then((state) => {
      if (live) setGpu(state);
    }, () => { if (live) setGpu({ model: "Cg3em", error: "bridge" }); });
    return () => { live = false; };
  }, [active, ec, executable]);

  const controls: Control[] = [];
  if (!ec || !active) return controls;
  const apply = (request: Request) => {
    if (writing.current) return;
    writing.current = true;
    setPending(request.group);
    void send<Reading>(request).then((result) => {
      if (request.group === "power") setPower(result.power);
      if (request.group === "fans") setFans(result.fans);
      if (request.group === "intel" && !gpu?.live) toast(t("Restart the game"));
    }, (error) => toast(problem(String(error)), "warn")).finally(() => {
      writing.current = false;
      setPending(undefined);
      reload();
    });
  };
  const action = (id: string, label: string, detail: string, run = reload) =>
    controls.push({ kind: "action", icon: "activity", id: prefix + id, label, detail, run });
  const choice = (id: string, label: string, value: string, options: [string, string][], select: (v: string) => void) =>
    controls.push({ kind: "choice", icon: "activity", id: prefix + id, label, value, select,
      detail: options.find(([key]) => key === value)?.[1], options: options.map(([key, text]) => ({ id: key, label: text })) });
  const level = (id: string, label: string, value: number, min: number, max: number, unit: string, update: (v: number) => void) => {
    const set = (n: number) => { if (Number.isFinite(n)) update(Math.max(min, Math.min(max, min + Math.round(n)))); };
    controls.push({ kind: "level", icon: "activity", id: prefix + id, label, value: value - min, set,
      adjust: (d) => set(value - min + d), scale: { max: max - min, step: 1, text: (v) => (v + min) + unit } });
  };
  const buttons = (group: "power" | "fans", label: string, expected: number[], target: number[]) => {
    const game = ec.game;
    const saved = !!ec.saved?.[group];
    const dirty = String(expected) !== String(target);
    const status = pending === group ? t("Applying your choice…") : t("Global");
    if (!saved) action(group + "-apply", t("Apply") + " · " + label + (dirty ? " *" : ""), status,
      () => { if (dirty) apply({ group, expected, target }); });
    if (game) action(group + "-save", t("Save for this game") + " · " + label,
      pending === group ? t("Applying your choice…") : games.find((g) => g.id === game)?.name ?? game, () => apply({ group, expected, target, game }));
    if (saved || ec.undo?.[group]) action(group + "-undo", (saved ? t("Remove game profile") : t("Restore")) + " · " + label, saved ? t("Game profile") : t("Global"),
      () => apply({ group, expected, restore: true, game: saved ? game : undefined }));
  };

  if (ec.error) action("status", "MSI Claw", problem(ec.error));
  if (ec.model !== "Cg3em") return controls;
  choice("button", t("Control Center button"), binding,
    [["quick", "Quick Settings"], ["center", "MSI Center M"], ["off", t("Off")]], (value) => {
      if (value !== "quick" && value !== "center" && value !== "off") return;
      void patchAster({ clawButton: value }).catch(() => toast(t("Unavailable"), "warn")).finally(reload);
    });
  if (binding === "quick") {
    choice("mouse", t("MSI Center M button"), mouse ? "mouse" : "off",
      [["mouse", t("Mouse / controller")], ["off", t("Off")]], (value) => {
        if (value !== "mouse" && value !== "off") return;
        void patchAster({ clawMouse: value === "mouse" }).catch(() => toast(t("Unavailable"), "warn")).finally(reload);
      });
  }
  if (binding !== "off" && ec.buttonsReady === false)
    action("button-status", "MSI_Event", t("Button unavailable. Use the controller shortcut."));

  const modes: [string, string][] = [["1", "AI Engine · " + t("Automatic")], ["2", "Endurance"], ["6", t("Manual")]];
  if (power?.length === 3 && ec.power) {
    const [mode, pl1, pl2] = power;
    if (ec.writable && editablePower(power) && editablePower(ec.power)) {
      choice("mode", "MSI Claw", String(mode), modes, (v) => setPower(powerMode(power, Number(v), ec.power)));
      if (validPowerWatts(power)) {
        level("pl1", "PL1 · " + t("Manual"), pl1, 8, 35, " W", (v) => setPower(watts(power, 1, v)));
        level("pl2", "PL2 · " + t("Manual"), pl2, 10, 45, " W", (v) => setPower(watts(power, 2, v)));
      }
      buttons("power", "PL1 / PL2", ec.power, power);
    } else action("watts", "PL1 / PL2 · " + t("Read only"), (modes.find(([v]) => Number(v) === mode)?.[1] ?? "?") + " · " + pl1 + " / " + pl2 + " W");
  } else action("watts", "PL1 / PL2", t("Unavailable"));

  const fanLabel = t("Fan curve");
  if (fans?.length === 15 && ec.fans) {
    const editable = ec.writable && editableFans(fans);
    const current = ec.fans;
    if (editable) choice("fan-mode", fanLabel, String(fans[0]), [["0", t("Automatic")], ["1", t("Custom")]],
      (v) => setFans(v === "0" ? automaticFans(current, ec.autoFans) : customFans(fans)));
    else action("fan-mode", fanLabel + " · " + t("Read only"), fans[0] ? t("Custom") : t("Automatic"));
    const points: [string, string][] = fans.slice(1).map((v, i) => [String(i + 1),
      t("Fan") + " " + (i < 7 ? 1 : 2) + " · " + bands[i % 7] + " °C · " + v + "%"]);
    choice("point", t("Fan"), String(point), points, (v) => setPoint(Number(v)));
    if (editable) {
      if (fans[0] === 1) level("duty", points[point - 1][1].split(" · ").slice(0, 2).join(" · "), fans[point], point % 7 === 0 ? 84 : point % 7 === 6 ? 80 : 1, 100, "%",
        (v) => setFans(duty(fans, point, v)));
      buttons("fans", fanLabel, ec.fans, fans);
    }
  } else action("fans", fanLabel, t("Unavailable"));

  if (gpu) {
    const label = gpu.compatibility ? t("XeSS FG (compatibility)") : "XeSS FG";
    const option = (v: number) => v === 0 ? t("Automatic") : (v + 1) + "×";
    if (gpu.perApp || executable) {
      const options: [string, string][] = applications(games).map((file) => [file, file]);
      choice("application", label + " · " + t("Application"), executable, [["", t("Global")], ...options], setExecutable);
    }
    const options = multipliers(gpu.mask ?? 0);
    const value = gpu.value;
    if (value != null && options.length > 1 && options.includes(value)) {
      choice("intel", label, String(value), options.map((v) => [String(v), option(v)]),
        (v) => {
          if (v !== String(value)) apply({ group: "intel", expected: [value], target: [Number(v)], executable });
        });
      if (gpu.undo?.intel) action("intel-undo", t("Restore") + " · " + label, executable || t("Global"),
        () => apply({ group: "intel", expected: [value], restore: true, executable }));
    } else {
      const observed = gpu.error === "mask" && value != null && value >= 0 && value <= 3;
      action("intel-status", label + " · " + (observed ? option(value!) + " · " + t("Read only") : t("Unavailable")),
        [gpu.driver ?? "IGCL", observed ? t("Driver reports no multipliers") : gpu.error].filter(Boolean).join(" · "));
    }
  }
  return controls;
}
