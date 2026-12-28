use crate::state::{Ownership, PendingAction, TraySnapshot, UpdateState, truncate_utf16};
use tray_icon::menu::{CheckMenuItem, Menu, MenuId, MenuItem, PredefinedMenuItem};

pub const ID_UPDATE: &str = "update";
pub const ID_OPEN_WEB: &str = "open_web";
pub const ID_TOGGLE_SERVICE: &str = "toggle_service";
pub const ID_START: &str = "start";
pub const ID_STOP: &str = "stop";
pub const ID_RESTART: &str = "restart";
pub const ID_START_AT_LOGIN: &str = "start_at_login";
pub const ID_OPEN_DATA: &str = "open_data";
pub const ID_OPEN_LOGS: &str = "open_logs";
pub const ID_CHECK_UPDATES: &str = "check_updates";
pub const ID_QUIT: &str = "quit";

pub const WINDOWS_TOOLTIP_MAX_UTF16: usize = 128;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ToggleAction {
    Start,
    Stop,
    Disabled,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Locale {
    Zh,
    En,
}

impl Locale {
    #[cfg(any(not(target_os = "windows"), test))]
    pub fn from_tag(tag: &str) -> Self {
        let trimmed = tag.trim();
        let lower = trimmed.to_ascii_lowercase();
        if lower == "zh"
            || lower.starts_with("zh-")
            || lower.starts_with("zh_")
            || lower.starts_with("zh.")
        {
            Self::Zh
        } else {
            Self::En
        }
    }
}

#[cfg(any(target_os = "linux", test))]
pub fn resolve_posix_locale(
    lc_all: Option<&str>,
    lc_messages: Option<&str>,
    lang: Option<&str>,
    language: Option<&str>,
) -> Locale {
    let primary = [lc_all, lc_messages, lang]
        .into_iter()
        .flatten()
        .map(str::trim)
        .find(|s| !s.is_empty());

    if let Some(p) = primary {
        let upper = p.to_ascii_uppercase();
        if upper == "C"
            || upper == "POSIX"
            || upper.starts_with("C.")
            || upper.starts_with("POSIX.")
        {
            return Locale::En;
        }
    }

    if let Some(first_lang) =
        language.and_then(|s| s.split(':').map(str::trim).find(|part| !part.is_empty()))
    {
        return Locale::from_tag(first_lang);
    }

    primary.map_or(Locale::En, Locale::from_tag)
}

pub struct Strings {
    pub running: &'static str,
    pub starting: &'static str,
    pub stopping: &'static str,
    pub restarting: &'static str,
    pub stopped: &'static str,
    pub conflict: &'static str,
    pub ownership_service: &'static str,
    pub ownership_tray: &'static str,
    pub ownership_external: &'static str,
    pub open_web: &'static str,
    pub start_service: &'static str,
    pub stop_service: &'static str,
    pub restart_service: &'static str,
    pub start_at_login: &'static str,
    pub open_data: &'static str,
    pub open_logs: &'static str,
    pub check_updates: &'static str,
    pub update_failed: &'static str,
    pub quit_app: &'static str,
    pub quit_tray: &'static str,
    pub alert_title: &'static str,
    #[cfg(target_os = "macos")]
    pub alert_open_release: &'static str,
    #[cfg(target_os = "macos")]
    pub alert_later: &'static str,
    #[cfg(target_os = "macos")]
    pub alert_ok: &'static str,
    pub alert_failed_body: &'static str,
}

pub fn strings(locale: Locale) -> &'static Strings {
    match locale {
        Locale::Zh => &ZH_STRINGS,
        Locale::En => &EN_STRINGS,
    }
}

