use crate::platform::configure_no_window;
use crate::state::{ApiStatusInfo, ProbeOutcome, ServiceRegistration};
use serde::Deserialize;
use std::fs::{self, OpenOptions};
use std::io::{ErrorKind, Read, Write};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::time::{Duration, Instant};

const INIT_TIMEOUT: Duration = Duration::from_secs(30);
// Windows loopback connect() retries ~2s before returning WSAECONNREFUSED for an unbound port.
// Keep connect timeout well above that floor so a stopped server is not misclassified as a conflict.
const PROBE_CONNECT_TIMEOUT: Duration = Duration::from_secs(5);
const PROBE_RESPONSE_TIMEOUT: Duration = Duration::from_secs(2);
const PROBE_GLOBAL_TIMEOUT: Duration = Duration::from_secs(6);

pub const DEFAULT_PORT: u16 = 18888;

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

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ServiceStatusDto {
    installed: bool,
    #[serde(default)]
    tray_installed: bool,
    port: u16,
}

#[derive(Debug, Clone, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct LatestReleaseDto {
    pub latest_version: String,
    pub release_url: String,
}

pub fn resolve_tacit_home(home_override: Option<&Path>) -> PathBuf {
    if let Some(path) = home_override {
        return path.to_path_buf();
    }
    if let Ok(env_home) = std::env::var("TACIT_HOME") {
        let trimmed = env_home.trim();
        if !trimmed.is_empty() {
            return PathBuf::from(trimmed);
        }
    }
    let user_home = std::env::var_os("HOME")
        .or_else(|| std::env::var_os("USERPROFILE"))
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from("."));
    user_home.join(".tacit")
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

pub fn query_service_registration(
    tacit_cli: &Path,
    tacit_home: &Path,
) -> Option<ServiceRegistration> {
    let mut cmd = Command::new(tacit_cli);
    cmd.args(["service", "status", "--json"])
        .env("TACIT_HOME", tacit_home)
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null());
    configure_no_window(&mut cmd);

    let output = cmd.output().ok()?;
    if !output.status.success() {
        return None;
    }
    let dto: ServiceStatusDto = serde_json::from_slice(&output.stdout).ok()?;
    Some(ServiceRegistration {
        service_installed: dto.installed,
        tray_installed: dto.tray_installed,
        port: Some(dto.port),
    })
}

pub fn run_service_command(tacit_cli: &Path, tacit_home: &Path, args: &[&str]) -> bool {
    let mut cmd = Command::new(tacit_cli);
    cmd.args(args)
        .env("TACIT_HOME", tacit_home)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    configure_no_window(&mut cmd);

    cmd.status().map(|s| s.success()).unwrap_or(false)
}

pub fn ensure_initialized(tacit_cli: &Path, tacit_home: &Path) -> Result<(), String> {
    if tacit_home.join("config.yaml").is_file() {
        return Ok(());
    }
    let result = run_init_command(tacit_cli, tacit_home);
    if let Err(ref message) = result {
        record_init_error(tacit_home, message);
    }
    result
}

fn run_init_command(tacit_cli: &Path, tacit_home: &Path) -> Result<(), String> {
    let mut cmd = Command::new(tacit_cli);
    cmd.arg("init")
        .env("TACIT_HOME", tacit_home)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::piped());
    configure_no_window(&mut cmd);

    let mut child = cmd
        .spawn()
        .map_err(|err| format!("Failed to run `tacit init`: {err}"))?;

    let deadline = Instant::now() + INIT_TIMEOUT;
    let status = loop {
        match child.try_wait() {
            Ok(Some(status)) => break status,
            Ok(None) if Instant::now() < deadline => {
                std::thread::sleep(Duration::from_millis(100));
            }
            Ok(None) => {
                let _ = child.kill();
                let _ = child.wait();
                return Err(format!(
                    "`tacit init` timed out after {}s",
                    INIT_TIMEOUT.as_secs()
                ));
            }
            Err(err) => return Err(format!("Failed waiting for `tacit init`: {err}")),
        }
    };

    if status.success() {
        return Ok(());
    }

    // SIMPLIFIED: `tacit init` stderr is at most a few lines; drain after exit instead of a reader thread.
    let mut stderr = String::new();
    if let Some(mut pipe) = child.stderr.take() {
        let _ = pipe.read_to_string(&mut stderr);
    }
    let detail = stderr.trim();
    if detail.is_empty() {
        Err(format!("`tacit init` exited with {status}"))
    } else {
        Err(format!("`tacit init` failed: {detail}"))
    }
}

fn record_init_error(tacit_home: &Path, message: &str) {
    eprintln!("tacit-tray: {message}");
    let logs_dir = tacit_home.join("logs");
    if fs::create_dir_all(&logs_dir).is_err() {
        return;
    }
    if let Ok(mut file) = OpenOptions::new()
        .create(true)
        .append(true)
        .open(logs_dir.join("tray-init.log"))
    {
        let _ = writeln!(file, "{message}");
    }
}

pub fn spawn_serve_child(tacit_cli: &Path, tacit_home: &Path) -> std::io::Result<Child> {
    let mut cmd = Command::new(tacit_cli);
    cmd.arg("serve")
        .arg("--home")
        .arg(tacit_home)
        .env("TACIT_HOME", tacit_home)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    configure_no_window(&mut cmd);
    cmd.spawn()
}

pub fn stop_serve_child(child: &mut Child, port: u16) {
    if request_shutdown(port) {
        for _ in 0..40 {
            if matches!(child.try_wait(), Ok(Some(_))) {
                return;
            }
            std::thread::sleep(Duration::from_millis(100));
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

#[cfg(test)]
mod tests {
    use super::*;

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

        let service_json = r#"{"platform":"macos","serviceName":"io.tacitcontext.service","configPath":"/tmp/a.plist","serviceManagerAvailable":true,"installed":true,"ownership":"managed","port":18888,"pid":4242,"managed":true,"version":"2.5.0","detail":null,"trayInstalled":true,"trayConfigPath":"/tmp/t.plist"}"#;
        let svc: ServiceStatusDto = serde_json::from_str(service_json).unwrap();
        assert!(svc.installed);
        assert!(svc.tray_installed);
        assert_eq!(svc.port, 18888);

        let release_json = r#"{"latestVersion":"2.6.0","releaseUrl":"https://github.com/kearril/tacit-context/releases/tag/v2.6.0","checkedAt":"2026-12-26T00:00:00Z"}"#;
        let rel: LatestReleaseDto = serde_json::from_str(release_json).unwrap();
        assert_eq!(rel.latest_version, "2.6.0");
        assert_eq!(
            rel.release_url,
            "https://github.com/kearril/tacit-context/releases/tag/v2.6.0"
        );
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
}
