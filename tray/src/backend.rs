use crate::platform::{self, configure_no_window};
use crate::state::{ApiStatusInfo, ProbeOutcome, homes_equal, normalize_home_string};
use serde::Deserialize;
use std::ffi::OsString;
use std::fs::{self, OpenOptions};
use std::io::{ErrorKind, Read, Write};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::time::{Duration, Instant};

const INIT_TIMEOUT: Duration = Duration::from_secs(30);
const SERVICE_CMD_TIMEOUT: Duration = Duration::from_secs(20);
// Windows loopback connect() retries ~2s before returning WSAECONNREFUSED for an unbound port.
// Keep connect timeout well above that floor for the HTTP fallback path when the TCP table is unavailable.
const PROBE_CONNECT_TIMEOUT: Duration = Duration::from_secs(5);
const PROBE_RESPONSE_TIMEOUT: Duration = Duration::from_secs(2);
const PROBE_GLOBAL_TIMEOUT: Duration = Duration::from_secs(6);

pub const DEFAULT_PORT: u16 = 18888;
#[cfg(any(target_os = "windows", test))]
pub const WINDOWS_RUN_KEY: &str = r"Software\Microsoft\Windows\CurrentVersion\Run";
#[cfg(any(target_os = "windows", test))]
pub const WINDOWS_TRAY_RUN_VALUE: &str = "TacitContextTray";

#[derive(Debug, Deserialize)]
struct ApiStatusDto {
    version: String,
    files: ApiFilesDto,
    pid: u32,
    managed: bool,
}

#[derive(Debug, Deserialize)]
struct ApiFilesDto {
    home: String,
}

#[derive(Debug, Clone, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct LatestReleaseDto {
    pub latest_version: String,
    pub release_url: String,
}

pub fn resolve_tacit_home(home_override: Option<&Path>) -> PathBuf {
    resolve_tacit_home_from(
        home_override,
        std::env::var_os("TACIT_HOME"),
        std::env::var_os("HOME"),
        std::env::var_os("USERPROFILE"),
        cfg!(target_os = "windows"),
    )
}

pub fn resolve_tacit_home_from(
    home_override: Option<&Path>,
    env_tacit_home: Option<OsString>,
    env_home: Option<OsString>,
    env_userprofile: Option<OsString>,
    is_windows: bool,
) -> PathBuf {
    if let Some(path) = home_override {
        return path.to_path_buf();
    }
    if let Some(raw) = env_tacit_home {
        let s = raw.to_string_lossy();
        let trimmed = s.trim();
        if !trimmed.is_empty() {
            return PathBuf::from(trimmed);
        }
    }
    let user_home = if is_windows {
        env_userprofile.or(env_home)
    } else {
        env_home.or(env_userprofile)
    }
    .map(PathBuf::from)
    .unwrap_or_else(|| PathBuf::from("."));
    user_home.join(".tacit")
}

pub fn resolve_user_home() -> PathBuf {
    let env_home = std::env::var_os("HOME");
    let env_userprofile = std::env::var_os("USERPROFILE");
    if cfg!(target_os = "windows") {
        env_userprofile.or(env_home)
    } else {
        env_home.or(env_userprofile)
    }
    .map(PathBuf::from)
    .unwrap_or_else(|| PathBuf::from("."))
}

pub fn is_custom_tacit_home(tacit_home: &Path) -> bool {
    !homes_equal(tacit_home, &resolve_user_home().join(".tacit"))
}