const ZH_STRINGS: Strings = Strings {
    running: "运行中",
    starting: "正在启动…",
    stopping: "正在停止…",
    restarting: "正在重启…",
    stopped: "已停止",
    conflict: "端口被占用",
    ownership_service: "系统服务",
    ownership_tray: "托盘托管",
    ownership_external: "外部进程",
    open_web: "打开 Web 控制台",
    start_service: "启动服务",
    stop_service: "停止服务",
    restart_service: "重启服务",
    start_at_login: "开机自启",
    open_data: "打开数据目录",
    open_logs: "打开日志",
    check_updates: "检查更新",
    update_failed: "检查更新失败",
    quit_app: "退出 TacitContext",
    quit_tray: "退出托盘",
    alert_title: "TacitContext 更新",
    #[cfg(target_os = "macos")]
    alert_open_release: "打开下载页",
    #[cfg(target_os = "macos")]
    alert_later: "稍后",
    #[cfg(target_os = "macos")]
    alert_ok: "好",
    alert_failed_body: "检查更新失败，请确认网络或服务状态后重试。",
};

const EN_STRINGS: Strings = Strings {
    running: "Running",
    starting: "Starting…",
    stopping: "Stopping…",
    restarting: "Restarting…",
    stopped: "Stopped",
    conflict: "Port in use",
    ownership_service: "Service",
    ownership_tray: "Tray",
    ownership_external: "External",
    open_web: "Open Web Console",
    start_service: "Start Service",
    stop_service: "Stop Service",
    restart_service: "Restart Service",
    start_at_login: "Start at Login",
    open_data: "Open Data Folder",
    open_logs: "Open Logs",
    check_updates: "Check for Updates",
    update_failed: "Update check failed",
    quit_app: "Quit TacitContext",
    quit_tray: "Quit Tray",
    alert_title: "TacitContext Update",
    #[cfg(target_os = "macos")]
    alert_open_release: "Open Release Page",
    #[cfg(target_os = "macos")]
    alert_later: "Later",
    #[cfg(target_os = "macos")]
    alert_ok: "OK",
    alert_failed_body: "Failed to check for updates. Verify your network and try again.",
};

pub fn format_update_available(locale: Locale, version: &str) -> String {
    match locale {
        Locale::Zh => format!("发现新版本 v{version} ↗"),
        Locale::En => format!("Update available: v{version} ↗"),
    }
}

pub fn format_up_to_date(locale: Locale, version: &str) -> String {
    match locale {
        Locale::Zh => format!("已是最新版本 (v{version})"),
        Locale::En => format!("Up to date (v{version})"),
    }
}

pub fn format_alert_available(locale: Locale, version: &str, current: &str) -> String {
    match locale {
        Locale::Zh => {
            if current.is_empty() {
                format!("发现新版本 v{version}。")
            } else {
                format!("发现新版本 v{version}（当前 v{current}）。")
            }
        }
        Locale::En => {
            if current.is_empty() {
                format!("A new version (v{version}) is available.")
            } else {
                format!("A new version (v{version}) is available (current v{current}).")
            }
        }
    }
}

