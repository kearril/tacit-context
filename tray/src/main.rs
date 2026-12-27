#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod backend;
mod cli;
mod icons;
mod menu;
mod platform;
mod state;

use backend::{
    check_update, ensure_initialized, is_newer_version, open_folder_or_fallback, probe_status,
    query_service_registration, read_configured_port, resolve_tacit_cli, resolve_tacit_home,
    run_service_command, spawn_serve_child, stop_serve_child,
};
use cli::{CliAction, LaunchConfig, TrayLock, help_text, parse_args, version_line};
use menu::{
    ID_CHECK_UPDATES, ID_OPEN_DATA, ID_OPEN_LOGS, ID_OPEN_WEB, ID_QUIT, ID_RESTART, ID_START,
    ID_START_AT_LOGIN, ID_STOP, ID_UPDATE,
};
use platform::{UiMessage, run_event_loop};
use state::{
    Ownership, ProbeOutcome, TRANSIENT_UPDATE_DURATION, TraySnapshot, UpdateNotice, UpdateState,
    classify_ownership, select_next_port,
};
use std::collections::VecDeque;
use std::path::PathBuf;
use std::process::{Child, ExitCode};
use std::sync::mpsc::{self, Receiver, Sender};
use std::time::{Duration, Instant};

const POLL_INTERVAL: Duration = Duration::from_secs(4);
const INITIAL_UPDATE_DELAY: Duration = Duration::from_secs(30);
const UPDATE_POLL_INTERVAL: Duration = Duration::from_secs(6 * 60 * 60);

struct Controller {
    tacit_cli: PathBuf,
    tacit_home: PathBuf,
    no_autostart: bool,
    child: Option<Child>,
    snapshot: TraySnapshot,
    next_update_check: Instant,
    ui_tx: Sender<UiMessage>,
}

impl Drop for Controller {
    fn drop(&mut self) {
        if let Some(mut child) = self.child.take()
            && matches!(child.try_wait(), Ok(None))
        {
            stop_serve_child(&mut child, self.snapshot.port);
        }
    }
}

impl Controller {
    fn new(config: LaunchConfig, ui_tx: Sender<UiMessage>) -> Self {
        let tacit_home = resolve_tacit_home(config.home_override.as_deref());
        let tacit_cli = resolve_tacit_cli();
        let port = read_configured_port(&tacit_home);
        Self {
            tacit_cli,
            tacit_home,
            no_autostart: config.no_autostart,
            child: None,
            snapshot: TraySnapshot {
                ownership: Ownership::Stopped,
                port,
                version: None,
                detail: None,
                service_installed: false,
                tray_installed: false,
                update: UpdateState::Idle,
            },
            next_update_check: Instant::now() + INITIAL_UPDATE_DELAY,
            ui_tx,
        }
    }

    fn live_child_pid(&mut self) -> Option<u32> {
        if let Some(child) = self.child.as_mut() {
            match child.try_wait() {
                Ok(None) => return Some(child.id()),
                _ => self.child = None,
            }
        }
        None
    }

    fn refresh(&mut self, query_registration: bool, explicit_refresh: bool) {
        let prev_ownership = self.snapshot.ownership;
        let probe = probe_status(self.snapshot.port);

        let need_registration =
            query_registration || explicit_refresh || !matches!(probe, ProbeOutcome::Running(_));

        let configured_port = if need_registration {
            if let Some(reg) = query_service_registration(&self.tacit_cli, &self.tacit_home) {
                self.snapshot.service_installed = reg.service_installed;
                self.snapshot.tray_installed = reg.tray_installed;
                reg.port
            } else {
                Some(read_configured_port(&self.tacit_home))
            }
        } else {
            None
        };

        let next_port = select_next_port(
            self.snapshot.port,
            &probe,
            explicit_refresh,
            configured_port,
        );
        let final_probe = if next_port != self.snapshot.port {
            self.snapshot.port = next_port;
            probe_status(next_port)
        } else {
            probe
        };

        let child_pid = self.live_child_pid();
        let (ownership, version, detail) =
            classify_ownership(&final_probe, &self.tacit_home, child_pid);

        if ownership != prev_ownership
            && !need_registration
            && let Some(reg) = query_service_registration(&self.tacit_cli, &self.tacit_home)
        {
            self.snapshot.service_installed = reg.service_installed;
            self.snapshot.tray_installed = reg.tray_installed;
        }

        self.snapshot.ownership = ownership;
        self.snapshot.version = version;
        self.snapshot.detail = detail;
        self.snapshot.expire_transient_update(Instant::now());
        self.push_ui();
    }

    fn push_ui(&self) {
        let _ = self.ui_tx.send(UiMessage::Update(self.snapshot.clone()));
    }

    fn startup(&mut self) {
        self.refresh(true, true);
        if !self.no_autostart && self.snapshot.ownership == Ownership::Stopped {
            self.start_backend();
        }
    }

