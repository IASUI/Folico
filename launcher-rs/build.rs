fn main() {
    if std::env::var("CARGO_CFG_TARGET_OS").unwrap_or_default() == "windows" {
        let mut res = winres::WindowsResource::new();
        res.set_icon("../src/Folico.App/Assets/Folico.ico");
        res.set("ProductName", "Folico · 匣徽");
        res.set("FileDescription", "Folico — Windows 文件夹图标与透视样式管家");
        let _ = res.compile();
    }
}
