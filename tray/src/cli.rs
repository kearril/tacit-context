use std::fs::{self, File, OpenOptions};
use std::path::{Path, PathBuf};

pub const VERSION: &str = env!("TACIT_BUILD_VERSION");

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CliAction {
    Run(LaunchConfig),
    ShowVersion,
    ShowHelp,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct LaunchConfig {
    pub home_override: Option<PathBuf>,
    pub no_autostart: bool,
}

pub fn parse_args<I, S>(args: I) -> Result<CliAction, String>
where
    I: IntoIterator<Item = S>,
    S: Into<String>,
{
    let mut iter = args.into_iter().map(Into::into);
    let mut home_override = None;
    let mut no_autostart = false;

    while let Some(arg) = iter.next() {
        match arg.as_str() {
            "--version" | "-V" => return Ok(CliAction::ShowVersion),
            "--help" | "-h" => return Ok(CliAction::ShowHelp),
            "--no-autostart" => no_autostart = true,
            "--home" => {
                let value = iter
                    .next()
                    .filter(|s| !s.is_empty())
                    .ok_or_else(|| "Missing path after '--home'.".to_string())?;
                home_override = Some(PathBuf::from(value));
            }
            other if other.starts_with("--home=") => {
                let value = &other["--home=".len()..];
                if value.is_empty() {
                    return Err("Missing path after '--home='.".to_string());
                }
                home_override = Some(PathBuf::from(value));
            }
            other => {
                return Err(format!(
                    "Unknown argument '{other}'. Run 'tacit-tray --help'."
                ));
            }
        }
    }

    Ok(CliAction::Run(LaunchConfig {
        home_override,
        no_autostart,
    }))
}

pub fn help_text() -> &'static str {
    "TacitContext system tray companion\n\n\
     Usage:\n  \
       tacit-tray [options]\n\n\
     Options:\n  \
       --home <path>     Override TACIT_HOME directory\n  \
       --no-autostart    Do not start the background service if it is stopped\n  \
       -V, --version     Print version and exit\n  \
       -h, --help        Print this help and exit\n"
}

pub fn version_line() -> String {
    format!("tacit-tray {VERSION}")
}

/// Exclusive single-instance file lock held for the lifetime of the tray process.
pub struct TrayLock {
    _file: File,
}

impl TrayLock {
    /// Acquires `<tacit_home>/state/tray.lock` without blocking. Returns `Ok(None)` when another
    /// `tacit-tray` instance already holds the lock.
    pub fn try_acquire(tacit_home: &Path) -> Result<Option<Self>, std::io::Error> {
        let state_dir = tacit_home.join("state");
        fs::create_dir_all(&state_dir)?;
        let lock_path = state_dir.join("tray.lock");
        let file = OpenOptions::new()
            .create(true)
            .read(true)
            .write(true)
            .truncate(false)
            .open(&lock_path)?;
        match file.try_lock() {
            Ok(()) => Ok(Some(Self { _file: file })),
            Err(std::fs::TryLockError::WouldBlock) => Ok(None),
            Err(std::fs::TryLockError::Error(e)) => Err(e),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_version_help_and_options() {
        assert_eq!(parse_args(["--version"]).unwrap(), CliAction::ShowVersion);
        assert_eq!(parse_args(["-V"]).unwrap(), CliAction::ShowVersion);
        assert_eq!(parse_args(["--help"]).unwrap(), CliAction::ShowHelp);
        assert_eq!(parse_args(["-h"]).unwrap(), CliAction::ShowHelp);

        assert_eq!(
            parse_args(["--no-autostart", "--home", "/tmp/my-home"]).unwrap(),
            CliAction::Run(LaunchConfig {
                home_override: Some(PathBuf::from("/tmp/my-home")),
                no_autostart: true,
            })
        );
        assert_eq!(
            parse_args(["--home=/tmp/other"]).unwrap(),
            CliAction::Run(LaunchConfig {
                home_override: Some(PathBuf::from("/tmp/other")),
                no_autostart: false,
            })
        );
        assert!(parse_args(["--home"]).is_err());
        assert!(parse_args(["--bogus"]).is_err());
    }

    #[test]
    fn tray_lock_is_mutually_exclusive() {
        let dir = std::env::temp_dir().join(format!("tacit-tray-lock-test-{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);

        let first = TrayLock::try_acquire(&dir).unwrap();
        assert!(first.is_some());

        let second = TrayLock::try_acquire(&dir).unwrap();
        assert!(second.is_none());

        drop(first);

        let third = TrayLock::try_acquire(&dir).unwrap();
        assert!(third.is_some());
        drop(third);

        let _ = fs::remove_dir_all(&dir);
    }
}