    fn start_backend(&mut self) {
        if self.snapshot.ownership != Ownership::Stopped {
            return;
        }
        if let Err(err) = ensure_initialized(&self.tacit_cli, &self.tacit_home) {
            self.snapshot.detail = Some(err);
            self.push_ui();
            return;
        }
        if self.snapshot.service_installed {
            run_service_command(&self.tacit_cli, &self.tacit_home, &["service", "start"]);
        } else {
            match spawn_serve_child(&self.tacit_cli, &self.tacit_home) {
                Ok(child) => self.child = Some(child),
                Err(_) => return,
            }
        }
        for _ in 0..25 {
            std::thread::sleep(Duration::from_millis(150));
            let probe = probe_status(self.snapshot.port);
            let child_pid = self.live_child_pid();
            let (ownership, version, detail) =
                classify_ownership(&probe, &self.tacit_home, child_pid);
            self.snapshot.ownership = ownership;
            self.snapshot.version = version;
            self.snapshot.detail = detail;
            self.push_ui();
            if matches!(ownership, Ownership::Service | Ownership::Tray) {
                break;
            }
        }
        self.refresh(true, true);
    }

    fn stop_backend(&mut self) {
        match self.snapshot.ownership {
            Ownership::Service => {
                run_service_command(&self.tacit_cli, &self.tacit_home, &["service", "stop"]);
            }
            Ownership::Tray => {
                if let Some(mut child) = self.child.take() {
                    stop_serve_child(&mut child, self.snapshot.port);
                }
            }
            _ => return,
        }
        self.refresh(true, true);
    }

    fn restart_backend(&mut self) {
        match self.snapshot.ownership {
            Ownership::Service => {
                run_service_command(&self.tacit_cli, &self.tacit_home, &["service", "restart"]);
            }
            Ownership::Tray => {
                if let Some(mut child) = self.child.take() {
                    stop_serve_child(&mut child, self.snapshot.port);
                }
                self.snapshot.ownership = Ownership::Stopped;
                self.start_backend();
                return;
            }
            _ => return,
        }
        self.refresh(true, true);
    }

    fn toggle_start_at_login(&mut self) {
        if self.snapshot.start_at_login() {
            let was_running_service = self.snapshot.ownership == Ownership::Service;
            run_service_command(&self.tacit_cli, &self.tacit_home, &["service", "uninstall"]);
            self.refresh(true, true);
            // Seamlessly hand back to a tray-owned child so unchecking Start at Login does not drop an active session.
            if was_running_service && self.snapshot.ownership == Ownership::Stopped {
                self.start_backend();
            }
        } else {
            match self.snapshot.ownership {
                Ownership::Tray => {
                    if let Some(mut child) = self.child.take() {
                        stop_serve_child(&mut child, self.snapshot.port);
                    }
                    let ok = run_service_command(
                        &self.tacit_cli,
                        &self.tacit_home,
                        &["service", "install", "--tray"],
                    );
                    self.refresh(true, true);
                    if !ok && self.snapshot.ownership == Ownership::Stopped {
                        self.start_backend();
                    }
                }
                Ownership::External => {
                    run_service_command(
                        &self.tacit_cli,
                        &self.tacit_home,
                        &["service", "install", "--tray", "--no-start"],
                    );
                    self.refresh(true, true);
                }
                _ => {
                    run_service_command(
                        &self.tacit_cli,
                        &self.tacit_home,
                        &["service", "install", "--tray"],
                    );
                    self.refresh(true, true);
                }
            }
        }
    }

    fn run_update_check(&mut self, manual: bool) -> Option<UpdateNotice> {
        if !matches!(
            self.snapshot.ownership,
            Ownership::Service | Ownership::Tray | Ownership::External
        ) {
            return None;
        }
        let current = self.snapshot.version.clone().unwrap_or_default();
        let mut manual_alert = None;
        match check_update(self.snapshot.port, manual) {
            Ok(release) => {
                if is_newer_version(&release.latest_version, &current) {
                    if manual {
                        manual_alert = Some(UpdateNotice::Available {
                            version: release.latest_version.clone(),
                            current: current.clone(),
                            url: release.release_url.clone(),
                        });
                    }
                    self.snapshot.update = UpdateState::Available {
                        version: release.latest_version,
                        url: release.release_url,
                    };
                } else if manual {
                    let display = if current.is_empty() {
                        release.latest_version
                    } else {
                        current
                    };
                    self.snapshot.update = UpdateState::UpToDate {
                        version: display.clone(),
                        until: Instant::now() + TRANSIENT_UPDATE_DURATION,
                    };
                    manual_alert = Some(UpdateNotice::UpToDate { version: display });
                } else if matches!(self.snapshot.update, UpdateState::Available { .. }) {
                    self.snapshot.update = UpdateState::Idle;
                }
            }
            Err(_) if manual => {
                self.snapshot.update = UpdateState::Failed {
                    until: Instant::now() + TRANSIENT_UPDATE_DURATION,
                };
                manual_alert = Some(UpdateNotice::Failed);
            }
            Err(_) => {}
        }
        self.next_update_check = Instant::now() + UPDATE_POLL_INTERVAL;
        self.push_ui();
        manual_alert
    }

