use std::path::{Path, PathBuf};
use std::process::Command;

fn main() {
    println!("cargo:rerun-if-env-changed=TACIT_VERSION");
    let version = std::env::var("TACIT_VERSION")
        .ok()
        .map(|v| v.trim().to_string())
        .filter(|v| !v.is_empty())
        .unwrap_or_else(|| env!("CARGO_PKG_VERSION").to_string());
    println!("cargo:rustc-env=TACIT_BUILD_VERSION={version}");

    let target_os = std::env::var("CARGO_CFG_TARGET_OS").unwrap_or_default();
    let target_env = std::env::var("CARGO_CFG_TARGET_ENV").unwrap_or_default();
    if target_os == "windows" && target_env == "msvc" {
        embed_windows_resources();
    }
}

fn embed_windows_resources() {
    let manifest_dir = PathBuf::from(env!("CARGO_MANIFEST_DIR"));
    let icon_src = manifest_dir.join("../src/TacitContext.Cli/tacit.ico");
    let manifest_src = manifest_dir.join("assets/tacit-tray.manifest");
    println!("cargo:rerun-if-changed={}", icon_src.display());
    println!("cargo:rerun-if-changed={}", manifest_src.display());

    let out_dir = PathBuf::from(std::env::var_os("OUT_DIR").expect("OUT_DIR is set"));
    // Copy assets beside the generated .rc file so the resource script stays pure ASCII with no
    // path-escaping, whitespace, or verbatim-prefix pitfalls for rc.exe.
    std::fs::copy(&icon_src, out_dir.join("tacit.ico"))
        .unwrap_or_else(|e| panic!("failed to copy {}: {e}", icon_src.display()));
    std::fs::copy(&manifest_src, out_dir.join("tacit-tray.manifest"))
        .unwrap_or_else(|e| panic!("failed to copy {}: {e}", manifest_src.display()));
    let rc_path = out_dir.join("tacit-tray.rc");
    std::fs::write(
        &rc_path,
        "1 ICON \"tacit.ico\"\n1 24 \"tacit-tray.manifest\"\n",
    )
    .unwrap_or_else(|e| panic!("failed to write {}: {e}", rc_path.display()));

    let res_path = out_dir.join("tacit-tray.res");
    let rc_exe = find_rc_exe().expect("could not locate rc.exe in PATH or Windows Kits/10/bin");
    let status = Command::new(&rc_exe)
        .current_dir(&out_dir)
        .args(["/nologo", "/fo", "tacit-tray.res", "tacit-tray.rc"])
        .status()
        .unwrap_or_else(|e| panic!("failed to execute {}: {e}", rc_exe.display()));
    assert!(
        status.success(),
        "{} exited with status {status}",
        rc_exe.display()
    );

    // Embed the manifest solely through rc.exe and disable MSVC's default manifest generation so
    // the linker neither produces duplicate RT_MANIFEST resources nor invokes mt.exe (LNK1327).
    println!("cargo:rustc-link-arg-bins=/MANIFEST:NO");
    println!("cargo:rustc-link-arg-bins={}", res_path.display());
}

fn find_rc_exe() -> Option<PathBuf> {
    if Command::new("rc.exe").arg("/?").output().is_ok() {
        return Some(PathBuf::from("rc.exe"));
    }

    let candidate_arches: &[&str] = match std::env::consts::ARCH {
        "aarch64" => &["arm64", "x64", "x86"],
        "x86_64" => &["x64", "x86"],
        "x86" => &["x86"],
        _ => &["x64", "x86"],
    };

    for env_key in ["ProgramFiles(x86)", "ProgramFiles"] {
        let Some(base) = std::env::var_os(env_key) else {
            continue;
        };
        let kits_bin = Path::new(&base).join("Windows Kits").join("10").join("bin");
        if let Some(found) = find_rc_in_kits_bin(&kits_bin, candidate_arches) {
            return Some(found);
        }
    }
    None
}

fn find_rc_in_kits_bin(kits_bin: &Path, candidate_arches: &[&str]) -> Option<PathBuf> {
    let entries = std::fs::read_dir(kits_bin).ok()?;
    let mut versioned = Vec::new();
    for entry in entries.flatten() {
        let path = entry.path();
        if !path.is_dir() {
            continue;
        }
        let name = entry.file_name().to_string_lossy().into_owned();
        if let Some(ver) = parse_sdk_version(&name) {
            versioned.push((ver, path));
        }
    }
    versioned.sort_by(|a, b| b.0.cmp(&a.0));
    for (_, dir) in versioned {
        for candidate_arch in candidate_arches {
            let candidate = dir.join(candidate_arch).join("rc.exe");
            if candidate.is_file() {
                return Some(candidate);
            }
        }
    }
    for candidate_arch in candidate_arches {
        let direct = kits_bin.join(candidate_arch).join("rc.exe");
        if direct.is_file() {
            return Some(direct);
        }
    }
    None
}

fn parse_sdk_version(name: &str) -> Option<Vec<u32>> {
    let parts: Option<Vec<u32>> = name.split('.').map(|s| s.parse::<u32>().ok()).collect();
    let parts = parts?;
    (!parts.is_empty()).then_some(parts)
}
