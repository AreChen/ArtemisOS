//! The installer UI trusts only the engine and archive pinned into this build.
//! The same UI is run from Inno's temporary directory for interactive removal.
use crate::{
    VERSION,
    bridge::{self, Tx},
    desktop::{Desktop, controls::*},
    layout::Rect,
    native,
    state::*,
    theme::*,
};
use anyhow::{Context as _, Result, ensure};
use gpui::{prelude::*, *};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    ffi::OsString,
    fs::{self, File, OpenOptions},
    io::{Read, Seek},
    os::windows::{
        ffi::OsStringExt,
        fs::{MetadataExt, OpenOptionsExt},
    },
    path::{Path, PathBuf},
    ptr::null_mut,
    thread,
    time::{Duration, SystemTime, UNIX_EPOCH},
};
use windows_sys::Win32::{
    Storage::FileSystem::{FILE_ATTRIBUTE_REPARSE_POINT, FILE_SHARE_READ, GetDiskFreeSpaceExW},
    System::Registry::*,
};

const ENGINE: Option<&str> = option_env!("ARTEMIS_ENGINE_SHA");
const PAYLOAD: Option<&str> = option_env!("ARTEMIS_PAYLOAD_SHA");
const SIZE: Option<&str> = option_env!("ARTEMIS_PAYLOAD_SIZE");
const FIXTURE: Option<&str> = option_env!("ARTEMIS_TEST_PRODUCT");
const NAME: &str = "ArtemisOS2-Release";
fn product() -> &'static str {
    FIXTURE.filter(|s| !s.is_empty()).unwrap_or(NAME)
}
fn registered() -> Option<PathBuf> {
    let k = native::wide(format!(
        r"Software\Microsoft\Windows\CurrentVersion\Uninstall\{}_is1",
        product()
    ));
    let mut buf = [0u16; 4096];
    let mut bytes = std::mem::size_of_val(&buf) as u32;
    unsafe {
        if RegGetValueW(
            HKEY_CURRENT_USER,
            k.as_ptr(),
            native::wide("InstallLocation").as_ptr(),
            RRF_RT_REG_SZ | RRF_SUBKEY_WOW6464KEY,
            null_mut(),
            buf.as_mut_ptr().cast(),
            &mut bytes,
        ) != 0
        {
            return None;
        }
    }
    let count = buf.iter().position(|s| *s == 0)?;
    let p = PathBuf::from(OsString::from_wide(&buf[..count]));
    if !p.is_absolute() || !p.is_dir() {
        return None;
    }
    Some(p)
}
fn version(root: &Path) -> Option<String> {
    let content = fs::read_to_string(root.join("version.ini")).ok()?;
    let text = content.trim_start_matches('\u{feff}').trim();
    if !text.starts_with("[ArtemisOS-20-Preview]") {
        return None;
    }
    let value = text
        .lines()
        .find_map(|l| l.strip_prefix("Version="))?
        .trim();
    if !value.starts_with("2.")
        || value.split('.').count() != 3
        || !value.split('.').all(|s| s.parse::<u16>().is_ok())
    {
        return None;
    }
    Some(value.to_owned())
}
pub fn entry(exe: &Path, args: &[String]) -> Result<bool> {
    let dir = exe.parent().unwrap();
    if args.first().is_some_and(|s| s == "--uninstall-ui") {
        ensure!(
            args.len() == 3
                && args[2].parse::<u32>().is_ok()
                && exe
                    .file_name()
                    .is_some_and(|n| n.eq_ignore_ascii_case("ArtemisOS-Remove.exe"))
                && dir.is_absolute()
                && dir
                    .file_name()
                    .is_some_and(|s| s.to_string_lossy().starts_with("is-"))
                && Path::new(&args[1]).is_absolute(),
            "请在 Windows 已安装的应用中卸载 ArtemisOS 17。"
        );
        if let Some(ticket) = native::Ticket::acquire(Path::new(&args[1]), "remove")? {
            crate::launch(dir.to_owned(), Mode::Remove, args.to_vec(), ticket);
        }
        return Ok(true);
    }
    // Environment presence is never a signal to run an installer. In
    // particular, an empty value is Some("") when compiled on Windows.
    if !cfg!(feature = "installer") {
        return Ok(false);
    }
    if let Some(ticket) = native::Ticket::acquire(dir, "install")? {
        crate::launch(dir.to_owned(), Mode::Install, vec![], ticket);
    }
    Ok(true)
}
fn free(dir: &Path) -> Option<u64> {
    let p = dir.ancestors().find(|d| d.is_dir())?;
    let mut available = 0u64;
    let success = unsafe {
        GetDiskFreeSpaceExW(
            native::wide(p).as_ptr(),
            &mut available,
            null_mut(),
            null_mut(),
        )
    };
    (success != 0).then_some(available)
}
fn read_only(path: &Path) -> Result<File> {
    let f = OpenOptions::new()
        .read(true)
        .share_mode(FILE_SHARE_READ)
        .open(path)
        .with_context(|| {
            format!(
                "找不到或无法读取 {}，请将完整的 ZIP 解压到同一目录。",
                path.file_name().unwrap_or_default().to_string_lossy()
            )
        })?;
    ensure!(f.metadata()?.is_file(), "无效的安装文件。");
    Ok(f)
}
fn send(tx: &Tx, stage: &str, percent: u32) {
    bridge::emit(tx, "setup", json!({"stage":stage,"pct":percent}));
}
fn verify(file: &mut File, expected: &str, size: Option<u64>, tx: &Tx) -> Result<()> {
    let len = file.metadata()?.len();
    ensure!(
        len != 0 && size.is_none_or(|n| n == len),
        "安装文件大小不符，请使用完整安装包重新解压。"
    );
    let mut buf = vec![0u8; 2 * 1024 * 1024];
    let mut digest = Sha256::new();
    let mut sum = 0;
    let mut prev = 0;
    loop {
        let n = file.read(&mut buf)?;
        if n == 0 {
            break;
        }
        digest.update(&buf[..n]);
        sum += n as u64;
        if size.is_some() {
            let pct = (sum * 18 / len) as u32;
            if pct > prev {
                send(tx, "正在校验离线文件", pct);
                prev = pct;
            }
        }
    }
    ensure!(
        sum == len && hex::encode(digest.finalize()).eq_ignore_ascii_case(expected),
        "安装文件校验失败，请重新解压完整安装包。"
    );
    Ok(())
}
fn new_log() -> Result<PathBuf> {
    let token = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let dir = std::env::temp_dir().join(format!("ArtemisOS-Setup-{}-{token}", std::process::id()));
    fs::create_dir(&dir)?;
    Ok(dir.join("install.log"))
}
fn same_path(p: &Path, q: &Path) -> bool {
    p.components()
        .map(|c| c.as_os_str().to_string_lossy().to_lowercase())
        .eq(q
            .components()
            .map(|c| c.as_os_str().to_string_lossy().to_lowercase()))
}
// Keep the destination visible, including when the parent uses a long name.
fn directory_label(dir: &Path, width: f32) -> String {
    let whole = dir.display().to_string();
    let budget = (width / 7.).floor().max(14.) as usize;
    let units = |c: char| if c.is_ascii() { 1 } else { 2 };
    if whole.chars().map(units).sum::<usize>() <= budget {
        return whole;
    }
    let prefix = whole.chars().take(3).collect::<String>();
    let mut remaining = budget.saturating_sub(6);
    let tail = whole
        .trim_end_matches(['\\', '/'])
        .chars()
        .rev()
        .take_while(|c| {
            let take = units(*c);
            if take > remaining {
                return false;
            }
            remaining -= take;
            true
        })
        .collect::<Vec<_>>();
    format!("{prefix}…{}", tail.into_iter().rev().collect::<String>())
}
fn guard_path(root: &Path) -> Result<()> {
    ensure!(
        root.is_absolute() && root.parent().is_some(),
        "请选择本机的安装目录。"
    );
    for component in root.ancestors() {
        if let Ok(info) = fs::symlink_metadata(component) {
            ensure!(
                info.is_dir() && info.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0,
                "安装目录中包含链接或无效路径。"
            );
        }
    }
    for file in ["version.ini", "ArtemisOS.exe"] {
        if let Ok(info) = fs::symlink_metadata(root.join(file)) {
            ensure!(
                info.is_file() && info.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0,
                "安装目录中包含无效文件。"
            );
        }
    }
    if root.is_dir() && version(root).is_none() {
        ensure!(
            root.read_dir()?.next().is_none(),
            "请选择空目录，或选择现有的 ArtemisOS 17 目录。"
        );
    }
    Ok(())
}
fn progress_line(line: &str) -> Option<u32> {
    let (_, n) = line.rsplit_once("ArtemisProgress=")?;
    let n = n.trim().parse::<u32>().ok()?;
    (n <= 100).then_some(18 + n * 80 / 100)
}
fn install(folder: &Path, root: &Path, tx: &Tx) -> Result<()> {
    guard_path(root)?;
    let payload = folder.join("payload");
    let basename = format!("ArtemisOS-Offline-Installer-{VERSION}");
    let exe = payload.join(format!("{basename}.exe"));
    let bin = payload.join(format!("{basename}-1.bin"));
    let size = SIZE.context("没有离线文件清单。")?.parse::<u64>()?;
    let mut engine = read_only(&exe)?;
    let mut archive = read_only(&bin)?;
    send(tx, "正在校验离线文件", 0);
    verify(&mut engine, ENGINE.unwrap_or_default(), None, tx)?;
    verify(&mut archive, PAYLOAD.unwrap_or_default(), Some(size), tx)?;
    send(tx, "正在检查安装目录", 18);
    let log = new_log()?;
    bridge::emit(tx, "setup", json!({"log":log.parent()}));
    let mut proc = native::process(exe)
        .current_dir(&payload)
        .args(["/VERYSILENT", "/SUPPRESSMSGBOXES", "/SP-", "/NORESTART"])
        .arg(format!("/DIR={}", root.display()))
        .arg(format!("/LOG={}", log.display()))
        .spawn()
        .context("无法启动安装引擎。请检查日志和 Windows 的应用控制提示。")?;
    let mut offset = 0u64;
    let mut percent = 18;
    let mut pending = String::new();
    let mut reason = "请关闭工作台、模拟器及正在使用该目录的程序后重试。".to_owned();
    let result = loop {
        if let Ok(mut reader) = File::open(&log)
            && reader.seek(std::io::SeekFrom::Start(offset)).is_ok()
        {
            let mut contents = vec![];
            if let Ok(n) = reader.take(512 * 1024).read_to_end(&mut contents) {
                offset += n as u64;
                pending.push_str(&String::from_utf8_lossy(&contents).replace('\0', ""));
                while let Some(pos) = pending.find('\n') {
                    let line = pending.drain(..=pos).collect::<String>();
                    if let Some(next) = progress_line(&line)
                        && next > percent
                    {
                        percent = next;
                        send(
                            tx,
                            if percent < 97 {
                                "正在安装 Android 17 和工作台"
                            } else {
                                "正在创建快捷方式"
                            },
                            percent,
                        );
                    }
                    if let Some((_, e)) = line.split_once("ArtemisFailure=") {
                        reason = e.trim().into();
                    }
                }
            }
        }
        if let Some(status) = proc.try_wait()? {
            break status;
        }
        thread::sleep(Duration::from_millis(130));
    };
    drop((archive, engine));
    ensure!(
        result.success(),
        "安装未完成（{}）。{reason}\n日志保存在 {}",
        result.code().unwrap_or(-1),
        log.display()
    );
    ensure!(
        version(root).as_deref() == Some(VERSION)
            && root.join("ArtemisOS.exe").is_file()
            && bridge::worker(root).is_file()
            && root.join("preview/engine/emulator.exe").is_file()
            && root
                .join("sdk/system-images/android-37.0/google_apis/x86_64/system.img")
                .is_file()
            && registered().is_some_and(|p| same_path(&p, root)),
        "安装目录或版本核对失败，请查看 {}",
        log.display()
    );
    Ok(())
}

