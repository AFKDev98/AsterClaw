//! MSI Claw. Only a verified product + board pair may reach the EC.
//! The .NET bridge independently checks identity and ranges in the task's process.
use crate::handheld::{board, Board};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use tauri::AppHandle;

#[cfg(any(windows, test))]
#[path = "claw_button.rs"]
mod button;

#[derive(Clone, Copy, Debug, PartialEq, Serialize)]
pub(crate) enum Model { Cg3em, A2vm, A1m, Unknown }

pub(crate) fn identify(product: &str, maker: &str, board: &str) -> Model {
    match product {
        "CLAW 8 EX AI+ CG3EM" if maker.starts_with("MICRO-STAR") && board == "MS-1T91" => Model::Cg3em,
        _ if product.split_whitespace().any(|id| id == "A2VM") => Model::A2vm,
        _ if product.split_whitespace().any(|id| id == "A1M") => Model::A1m,
        _ => Model::Unknown,
    }
}

#[derive(Clone, Copy, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "lowercase")]
pub(crate) enum Group { Power, Fans, Intel }

#[derive(Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(crate) struct Request {
    group: Group,
    expected: Option<Vec<u8>>,
    target: Option<Vec<u8>>,
    restore: bool,
    game: Option<String>,
    executable: Option<String>,
}

fn valid_power_watts(data: &[u8]) -> bool {
    matches!(data, [_, 8..=35, 10..=45]) && data[2] >= data[1] + 2
}

fn dormant_zero_power(data: &[u8]) -> bool {
    matches!(data, [1 | 2, 0, 0])
}

fn valid(group: Group, data: &[u8]) -> bool {
    match group {
        Group::Power => matches!(data.first(), Some(1 | 2 | 6))
            && (valid_power_watts(data) || dormant_zero_power(data)),
        Group::Fans => data.len() == 15 && data[0] <= 1 && data[1..].chunks_exact(7).all(|curve| {
            (data[0] == 0 || curve[0] > 0) && curve[1] > 0
                && curve[6] <= 100 && curve.windows(2).all(|pair| pair[0] <= pair[1])
                && (data[0] == 0 || (curve[5] >= 80 && curve[6] >= 84))
        }),
        Group::Intel => matches!(data, [0..=3]),
    }
}

fn power_reached(group: Group, actual: &[u8], target: &[u8]) -> bool {
    actual == target
        || (group == Group::Power && matches!(target.first(), Some(1 | 2))
            && actual.first() == target.first()
            && (dormant_zero_power(actual) || dormant_zero_power(target))
            && valid(group, actual))
}

#[tauri::command]
pub(crate) async fn claw_control(app: AppHandle, request: Request) -> Result<Value, String> {
    let Some(Board::Msi(model)) = board() else { return Ok(Value::Null) };
    if model != Model::Cg3em { return Ok(json!({ "model": model, "error": "model" })); }
    #[cfg(windows)]
    {
        tauri::async_runtime::spawn_blocking(move || win::control(&app, request))
            .await.map_err(|_| "bridge".to_owned())?.map_err(str::to_owned)
    }
    #[cfg(not(windows))]
    { let _ = (app, request); Ok(Value::Null) }
}

#[cfg(not(windows))]
pub(crate) fn game_changed(_: &AppHandle) {}

#[cfg(windows)]
pub(crate) use win::{game_changed, mouse_enabled, refresh, serve, sleep, start, stop, take_mouse, wake};

#[cfg(windows)]
mod win {
    use super::*;
    use crate::{gog_move, store::{write_whole, AppState}};
    use std::{
        collections::BTreeMap,
        io::{BufRead, BufReader, Write},
        os::windows::process::CommandExt,
        path::PathBuf,
        process::{Command, Stdio},
        sync::{atomic::{AtomicBool, AtomicU64, Ordering}, Mutex, OnceLock},
        time::Duration,
    };
    use tauri::{Emitter, Manager};
    use windows_sys::Win32::System::{Pipes::WaitNamedPipeW, RemoteDesktop::ProcessIdToSessionId, Threading::CREATE_NO_WINDOW};

