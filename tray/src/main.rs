#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod backend;
mod cli;
mod icons;
mod menu;
mod platform;
mod state;

use backend::{
    check_update, ensure_initialized, is_newer_version, open_folder_or_fallback, probe_status,
    query_tray_autostart, read_configured_port, record_tray_error, resolve_tacit_cli,
    resolve_tacit_home, run_service_command, set_tray_autostart, spawn_serve_child,
    stable_tray_guid, stop_serve_child,
};
use cli::{CliAction, LaunchConfig, TrayLock, help_text, parse_args, version_line};
use menu::{
    ID_CHECK_UPDATES, ID_OPEN_DATA, ID_OPEN_LOGS, ID_OPEN_WEB, ID_QUIT, ID_RESTART, ID_START,
    ID_START_AT_LOGIN, ID_STOP, ID_UPDATE,
};
use platform::{UiMessage, run_event_loop};
use state::{
    Ownership, PendingAction, ProbeOutcome, TRANSIENT_UPDATE_DURATION, TraySnapshot, UpdateNotice,
    UpdateState, classify_ownership, select_next_port,
};
use std::collections::VecDeque;
use std::path::PathBuf;
use std::process::{Child, ExitCode};
use std::sync::mpsc::{self, Receiver, Sender};
use std::time::{Duration, Instant};