fn monitor_removal(dir: PathBuf, pid: u32, tx: Tx) -> Result<()> {
    use windows_sys::Win32::{
        Foundation::{CloseHandle, WAIT_TIMEOUT},
        System::Threading::{OpenProcess, PROCESS_SYNCHRONIZE, WaitForSingleObject},
    };
    let handle = unsafe { OpenProcess(PROCESS_SYNCHRONIZE, 0, pid) };
    ensure!(!handle.is_null(), "卸载程序已关闭。");
    let opened = (|| -> Result<()> {
        fs::write(dir.join("window.pid"), std::process::id().to_string())?;
        let mut last = String::new();
        loop {
            if tx.is_closed() {
                return Ok(());
            }
            if let Ok(status) = fs::read_to_string(dir.join("state"))
                && status != last
            {
                match status.trim() {
                    "checking" => send(&tx, "正在检查应用状态", 18),
                    "removing" => send(&tx, "正在移除程序和快捷方式", 44),
                    "finishing" => send(&tx, "正在保留实例数据", 90),
                    "done" => {
                        send(&tx, "已卸载", 100);
                        return Ok(());
                    }
                    "blocked" => {
                        anyhow::bail!("请先停止所有实例并退出工作台和单机窗口，然后重新卸载。")
                    }
                    "incomplete" => {
                        anyhow::bail!("部分程序文件仍被占用。请关闭正在使用的程序后重试。")
                    }
                    _ => {}
                }
                last = status;
            }
            ensure!(
                unsafe { WaitForSingleObject(handle, 150) } == WAIT_TIMEOUT,
                "卸载进程已关闭，未确认卸载结果。"
            );
        }
    })();
    unsafe {
        CloseHandle(handle);
    }
    opened
}
fn failed(tx: &Tx, e: anyhow::Error) {
    bridge::emit(tx, "setup", json!({"error":format!("{e:#}")}));
}

