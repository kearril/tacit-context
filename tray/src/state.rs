use crate::icons::IconBadge;
use std::path::Path;
use std::time::{Duration, Instant};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Ownership {
    Service,
    Tray,
    External,
    Stopped,
    Conflict,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum PendingAction {
    Starting,
    Stopping,
    Restarting,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ApiStatusInfo {
    pub version: String,
    pub home: String,
    pub pid: u32,
    pub managed: bool,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ProbeOutcome {
    Running(ApiStatusInfo),
    Stopped,
    Conflict(String),
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum UpdateState {
    Idle,
    Available { version: String, url: String },
    UpToDate { version: String, until: Instant },
    Failed { until: Instant },
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum UpdateNotice {
    Available {
        version: String,
        current: String,
        url: String,
    },
    UpToDate {
        version: String,
    },
    Failed,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct TraySnapshot {
    pub ownership: Ownership,
    pub port: u16,
    pub version: Option<String>,
    pub detail: Option<String>,
    pub pending: Option<PendingAction>,
    pub tray_installed: bool,
    pub update: UpdateState,
}

impl TraySnapshot {
    /// Start at Login strictly reflects whether the tray companion itself is registered for login autostart.
    pub fn start_at_login(&self) -> bool {
        self.tray_installed
    }

    pub fn icon_badge(&self) -> IconBadge {
        if self.ownership == Ownership::Conflict {
            return IconBadge::Conflict;
        }
        if matches!(self.update, UpdateState::Available { .. })
            && matches!(
                self.ownership,
                Ownership::Service | Ownership::Tray | Ownership::External
            )
        {
            return IconBadge::Update;
        }
        match self.ownership {
            Ownership::Service | Ownership::Tray | Ownership::External => IconBadge::Running,
            Ownership::Stopped => IconBadge::Stopped,
            Ownership::Conflict => IconBadge::Conflict,
        }
    }

    pub fn expire_transient_update(&mut self, now: Instant) {
        match self.update {
            UpdateState::UpToDate { until, .. } | UpdateState::Failed { until } if now >= until => {
                self.update = UpdateState::Idle;
            }
            _ => {}
        }
    }
}

/// Classifies the 5-state hybrid-attach ownership from an `/api/status` probe, the tray's own
/// `TACIT_HOME`, and the tray child process (if alive).
pub fn classify_ownership(
    probe: &ProbeOutcome,
    expected_home: &Path,
    child_pid: Option<u32>,
) -> (Ownership, Option<String>, Option<String>) {
    match probe {
        ProbeOutcome::Stopped => (Ownership::Stopped, None, None),
        ProbeOutcome::Conflict(detail) => (Ownership::Conflict, None, Some(detail.clone())),
        ProbeOutcome::Running(status) => {
            if !homes_equal(Path::new(&status.home), expected_home) {
                return (
                    Ownership::Conflict,
                    Some(status.version.clone()),
                    Some(format!("Port in use by another instance ({})", status.home)),
                );
            }
            // Tray ownership requires BOTH a live child handle AND a matching PID from /api/status.
            if let Some(pid) = child_pid
                && status.pid == pid
            {
                return (Ownership::Tray, Some(status.version.clone()), None);
            }
            if status.managed {
                (Ownership::Service, Some(status.version.clone()), None)
            } else {
                (Ownership::External, Some(status.version.clone()), None)
            }
        }
    }
}

/// Follows `config.yaml` port changes only when the old port is unreachable or after an explicit
/// action, preventing false disconnects when the user saves a new port before restarting.
pub fn select_next_port(
    current_port: u16,
    probe: &ProbeOutcome,
    explicit_refresh: bool,
    configured_port: Option<u16>,
) -> u16 {
    if !explicit_refresh && matches!(probe, ProbeOutcome::Running(_)) {
        return current_port;
    }
    configured_port.unwrap_or(current_port)
}

pub fn homes_equal(a: &Path, b: &Path) -> bool {
    let norm_a = normalize_home_string(a);
    let norm_b = normalize_home_string(b);
    if cfg!(target_os = "linux") {
        norm_a == norm_b
    } else {
        norm_a.eq_ignore_ascii_case(&norm_b)
    }
}

pub fn normalize_home_string(path: &Path) -> String {
    let canonical = path.canonicalize().unwrap_or_else(|_| path.to_path_buf());
    normalize_home_str(&canonical.to_string_lossy())
}

pub fn normalize_home_str(raw: &str) -> String {
    let slashed = raw.replace('\\', "/");
    // Strip Windows verbatim prefixes produced by std::fs::canonicalize (e.g. \\?\C:\... or \\?\UNC\srv\share).
    let stripped = if let Some(rest) = slashed.strip_prefix("//?/") {
        if rest
            .as_bytes()
            .get(..4)
            .is_some_and(|prefix| prefix.eq_ignore_ascii_case(b"UNC/"))
        {
            format!("//{}", &rest[4..])
        } else {
            rest.to_string()
        }
    } else {
        slashed
    };
    stripped.trim_end_matches('/').to_string()
}

/// Truncates `text` so its UTF-16 encoding plus a trailing null terminator fits within
/// `max_units_with_nul` code units without splitting surrogate pairs or UTF-8 scalar values.
pub fn truncate_utf16(text: &str, max_units_with_nul: usize) -> String {
    if max_units_with_nul <= 1 {
        return String::new();
    }
    let max_units = max_units_with_nul - 1;
    let total: usize = text.encode_utf16().count();
    if total <= max_units {
        return text.to_string();
    }
    let ellipsis = '…';
    let budget = max_units.saturating_sub(ellipsis.len_utf16());
    let mut used = 0;
    let mut out = String::new();
    for ch in text.chars() {
        let len = ch.len_utf16();
        if used + len > budget {
            break;
        }
        out.push(ch);
        used += len;
    }
    out.push(ellipsis);
    out
}

pub const TRANSIENT_UPDATE_DURATION: Duration = Duration::from_secs(15);

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn classifies_all_five_ownership_states_with_pid_guard() {
        let home = Path::new("/tmp/tacit-home");
        let running = |pid: u32, managed: bool, h: &str| {
            ProbeOutcome::Running(ApiStatusInfo {
                version: "2.5.0".into(),
                home: h.into(),
                pid,
                managed,
            })
        };

        assert_eq!(
            classify_ownership(&running(100, true, "/tmp/tacit-home"), home, None).0,
            Ownership::Service
        );
        assert_eq!(
            classify_ownership(&running(200, false, "/tmp/tacit-home"), home, Some(200)).0,
            Ownership::Tray
        );
        // Dead or mismatched child PID must not be classified as Tray.
        assert_eq!(
            classify_ownership(&running(300, false, "/tmp/tacit-home"), home, Some(200)).0,
            Ownership::External
        );
        assert_eq!(
            classify_ownership(&running(300, false, "/tmp/tacit-home"), home, None).0,
            Ownership::External
        );
        assert_eq!(
            classify_ownership(&running(400, true, "/tmp/other-home"), home, None).0,
            Ownership::Conflict
        );
        assert_eq!(
            classify_ownership(&ProbeOutcome::Stopped, home, None).0,
            Ownership::Stopped
        );
        assert_eq!(
            classify_ownership(&ProbeOutcome::Conflict("busy".into()), home, None).0,
            Ownership::Conflict
        );
    }

    #[test]
    fn start_at_login_reflects_only_tray_autostart() {
        let mut s = TraySnapshot {
            ownership: Ownership::Service,
            port: 18888,
            version: Some("2.5.1".into()),
            detail: None,
            pending: None,
            tray_installed: false,
            update: UpdateState::Idle,
        };
        assert!(!s.start_at_login());
        s.tray_installed = true;
        assert!(s.start_at_login());
    }

    #[test]
    fn icon_badge_priority_is_conflict_over_update_over_running_over_stopped() {
        let base = TraySnapshot {
            ownership: Ownership::Service,
            port: 18888,
            version: Some("2.5.0".into()),
            detail: None,
            pending: None,
            tray_installed: true,
            update: UpdateState::Available {
                version: "2.6.0".into(),
                url: "https://example.com".into(),
            },
        };
        assert_eq!(base.icon_badge(), IconBadge::Update);

        let mut conflict = base.clone();
        conflict.ownership = Ownership::Conflict;
        assert_eq!(conflict.icon_badge(), IconBadge::Conflict);

        let mut stopped = base.clone();
        stopped.ownership = Ownership::Stopped;
        assert_eq!(stopped.icon_badge(), IconBadge::Stopped);

        let mut running = base;
        running.update = UpdateState::Idle;
        assert_eq!(running.icon_badge(), IconBadge::Running);
    }

    #[test]
    fn port_following_waits_for_unreachable_or_explicit_refresh() {
        let running = ProbeOutcome::Running(ApiStatusInfo {
            version: "2.5.0".into(),
            home: "/tmp/h".into(),
            pid: 1,
            managed: true,
        });
        assert_eq!(select_next_port(18888, &running, false, Some(19999)), 18888);
        assert_eq!(select_next_port(18888, &running, true, Some(19999)), 19999);
        assert_eq!(
            select_next_port(18888, &ProbeOutcome::Stopped, false, Some(19999)),
            19999
        );
    }

    #[test]
    fn normalizes_windows_verbatim_prefixes_for_home_comparison() {
        assert_eq!(
            normalize_home_str(r"\\?\C:\Users\dev\.tacit\"),
            "C:/Users/dev/.tacit"
        );
        assert_eq!(
            normalize_home_str(r"C:\Users\dev\.tacit"),
            "C:/Users/dev/.tacit"
        );
        assert_eq!(
            normalize_home_str(r"\\?\UNC\server\share\.tacit"),
            "//server/share/.tacit"
        );
        assert_eq!(normalize_home_str(r"\\?\D:\记忆\.tacit"), "D:/记忆/.tacit");
    }

    #[test]
    fn truncates_tooltip_within_windows_utf16_limit_without_splitting_surrogates() {
        let long_ascii = "a".repeat(200);
        let truncated = truncate_utf16(&long_ascii, 128);
        assert!(truncated.encode_utf16().count() < 128);
        assert!(truncated.ends_with('…'));

        let emoji_heavy = "😀".repeat(80);
        let truncated_emoji = truncate_utf16(&emoji_heavy, 128);
        assert!(truncated_emoji.encode_utf16().count() < 128);
        assert!(truncated_emoji.ends_with('…'));

        assert_eq!(truncate_utf16("short", 128), "short");
    }
}
