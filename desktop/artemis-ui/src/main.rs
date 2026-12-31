#![windows_subsystem = "windows"]
mod bridge;
mod desktop;
mod layout;
mod native;
mod setup;
mod state;
mod theme;
use anyhow::{Result, ensure};
use gpui::{AppContext, Bounds, TitlebarOptions, WindowBounds, WindowOptions, px, size};
use state::Mode;
use std::{path::PathBuf, sync::Arc};

const VERSION: &str = env!("CARGO_PKG_VERSION");
fn main() {
    // D3D11 must present to a redirected HWND. With GPUI's layered
    // DirectComposition host, a cross-process SDL child can stay black.
    // Configure only this process, before any GPUI or worker thread exists.
    unsafe {
        std::env::set_var("GPUI_DISABLE_DIRECT_COMPOSITION", "true");
    }
    if let Err(e) = run() {
        native::error(&format!("{e:#}"));
        std::process::exit(1);
    }
}
fn run() -> Result<()> {
    let exe = std::env::current_exe()?;
    let root = exe.parent().unwrap().to_owned();
    let mut args: Vec<_> = std::env::args().skip(1).collect();
    if setup::entry(&exe, &args)? {
        return Ok(());
    }
    if args.as_slice() == ["--check-update"] {
        native::request_update();
        args = vec!["--manager".into()];
    }
    if args.iter().any(|a| {
        matches!(
            a.as_str(),
            "--probe-vulkan" | "--stop-instance" | "--workspace" | "--workspace-custom"
        )
    }) || (args.iter().any(|a| a == "--headless")
        && !args.iter().any(|a| a == "--start-all" || a == "--manager"))
    {
        let mut p = native::process(bridge::worker(&root));
        if args[0] != "--probe-vulkan" {
            p.arg("--owner");
        }
        let code = p
            .current_dir(&root)
            .args(args)
            .status()?
            .code()
            .unwrap_or(1);
        std::process::exit(code)
    }
    let mode = Mode::from_args(&args)?;
    let key = mode.tag();
    if let Some(lock) = native::Ticket::acquire(&root, &key)? {
        ensure!(
            root.join("version.ini").is_file() && bridge::worker(&root).is_file(),
            "请从安装完成的 ArtemisOS 17 目录启动。"
        );
        launch(root, mode, args, lock);
    }
    Ok(())
}

fn launch(root: PathBuf, mode: Mode, args: Vec<String>, lock: native::Ticket) {
    gpui_kit::application().run(move |cx| {
        gpui_kit::init(cx);
        let (mut width, mut height, mw, mh) = mode.size();
        if let Some(d) = cx.active_display().or_else(|| cx.primary_display()) {
            let area = d.visible_bounds().size;
            let (aw, ah) = (f32::from(area.width) - 26., f32::from(area.height) - 28.);
            width = width.min(aw);
            height = height.min(ah);
            if matches!(mode, Mode::Solo(_)) {
                width = ((height - layout::SOLO_HEAD - layout::SOLO_FOOT) * layout::PORTRAIT
                    + layout::TOOLS)
                    .max(mw);
            }
        }
        let opts = WindowOptions {
            window_bounds: Some(WindowBounds::Windowed(Bounds::centered(
                None,
                size(px(width), px(height)),
                cx,
            ))),
            window_min_size: Some(size(px(mw.min(width)), px(mh.min(height)))),
            titlebar: Some(TitlebarOptions {
                title: Some(mode.title().into()),
                appears_transparent: true,
                ..Default::default()
            }),
            icon: image::load_from_memory(include_bytes!(
                "../../frontend/assets/ArtemisOS17-256.png"
            ))
            .ok()
            .map(|v| Arc::new(v.to_rgba8())),
            is_resizable: !mode.setup(),
            ..Default::default()
        };
        let result = cx.open_window(opts, move |w, cx| {
            native::prepare(w, &lock.name);
            cx.new(|cx| desktop::Desktop::new(root, mode, args, lock, w, cx))
        });
        cx.spawn(async move |cx| {
            let result = result.await;
            cx.update(|cx| {
                if let Err(e) = result {
                    native::error(&format!("图形界面无法启动。{e:#}"));
                    cx.quit();
                    return;
                }
                cx.activate(true);
            });
        })
        .detach();
        cx.on_window_closed(|cx, _| {
            if cx.windows().is_empty() {
                cx.quit();
            }
        })
        .detach();
    });
}