    type Outcome<T> = Result<T, &'static str>;
    static APP: OnceLock<AppHandle> = OnceLock::new();
    static LOCK: Mutex<()> = Mutex::new(());
    static ASLEEP: AtomicBool = AtomicBool::new(false);
    static CLOSED: AtomicBool = AtomicBool::new(false);

    fn helper() -> Option<Command> {
        let path = std::env::current_exe().ok()?.parent()?.join("Claw").join("AsterClaw.exe");
        if !path.is_file() || (crate::install_trust::elevated() && !crate::install_trust::sealed_install(&path)) {
            return None;
        }
        let mut cmd = Command::new(&path);
        cmd.current_dir(path.parent()?).creation_flags(CREATE_NO_WINDOW)
            .stdin(Stdio::null()).stdout(Stdio::null()).stderr(Stdio::null());
        Some(cmd)
    }

    // Keep ownership of the child's stdin. Closing it also drops any read-only
    // elevated relay. Never hold the EC lock while waiting for an event.
    static BUTTON_CHILD: Mutex<Option<std::process::Child>> = Mutex::new(None);
    static LISTENING: AtomicBool = AtomicBool::new(false);
    static GENERATION: AtomicU64 = AtomicU64::new(0);

    static MOUSE: Mutex<Option<button::MouseRequest>> = Mutex::new(None);
    static MOUSE_ENABLED: AtomicBool = AtomicBool::new(false);

    pub(crate) fn mouse_enabled() -> bool {
        MOUSE_ENABLED.load(Ordering::Acquire) && LISTENING.load(Ordering::Acquire)
    }

    fn binding(app: &AppHandle) -> button::Binding {
        let state = app.state::<AppState>();
        let Ok(user) = state.user.lock() else { return button::Binding::Off };
        let settings = user.settings.aster.as_ref();
        button::Binding::from_settings(
            settings.and_then(|v| v.get("clawButton")).and_then(Value::as_str),
            settings.and_then(|v| v.get("clawMouse")).and_then(Value::as_bool),
        )
    }

    // The WMI worker never injects input. Only the ordinary Aster pad loop
    // can consume this request and decide whether the window is still valid.
    pub(crate) fn take_mouse(window: isize) -> bool {
        if !mouse_enabled() { return false; }
        let request = MOUSE.lock().unwrap_or_else(|e| e.into_inner()).take();
        request.is_some_and(|event| event.matches(window, std::time::Instant::now()))
    }

    fn stop_buttons() {
        let mut child = BUTTON_CHILD.lock().unwrap_or_else(|e| e.into_inner());
        GENERATION.fetch_add(1, Ordering::AcqRel);
        LISTENING.store(false, Ordering::Release);
        MOUSE.lock().unwrap_or_else(|e| e.into_inner()).take();
        if let Some(mut old) = child.take() {
            drop(old.stdin.take());
            let _ = old.kill();
            let _ = std::thread::Builder::new().name("claw-stop".into()).spawn(move || { let _ = old.wait(); });
        }
    }