    fn handle_menu(&mut self, id: &str) -> (bool, Option<UpdateNotice>) {
        match id {
            ID_OPEN_WEB => {
                let _ = open::that(format!("http://127.0.0.1:{}", self.snapshot.port));
            }
            ID_UPDATE => {
                if let UpdateState::Available { url, .. } = &self.snapshot.update {
                    let _ = open::that(url);
                }
            }
            ID_START => self.start_backend(),
            ID_STOP => self.stop_backend(),
            ID_RESTART => self.restart_backend(),
            ID_START_AT_LOGIN => self.toggle_start_at_login(),
            ID_OPEN_DATA => open_folder_or_fallback(&self.tacit_home, &self.tacit_home),
            ID_OPEN_LOGS => {
                open_folder_or_fallback(&self.tacit_home.join("logs"), &self.tacit_home)
            }
            ID_CHECK_UPDATES => return (true, self.run_update_check(true)),
            ID_QUIT => {
                if let Some(mut child) = self.child.take()
                    && matches!(child.try_wait(), Ok(None))
                {
                    stop_serve_child(&mut child, self.snapshot.port);
                }
                let _ = self.ui_tx.send(UiMessage::Quit);
                return (false, None);
            }
            _ => {}
        }
        (true, None)
    }

    fn run_loop(mut self, cmd_rx: Receiver<String>) {
        self.startup();
        let mut last_poll = Instant::now();
        let mut pending = VecDeque::new();

        loop {
            let next_cmd = if let Some(cmd) = pending.pop_front() {
                Ok(cmd)
            } else {
                let wait = POLL_INTERVAL
                    .checked_sub(last_poll.elapsed())
                    .unwrap_or(Duration::from_millis(50))
                    .min(Duration::from_millis(500));
                cmd_rx.recv_timeout(wait)
            };

            match next_cmd {
                Ok(id) => {
                    let (keep_running, alert) = self.handle_menu(&id);
                    if !keep_running {
                        return;
                    }
                    if id == ID_CHECK_UPDATES {
                        // Drop duplicate queued update checks and suppress the modal if Quit is already pending.
                        let mut quitting = false;
                        while let Ok(queued) = cmd_rx.try_recv() {
                            if queued == ID_CHECK_UPDATES {
                                continue;
                            }
                            if queued == ID_QUIT {
                                quitting = true;
                            }
                            pending.push_back(queued);
                        }
                        if !quitting && let Some(notice) = alert {
                            let _ = self.ui_tx.send(UiMessage::UpdateAlert(notice));
                        }
                    }
                    last_poll = Instant::now();
                }
                Err(mpsc::RecvTimeoutError::Timeout) => {
                    let now = Instant::now();
                    if last_poll.elapsed() >= POLL_INTERVAL {
                        self.refresh(false, false);
                        last_poll = now;
                    }
                    if now >= self.next_update_check {
                        let _ = self.run_update_check(false);
                    }
                }
                Err(mpsc::RecvTimeoutError::Disconnected) => return,
            }
        }
    }
}

fn main() -> ExitCode {
    let config = match parse_args(std::env::args().skip(1)) {
        Ok(CliAction::ShowVersion) => {
            platform::attach_parent_console();
            println!("{}", version_line());
            return ExitCode::SUCCESS;
        }
        Ok(CliAction::ShowHelp) => {
            platform::attach_parent_console();
            print!("{}", help_text());
            return ExitCode::SUCCESS;
        }
        Ok(CliAction::Run(cfg)) => cfg,
        Err(msg) => {
            platform::attach_parent_console();
            eprintln!("{msg}");
            return ExitCode::from(2);
        }
    };

    let tacit_home = resolve_tacit_home(config.home_override.as_deref());
    // Acquire the single-instance lock BEFORE initializing AppKit / TrayIcon so duplicate launches exit
    // silently without flashing a menu bar icon.
    let _lock = match TrayLock::try_acquire(&tacit_home) {
        Ok(Some(lock)) => lock,
        Ok(None) => return ExitCode::SUCCESS,
        Err(e) => {
            eprintln!("Failed to acquire tray lock: {e}");
            return ExitCode::FAILURE;
        }
    };

    let initial = TraySnapshot {
        ownership: Ownership::Stopped,
        port: read_configured_port(&tacit_home),
        version: None,
        detail: None,
        service_installed: false,
        tray_installed: false,
        update: UpdateState::Idle,
    };

    let (ui_tx, ui_rx) = mpsc::channel();
    let (cmd_tx, cmd_rx) = mpsc::channel();

    let controller = Controller::new(config, ui_tx);
    let worker = std::thread::spawn(move || controller.run_loop(cmd_rx));

    let loop_result = run_event_loop(initial, ui_rx, move |id| {
        let _ = cmd_tx.send(id);
    });

    let _ = worker.join();
    match loop_result {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            eprintln!("Tray error: {e}");
            ExitCode::FAILURE
        }
    }
}
