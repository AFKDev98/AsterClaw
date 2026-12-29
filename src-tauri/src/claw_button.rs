// Fixed events from the CG3EM only. View+Menu, Home and keyboard input remain
// with Aster's normal gesture recognizer.
use std::time::{Duration, Instant};

pub(super) fn selected(preference: Option<&str>, event: &str) -> bool {
    matches!((preference.unwrap_or("quick"), event), ("quick", "quick") | ("center", "center"))
}

#[derive(Default)]
pub(super) struct Press(Option<Instant>);

impl Press {
    pub(super) fn accept(&mut self, now: Instant) -> bool {
        // A release/repeat in the same burst must not close the new panel.
        let preceding = self.0.replace(now);
        !preceding.is_some_and(|then| now.duration_since(then) < Duration::from_millis(300))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_the_bound_key_is_home() {
        assert!(selected(None, "quick"));
        assert!(!selected(None, "center"));
        assert!(selected(Some("center"), "center"));
        assert!(!selected(Some("center"), "quick"));
        for key in ["quick", "center", "ready", "listening", "unknown"] {
            assert!(!selected(Some("off"), key));
            assert!(!selected(Some("unknown"), key));
        }
    }

    #[test]
    fn repeat_burst_then_distinct_press() {
        let start = Instant::now();
        let mut press = Press::default();
        for (ms, expected) in [(0, true), (50, false), (270, false), (450, false), (800, true)] {
            assert_eq!(press.accept(start + Duration::from_millis(ms)), expected);
        }
    }
}