    fn ensure_buttons(app: &AppHandle) {
        let keys = binding(app);
        let mouse = matches!(keys, button::Binding::Quick { mouse: true });
        if MOUSE_ENABLED.swap(mouse, Ordering::AcqRel) && !mouse {
            MOUSE.lock().unwrap_or_else(|e| e.into_inner()).take();
        }
        if keys == button::Binding::Off { return stop_buttons(); }
        let mut slot = BUTTON_CHILD.lock().unwrap_or_else(|e| e.into_inner());
        if slot.is_some() || ASLEEP.load(Ordering::Acquire) || CLOSED.load(Ordering::Acquire) { return; }
        let Some(mut command) = helper() else { return };
        let Ok(mut child) = command.arg("buttons").stdin(Stdio::piped()).stdout(Stdio::piped()).spawn() else { return };
        let Some(output) = child.stdout.take() else { let _ = child.kill(); let _ = child.wait(); return };
        let generation = GENERATION.fetch_add(1, Ordering::AcqRel) + 1;
        *slot = Some(child);
        drop(slot);
        let app = app.clone();
        let reader = std::thread::Builder::new().name("claw-buttons".into()).spawn(move || {
            let current = || GENERATION.load(Ordering::Acquire) == generation
                && !CLOSED.load(Ordering::Acquire) && !ASLEEP.load(Ordering::Acquire);
            let mut keys = button::Buttons::default();
            let mut requested = false;
            for line in BufReader::new(output).lines().map_while(Result::ok) {
                if !current() { return; }
                match line.as_str() {
                    "ready" if !requested => {
                        requested = true;
                        // WMI denied the ordinary subscription. Only use the existing trusted task.
                        if !matches!(gog_move::availability(), gog_move::Availability::Ready) { break; }
                        gog_move::run_task();
                    }
                    "listening" => {
                        LISTENING.store(true, Ordering::Release);
                        crate::log::info("Claw: MSI_Event listening");
                        refresh();
                    }
                    "quick" | "center" => {
                        crate::log::info(&format!("Claw: MSI_Event {line}"));
                        let at = std::time::Instant::now();
                        let window = unsafe { windows_sys::Win32::UI::WindowsAndMessaging::GetForegroundWindow() } as isize;
                        match keys.press(binding(&app), &line, at) {
                            Some(button::Action::Panel) if current() => crate::guide::claw_panel(&app),
                            Some(button::Action::Mouse) if window != 0 => {
                                let mut pending = MOUSE.lock().unwrap_or_else(|e| e.into_inner());
                                if current() { *pending = Some(button::MouseRequest { window, at }); }
                            }
                            _ => {}
                        }
                    }
                    _ => break,
                }
            }
            // Keep the failed slot until sleep/resume or an explicit off/on.
            // A missing WMI class must not cause a process spawn loop.
            let mut slot = BUTTON_CHILD.lock().unwrap_or_else(|e| e.into_inner());
            if !current() { return; }
            if let Some(child) = slot.as_mut() {
                drop(child.stdin.take());
                let _ = child.kill();
                let _ = child.wait();
            }
            LISTENING.store(false, Ordering::Release);
            MOUSE.lock().unwrap_or_else(|e| e.into_inner()).take();
            drop(slot);
            crate::log::warn("Claw: MSI_Event unavailable; use the controller shortcut");
            refresh();
        });
        if reader.is_err() { stop_buttons(); }
    }

    // Called only by the existing trusted setup task, including while it holds a game.
    // The bridge authenticates the pipe peer and permits only bounded EC requests and the fixed event relay.
    pub(crate) fn serve() -> bool {
        if board() != Some(Board::Msi(Model::Cg3em)) { return false; }
        let mut session = 0;
        if unsafe { ProcessIdToSessionId(std::process::id(), &mut session) } == 0 { return false; }
        let pipe: Vec<u16> = format!(r"\\.\pipe\Aster.Claw.{session}").encode_utf16().chain([0]).collect();
        if unsafe { WaitNamedPipeW(pipe.as_ptr(), 1) } == 0 { return false; }
        let Some(mut cmd) = helper() else { return false };
        cmd.arg("serve").status().is_ok_and(|s| s.success())
    }