/// Deterministic 128-bit icon GUID scoped to `tacit_home` so Windows keeps user taskbar visibility
/// preferences across upgrades while allowing multiple `--home` instances to coexist.
pub fn stable_tray_guid(tacit_home: &Path) -> u128 {
    let norm = normalize_home_string(tacit_home);
    let key = if cfg!(target_os = "linux") {
        norm
    } else {
        norm.to_ascii_lowercase()
    };
    let h1 = fnv1a_64(
        0xcbf2_9ce4_8422_2325,
        b"io.tacitcontext.tray:",
        key.as_bytes(),
    );
    let h2 = fnv1a_64(0x8422_2325_cbf2_9ce4, key.as_bytes(), b":guid");
    let mut guid = ((h1 as u128) << 64) | (h2 as u128);
    // Stamp RFC 4122 version 4 and variant bits for cleanliness.
    guid = (guid & !(0xF_u128 << 76)) | (0x4_u128 << 76);
    guid = (guid & !(0x3_u128 << 62)) | (0x2_u128 << 62);
    guid
}

fn fnv1a_64(mut hash: u64, a: &[u8], b: &[u8]) -> u64 {
    const PRIME: u64 = 0x0000_0100_0000_01b3;
    for byte in a.iter().chain(b.iter()) {
        hash ^= *byte as u64;
        hash = hash.wrapping_mul(PRIME);
    }
    hash
}

/// Reads `server.port` from `<tacit_home>/config.yaml` without pulling a full YAML parser.
pub fn read_configured_port(tacit_home: &Path) -> u16 {
    let Ok(content) = fs::read_to_string(tacit_home.join("config.yaml")) else {
        return DEFAULT_PORT;
    };
    parse_server_port(&content).unwrap_or(DEFAULT_PORT)
}

pub fn parse_server_port(yaml: &str) -> Option<u16> {
    let mut in_server = false;
    for raw_line in yaml.lines() {
        let trimmed = raw_line.trim();
        if trimmed.is_empty() || trimmed.starts_with('#') {
            continue;
        }
        let indent = raw_line.len() - raw_line.trim_start().len();
        if indent == 0 {
            in_server = trimmed == "server:"
                || trimmed.starts_with("server:#")
                || trimmed.starts_with("server: #");
            continue;
        }
        if in_server && let Some(rest) = trimmed.strip_prefix("port:") {
            let value = rest.split('#').next().unwrap_or("").trim();
            let unquoted = value.trim_matches(|c| c == '"' || c == '\'');
            if let Ok(port) = unquoted.parse::<u16>()
                && port > 0
            {
                return Some(port);
            }
        }
    }
    None
}

pub fn resolve_tacit_cli() -> PathBuf {
    let exe_name = if cfg!(target_os = "windows") {
        "tacit.exe"
    } else {
        "tacit"
    };
    if let Ok(current) = std::env::current_exe() {
        if let Some(dir) = current.parent() {
            let sibling = dir.join(exe_name);
            if sibling.is_file() {
                return sibling;
            }
        }
        if let Ok(resolved) = fs::canonicalize(&current)
            && let Some(dir) = resolved.parent()
        {
            let sibling = dir.join(exe_name);
            if sibling.is_file() {
                return sibling;
            }
        }
    }
    PathBuf::from(exe_name)
}

fn loopback_agent(timeout: Duration) -> ureq::Agent {
    ureq::Agent::config_builder()
        .timeout_global(Some(timeout))
        .proxy(None)
        .http_status_as_error(false)
        .build()
        .into()
}

fn probe_agent() -> ureq::Agent {
    ureq::Agent::config_builder()
        .timeout_connect(Some(PROBE_CONNECT_TIMEOUT))
        .timeout_recv_response(Some(PROBE_RESPONSE_TIMEOUT))
        .timeout_recv_body(Some(PROBE_RESPONSE_TIMEOUT))
        .timeout_global(Some(PROBE_GLOBAL_TIMEOUT))
        .proxy(None)
        .http_status_as_error(false)
        .build()
        .into()
}

