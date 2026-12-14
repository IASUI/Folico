#![windows_subsystem = "windows"]

use std::env;
use std::ffi::OsStr;
use std::fs;
use std::os::windows::ffi::OsStrExt;
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::thread;
use std::time::Duration;

type Handle = isize;
const INVALID_HANDLE_VALUE: Handle = -1;
const ERROR_ALREADY_EXISTS: u32 = 183;
const CREATE_NO_WINDOW: u32 = 0x0800_0000;
const FILE_NOTIFY_CHANGE_FILE_NAME: u32 = 0x0000_0001;
const FILE_NOTIFY_CHANGE_DIR_NAME: u32 = 0x0000_0002;
const FILE_NOTIFY_CHANGE_LAST_WRITE: u32 = 0x0000_0010;
const INFINITE: u32 = 0xFFFF_FFFF;

#[link(name = "kernel32")]
extern "system" {
    fn CreateMutexW(lp_attrs: *const u8, initial_owner: i32, lp_name: *const u16) -> Handle;
    fn GetLastError() -> u32;
    fn CloseHandle(h: Handle) -> i32;
    fn FindFirstChangeNotificationW(path: *const u16, watch_subtree: i32, filter: u32) -> Handle;
    fn FindNextChangeNotification(h: Handle) -> i32;
    fn FindCloseChangeNotification(h: Handle) -> i32;
    fn WaitForMultipleObjects(count: u32, handles: *const Handle, wait_all: i32, timeout_ms: u32) -> u32;
}

#[link(name = "user32")]
extern "system" {
    fn MessageBoxW(hwnd: Handle, text: *const u16, caption: *const u16, utype: u32) -> i32;
    fn FindWindowW(class_name: *const u16, window_name: *const u16) -> Handle;
    fn ShowWindow(hwnd: Handle, cmd_show: i32) -> i32;
    fn SetForegroundWindow(hwnd: Handle) -> i32;
}

fn to_wide(s: &str) -> Vec<u16> {
    OsStr::new(s).encode_wide().chain(std::iter::once(0)).collect()
}

fn show_error(title: &str, msg: &str) {
    let t = to_wide(title);
    let m = to_wide(msg);
    unsafe {
        MessageBoxW(0, m.as_ptr(), t.as_ptr(), 0x0000_0010);
    }
}

fn has_dotnet8_desktop_runtime() -> bool {
    let base = env::var("ProgramFiles").unwrap_or_else(|_| r"C:\Program Files".to_string());
    let shared = Path::new(&base).join(r"dotnet\shared\Microsoft.WindowsDesktop.App");
    if let Ok(entries) = fs::read_dir(shared) {
        for e in entries.flatten() {
            if let Some(name) = e.file_name().to_str() {
                if name.starts_with("8.") {
                    return true;
                }
            }
        }
    }
    false
}

fn activate_existing_main_window() -> bool {
    let title = to_wide("Folico · 匣徽");
    unsafe {
        let hwnd = FindWindowW(std::ptr::null(), title.as_ptr());
        if hwnd != 0 {
            ShowWindow(hwnd, 9);
            SetForegroundWindow(hwnd);
            return true;
        }
    }
    false
}

/// 轻量提取 data\peek-watches.json 中启用的 FolderPath 列表（零 serde 依赖，保持进程 <3MB）。
fn parse_watched_folders(json_path: &Path) -> Vec<String> {
    let Ok(text) = fs::read_to_string(json_path) else {
        return Vec::new();
    };
    let mut folders = Vec::new();
    let needle = "\"FolderPath\"";
    let mut rest = text.as_str();
    while let Some(idx) = rest.find(needle) {
        rest = &rest[idx + needle.len()..];
        if let Some(colon) = rest.find(':') {
            rest = &rest[colon + 1..];
            if let Some(q1) = rest.find('"') {
                rest = &rest[q1 + 1..];
                let mut val = String::new();
                let mut chars = rest.chars().peekable();
                let mut consumed = 0usize;
                while let Some(ch) = chars.next() {
                    consumed += ch.len_utf8();
                    if ch == '\\' {
                        if let Some(esc) = chars.next() {
                            consumed += esc.len_utf8();
                            match esc {
                                '\\' => val.push('\\'),
                                '"' => val.push('"'),
                                'n' => val.push('\n'),
                                other => val.push(other),
                            }
                        }
                    } else if ch == '"' {
                        break;
                    } else {
                        val.push(ch);
                    }
                }
                rest = &rest[consumed..];
                if !val.is_empty() && Path::new(&val).is_dir() && !folders.contains(&val) {
                    folders.push(val);
                }
            }
        }
    }
    folders.truncate(32);
    folders
}

fn extract_json_string_field(json_path: &Path, field: &str) -> Option<String> {
    let text = fs::read_to_string(json_path).ok()?;
    let needle = format!("\"{}\"", field);
    let idx = text.find(&needle)?;
    let rest = &text[idx + needle.len()..];
    let colon = rest.find(':')?;
    let rest = &rest[colon + 1..];
    let q1 = rest.find('"')?;
    let rest = &rest[q1 + 1..];
    let mut val = String::new();
    let mut chars = rest.chars();
    while let Some(ch) = chars.next() {
        if ch == '\\' {
            if let Some(esc) = chars.next() {
                match esc {
                    '\\' => val.push('\\'),
                    '"' => val.push('"'),
                    other => val.push(other),
                }
            }
        } else if ch == '"' {
            break;
        } else {
            val.push(ch);
        }
    }
    if val.trim().is_empty() { None } else { Some(val.trim().to_string()) }
}