    fn call(payload: &Value, task: bool) -> Outcome<Value> {
        let mut child = helper().ok_or("bridge")?.arg(if task { "ask" } else { "direct" })
            .stdin(Stdio::piped()).stdout(Stdio::piped()).spawn().map_err(|_| "bridge")?;
        writeln!(child.stdin.take().ok_or("bridge")?, "{payload}").map_err(|_| "bridge")?;
        let mut lines = BufReader::new(child.stdout.take().ok_or("bridge")?).lines();
        if task {
            if lines.next().and_then(Result::ok).as_deref() != Some("ready") { return Err("rights"); }
            // A task already running for another reason also checks this pipe.
            gog_move::run_task();
        }
        let line = lines.next().and_then(Result::ok).ok_or("bridge")?;
        if !child.wait().is_ok_and(|status| status.success()) { return Err("bridge"); }
        serde_json::from_str(&line).map_err(|_| "bridge")
    }

    fn transact(group: Group, exe: &str, change: Option<(&[u8], &[u8])>) -> Outcome<Value> {
        if ASLEEP.load(Ordering::Acquire) { return Err("sleep"); }
        let mut payload = json!({ "kind": group, "app": exe });
        if let Some((before, after)) = change {
            if !valid(group, before) || !valid(group, after) { return Err("invalid"); }
            payload["expected"] = json!(before);
            payload["target"] = json!(after);
        } else if group != Group::Intel {
            payload["kind"] = json!("read");
        }
        let task = group != Group::Intel && !crate::install_trust::elevated()
            && matches!(gog_move::availability(), gog_move::Availability::Ready);
        match call(&payload, task) {
            // A timed out write might have reached the device. Never retry a write.
            Err(_) if task && change.is_none() => call(&payload, false),
            answer => answer,
        }
    }

    #[derive(Serialize, Deserialize, Clone)]
    struct Applied {
        before: Vec<u8>,
        written: Vec<u8>,
        game: Option<String>,
    }

    // Separate from the normal settings so an older settings window can't erase the undo record.
    #[derive(Clone, Default, Serialize, Deserialize)]
    struct Book {
        originals: BTreeMap<String, Applied>,
        sessions: BTreeMap<String, Applied>,
        profiles: BTreeMap<String, BTreeMap<String, Vec<u8>>>,
    }

    fn path(app: &AppHandle) -> PathBuf { app.state::<AppState>().dir().join("claw-cg3em.json") }

    impl Book {
        fn load(app: &AppHandle) -> Outcome<Self> {
            match std::fs::read(path(app)) {
                Ok(data) => serde_json::from_slice(&data).map_err(|_| "file"),
                Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(Self::default()),
                Err(_) => Err("file"),
            }
        }

        fn save(&self, app: &AppHandle) -> Outcome<()> {
            let bytes = serde_json::to_vec(self).map_err(|_| "file")?;
            write_whole(&path(app), &bytes).map_err(|_| "file")
        }
    }

    fn active(app: &AppHandle) -> Option<String> {
        let state = app.state::<AppState>();
        let games = state.running.lock().ok()?;
        games.iter().filter(|r| r.detected && !r.id.starts_with("app:"))
            .max_by_key(|r| r.started_at).map(|r| r.id.clone())
    }

    fn key(group: Group, exe: &str) -> String {
        match group {
            Group::Power => "power".into(),
            Group::Fans => "fans".into(),
            Group::Intel => format!("intel:{}", exe.to_ascii_lowercase()),
        }
    }

    fn reading(state: &Value, group: Group) -> Option<Vec<u8>> {
        let data = match group {
            Group::Intel if state["mask"].as_u64()? > 0 => vec![u8::try_from(state["value"].as_u64()?).ok()?],
            Group::Intel => return None,
            _ => serde_json::from_value(state.get(key(group, ""))?.clone()).ok()?,
        };
        valid(group, &data).then_some(data)
    }