const POLL_INTERVAL: Duration = Duration::from_secs(4);
const START_TIMEOUT: Duration = Duration::from_secs(12);
const START_POLL_INTERVAL: Duration = Duration::from_millis(100);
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
    fn new(
        config: LaunchConfig,
        tacit_home: PathBuf,
        initial: TraySnapshot,
        ui_tx: Sender<UiMessage>,
    ) -> Self {
        let tacit_cli = resolve_tacit_cli();
        Self {
            tacit_cli,
            tacit_home,
            no_autostart: config.no_autostart,
            child: None,
            snapshot: initial,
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

    fn refresh(&mut self, explicit_refresh: bool) {
        let probe = probe_status(self.snapshot.port);
        let configured_port = if explicit_refresh || !matches!(probe, ProbeOutcome::Running(_)) {
            Some(read_configured_port(&self.tacit_home))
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

        if explicit_refresh {
            self.snapshot.tray_installed = query_tray_autostart();
        }

        let child_pid = self.live_child_pid();
        let (ownership, version, detail) =
            classify_ownership(&final_probe, &self.tacit_home, child_pid);

        self.snapshot.ownership = ownership;
        self.snapshot.version = version;
        self.snapshot.detail = detail;
        self.snapshot.expire_transient_update(Instant::now());
        self.push_ui();
    }

    fn push_ui(&self) {
        let _ = self.ui_tx.send(UiMessage::Update(self.snapshot.clone()));
    }

    fn report_error(&mut self, message: String) {
        self.snapshot.detail = Some(message.clone());
        self.push_ui();
        let _ = self.ui_tx.send(UiMessage::ErrorAlert(message));
    }

    fn startup(&mut self) {
        if !self.no_autostart && self.snapshot.ownership == Ownership::Stopped {
            self.start_backend();
        }
    }

    fn start_backend(&mut self) {
        self.start_backend_with_pending(PendingAction::Starting);
    }

    fn start_backend_with_pending(&mut self, pending: PendingAction) {
        if self.snapshot.ownership != Ownership::Stopped {
            return;
        }
        self.snapshot.pending = Some(pending);
        self.snapshot.detail = None;
        self.push_ui();

        if let Err(err) = ensure_initialized(&self.tacit_cli, &self.tacit_home) {
            self.snapshot.pending = None;
            self.report_error(err);
            return;
        }

        let port = read_configured_port(&self.tacit_home);
        self.snapshot.port = port;

        match spawn_serve_child(&self.tacit_cli, &self.tacit_home) {
            Ok(child) => self.child = Some(child),
            Err(err) => {
                self.snapshot.pending = None;
                self.report_error(err);
                return;
            }
        }

        let mut ready = false;
        let deadline = Instant::now() + START_TIMEOUT;
        while Instant::now() < deadline {
            if let Some(child) = self.child.as_mut() {
                match child.try_wait() {
                    Ok(Some(status)) => {
                        self.child = None;
                        self.snapshot.pending = None;
                        let msg = format!("`tacit serve` exited early ({status}).");
                        record_tray_error(&self.tacit_home, &msg);
                        self.refresh(true);
                        self.report_error(msg);
                        return;
                    }
                    Err(err) => {
                        self.child = None;
                        self.snapshot.pending = None;
                        let msg = format!("Failed waiting for `tacit serve`: {err}");
                        record_tray_error(&self.tacit_home, &msg);
                        self.refresh(true);
                        self.report_error(msg);
                        return;
                    }
                    Ok(None) => {}
                }
            }

            let probe = probe_status(self.snapshot.port);
            let child_pid = self.live_child_pid();
            let (ownership, version, detail) =
                classify_ownership(&probe, &self.tacit_home, child_pid);
            if matches!(
                ownership,
                Ownership::Tray | Ownership::Service | Ownership::Conflict
            ) {
                self.snapshot.ownership = ownership;
                self.snapshot.version = version;
                self.snapshot.detail = detail;
                ready = true;
                break;
            }
            std::thread::sleep(START_POLL_INTERVAL);
        }

        self.snapshot.pending = None;
        self.refresh(true);
        if !ready && self.snapshot.ownership == Ownership::Stopped {
            if let Some(mut child) = self.child.take() {
                stop_serve_child(&mut child, self.snapshot.port);
            }
            let msg = format!(
                "`tacit serve` did not start listening on port {} within {}s.",
                self.snapshot.port,
                START_TIMEOUT.as_secs()
            );
            record_tray_error(&self.tacit_home, &msg);
            self.report_error(msg);
        }
    }

    fn stop_backend(&mut self) {
        let ownership = self.snapshot.ownership;
        if !matches!(ownership, Ownership::Tray | Ownership::Service) {
            return;
        }
        self.snapshot.pending = Some(PendingAction::Stopping);
        self.push_ui();

        let mut error = None;
        match ownership {
            Ownership::Tray => {
                if let Some(mut child) = self.child.take() {
                    stop_serve_child(&mut child, self.snapshot.port);
                }
            }
            Ownership::Service => {
                if let Err(err) =
                    run_service_command(&self.tacit_cli, &self.tacit_home, &["service", "stop"])
                {
                    error = Some(err);
                }
            }
            _ => {}
        }

        self.snapshot.pending = None;
        self.refresh(true);
        if let Some(err) = error {
            self.report_error(err);
        }
    }

    fn restart_backend(&mut self) {
        let ownership = self.snapshot.ownership;
        if !matches!(ownership, Ownership::Tray | Ownership::Service) {
            return;
        }
        self.snapshot.pending = Some(PendingAction::Restarting);
        self.push_ui();

        let mut error = None;
        match ownership {
            Ownership::Tray => {
                if let Some(mut child) = self.child.take() {
                    stop_serve_child(&mut child, self.snapshot.port);
                }
                self.snapshot.ownership = Ownership::Stopped;
                self.start_backend_with_pending(PendingAction::Restarting);
                return;
            }
            Ownership::Service => {
                if let Err(err) =
                    run_service_command(&self.tacit_cli, &self.tacit_home, &["service", "restart"])
                {
                    error = Some(err);
                }
            }
            _ => {}
        }

        self.snapshot.pending = None;
        self.refresh(true);
        if let Some(err) = error {
            self.report_error(err);
        }
    }

    fn toggle_start_at_login(&mut self) {
        // Only toggles tray login autostart; never installs/uninstalls OS services or starts/stops the backend.
        let desired = !self.snapshot.tray_installed;
        let result = set_tray_autostart(&self.tacit_cli, &self.tacit_home, desired);
        self.snapshot.tray_installed = query_tray_autostart();
        match result {
            Ok(()) => self.push_ui(),
            Err(err) => self.report_error(err),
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
            Err(err) if manual => {
                record_tray_error(&self.tacit_home, &format!("Update check failed: {err}"));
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
                    .min(Duration::from_millis(250));
                cmd_rx.recv_timeout(wait)
            };

            match next_cmd {
                Ok(id) => {
                    let (keep_running, alert) = self.handle_menu(&id);
                    if !keep_running {
                        return;
                    }
                    if id == ID_CHECK_UPDATES {
                        // Drop duplicate queued update checks and suppress the alert if Quit is already pending.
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
                        self.refresh(false);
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

fn build_initial_snapshot(tacit_home: &std::path::Path) -> TraySnapshot {
    let port = read_configured_port(tacit_home);
    let probe = probe_status(port);
    let (ownership, version, detail) = classify_ownership(&probe, tacit_home, None);
    let tray_installed = query_tray_autostart();
    TraySnapshot {
        ownership,
        port,
        version,
        detail,
        pending: None,
        tray_installed,
        update: UpdateState::Idle,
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

    // Probe synchronously before creating the tray icon so an already-running backend never flashes Stopped.
    let initial = build_initial_snapshot(&tacit_home);
    let guid = stable_tray_guid(&tacit_home);

    let (ui_tx, ui_rx) = mpsc::channel();
    let (cmd_tx, cmd_rx) = mpsc::channel();

    let controller = Controller::new(config, tacit_home, initial.clone(), ui_tx);
    let worker = std::thread::spawn(move || controller.run_loop(cmd_rx));

    let loop_result = run_event_loop(initial, guid, ui_rx, move |id| {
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