pub fn format_alert_up_to_date(locale: Locale, version: &str) -> String {
    match locale {
        Locale::Zh => format!("当前已是最新版本（v{version}）。"),
        Locale::En => format!("You are up to date (v{version})."),
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct MenuModel {
    pub status_line: String,
    pub update_line: Option<String>,
    pub open_web_enabled: bool,
    pub toggle_label: String,
    pub toggle_enabled: bool,
    pub toggle_action: ToggleAction,
    pub restart_enabled: bool,
    pub start_at_login_checked: bool,
    pub check_updates_label: String,
    pub check_updates_enabled: bool,
    pub quit_label: String,
    pub tooltip: String,
}

impl MenuModel {
    pub fn from_snapshot(s: &TraySnapshot, locale: Locale) -> Self {
        let t = strings(locale);
        let ver = s
            .version
            .as_deref()
            .map(|v| format!(" · v{v}"))
            .unwrap_or_default();

        let is_running = matches!(
            s.ownership,
            Ownership::Service | Ownership::Tray | Ownership::External
        );

        let status_line = match s.pending {
            Some(PendingAction::Starting) => t.starting.to_string(),
            Some(PendingAction::Stopping) => t.stopping.to_string(),
            Some(PendingAction::Restarting) => t.restarting.to_string(),
            None => match s.ownership {
                Ownership::Service | Ownership::Tray | Ownership::External => {
                    format!("{}{ver}", t.running)
                }
                Ownership::Stopped => t.stopped.to_string(),
                Ownership::Conflict => t.conflict.to_string(),
            },
        };

        let update_line = match &s.update {
            UpdateState::Available { version, .. } => {
                Some(format_update_available(locale, version))
            }
            _ => None,
        };

        let (toggle_label, toggle_enabled, toggle_action) = match s.pending {
            Some(PendingAction::Starting) => {
                (t.start_service.to_string(), false, ToggleAction::Disabled)
            }
            Some(PendingAction::Stopping | PendingAction::Restarting) => {
                (t.stop_service.to_string(), false, ToggleAction::Disabled)
            }
            None => match s.ownership {
                Ownership::Stopped => (t.start_service.to_string(), true, ToggleAction::Start),
                Ownership::Service | Ownership::Tray => {
                    (t.stop_service.to_string(), true, ToggleAction::Stop)
                }
                Ownership::External | Ownership::Conflict => {
                    (t.stop_service.to_string(), false, ToggleAction::Disabled)
                }
            },
        };

        let check_updates_label = match &s.update {
            UpdateState::UpToDate { version, .. } => format_up_to_date(locale, version),
            UpdateState::Failed { .. } => t.update_failed.to_string(),
            _ => t.check_updates.to_string(),
        };

        // Keep Quit semantics stable: only detach silently for external/legacy OS service processes.
        let quit_label = match s.ownership {
            Ownership::Service | Ownership::External | Ownership::Conflict => {
                t.quit_tray.to_string()
            }
            Ownership::Tray | Ownership::Stopped => t.quit_app.to_string(),
        };

        let raw_tooltip = match s.pending {
            Some(PendingAction::Starting) => format!("TacitContext — {} · :{}", t.starting, s.port),
            Some(PendingAction::Stopping) => format!("TacitContext — {} · :{}", t.stopping, s.port),
            Some(PendingAction::Restarting) => {
                format!("TacitContext — {} · :{}", t.restarting, s.port)
            }
            None => match s.ownership {
                Ownership::Conflict | Ownership::Stopped => {
                    if let Some(detail) = s.detail.as_deref() {
                        format!("TacitContext — {detail}")
                    } else {
                        let label = if s.ownership == Ownership::Conflict {
                            t.conflict
                        } else {
                            t.stopped
                        };
                        format!("TacitContext — {label} · :{}", s.port)
                    }
                }
                Ownership::Service => {
                    format!(
                        "TacitContext — {} ({}) · :{ver_port}{ver}",
                        t.running,
                        t.ownership_service,
                        ver_port = s.port
                    )
                }
                Ownership::Tray => {
                    format!(
                        "TacitContext — {} ({}) · :{ver_port}{ver}",
                        t.running,
                        t.ownership_tray,
                        ver_port = s.port
                    )
                }
                Ownership::External => {
                    format!(
                        "TacitContext — {} ({}) · :{ver_port}{ver}",
                        t.running,
                        t.ownership_external,
                        ver_port = s.port
                    )
                }
            },
        };
        let tooltip = if cfg!(target_os = "windows") {
            truncate_utf16(&raw_tooltip, WINDOWS_TOOLTIP_MAX_UTF16)
        } else {
            raw_tooltip
        };

        Self {
            status_line,
            update_line,
            open_web_enabled: is_running && s.pending.is_none(),
            toggle_label,
            toggle_enabled,
            toggle_action,
            restart_enabled: s.pending.is_none()
                && matches!(s.ownership, Ownership::Service | Ownership::Tray),
            start_at_login_checked: s.start_at_login(),
            check_updates_label,
            check_updates_enabled: is_running && s.pending.is_none(),
            quit_label,
            tooltip,
        }
    }
}

pub struct TrayMenuWidgets {
    pub menu: Menu,
    status_item: MenuItem,
    update_item: MenuItem,
    update_visible: bool,
    open_web_item: MenuItem,
    toggle_item: MenuItem,
    restart_item: MenuItem,
    start_at_login_item: CheckMenuItem,
    check_updates_item: MenuItem,
    quit_item: MenuItem,
}

impl TrayMenuWidgets {
    pub fn build(initial: &MenuModel, locale: Locale) -> Result<Self, tray_icon::menu::Error> {
        let t = strings(locale);
        let menu = Menu::new();
        let status_item = MenuItem::new(&initial.status_line, false, None);
        let update_item = MenuItem::with_id(
            MenuId::new(ID_UPDATE),
            initial.update_line.as_deref().unwrap_or(""),
            true,
            None,
        );
        let open_web_item = MenuItem::with_id(
            MenuId::new(ID_OPEN_WEB),
            t.open_web,
            initial.open_web_enabled,
            None,
        );
        let toggle_item = MenuItem::with_id(
            MenuId::new(ID_TOGGLE_SERVICE),
            &initial.toggle_label,
            initial.toggle_enabled,
            None,
        );
        let restart_item = MenuItem::with_id(
            MenuId::new(ID_RESTART),
            t.restart_service,
            initial.restart_enabled,
            None,
        );
        let start_at_login_item = CheckMenuItem::with_id(
            MenuId::new(ID_START_AT_LOGIN),
            t.start_at_login,
            true,
            initial.start_at_login_checked,
            None,
        );
        let open_data_item = MenuItem::with_id(MenuId::new(ID_OPEN_DATA), t.open_data, true, None);
        let open_logs_item = MenuItem::with_id(MenuId::new(ID_OPEN_LOGS), t.open_logs, true, None);
        let check_updates_item = MenuItem::with_id(
            MenuId::new(ID_CHECK_UPDATES),
            &initial.check_updates_label,
            initial.check_updates_enabled,
            None,
        );
        let quit_item = MenuItem::with_id(MenuId::new(ID_QUIT), &initial.quit_label, true, None);

        menu.append(&status_item)?;
        let update_visible = initial.update_line.is_some();
        if update_visible {
            menu.append(&update_item)?;
        }
        menu.append(&PredefinedMenuItem::separator())?;
        menu.append(&open_web_item)?;
        menu.append(&PredefinedMenuItem::separator())?;
        menu.append(&toggle_item)?;
        menu.append(&restart_item)?;
        menu.append(&start_at_login_item)?;
        menu.append(&PredefinedMenuItem::separator())?;
        menu.append(&open_data_item)?;
        menu.append(&open_logs_item)?;
        menu.append(&check_updates_item)?;
        menu.append(&PredefinedMenuItem::separator())?;
        menu.append(&quit_item)?;

        Ok(Self {
            menu,
            status_item,
            update_item,
            update_visible,
            open_web_item,
            toggle_item,
            restart_item,
            start_at_login_item,
            check_updates_item,
            quit_item,
        })
    }

    pub fn apply(&mut self, model: &MenuModel) {
        self.status_item.set_text(&model.status_line);
        match (&model.update_line, self.update_visible) {
            (Some(text), true) => self.update_item.set_text(text),
            (Some(text), false) => {
                self.update_item.set_text(text);
                if self.menu.insert(&self.update_item, 1).is_ok() {
                    self.update_visible = true;
                }
            }
            (None, true) => {
                if self.menu.remove(&self.update_item).is_ok() {
                    self.update_visible = false;
                }
            }
            (None, false) => {}
        }

        self.open_web_item.set_enabled(model.open_web_enabled);
        self.toggle_item.set_text(&model.toggle_label);
        self.toggle_item.set_enabled(model.toggle_enabled);
        self.restart_item.set_enabled(model.restart_enabled);
        self.start_at_login_item
            .set_checked(model.start_at_login_checked);
        self.check_updates_item.set_text(&model.check_updates_label);
        self.check_updates_item
            .set_enabled(model.check_updates_enabled);
        self.quit_item.set_text(&model.quit_label);
    }

    pub fn sync_start_at_login(&self, checked: bool) {
        self.start_at_login_item.set_checked(checked);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Instant;

    fn sample(ownership: Ownership) -> TraySnapshot {
        TraySnapshot {
            ownership,
            port: 18888,
            version: Some("2.5.0".into()),
            detail: None,
            pending: None,
            tray_installed: ownership == Ownership::Service,
            update: UpdateState::Idle,
        }
    }

    #[test]
    fn maps_menu_labels_and_enablement_per_ownership_in_english() {
        let svc = MenuModel::from_snapshot(&sample(Ownership::Service), Locale::En);
        assert_eq!(svc.status_line, "Running · v2.5.0");
        assert!(svc.tooltip.contains("Service"));
        assert!(svc.tooltip.contains(":18888"));
        assert!(svc.open_web_enabled);
        assert_eq!(svc.toggle_label, "Stop Service");
        assert!(svc.toggle_enabled);
        assert!(svc.restart_enabled);
        assert!(svc.start_at_login_checked);
        assert_eq!(svc.quit_label, "Quit Tray");

        let tray = MenuModel::from_snapshot(&sample(Ownership::Tray), Locale::En);
        assert_eq!(tray.status_line, "Running · v2.5.0");
        assert_eq!(tray.toggle_label, "Stop Service");
        assert!(tray.toggle_enabled);
        assert!(tray.restart_enabled);
        assert_eq!(tray.quit_label, "Quit TacitContext");

        let ext = MenuModel::from_snapshot(&sample(Ownership::External), Locale::En);
        assert!(ext.open_web_enabled);
        assert_eq!(ext.toggle_label, "Stop Service");
        assert!(!ext.toggle_enabled);
        assert!(!ext.restart_enabled);
        assert_eq!(ext.quit_label, "Quit Tray");

        let stopped = MenuModel::from_snapshot(&sample(Ownership::Stopped), Locale::En);
        assert_eq!(stopped.status_line, "Stopped");
        assert!(!stopped.open_web_enabled);
        assert_eq!(stopped.toggle_label, "Start Service");
        assert!(stopped.toggle_enabled);
        assert!(!stopped.check_updates_enabled);
        assert_eq!(stopped.quit_label, "Quit TacitContext");

        let conflict = MenuModel::from_snapshot(&sample(Ownership::Conflict), Locale::En);
        assert_eq!(conflict.status_line, "Port in use");
        assert!(!conflict.open_web_enabled);
        assert!(!conflict.toggle_enabled);
        assert_eq!(conflict.quit_label, "Quit Tray");
    }

    #[test]
    fn maps_pending_actions_to_disabled_transitional_state() {
        let mut s = sample(Ownership::Stopped);
        s.pending = Some(PendingAction::Starting);
        let starting = MenuModel::from_snapshot(&s, Locale::Zh);
        assert_eq!(starting.status_line, "正在启动…");
        assert!(!starting.toggle_enabled);
        assert!(!starting.restart_enabled);
        assert!(!starting.open_web_enabled);
        assert_eq!(starting.quit_label, "退出 TacitContext");

        let mut s2 = sample(Ownership::Tray);
        s2.pending = Some(PendingAction::Stopping);
        let stopping = MenuModel::from_snapshot(&s2, Locale::En);
        assert_eq!(stopping.status_line, "Stopping…");
        assert!(!stopping.toggle_enabled);
        assert!(!stopping.restart_enabled);
        assert!(!stopping.open_web_enabled);
        assert!(!stopping.check_updates_enabled);

        s2.pending = Some(PendingAction::Restarting);
        let restarting = MenuModel::from_snapshot(&s2, Locale::Zh);
        assert_eq!(restarting.status_line, "正在重启…");
        assert!(!restarting.toggle_enabled);
        assert!(!restarting.restart_enabled);
    }

    #[test]
    fn maps_menu_labels_and_update_states_in_chinese() {
        let mut s = sample(Ownership::Tray);
        s.update = UpdateState::Available {
            version: "2.6.0".into(),
            url: "https://example.com".into(),
        };
        let m = MenuModel::from_snapshot(&s, Locale::Zh);
        assert_eq!(m.status_line, "运行中 · v2.5.0");
        assert_eq!(m.update_line.as_deref(), Some("发现新版本 v2.6.0 ↗"));
        assert_eq!(m.toggle_label, "停止服务");
        assert_eq!(m.quit_label, "退出 TacitContext");

        s.update = UpdateState::UpToDate {
            version: "2.5.0".into(),
            until: Instant::now(),
        };
        assert_eq!(
            MenuModel::from_snapshot(&s, Locale::Zh).check_updates_label,
            "已是最新版本 (v2.5.0)"
        );

        s.update = UpdateState::Failed {
            until: Instant::now(),
        };
        assert_eq!(
            MenuModel::from_snapshot(&s, Locale::Zh).check_updates_label,
            "检查更新失败"
        );

        let stopped = MenuModel::from_snapshot(&sample(Ownership::Stopped), Locale::Zh);
        assert_eq!(stopped.status_line, "已停止");
        assert_eq!(stopped.toggle_label, "启动服务");
        assert_eq!(stopped.quit_label, "退出 TacitContext");
    }

    #[test]
    fn detects_locale_from_language_tags() {
        assert_eq!(Locale::from_tag("zh-Hans-CN"), Locale::Zh);
        assert_eq!(Locale::from_tag("zh_CN.UTF-8"), Locale::Zh);
        assert_eq!(Locale::from_tag("zh"), Locale::Zh);
        assert_eq!(Locale::from_tag("en-US"), Locale::En);
        assert_eq!(Locale::from_tag("ja-JP"), Locale::En);
        assert_eq!(Locale::from_tag("C"), Locale::En);
        assert_eq!(Locale::from_tag(""), Locale::En);
    }

    #[test]
    fn resolves_posix_locale_with_language_and_c_override() {
        assert_eq!(
            resolve_posix_locale(None, None, Some("en_US.UTF-8"), Some("zh_CN:zh:en_US")),
            Locale::Zh
        );
        assert_eq!(
            resolve_posix_locale(Some("C"), None, Some("zh_CN.UTF-8"), Some("zh_CN:zh")),
            Locale::En
        );
        assert_eq!(
            resolve_posix_locale(Some("POSIX"), None, Some("zh_CN.UTF-8"), None),
            Locale::En
        );
        assert_eq!(
            resolve_posix_locale(Some("C.UTF-8"), None, Some("zh_CN.UTF-8"), Some("zh_CN")),
            Locale::En
        );
        assert_eq!(
            resolve_posix_locale(None, Some("zh_CN.UTF-8"), Some("en_US.UTF-8"), None),
            Locale::Zh
        );
        assert_eq!(
            resolve_posix_locale(None, None, Some("en_US.UTF-8"), Some(":en_GB:zh_CN")),
            Locale::En
        );
    }

    #[test]
    fn stopped_tooltip_shows_detail_when_present() {
        let mut s = sample(Ownership::Stopped);
        s.detail = Some("`tacit init` failed: git not found".to_string());
        let model = MenuModel::from_snapshot(&s, Locale::En);
        assert_eq!(
            model.tooltip,
            "TacitContext — `tacit init` failed: git not found"
        );
    }
}
