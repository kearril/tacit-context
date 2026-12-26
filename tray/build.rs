fn main() {
    println!("cargo:rerun-if-env-changed=TACIT_VERSION");
    let version = std::env::var("TACIT_VERSION")
        .ok()
        .map(|v| v.trim().to_string())
        .filter(|v| !v.is_empty())
        .unwrap_or_else(|| env!("CARGO_PKG_VERSION").to_string());
    println!("cargo:rustc-env=TACIT_BUILD_VERSION={version}");
}