#[derive(Clone, Copy, PartialEq)]
enum Phase {
    Ready,
    Running,
    Done,
    Error,
}
pub struct Setup {
    remove: bool,
    folder: PathBuf,
    target: PathBuf,
    discovered: bool,
    old: Option<String>,
    room: Option<u64>,
    phase: Phase,
    percent: u32,
    status: String,
    log: Option<PathBuf>,
}
impl Setup {
    pub fn new(folder: &Path, mode: Mode, args: &[String], tx: &Tx) -> Self {
        let remove = mode == Mode::Remove;
        let discovered = registered();
        let target = if remove {
            PathBuf::from(&args[1])
        } else if let Some(existing) = discovered.as_ref() {
            existing.clone()
        } else if product() != NAME {
            folder.join("Test App")
        } else {
            PathBuf::from(std::env::var_os("LOCALAPPDATA").unwrap_or_default())
                .join("Programs")
                .join("ArtemisOS2")
        };
        if remove {
            let dir = folder.to_owned();
            let pid = args[2].parse::<u32>().unwrap();
            let tx = tx.clone();
            thread::spawn(move || {
                if let Err(e) = monitor_removal(dir, pid, tx.clone()) {
                    failed(&tx, e);
                }
            });
        }
        Self {
            remove,
            folder: folder.to_owned(),
            old: version(&target),
            room: free(&target),
            target,
            discovered: discovered.is_some(),
            phase: Phase::Ready,
            percent: 0,
            status: String::new(),
            log: None,
        }
    }
    pub fn progress(&mut self, data: Value) {
        if let Some(path) = data["folder"].as_str()
            && !self.discovered
            && !self.busy()
            && !self.remove
        {
            let mut p = PathBuf::from(path);
            if version(&p).is_none()
                && !p
                    .file_name()
                    .is_some_and(|s| s.eq_ignore_ascii_case("ArtemisOS2"))
            {
                p.push("ArtemisOS2");
            }
            self.target = p;
            self.old = version(&self.target);
            self.room = free(&self.target);
            self.phase = Phase::Ready;
        } else if let Some(folder) = data["log"].as_str() {
            self.log = Some(folder.into());
        } else if let Some(error) = data["error"].as_str() {
            self.phase = Phase::Error;
            self.status = error.to_owned();
        } else if let Some(stage) = data["stage"].as_str() {
            self.percent = data["pct"].as_u64().unwrap_or_default().min(100) as u32;
            self.status = stage.to_owned();
            self.phase = if self.percent == 100 {
                Phase::Done
            } else {
                Phase::Running
            };
        }
    }
    pub fn busy(&self) -> bool {
        self.phase == Phase::Running
    }
    pub fn primary(&self) -> Option<Cmd> {
        match self.phase {
            Phase::Ready if !self.remove => Some(Cmd::Proceed),
            Phase::Done => Some(Cmd::Quit),
            _ => None,
        }
    }
    pub fn action(
        &mut self,
        cmd: &Cmd,
        tx: &Tx,
        _: &Window,
        cx: &mut Context<Desktop>,
    ) -> Result<()> {
        if self.busy() {
            return Ok(());
        }
        match cmd {
            Cmd::ChooseDir if !self.remove && !self.discovered => {
                let paths = cx.prompt_for_paths(PathPromptOptions {
                    files: false,
                    directories: true,
                    multiple: false,
                    prompt: Some("选择安装位置".into()),
                });
                let tx = tx.clone();
                cx.spawn(async move |_, _| {
                    if let Ok(Ok(Some(p))) = paths.await
                        && let Some(p) = p.first()
                    {
                        bridge::emit(&tx, "setup", json!({"folder":p}));
                    }
                })
                .detach();
            }
            Cmd::Proceed if self.phase == Phase::Ready => {
                self.percent = 0;
                if self.remove {
                    fs::write(self.folder.join("confirm"), b"remove")
                        .context("无法确认卸载操作。")?;
                    self.status = "正在准备卸载".into();
                } else {
                    let (dir, root, tx) = (self.folder.clone(), self.target.clone(), tx.clone());
                    self.status = "正在准备安装".into();
                    thread::spawn(move || match install(&dir, &root, &tx) {
                        Ok(()) => send(&tx, "已安装", 100),
                        Err(e) => failed(&tx, e),
                    });
                }
                self.phase = Phase::Running;
            }
            Cmd::RunInstalled if self.phase == Phase::Done && !self.remove => {
                bridge::launch(&self.target, &["--manager"])?;
            }
            Cmd::GoBack if !self.remove => {
                self.phase = Phase::Ready;
                self.percent = 0;
                self.status.clear();
                self.log = None;
            }
            Cmd::InstallLog => {
                if let Some(dir) = self.log.as_deref().filter(|p| p.is_dir()) {
                    native::open_dir(dir)?;
                }
            }
            Cmd::License => native::open_dir(&self.folder.join("licenses"))?,
            _ => {}
        }
        Ok(())
    }