fn classify_probe_error(port: u16, err: &ureq::Error) -> ProbeOutcome {
    match err {
        ureq::Error::Io(io_err) if io_err.kind() == ErrorKind::ConnectionRefused => {
            ProbeOutcome::Stopped
        }
        ureq::Error::ConnectionFailed => ProbeOutcome::Stopped,
        ureq::Error::Timeout(ureq::Timeout::Connect) => {
            ProbeOutcome::Conflict(format!("Port {port} connection timed out."))
        }
        ureq::Error::Timeout(ureq::Timeout::RecvResponse | ureq::Timeout::RecvBody) => {
            ProbeOutcome::Conflict(format!(
                "Port {port} accepted a connection but did not answer in time."
            ))
        }
        other => ProbeOutcome::Conflict(format!("Port {port} probe error: {other}")),
    }
}

pub fn probe_status(port: u16) -> ProbeOutcome {
    // On Windows, check the kernel TCP listener table first so an unbound port returns immediately
    // instead of hitting Windows' ~2s loopback WSAECONNREFUSED retry delay.
    #[cfg(target_os = "windows")]
    if let Ok(None) = platform::find_tcp_listener_pid(port) {
        return ProbeOutcome::Stopped;
    }

    let agent = probe_agent();
    let url = format!("http://127.0.0.1:{port}/api/status");
    match agent.get(&url).call() {
        Ok(mut response) => {
            let status = response.status().as_u16();
            if status != 200 {
                return ProbeOutcome::Conflict(format!(
                    "Port {port} answered with HTTP {status}, not tacit serve."
                ));
            }
            match response.body_mut().read_to_string() {
                Ok(text) => match serde_json::from_str::<ApiStatusDto>(&text) {
                    Ok(dto) => ProbeOutcome::Running(ApiStatusInfo {
                        version: dto.version,
                        home: dto.files.home,
                        pid: dto.pid,
                        managed: dto.managed,
                    }),
                    Err(_) => ProbeOutcome::Conflict(format!(
                        "Port {port} returned an unrecognized status payload."
                    )),
                },
                Err(e) => classify_probe_error(port, &e),
            }
        }
        Err(other) => classify_probe_error(port, &other),
    }
}

pub fn request_shutdown(port: u16) -> bool {
    let agent = loopback_agent(Duration::from_secs(3));
    let url = format!("http://127.0.0.1:{port}/api/shutdown");
    match agent
        .post(&url)
        .header("Content-Type", "application/json")
        .send("{}")
    {
        Ok(resp) => resp.status().as_u16() == 202,
        Err(_) => false,
    }
}

pub fn check_update(port: u16, refresh: bool) -> Result<LatestReleaseDto, String> {
    let agent = loopback_agent(Duration::from_secs(12));
    let url = if refresh {
        format!("http://127.0.0.1:{port}/api/update-check?refresh=true")
    } else {
        format!("http://127.0.0.1:{port}/api/update-check")
    };
    let mut resp = agent.get(&url).call().map_err(|e| e.to_string())?;
    let code = resp.status().as_u16();
    if code != 200 {
        return Err(format!("HTTP {code}"));
    }
    let body = resp
        .body_mut()
        .read_to_string()
        .map_err(|e| e.to_string())?;
    serde_json::from_str::<LatestReleaseDto>(&body).map_err(|e| e.to_string())
}

pub fn is_newer_version(latest: &str, current: &str) -> bool {
    let parse = |v: &str| -> Option<(u64, u64, u64)> {
        let core = v.trim().trim_start_matches('v').split('-').next()?;
        let mut parts = core.split('.');
        let major = parts.next()?.parse().ok()?;
        let minor = parts.next()?.parse().ok()?;
        let patch = parts.next()?.parse().ok()?;
        Some((major, minor, patch))
    };
    match (parse(latest), parse(current)) {
        (Some(l), Some(c)) => l > c,
        _ => false,
    }
}

pub fn run_service_command(
    tacit_cli: &Path,
    tacit_home: &Path,
    args: &[&str],
) -> Result<(), String> {
    let label = format!("tacit {}", args.join(" "));
    let result = run_cli_with_timeout(tacit_cli, tacit_home, args, SERVICE_CMD_TIMEOUT, &label);
    if let Err(ref message) = result {
        record_tray_error(tacit_home, message);
    }
    result
}