    fn annotate(state: &mut Value, book: &Book, game: Option<&str>, exe: &str) {
        state["model"] = json!(Model::Cg3em);
        state["buttonsReady"] = json!(LISTENING.load(Ordering::Acquire));
        state["game"] = json!(game);
        for group in [Group::Power, Group::Fans, Group::Intel] {
            let k = key(group, exe);
            let name = if group == Group::Intel { "intel".into() } else { k.clone() };
            let record = book.sessions.get(&k).or_else(|| book.originals.get(&k));
            let undo = record.is_some_and(|r| reading(state, group).as_ref() == Some(&r.written));
            if group == Group::Fans && undo {
                if let Some(r) = record.filter(|r| valid(group, &r.before) && r.before[0] == 0) {
                    state["autoFans"] = json!(r.before);
                }
            }
            state["undo"][&name] = json!(undo);
            state["saved"][&name] = json!(game.and_then(|id| book.profiles.get(id)).is_some_and(|p| p.contains_key(&k)));
        }
    }

    pub(super) fn control(app: &AppHandle, r: Request) -> Outcome<Value> {
        if APP.get().is_none() || crate::isolated_data_dir().is_some() { return Err("rights"); }
        let _lock = LOCK.lock().map_err(|_| "busy")?;
        if CLOSED.load(Ordering::Acquire) { return Err("busy"); }
        let group = r.group;
        if group == Group::Power { ensure_buttons(app); }
        let exe = r.executable.as_deref().unwrap_or("");
        if exe.len() > 127 || (!exe.is_empty() && group != Group::Intel) { return Err("invalid"); }
        let mut book = Book::load(app)?;
        let game = active(app);
        let mut state = transact(group, exe, None)?;
        let k = key(group, exe);
        if r.restore || r.target.is_some() {
            if group == Group::Intel && r.game.is_some() { return Err("invalid"); }
            if r.game.is_some() && r.game != game { return Err("stale"); }
            // A program or firmware may already have taken over. In that case
            // removing the saved game preference must not write any hardware.
            if let Some(id) = r.game.as_ref().filter(|_| r.restore) {
                let owned = book.sessions.get(&k).is_some_and(|a|
                    a.game.as_ref() == Some(id) && reading(&state, group).as_ref() == Some(&a.written));
                if !owned && reading(&state, group).is_some() {
                    if let Some(profile) = book.profiles.get_mut(id) { profile.remove(&k); }
                    if book.sessions.get(&k).is_some_and(|a| a.game.as_ref() == Some(id)) {
                        book.sessions.remove(&k);
                    }
                    book.save(app)?;
                    let _ = app.emit("aster:claw", ());
                    annotate(&mut state, &book, game.as_deref(), exe);
                    return Ok(state);
                }
            }
            if state["error"] == "busy" { return Err("busy"); }
            if group != Group::Intel && state["writable"] != true { return Err("rights"); }
            let now = reading(&state, group).ok_or("invalid")?;
            if r.expected.as_ref() != Some(&now) { return Err("stale"); }
            let session = r.game.is_some();
            if !session && book.sessions.contains_key(&k) { return Err("profile"); }
            let previous = book.clone();
            let records = if session { &mut book.sessions } else { &mut book.originals };
            if session && records.get(&k).is_some_and(|a| a.game != r.game) { return Err("stale"); }
            let old = records.get(&k).filter(|a| a.written == now && a.game == r.game);
            let original = old.map(|a| a.before.clone()).unwrap_or_else(|| now.clone());
            let target = if r.restore { old.ok_or("stale")?.before.clone() } else { r.target.ok_or("invalid")? };
            if !valid(group, &target) { return Err("invalid"); }
            if group == Group::Intel && state["mask"].as_u64().unwrap_or(0) & (1u64 << target[0]) == 0 {
                return Err("invalid");
            }
            records.insert(k.clone(), Applied { before: original, written: target.clone(), game: r.game.clone() });
            book.save(app)?;
            let mut committed = target.clone();
            if now != target {
                let write = transact(group, exe, Some((&now, &target)));
                // A failed SET can also mean the driver kept the old value.
                // Re-read that exact scope once without issuing a second SET.
                // Keep the earlier undo record if the setting did not move.
                if group == Group::Intel && write.as_ref().ok().and_then(|s| reading(s, group)).as_ref() != Some(&target) {
                    let checked = transact(group, exe, None).ok().and_then(|s| reading(&s, group));
                    if checked.as_ref() == Some(&now) {
                        previous.save(app)?;
                        return Err("intelRejected");
                    }
                    return Err("intelUnconfirmed");
                }
                state = write?;
                let actual = reading(&state, group);
                if !actual.as_deref().is_some_and(|a| power_reached(group, a, &target)) {
                    if actual.as_ref() == Some(&now) { previous.save(app)?; }
                    return Err(match state["error"].as_str() {
                        Some("reverted") => "reverted",
                        Some("busy") => "busy",
                        _ => "partial",
                    });
                }
                if let Some(actual) = actual {
                    committed = actual;
                    if let Some(entry) = (if session { &mut book.sessions } else { &mut book.originals }).get_mut(&k) {
                        entry.written = committed.clone();
                    }
                }
            }
            if let Some(id) = r.game {
                let profile = book.profiles.entry(id).or_default();
                if r.restore { profile.remove(&k); } else { profile.insert(k.clone(), committed); }
            }
            if r.restore {
                if session { book.sessions.remove(&k); } else { book.originals.remove(&k); }
            }
            book.save(app)?;
            let _ = app.emit("aster:claw", ());
        }
        annotate(&mut state, &book, game.as_deref(), exe);
        Ok(state)
    }

