fn main() {
    if std::env::var("CARGO_CFG_TARGET_OS").unwrap_or_default() == "windows" {
        let mut res = winres::WindowsResource::new();
        const ICON: &str = "../src/Folico.App/Assets/Folico.ico";
        println!("cargo:rerun-if-changed={ICON}");
        println!("cargo:rerun-if-changed=build.rs");
        // Portable MSVC toolchains may expose the SDK only through PATH.
        if std::env::var("CARGO_CFG_TARGET_ENV").as_deref() == Ok("msvc") {
            if let Some(dir) = std::env::var_os("PATH").and_then(|paths| {
                std::env::split_paths(&paths)
                    .find(|p| p.is_absolute() && p.join("rc.exe").is_file())
            }) {
                res.set_toolkit_path(dir.to_str().expect("Invalid Windows SDK path"));
            }
        }
        res.set_icon(ICON);
        res.set("ProductName", "Folico · 匣徽");
        res.set("FileDescription", "Folico — Windows 文件夹图标与透视样式管家");
        res.compile().expect("Failed to embed Windows launcher icon and version resources");
    }
}