pub fn ensure_initialized(tacit_cli: &Path, tacit_home: &Path) -> Result<(), String> {
    if tacit_home.join("config.yaml").is_file() {
        return Ok(());
    }
    let result = run_cli_with_timeout(tacit_cli, tacit_home, &["init"], INIT_TIMEOUT, "tacit init");
    if let Err(ref message) = result {
        record_tray_error(tacit_home, message);
    }
    result
}

fn run_cli_with_timeout(
    tacit_cli: &Path,
    tacit_home: &Path,
    args: &[&str],
    timeout: Duration,
    label: &str,
) -> Result<(), String> {
    let mut cmd = Command::new(tacit_cli);
    cmd.args(args)
        .env("TACIT_HOME", tacit_home)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::piped());
    configure_no_window(&mut cmd);

    let mut child = cmd
        .spawn()
        .map_err(|err| format!("Failed to run `{label}`: {err}"))?;

    let deadline = Instant::now() + timeout;
    let status = loop {
        match child.try_wait() {
            Ok(Some(status)) => break status,
            Ok(None) if Instant::now() < deadline => {
                std::thread::sleep(Duration::from_millis(50));
            }
            Ok(None) => {
                let _ = child.kill();
                let _ = child.wait();
                return Err(format!("`{label}` timed out after {}s", timeout.as_secs()));
            }
            Err(err) => return Err(format!("Failed waiting for `{label}`: {err}")),
        }
    };

    if status.success() {
        return Ok(());
    }

    // SIMPLIFIED: CLI stderr for init/service commands is at most a few lines; drain after exit instead of a reader thread.
    let mut stderr = String::new();
    if let Some(mut pipe) = child.stderr.take() {
        let _ = pipe.read_to_string(&mut stderr);
    }
    let detail = stderr.trim();
    if detail.is_empty() {
        Err(format!("`{label}` exited with {status}"))
    } else {
        Err(format!("`{label}` failed: {detail}"))
    }
}

pub fn record_tray_error(tacit_home: &Path, message: &str) {
    eprintln!("tacit-tray: {message}");
    let logs_dir = tacit_home.join("logs");
    if fs::create_dir_all(&logs_dir).is_err() {
        return;
    }
    if let Ok(mut file) = OpenOptions::new()
        .create(true)
        .append(true)
        .open(logs_dir.join("tray.log"))
    {
        let _ = writeln!(file, "{message}");
    }
}

pub fn spawn_serve_child(tacit_cli: &Path, tacit_home: &Path) -> Result<Child, String> {
    let mut cmd = Command::new(tacit_cli);
    cmd.arg("serve")
        .arg("--home")
        .arg(tacit_home)
        .env("TACIT_HOME", tacit_home)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    configure_no_window(&mut cmd);
    cmd.spawn().map_err(|err| {
        let msg = format!("Failed to start `tacit serve`: {err}");
        record_tray_error(tacit_home, &msg);
        msg
    })
}

pub fn stop_serve_child(child: &mut Child, port: u16) {
    if request_shutdown(port) {
        for _ in 0..80 {
            if matches!(child.try_wait(), Ok(Some(_))) {
                return;
            }
            std::thread::sleep(Duration::from_millis(50));
        }
    }
    let _ = child.kill();
    let _ = child.wait();
}

pub fn open_folder_or_fallback(primary: &Path, fallback: &Path) {
    if primary.exists() {
        let _ = open::that(primary);
    } else if fallback.exists() {
        let _ = open::that(fallback);
    }
}