    // Only on session transitions. A changed value belongs to the firmware or another program.
    fn sync(app: &AppHandle, closing: bool) -> Outcome<()> {
        let _lock = LOCK.lock().map_err(|_| "busy")?;
        if !closing && CLOSED.load(Ordering::Acquire) { return Ok(()); }
        let mut book = Book::load(app)?;
        let game = if closing { None } else { active(app) };
        for group in [Group::Power, Group::Fans] {
            let k = key(group, "");
            let old = book.sessions.get(&k).cloned();
            if old.as_ref().is_some_and(|a| a.game == game) { continue; }
            let next = game.as_ref().and_then(|id| book.profiles.get(id)).and_then(|p| p.get(&k)).cloned();
            if old.is_none() && next.is_none() { continue; }
            let state = transact(group, "", None)?;
            if state["writable"] != true { return Err("rights"); }
            let now = reading(&state, group).ok_or("invalid")?;
            if old.as_ref().is_some_and(|a| a.written != now) {
                book.sessions.remove(&k);
                book.save(app)?;
                continue;
            }
            let before = old.map(|a| a.before).unwrap_or_else(|| now.clone());
            let target = next.clone().unwrap_or_else(|| before.clone());
            if !valid(group, &target) { return Err("invalid"); }
            let previous = book.clone();
            if next.is_some() {
                book.sessions.insert(k.clone(), Applied { before, written: target.clone(), game: game.clone() });
                book.save(app)?;
            }
            if now != target {
                let after = transact(group, "", Some((&now, &target)))?;
                let actual = reading(&after, group);
                if !actual.as_deref().is_some_and(|a| power_reached(group, a, &target)) {
                    if actual.as_ref() == Some(&now) { previous.save(app)?; }
                    return Err("partial");
                }
                if let Some(actual) = actual.filter(|_| next.is_some()) {
                    if let Some(entry) = book.sessions.get_mut(&k) { entry.written = actual; }
                    book.save(app)?;
                }
            }
            if next.is_none() {
                book.sessions.remove(&k);
                book.save(app)?;
            }
        }
        Ok(())
    }

    pub(crate) fn game_changed(app: &AppHandle) {
        if APP.get().is_none() { return; }
        if !path(app).exists() { return refresh(); }
        let app = app.clone();
        tauri::async_runtime::spawn_blocking(move || {
            if let Err(e) = sync(&app, false) { crate::log::warn(&format!("Claw profile: {e}")); }
            refresh();
        });
    }