    pub fn view(
        &self,
        width: f32,
        height: f32,
        alpha: f32,
        controls: Div,
        cx: &mut Context<Desktop>,
    ) -> Div {
        let tight = height < 453.;
        let left = if width < 610. {
            0.
        } else {
            (width * 0.395).round()
        };
        let pad = if width < 690. { 22. } else { 34. };
        let body_w = width - left - 2. * pad;
        let hero = at(Rect::new(0., 0., left, height))
            .flex()
            .flex_col()
            .bg(gradient(0x182e56, 0x111633))
            .border_r_1()
            .border_color(rgb(0x2b3954))
            .child(
                row()
                    .mx(px(24.))
                    .mt(px(25.))
                    .gap(px(11.))
                    .child(logo(36.))
                    .child(title("ArtemisOS", 22.).font_family("Segoe UI"))
                    .child(chip("17", BLUE)),
            )
            .child(
                col()
                    .flex_1()
                    .justify_center()
                    .items_center()
                    .child(art(left - 8.)),
            )
            .child(
                col()
                    .mx(px(26.))
                    .mb(px(if tight { 19. } else { 33. }))
                    .gap(px(7.))
                    .child(title("Android 17", 22.).font_family("Segoe UI"))
                    .child(
                        text(format!("Windows  x64    /    v{VERSION}"), 13., 0xabbce7)
                            .font_family("Segoe UI"),
                    ),
            );
        let upgrade = self.old.is_some();
        let repair = self.old.as_deref() == Some(VERSION);
        let (heading, subtitle) = match self.phase {
            Phase::Ready if self.remove => (
                "卸载 ArtemisOS 17",
                "将移除模拟器程序、运行组件和快捷方式。",
            ),
            Phase::Ready if repair => ("修复当前安装", "重新安装程序文件，保留所有实例和设置。"),
            Phase::Ready if upgrade => (
                "更新 ArtemisOS 17",
                "发现已有安装。更新将保留应用、文件和实例设置。",
            ),
            Phase::Ready => (
                "安装 ArtemisOS 17",
                "包含单机窗口、多开工作台和 Android 17 系统。",
            ),
            Phase::Running if self.remove => ("正在卸载", "正在移除程序组件，请保持窗口打开。"),
            Phase::Running => ("正在安装", "离线安装正在进行，可以最小化此窗口。"),
            Phase::Error if self.remove => ("卸载未完成", ""),
            Phase::Error => ("安装未完成", ""),
            Phase::Done if self.remove => (
                "已卸载 ArtemisOS 17",
                "已保留实例数据。重新安装到原目录即可继续使用。",
            ),
            Phase::Done if upgrade => ("更新完成", "可以打开工作台继续使用原来的实例。"),
            Phase::Done => ("安装完成", "打开多开工作台，启动你的第一台 Android 设备。"),
        };
        let mut content = col().w_full().gap(px(if tight { 9. } else { 15. })).child(
            row()
                .gap(px(9.))
                .when(self.phase == Phase::Done, |b| {
                    b.child(icon("check", 24., MINT))
                })
                .when(self.phase == Phase::Error, |b| {
                    b.child(icon("info", 24., AMBER))
                })
                .child(title(heading, if body_w < 342. { 22. } else { 26. })),
        );
        if !subtitle.is_empty() {
            content = content.child(copy(subtitle, 14., MUTED));
        }
        let mut actions = row().w_full().justify_end().gap(px(9.));
        if self.phase == Phase::Running {
            content = content
                .child(
                    col()
                        .mt(px(17.))
                        .gap(px(11.))
                        .child(
                            row()
                                .justify_between()
                                .child(text(self.status.clone(), 13., INK))
                                .child(title(format!("{}%", self.percent), 14.)),
                        )
                        .child(
                            div().w_full().h(px(7.)).bg(rgb(LINE)).rounded_full().child(
                                div()
                                    .h_full()
                                    .w(px(body_w * self.percent as f32 / 100.))
                                    .rounded_full()
                                    .bg(gradient(0x5584ff, 0x72e1df)),
                            ),
                        ),
                )
                .child(text(directory_label(&self.target, body_w), 12., MUTED).truncate());
        } else if self.phase == Phase::Error {
            content = content.child(
                col()
                    .id("install-error")
                    .overflow_y_scroll()
                    .max_h(px(height - 231.))
                    .p(px(12.))
                    .bg(rgb(RAISED))
                    .rounded(px(9.))
                    .child(copy(self.status.clone(), 13., INK)),
            );
            if self.log.is_some() {
                actions = actions.child(button("log", "", "打开日志", Cmd::InstallLog, false, cx));
            }
            actions = actions.child(button("exit", "", "关闭", Cmd::Quit, false, cx));
            if !self.remove {
                actions =
                    actions.child(button("again", "return", "返回安装", Cmd::GoBack, true, cx));
            }
        } else {
            let mut dir = col()
                .gap(px(8.))
                .child(
                    row()
                        .gap(px(8.))
                        .child(icon("folder", 16., BLUE))
                        .child(text(
                            if self.remove {
                                "原安装位置"
                            } else {
                                "安装位置"
                            },
                            13.,
                            MUTED,
                        ))
                        .when_some(
                            self.old
                                .as_ref()
                                .filter(|_| !self.remove && self.phase == Phase::Ready),
                            |bar, old| bar.child(chip(format!("v{old}"), MINT)),
                        ),
                )
                .child(
                    text(
                        directory_label(
                            &self.target,
                            body_w
                                - if !self.remove && !self.discovered && self.phase == Phase::Ready
                                {
                                    104.
                                } else {
                                    35.
                                },
                        ),
                        13.,
                        INK,
                    )
                    .truncate(),
                );
            if self.phase == Phase::Done && self.remove {
                dir = dir.child(text("重装时请使用此目录", 12., MUTED));
            }
            let change = !self.remove && !self.discovered && self.phase == Phase::Ready;
            let mut card = row()
                .p(px(14.))
                .rounded(px(11.))
                .border_1()
                .border_color(rgb(LINE))
                .bg(rgb(PANEL))
                .gap(px(6.))
                .child(dir.flex_1().min_w(px(0.)));
            if change {
                card =
                    card.child(button("browse", "", "更改", Cmd::ChooseDir, false, cx).h(px(31.)));
            }
            content = content.child(card.mt(px(6.)).id("dir-card").tooltip({
                let path = self.target.display().to_string();
                move |_, cx| cx.new(|_| Tip(path.clone().into())).into()
            }));
            if self.phase == Phase::Ready {
                if self.remove || upgrade {
                    content =
                        content.child(row().gap(px(7.)).child(icon("shield", 16., MINT)).child(
                            text(
                                if self.remove {
                                    "保留已安装的应用、文件和虚拟 SD 卡"
                                } else {
                                    "请先停止所有实例并退出旧版工作台"
                                },
                                12.,
                                MUTED,
                            ),
                        ));
                } else if let Some(n) = self.room {
                    content = content.child(text(
                        format!(
                            "可用空间  {:.1} GiB    ·    建议预留 16 GiB",
                            n as f64 / 1073741824.
                        ),
                        12.,
                        MUTED,
                    ));
                }
                actions = actions.child(button("exit", "", "取消", Cmd::Quit, false, cx));
                if self.remove {
                    actions = actions.child(
                        button("remove", "trash", "确认卸载", Cmd::Proceed, false, cx)
                            .border_color(rgb(0x9c5265))
                            .bg(rgb(0x6d3044))
                            .hover(|b| b.bg(rgb(0x97364a))),
                    );
                } else {
                    actions = actions.child(
                        button(
                            "start",
                            "next",
                            if repair {
                                "修复安装"
                            } else if upgrade {
                                "立即更新"
                            } else {
                                "立即安装"
                            },
                            Cmd::Proceed,
                            true,
                            cx,
                        )
                        .h(px(40.)),
                    );
                }
            } else if self.remove {
                actions = actions.child(button("exit", "check", "完成", Cmd::Quit, true, cx));
            } else {
                actions = actions
                    .child(button("exit", "", "完成", Cmd::Quit, false, cx))
                    .child(
                        button("launch", "grid", "打开工作台", Cmd::RunInstalled, true, cx)
                            .h(px(40.)),
                    );
            }
        }
        let license =
            !self.remove && self.phase == Phase::Ready && self.folder.join("licenses").is_dir();
        let body = at(Rect::new(left + pad, 42., body_w, height - 42.))
            .flex()
            .flex_col()
            .pb(px(if tight { 20. } else { 32. }))
            .child(col().flex_1().justify_center().child(content))
            .child(
                row()
                    .gap(px(4.))
                    .when(license, |r| {
                        r.child(
                            action("lic", Cmd::License, cx)
                                .px(px(4.))
                                .h(px(32.))
                                .child(text("许可说明", 12., BLUE)),
                        )
                    })
                    .child(actions.flex_1()),
            );
        div()
            .size_full()
            .relative()
            .when(left > 0., |root| root.child(hero))
            .child(body.opacity(alpha))
            .child(
                at(Rect::new(0., 0., width, 44.))
                    .flex()
                    .items_center()
                    .pr(px(8.))
                    .child(drag())
                    .child(controls),
            )
    }
}