#[cfg(target_os = "windows")]
pub fn normalize_scoop_path(path: &str) -> String {
    let normalized = path.replace('/', "\\");
    let lower = normalized.to_ascii_lowercase();
    const MARKER: &str = "\\scoop\\apps\\";
    if let Some(idx) = lower.find(MARKER) {
        let after = &normalized[idx + MARKER.len()..];
        let parts: Vec<&str> = after.split('\\').filter(|p| !p.is_empty()).collect();
        if parts.len() == 3 && !parts[1].eq_ignore_ascii_case("current") {
            let stable = format!(
                "{}{}{}\\current\\{}",
                &normalized[..idx],
                MARKER,
                parts[0],
                parts[2]
            );
            if Path::new(&stable).is_file() {
                return stable;
            }
        }
    }
    normalized
}

#[cfg(any(target_os = "windows", test))]
pub fn quote_windows_arg(value: &str) -> String {
    let mut out = String::with_capacity(value.len() + 2);
    out.push('"');
    let mut backslashes = 0usize;
    for ch in value.chars() {
        if ch == '\\' {
            backslashes += 1;
        } else if ch == '"' {
            for _ in 0..(backslashes * 2 + 1) {
                out.push('\\');
            }
            out.push('"');
            backslashes = 0;
        } else {
            for _ in 0..backslashes {
                out.push('\\');
            }
            out.push(ch);
            backslashes = 0;
        }
    }
    for _ in 0..(backslashes * 2) {
        out.push('\\');
    }
    out.push('"');
    out
}

#[cfg(any(target_os = "windows", test))]
pub fn format_windows_run_command(exe_path: &str, tacit_home: &Path, is_custom: bool) -> String {
    if is_custom {
        format!(
            "{} --home {}",
            quote_windows_arg(exe_path),
            quote_windows_arg(&tacit_home.to_string_lossy())
        )
    } else {
        quote_windows_arg(exe_path)
    }
}

#[cfg(any(target_os = "windows", test))]
pub fn parse_windows_run_exe(command: &str) -> Option<String> {
    let trimmed = command.trim();
    if trimmed.is_empty() {
        return None;
    }
    if let Some(rest) = trimmed.strip_prefix('"') {
        let mut out = String::new();
        let mut backslashes = 0usize;
        for ch in rest.chars() {
            if ch == '\\' {
                backslashes += 1;
            } else if ch == '"' {
                if backslashes % 2 == 0 {
                    for _ in 0..(backslashes / 2) {
                        out.push('\\');
                    }
                    return (!out.is_empty()).then_some(out);
                }
                for _ in 0..(backslashes / 2) {
                    out.push('\\');
                }
                out.push('"');
                backslashes = 0;
            } else {
                for _ in 0..backslashes {
                    out.push('\\');
                }
                out.push(ch);
                backslashes = 0;
            }
        }
        return None;
    }
    let first = trimmed.split_whitespace().next()?;
    (!first.is_empty()).then(|| first.to_string())
}

#[cfg(target_os = "linux")]
pub fn linux_autostart_path() -> PathBuf {
    let config_home = std::env::var_os("XDG_CONFIG_HOME")
        .filter(|s| !s.is_empty())
        .map(PathBuf::from)
        .unwrap_or_else(|| resolve_user_home().join(".config"));
    config_home.join("autostart").join("tacit-tray.desktop")
}

#[cfg(any(target_os = "linux", test))]
pub fn is_desktop_entry_hidden(content: &str) -> bool {
    content
        .lines()
        .any(|line| line.trim().eq_ignore_ascii_case("Hidden=true"))
}

#[cfg(any(target_os = "linux", test))]
pub fn render_linux_desktop_entry(exe_path: &Path, tacit_home: &Path, is_custom: bool) -> String {
    let escape = |v: &str| {
        let escaped = v
            .replace('\\', "\\\\")
            .replace('"', "\\\"")
            .replace('%', "%%");
        format!("\"{escaped}\"")
    };
    let exec = if is_custom {
        format!(
            "{} --home {}",
            escape(&exe_path.to_string_lossy()),
            escape(&tacit_home.to_string_lossy())
        )
    } else {
        escape(&exe_path.to_string_lossy())
    };
    format!(
        "[Desktop Entry]\nType=Application\nName=TacitContext\nComment=TacitContext system tray\nExec={exec}\nTerminal=false\nX-GNOME-Autostart-enabled=true\n"
    )
}

