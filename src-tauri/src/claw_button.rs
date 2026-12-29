// Fixed events from the CG3EM only. Each key gets its own repeat filter.
use std::time::{Duration, Instant};

#[derive(Clone, Copy, PartialEq, Debug)]
pub(super) enum Binding { Quick { mouse: bool }, Center, Off }

#[derive(Clone, Copy, PartialEq, Debug)]
pub(super) enum Action { Panel, Mouse }

impl Binding {
    pub(super) fn from_settings(panel: Option<&str>, mouse: Option<bool>) -> Self {
        match panel {
            None | Some("quick") => Self::Quick { mouse: mouse.unwrap_or(true) },
            Some("center") => Self::Center,
            _ => Self::Off,
        }
    }
}

#[derive(Default)]
pub(super) struct Buttons {
    quick: Option<Instant>,
    center: Option<Instant>,
}

impl Buttons {
    pub(super) fn press(&mut self, binding: Binding, key: &str, now: Instant) -> Option<Action> {
        let last = match key {
            "quick" => &mut self.quick,
            "center" => &mut self.center,
            _ => return None,
        };
        // One press can deliver a burst. A different key is never part of it.
        if last.replace(now).is_some_and(|then| now.duration_since(then) < Duration::from_millis(300)) {
            return None;
        }
        match (binding, key) {
            (Binding::Quick { .. }, "quick") | (Binding::Center, "center") => Some(Action::Panel),
            (Binding::Quick { mouse: true }, "center") => Some(Action::Mouse),
            _ => None,
        }
    }
}

// One short-lived request to the SDL loop. Never change a newly focused
// program because a WMI event was queued while the previous one was active.
pub(super) struct MouseRequest {
    pub(super) window: isize,
    pub(super) at: Instant,
}

impl MouseRequest {
    pub(super) fn matches(&self, window: isize, now: Instant) -> bool {
        window != 0 && window == self.window && now.duration_since(self.at) < Duration::from_millis(350)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use Action::*;
    #[test]
    fn separate_buttons_and_independent_debounce() {
        let start = Instant::now();
        let mut keys = Buttons::default();
        let binding = Binding::from_settings(None, None);
        let mut send = |ms, key| keys.press(binding, key, start + Duration::from_millis(ms));
        assert_eq!(send(0, "quick"), Some(Panel));
        assert_eq!(send(50, "center"), Some(Mouse));
        assert_eq!(send(60, "quick"), None);
        assert_eq!(send(270, "center"), None);
        assert_eq!(send(450, "center"), None);
        assert_eq!(send(800, "center"), Some(Mouse));
        assert_eq!(send(820, "quick"), Some(Panel));
    }

    #[test]
    fn preferences_never_assign_two_actions_to_one_key() {
        let press = |panel, mouse, key| Buttons::default().press(
            Binding::from_settings(panel, mouse), key, Instant::now());
        assert_eq!(press(Some("quick"), Some(false), "center"), None);
        assert_eq!(press(Some("quick"), Some(false), "quick"), Some(Panel));
        assert_eq!(press(Some("center"), Some(true), "center"), Some(Panel));
        assert_eq!(press(Some("center"), None, "quick"), None);
        for key in ["quick", "center", "ready", "listening", "unknown"] {
            assert_eq!(press(Some("off"), Some(true), key), None);
            assert_eq!(press(Some("unknown"), None, key), None);
        }
        assert_eq!(press(None, None, "unknown"), None);
    }

    #[test]
    fn stale_or_cross_window_requests_are_discarded() {
        let at = Instant::now();
        let event = MouseRequest { window: 10, at };
        assert!(event.matches(10, at + Duration::from_millis(12)));
        assert!(!event.matches(11, at));
        assert!(!event.matches(10, at + Duration::from_secs(1)));
        assert!(!MouseRequest { window: 0, at }.matches(0, at));
    }
}