#[cfg(test)]
mod tests {
    use super::{
        Digest, Result, Sha256, SystemTime, UNIX_EPOCH, fs, guard_path, progress_line, read_only,
        verify, version,
    };
    #[test]
    fn progress_is_bounded_and_cannot_finish_the_install() {
        assert_eq!(progress_line("14:00:00 ArtemisProgress=0\n"), Some(18));
        assert_eq!(progress_line("  ArtemisProgress=50\r\n"), Some(58));
        assert_eq!(progress_line("ArtemisProgress=100"), Some(98));
        for s in [
            "Wrong key=98",
            "ArtemisProgress=101",
            "ArtemisProgress=-1",
            "ArtemisProgress=4%",
        ] {
            assert_eq!(progress_line(s), None);
        }
    }
    #[test]
    fn existing_installations_are_distinct_from_unrelated_directories() -> Result<()> {
        let tmp = std::env::temp_dir().join(format!(
            "ArtemisUI-setup-test-{}-{}",
            std::process::id(),
            SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos()
        ));
        fs::create_dir(&tmp)?;
        let file = tmp.join("version.ini");
        assert!(guard_path(&tmp).is_ok());
        for invalid in [
            "[ArtemisOS-20-Preview]\nVersion=1.3.2",
            "[Other]\nVersion=2.4.2",
            "[ArtemisOS-20-Preview]\nVersion=2.x",
        ] {
            fs::write(&file, invalid)?;
            assert!(guard_path(&tmp).is_err());
        }
        fs::write(&file, "\u{feff}[ArtemisOS-20-Preview]\r\nVersion=2.4.2\r\n")?;
        assert_eq!(version(&tmp).as_deref(), Some("2.4.2"));
        assert!(guard_path(&tmp).is_ok());
        fs::remove_file(file)?;
        fs::remove_dir(tmp)?;
        Ok(())
    }
    #[test]
    fn short_or_corrupt_payload_cannot_be_used() -> Result<()> {
        let (tx, rx) = async_channel::unbounded();
        let file = std::env::current_exe()?;
        let size = file.metadata()?.len();
        let expected = hex::encode(Sha256::digest(fs::read(&file)?));
        assert!(verify(&mut read_only(&file)?, &expected, Some(size + 1), &tx).is_err());
        assert!(rx.is_empty());
        assert!(verify(&mut read_only(&file)?, &"0".repeat(64), None, &tx).is_err());
        verify(&mut read_only(&file)?, &expected, Some(size), &tx)?;
        assert_eq!(
            std::iter::from_fn(|| rx.try_recv().ok())
                .last()
                .unwrap()
                .data["pct"],
            18
        );
        Ok(())
    }
}