fn resolve_active_watch_json(root: &Path) -> PathBuf {
    let has_uninstaller = root.join("unins000.exe").exists();
    let is_portable = !has_uninstaller && (root.join(".portable").exists() || root.join("data").is_dir());
    let roaming = env::var("APPDATA").unwrap_or_default();
    let pointer = if is_portable {
        root.join("storage.json")
    } else {
        PathBuf::from(&roaming).join("Folico").join("storage.json")
    };
    if let Some(custom_data) = extract_json_string_field(&pointer, "DataDir") {
        return PathBuf::from(custom_data).join("peek-watches.json");
    }
    if let Some(custom_root) = extract_json_string_field(&pointer, "DataRoot") {
        let p = PathBuf::from(&custom_root);
        let is_data_dir = p.file_name()
            .and_then(|n| n.to_str())
            .map(|s| s.eq_ignore_ascii_case("data"))
            .unwrap_or(false);
        return if is_data_dir {
            p.join("peek-watches.json")
        } else {
            p.join("data").join("peek-watches.json")
        };
    }
    if is_portable {
        root.join("data").join("peek-watches.json")
    } else {
        PathBuf::from(&roaming).join("Folico").join("peek-watches.json")
    }
}

/// 超低占用后台监听模式：纯 Windows 内核事件 WaitForMultipleObjects（0% 空闲 CPU，<3MB 内存）。
fn run_watch_daemon(root: &Path, app_exe: &Path) {
    let mutex_name = to_wide("Global\\Folico_WatchDaemon_Mutex_v1");
    let mutex = unsafe { CreateMutexW(std::ptr::null(), 1, mutex_name.as_ptr()) };
    if mutex == 0 || unsafe { GetLastError() } == ERROR_ALREADY_EXISTS {
        if mutex != 0 {
            unsafe { CloseHandle(mutex); }
        }
        return;
    }

    let watch_json = resolve_active_watch_json(root);
    let folders = parse_watched_folders(&watch_json);
    if folders.is_empty() {
        unsafe { CloseHandle(mutex); }
        return;
    }

    let filter = FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_DIR_NAME | FILE_NOTIFY_CHANGE_LAST_WRITE;
    let mut handles: Vec<Handle> = Vec::new();
    let mut active_folders: Vec<String> = Vec::new();

    for dir in folders {
        let w = to_wide(&dir);
        let h = unsafe { FindFirstChangeNotificationW(w.as_ptr(), 0, filter) };
        if h != INVALID_HANDLE_VALUE && h != 0 {
            handles.push(h);
            active_folders.push(dir);
        }
    }

    if !handles.is_empty() {
        loop {
            let res = unsafe {
                WaitForMultipleObjects(handles.len() as u32, handles.as_ptr(), 0, INFINITE)
            };
            let idx = res as usize;
            if idx < handles.len() {
                // 3 秒防抖，合并连续写入事件
                thread::sleep(Duration::from_secs(3));
                let _ = unsafe { FindNextChangeNotification(handles[idx]) };
                let target = &active_folders[idx];
                let _ = Command::new(app_exe)
                    .arg("--refresh-peek")
                    .arg(target)
                    .current_dir(app_exe.parent().unwrap_or(root))
                    .creation_flags(CREATE_NO_WINDOW)
                    .status();
            } else {
                break;
            }
        }
    }

    for h in handles {
        unsafe { FindCloseChangeNotification(h); }
    }
    unsafe { CloseHandle(mutex); }
}

fn main() {
    let exe_path = env::current_exe().unwrap_or_else(|_| PathBuf::from("."));
    let root = exe_path.parent().unwrap_or_else(|| Path::new("."));
    let app_dir = root.join("app");
    let app_exe = app_dir.join("Folico.App.exe");

    if !app_exe.exists() {
        show_error("Folico 启动失败", "未找到 app\\Folico.App.exe，请重新解压或安装 Folico。");
        return;
    }

    let args: Vec<String> = env::args().skip(1).collect();
    if args.iter().any(|a| a.eq_ignore_ascii_case("--watch")) {
        run_watch_daemon(root, &app_exe);
        return;
    }

    if activate_existing_main_window() {
        return;
    }

    let is_standalone = app_dir.join("coreclr.dll").exists();
    if !is_standalone && !has_dotnet8_desktop_runtime() {
        show_error(
            "Folico 缺少 .NET 8 桌面运行库",
            "未检测到 .NET 8 Desktop Runtime (x64)。\n\n请下载安装包版 Folico-Setup-win-x64.exe（自动补装运行库），或改用零依赖独立版 Folico-Standalone-win-x64.zip。",
        );
        return;
    }

    let _ = Command::new(&app_exe)
        .args(&args)
        .current_dir(&app_dir)
        .spawn();
}
