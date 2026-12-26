use crate::state::{Ownership, TraySnapshot, UpdateState};
use tray_icon::menu::{CheckMenuItem, Menu, MenuId, MenuItem, PredefinedMenuItem};

pub const ID_UPDATE: &str = "update";
pub const ID_OPEN_WEB: &str = "open_web";
pub const ID_START: &str = "start";
pub const ID_STOP: &str = "stop";
pub const ID_RESTART: &str = "restart";
pub const ID_START_AT_LOGIN: &str = "start_at_login";
pub const ID_OPEN_DATA: &str = "open_data";
pub const ID_OPEN_LOGS: &str = "open_logs";
pub const ID_CHECK_UPDATES: &str = "check_updates";
pub const ID_QUIT: &str = "quit";

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct MenuModel {
    pub status_line: String,
    pub update_line: Option<String>,
    pub open_web_enabled: bool,
    pub start_enabled: bool,
    pub stop_enabled: bool,
    pub restart_enabled: bool,
    pub start_at_login_checked: bool,
    pub check_updates_label: String,
    pub check_updates_enabled: bool,
    pub quit_label: String,
    pub tooltip: String,
}

impl MenuModel {
    pub fn from_snapshot(s: &TraySnapshot) -> Self {
        let ver = s
            .version
            .as_deref()
            .map(|v| format!(" · v{v}"))
            .unwrap_or_default();

        let status_line = match s.ownership {
            Ownership::Service => format!("Running (Service) · :{}{} ", s.port, ver)
                .trim_end()
                .to_string(),
            Ownership::Tray => format!("Running (Tray) · :{}{} ", s.port, ver)
                .trim_end()
                .to_string(),
            Ownership::External => format!("Running (External) · :{}{} ", s.port, ver)
                .trim_end()
                .to_string(),
            Ownership::Stopped => format!("Stopped · :{}", s.port),
            Ownership::Conflict => format!("Port {} in use", s.port),
        };

        let is_running = matches!(
            s.ownership,
            Ownership::Service | Ownership::Tray | Ownership::External
        );

        let update_line = match &s.update {
            UpdateState::Available { version, .. } => {
                Some(format!("Update available: v{version} ↗"))
            }
            _ => None,
        };

        let check_updates_label = match &s.update {
            UpdateState::UpToDate { version, .. } => format!("Up to date (v{version})"),
            UpdateState::Failed { .. } => "Update check failed".to_string(),
            _ => "Check for Updates".to_string(),
        };

        let quit_label = if s.ownership == Ownership::Tray {
            "Quit TacitContext".to_string()
        } else {
            "Quit Tray".to_string()
        };

        let tooltip = if s.ownership == Ownership::Conflict
            && let Some(detail) = s.detail.as_deref()
        {
            format!("TacitContext — {detail}")
        } else {
            format!("TacitContext — {status_line}")
        };

        Self {
            status_line,
            update_line,
            open_web_enabled: is_running,
            start_enabled: s.ownership == Ownership::Stopped,
            stop_enabled: matches!(s.ownership, Ownership::Service | Ownership::Tray),
            restart_enabled: matches!(s.ownership, Ownership::Service | Ownership::Tray),
            start_at_login_checked: s.start_at_login(),
            check_updates_label,
            check_updates_enabled: is_running,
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
    start_item: MenuItem,
    stop_item: MenuItem,
    restart_item: MenuItem,
    start_at_login_item: CheckMenuItem,
    check_updates_item: MenuItem,
    quit_item: MenuItem,
}

impl TrayMenuWidgets {
    pub fn build(initial: &MenuModel) -> Result<Self, tray_icon::menu::Error> {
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
            "Open Web Console",
            initial.open_web_enabled,
            None,
        );
        let start_item =
            MenuItem::with_id(MenuId::new(ID_START), "Start", initial.start_enabled, None);
        let stop_item = MenuItem::with_id(MenuId::new(ID_STOP), "Stop", initial.stop_enabled, None);
        let restart_item = MenuItem::with_id(
            MenuId::new(ID_RESTART),
            "Restart",
            initial.restart_enabled,
            None,
        );
        let start_at_login_item = CheckMenuItem::with_id(
            MenuId::new(ID_START_AT_LOGIN),
            "Start at Login",
            true,
            initial.start_at_login_checked,
            None,
        );
        let open_data_item =
            MenuItem::with_id(MenuId::new(ID_OPEN_DATA), "Open Data Folder", true, None);
        let open_logs_item = MenuItem::with_id(MenuId::new(ID_OPEN_LOGS), "Open Logs", true, None);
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
        menu.append(&start_item)?;
        menu.append(&stop_item)?;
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
            start_item,
            stop_item,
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
        self.start_item.set_enabled(model.start_enabled);
        self.stop_item.set_enabled(model.stop_enabled);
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
            service_installed: ownership == Ownership::Service,
            tray_installed: ownership == Ownership::Service,
            update: UpdateState::Idle,
        }
    }

    #[test]
    fn maps_menu_labels_and_enablement_per_ownership() {
        let svc = MenuModel::from_snapshot(&sample(Ownership::Service));
        assert_eq!(svc.status_line, "Running (Service) · :18888 · v2.5.0");
        assert!(svc.open_web_enabled);
        assert!(!svc.start_enabled);
        assert!(svc.stop_enabled);
        assert!(svc.restart_enabled);
        assert!(svc.start_at_login_checked);
        assert_eq!(svc.quit_label, "Quit Tray");

        let tray = MenuModel::from_snapshot(&sample(Ownership::Tray));
        assert_eq!(tray.status_line, "Running (Tray) · :18888 · v2.5.0");
        assert!(tray.stop_enabled);
        assert!(tray.restart_enabled);
        assert_eq!(tray.quit_label, "Quit TacitContext");

        let ext = MenuModel::from_snapshot(&sample(Ownership::External));
        assert!(ext.open_web_enabled);
        assert!(!ext.stop_enabled);
        assert!(!ext.restart_enabled);
        assert_eq!(ext.quit_label, "Quit Tray");

        let stopped = MenuModel::from_snapshot(&sample(Ownership::Stopped));
        assert!(!stopped.open_web_enabled);
        assert!(stopped.start_enabled);
        assert!(!stopped.stop_enabled);
        assert!(!stopped.check_updates_enabled);

        let conflict = MenuModel::from_snapshot(&sample(Ownership::Conflict));
        assert_eq!(conflict.status_line, "Port 18888 in use");
        assert!(!conflict.open_web_enabled);
        assert!(!conflict.start_enabled);
    }

    #[test]
    fn maps_update_states_to_menu_text() {
        let mut s = sample(Ownership::Service);
        s.update = UpdateState::Available {
            version: "2.6.0".into(),
            url: "https://example.com".into(),
        };
        let m = MenuModel::from_snapshot(&s);
        assert_eq!(m.update_line.as_deref(), Some("Update available: v2.6.0 ↗"));

        s.update = UpdateState::UpToDate {
            version: "2.5.0".into(),
            until: Instant::now(),
        };
        assert_eq!(
            MenuModel::from_snapshot(&s).check_updates_label,
            "Up to date (v2.5.0)"
        );

        s.update = UpdateState::Failed {
            until: Instant::now(),
        };
        assert_eq!(
            MenuModel::from_snapshot(&s).check_updates_label,
            "Update check failed"
        );
    }
}