    pub(crate) fn start(app: &AppHandle) {
        if crate::isolated_data_dir().is_some() { return; }
        let _ = APP.set(app.clone());
        let owner = app.clone();
        std::thread::spawn(move || ensure_buttons(&owner));
        game_changed(app);
    }

    pub(crate) fn refresh() {
        if let Some(app) = APP.get() { let _ = app.emit("aster:claw", ()); }
    }

    pub(crate) fn sleep() { ASLEEP.store(true, Ordering::Release); stop_buttons(); }

    pub(crate) fn wake() {
        ASLEEP.store(false, Ordering::Release);
        if let Some(app) = APP.get() {
            std::thread::spawn(move || {
                std::thread::sleep(Duration::from_secs(3));
                ensure_buttons(app);
                game_changed(app);
                refresh();
            });
        }
    }

    pub(crate) fn stop() {
        CLOSED.store(true, Ordering::Release);
        stop_buttons();
        if let Some(app) = APP.get() {
            let (done, wait) = std::sync::mpsc::channel();
            std::thread::spawn(move || { let _ = done.send(sync(app, true)); });
            if !matches!(wait.recv_timeout(Duration::from_secs(3)), Ok(Ok(()))) {
                crate::log::warn("Claw: pending game profile restore at next start");
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_a_matching_board_can_reach_the_ec() {
        let ex = "CLAW 8 EX AI+ CG3EM";
        assert_eq!(identify(ex, "MICRO-STAR", "MS-1T91"), Model::Cg3em);
        assert_eq!(identify(ex, "MICRO-STAR", "MS-1T910"), Model::Unknown);
        assert_eq!(identify(ex, "", "MS-1T91"), Model::Unknown);
        assert_eq!(identify("CLAW 8 AI+ A2VM", "MICRO-STAR", "MS-1T91"), Model::A2vm);
        assert_eq!(identify("CLAW A1M", "", ""), Model::A1m);
        assert_eq!(identify("CLAW", "", ""), Model::Unknown);
    }

    #[test]
    fn cg3em_idle_zero_is_only_valid_in_inactive_tables() {
        let mut fans = [0, 0, 60, 64, 68, 74, 80, 84, 0, 60, 64, 68, 74, 80, 84];
        assert!(valid(Group::Power, &[6, 8, 10]));
        assert!(valid(Group::Fans, &fans));
        fans[0] = 1;
        assert!(!valid(Group::Fans, &fans));
        fans[1] = 60;
        assert!(!valid(Group::Fans, &fans));
        fans[8] = 60;
        assert!(valid(Group::Fans, &fans));
        fans[..3].fill(0);
        assert!(!valid(Group::Fans, &fans));
    }

    #[test]
    fn invalid_or_truncated_requests_are_rejected() {
        assert!(valid(Group::Power, &[6, 35, 45]));
        assert!(valid(Group::Power, &[1, 0, 0]));
        assert!(valid(Group::Power, &[2, 0, 0]));
        assert!(power_reached(Group::Power, &[1, 0, 0], &[1, 14, 16]));
        assert!(power_reached(Group::Power, &[1, 14, 16], &[1, 0, 0]));
        assert!(!power_reached(Group::Power, &[2, 0, 0], &[1, 0, 0]));
        assert!(!power_reached(Group::Power, &[6, 8, 10], &[6, 14, 16]));
        for p in [[6, 0, 0], [6, 35, 36], [0, 8, 10], [0, 0, 0], [1, 0, 10], [2, 8, 0], [6, 7, 45], [6, 36, 45], [1, 20, 46]] {
            assert!(!valid(Group::Power, &p));
        }
        assert!(!valid(Group::Fans, &[0; 15]));
        assert!(!valid(Group::Fans, &[1; 14]));
        assert!(!valid(Group::Intel, &[4]));
    }
}
