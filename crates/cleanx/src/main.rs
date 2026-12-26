//! CleanX 入口：命令行解析、后端选择、图形界面或命令行分发。

#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod app;
mod cli;
mod fonts;
mod mock_backend;
mod screenshot;
mod theme;
mod widgets;

use clap::Parser;

fn main() -> eframe::Result<()> {
    env_logger::Builder::from_env(env_logger::Env::default().default_filter_or("info")).init();
    let cli = cli::Cli::parse();

    match &cli.cmd {
        Some(cli::Cmd::Gui) => run_gui(&cli),
        Some(cli::Cmd::Scan { out, retention_days, threads }) => {
            let code = cli::run_scan(
                cli::make_backend(cli.demo),
                out.clone(),
                *retention_days,
                *threads,
            );
            std::process::exit(code);
        }
        Some(cli::Cmd::Clean { ids, mode, dry_run, retention_days, out }) => {
            let code = cli::run_clean(
                cli::make_backend(cli.demo),
                ids.clone(),
                *mode,
                *dry_run,
                *retention_days,
                out.clone(),
            );
            std::process::exit(code);
        }
        None => run_gui(&cli),
    }
}

fn run_gui(cli: &cli::Cli) -> eframe::Result<()> {
    let (width, height) = cli
        .size
        .as_deref()
        .and_then(parse_size)
        .unwrap_or((1280.0, 800.0));
    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_inner_size([width, height])
            .with_min_inner_size([900.0, 600.0])
            .with_title("CleanX"),
        // 主题不在这里定：eframe 0.29 没有对应的选项，要在 App::new 里用 ctx.set_theme 固定成深色。
        ..Default::default()
    };
    let config = app::RunConfig {
        screenshot: cli.screenshot.clone(),
        state: cli.state.clone(),
        report: cli.report.clone(),
        select: cli.select.clone(),
        demo: cli.demo,
    };
    eframe::run_native(
        "CleanX",
        options,
        Box::new(move |cc| Ok(Box::new(app::App::new(cc, config)))),
    )
}

fn parse_size(text: &str) -> Option<(f32, f32)> {
    let (width, height) = text.split_once(['x', 'X', '*'])?;
    let width = width.trim().parse().ok()?;
    let height = height.trim().parse().ok()?;
    Some((width, height))
}

/// 把系统标题栏换成深色，和界面配色一致。
///
/// 只改自己这个窗口的外观：按标题找到窗口之后，还要确认它属于当前进程，免得改到别的程序
/// 恰好也叫这个名的窗口。系统不支持这些属性时什么都不发生。
#[cfg(windows)]
fn darken_title_bar(title: &str) {
    #[link(name = "user32")]
    extern "system" {
        fn FindWindowW(class_name: *const u16, window_name: *const u16) -> *mut core::ffi::c_void;
        fn GetWindowThreadProcessId(window: *mut core::ffi::c_void, process_id: *mut u32) -> u32;
        fn GetCurrentProcessId() -> u32;
    }
    #[link(name = "dwmapi")]
    extern "system" {
        fn DwmSetWindowAttribute(
            window: *mut core::ffi::c_void,
            attribute: u32,
            value: *const core::ffi::c_void,
            size: u32,
        ) -> i32;
    }

    // DWMWA_USE_IMMERSIVE_DARK_MODE：新版系统的编号是 20，Windows 10 早期是 19。
    const DARK_MODE: [u32; 2] = [20, 19];
    // DWMWA_CAPTION_COLOR
    const CAPTION_COLOR: u32 = 35;
    // COLORREF 的字节序是 0x00BBGGRR，对应界面底色 #0B1326。
    const CAPTION: u32 = 0x0026_130B;

    let title: Vec<u16> = title.encode_utf16().chain(std::iter::once(0)).collect();
    unsafe {
        let window = FindWindowW(std::ptr::null(), title.as_ptr());
        if window.is_null() {
            return;
        }
        let mut process_id = 0u32;
        GetWindowThreadProcessId(window, &mut process_id);
        if process_id != GetCurrentProcessId() {
            return;
        }
        let dark: i32 = 1;
        let size = std::mem::size_of::<i32>() as u32;
        for attribute in DARK_MODE {
            if DwmSetWindowAttribute(window, attribute, std::ptr::from_ref(&dark).cast(), size) == 0 {
                break;
            }
        }
        DwmSetWindowAttribute(
            window,
            CAPTION_COLOR,
            std::ptr::from_ref(&CAPTION).cast(),
            std::mem::size_of::<u32>() as u32,
        );
    }
}

#[cfg(not(windows))]
fn darken_title_bar(_title: &str) {}