#[cfg(target_os = "macos")]
fn mac_tray_plist_path() -> PathBuf {
    resolve_user_home()
        .join("Library")
        .join("LaunchAgents")
        .join("io.tacitcontext.tray.plist")
}

pub fn query_tray_autostart() -> bool {
    #[cfg(target_os = "windows")]
    {
        platform::windows_query_autostart()
            .and_then(|cmd| parse_windows_run_exe(&cmd))
            .is_some_and(|exe| Path::new(&exe).is_file())
    }
    #[cfg(target_os = "macos")]
    {
        mac_tray_plist_path().is_file()
    }
    #[cfg(target_os = "linux")]
    {
        let path = linux_autostart_path();
        fs::read_to_string(&path).is_ok_and(|text| !is_desktop_entry_hidden(&text))
    }
}

pub fn set_tray_autostart(
    tacit_cli: &Path,
    tacit_home: &Path,
    enabled: bool,
) -> Result<(), String> {
    #[cfg(target_os = "windows")]
    {
        let _ = tacit_cli;
        let result = if enabled {
            let exe = std::env::current_exe()
                .map_err(|err| format!("Failed to locate tacit-tray.exe: {err}"))?;
            let exe_str = normalize_scoop_path(&exe.to_string_lossy());
            let cmd =
                format_windows_run_command(&exe_str, tacit_home, is_custom_tacit_home(tacit_home));
            platform::windows_set_autostart(Some(&cmd))
        } else {
            platform::windows_set_autostart(None)
        };
        if let Err(ref msg) = result {
            record_tray_error(tacit_home, msg);
        }
        result
    }
    #[cfg(target_os = "macos")]
    {
        if enabled {
            // Reuse `tacit service install --tray --no-start` to keep the .app bundle symlink,
            // LSEnvironment, and lsregister cache refresh in sync without touching any OS service.
            run_service_command(
                tacit_cli,
                tacit_home,
                &["service", "install", "--tray", "--no-start"],
            )
        } else {
            let plist = mac_tray_plist_path();
            if plist.exists() || plist.symlink_metadata().is_ok() {
                fs::remove_file(&plist).map_err(|err| {
                    let msg = format!("Failed to remove tray autostart plist: {err}");
                    record_tray_error(tacit_home, &msg);
                    msg
                })?;
            }
            Ok(())
        }
    }
    #[cfg(target_os = "linux")]
    {
        let _ = tacit_cli;
        let path = linux_autostart_path();
        if enabled {
            let exe = std::env::current_exe()
                .map_err(|err| format!("Failed to locate tacit-tray: {err}"))?;
            let resolved_exe = fs::canonicalize(&exe).unwrap_or(exe);
            if let Some(parent) = path.parent() {
                fs::create_dir_all(parent).map_err(|err| {
                    let msg = format!("Failed to create autostart directory: {err}");
                    record_tray_error(tacit_home, &msg);
                    msg
                })?;
            }
            let content = render_linux_desktop_entry(
                &resolved_exe,
                tacit_home,
                is_custom_tacit_home(tacit_home),
            );
            fs::write(&path, content).map_err(|err| {
                let msg = format!("Failed to write tray autostart desktop entry: {err}");
                record_tray_error(tacit_home, &msg);
                msg
            })
        } else if path.exists() || path.symlink_metadata().is_ok() {
            fs::remove_file(&path).map_err(|err| {
                let msg = format!("Failed to remove tray autostart desktop entry: {err}");
                record_tray_error(tacit_home, &msg);
                msg
            })
        } else {
            Ok(())
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn resolves_windows_home_preferring_userprofile_over_home() {
        let win = resolve_tacit_home_from(
            None,
            None,
            Some(OsString::from(r"C:\msys-home")),
            Some(OsString::from(r"C:\Users\dev")),
            true,
        );
        assert_eq!(win, PathBuf::from(r"C:\Users\dev").join(".tacit"));

        let posix = resolve_tacit_home_from(
            None,
            None,
            Some(OsString::from("/home/dev")),
            Some(OsString::from("/other")),
            false,
        );
        assert_eq!(posix, PathBuf::from("/home/dev").join(".tacit"));

        let env_override = resolve_tacit_home_from(
            None,
            Some(OsString::from(r"D:\custom-tacit")),
            Some(OsString::from(r"C:\msys-home")),
            Some(OsString::from(r"C:\Users\dev")),
            true,
        );
        assert_eq!(env_override, PathBuf::from(r"D:\custom-tacit"));
    }

    #[test]
    fn parses_server_port_from_config_yaml() {
        let yaml = r#"
# Top comment
context:
  path: /tmp/context
server:
  # comment
  port: 19876 # inline comment
  allowedHosts:
    - localhost
"#;
        assert_eq!(parse_server_port(yaml), Some(19876));
        assert_eq!(parse_server_port("server:\n  port: '19001'\n"), Some(19001));
        assert_eq!(parse_server_port("context:\n  port: 9999\n"), None);
    }

    #[test]
    fn compares_semver_for_update_availability() {
        assert!(is_newer_version("2.6.0", "2.5.0"));
        assert!(is_newer_version("v2.5.1", "2.5.0"));
        assert!(!is_newer_version("2.5.0", "2.5.0"));
        assert!(!is_newer_version("2.4.9", "2.5.0"));
        assert!(is_newer_version("2.5.0", "2.4.1-alpha.0.3"));
    }

    #[test]
    fn deserializes_real_backend_json_payloads() {
        let status_json = r#"{"version":"2.5.0","files":{"home":"/home/dev/.tacit","config":"/home/dev/.tacit/config.yaml","logs":"/home/dev/.tacit/logs"},"pid":4242,"managed":true}"#;
        let status: ApiStatusDto = serde_json::from_str(status_json).unwrap();
        assert_eq!(status.version, "2.5.0");
        assert_eq!(status.files.home, "/home/dev/.tacit");
        assert_eq!(status.pid, 4242);
        assert!(status.managed);

        let release_json = r#"{"latestVersion":"2.6.0","releaseUrl":"https://github.com/kearril/tacit-context/releases/tag/v2.6.0","checkedAt":"2026-12-26T00:00:00Z"}"#;
        let rel: LatestReleaseDto = serde_json::from_str(release_json).unwrap();
        assert_eq!(rel.latest_version, "2.6.0");
        assert_eq!(
            rel.release_url,
            "https://github.com/kearril/tacit-context/releases/tag/v2.6.0"
        );
    }

    #[test]
    fn parses_windows_run_commands_and_linux_hidden_flag() {
        assert_eq!(
            parse_windows_run_exe(r#""C:\Program Files\Tacit\tacit-tray.exe" --home "D:\data""#),
            Some(r"C:\Program Files\Tacit\tacit-tray.exe".to_string())
        );
        assert_eq!(
            parse_windows_run_exe(r"C:\tacit\tacit-tray.exe --no-autostart"),
            Some(r"C:\tacit\tacit-tray.exe".to_string())
        );
        assert_eq!(parse_windows_run_exe(""), None);

        assert_eq!(
            format_windows_run_command(r"C:\tacit\tacit-tray.exe", Path::new(r"D:\my home"), true),
            r#""C:\tacit\tacit-tray.exe" --home "D:\my home""#
        );
        assert_eq!(
            format_windows_run_command(
                r"C:\tacit\tacit-tray.exe",
                Path::new(r"C:\Users\dev\.tacit"),
                false
            ),
            r#""C:\tacit\tacit-tray.exe""#
        );

        assert!(is_desktop_entry_hidden("[Desktop Entry]\nHidden=true\n"));
        assert!(!is_desktop_entry_hidden("[Desktop Entry]\nHidden=false\n"));
        let desktop = render_linux_desktop_entry(
            Path::new("/usr/local/bin/tacit-tray"),
            Path::new("/home/dev/custom home"),
            true,
        );
        assert!(
            desktop.contains("Exec=\"/usr/local/bin/tacit-tray\" --home \"/home/dev/custom home\"")
        );
    }

    #[test]
    fn generates_stable_unique_tray_guids_per_home() {
        let a1 = stable_tray_guid(Path::new(r"C:\Users\dev\.tacit"));
        let a2 = stable_tray_guid(Path::new(r"C:\Users\dev\.tacit"));
        let b = stable_tray_guid(Path::new(r"C:\Users\dev\.tacit-other"));
        assert_eq!(a1, a2);
        assert_ne!(a1, b);
    }

    struct TempDir(PathBuf);

    impl Drop for TempDir {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn ensure_initialized_skips_cli_when_config_file_exists() {
        let dir = TempDir(
            std::env::temp_dir().join(format!("tacit-tray-init-test-{}", std::process::id())),
        );
        let _ = fs::remove_dir_all(&dir.0);
        fs::create_dir_all(&dir.0).unwrap();
        let nonexistent_cli = dir.0.join("missing-tacit-cli");

        fs::write(dir.0.join("config.yaml"), "machine:\n  name: dev\n").unwrap();
        assert_eq!(ensure_initialized(&nonexistent_cli, &dir.0), Ok(()));
    }

    #[test]
    fn record_tray_error_appends_to_logs_tray_log() {
        let dir = TempDir(
            std::env::temp_dir().join(format!("tacit-tray-log-test-{}", std::process::id())),
        );
        let _ = fs::remove_dir_all(&dir.0);
        fs::create_dir_all(&dir.0).unwrap();

        record_tray_error(&dir.0, "first failure");
        record_tray_error(&dir.0, "second failure");

        let content = fs::read_to_string(dir.0.join("logs").join("tray.log")).unwrap();
        assert!(content.contains("first failure"));
        assert!(content.contains("second failure"));
    }

    #[test]
    fn classifies_probe_errors_without_treating_refused_as_conflict() {
        let refused = ureq::Error::Io(std::io::Error::new(ErrorKind::ConnectionRefused, "refused"));
        assert_eq!(classify_probe_error(18888, &refused), ProbeOutcome::Stopped);
        assert_eq!(
            classify_probe_error(18888, &ureq::Error::ConnectionFailed),
            ProbeOutcome::Stopped
        );
        assert_eq!(
            classify_probe_error(18888, &ureq::Error::Timeout(ureq::Timeout::Connect)),
            ProbeOutcome::Conflict("Port 18888 connection timed out.".into())
        );
        assert_eq!(
            classify_probe_error(18888, &ureq::Error::Timeout(ureq::Timeout::RecvResponse)),
            ProbeOutcome::Conflict(
                "Port 18888 accepted a connection but did not answer in time.".into()
            )
        );
        assert_eq!(
            classify_probe_error(18888, &ureq::Error::Timeout(ureq::Timeout::RecvBody)),
            ProbeOutcome::Conflict(
                "Port 18888 accepted a connection but did not answer in time.".into()
            )
        );
    }

    #[cfg(target_os = "windows")]
    #[test]
    fn windows_unbound_port_probe_returns_stopped_under_100ms() {
        let listener = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
        let port = listener.local_addr().unwrap().port();
        assert_eq!(
            platform::find_tcp_listener_pid(port).unwrap(),
            Some(std::process::id())
        );
        drop(listener);

        let started = Instant::now();
        assert_eq!(probe_status(port), ProbeOutcome::Stopped);
        assert!(
            started.elapsed() < Duration::from_millis(100),
            "unbound port probe took {:?}",
            started.elapsed()
        );
    }
}
