use crate::{
    VERSION,
    bridge::{self, Bridge, Event, Tx},
    layout::*,
    native,
    setup::Setup,
    state::*,
    theme::*,
};
use anyhow::{Result, bail, ensure};
use gpui::{prelude::*, *};
use gpui_ce_motion::{Easing, Motion, MotionState, Target, Transition};
use serde_json::{Value, json};
use std::{
    collections::{BTreeMap, VecDeque},
    path::PathBuf,
    time::{Duration, Instant},
};
pub(crate) mod controls;
mod inspector;
mod views;

pub struct Desktop {
    mode: Mode,
    root: PathBuf,
    _lock: native::Ticket,
    focus: FocusHandle,
    tx: Tx,
    worker: Option<Bridge>,
    devices: BTreeMap<u8, Device>,
    selected: u8,
    focused: u8,
    sheet: Sheet,
    dialog: Option<Dialog>,
    pinned: bool,
    hidden: bool,
    quality: Option<bool>,
    queue: VecDeque<u8>,
    next_start: Instant,
    start_all: bool,
    first_sync: bool,
    rail: f32,
    expanded: f32,
    resizing: bool,
    adapters: Vec<Adapter>,
    fps: String,
    toast: Option<(String, Instant)>,
    closing: bool,
    close_seconds: u64,
    again: bool,
    epoch: u32,
    reduced: bool,
    entrance: MotionState,
    start: Instant,
    setup: Option<Setup>,
    prefer_aspect: f32,
}
impl Desktop {
    pub fn new(
        root: PathBuf,
        mode: Mode,
        args: Vec<String>,
        lock: native::Ticket,
        w: &mut Window,
        cx: &mut Context<Self>,
    ) -> Self {
        let (tx, rx) = async_channel::unbounded();
        let now = Instant::now();
        let rail = read_rail(&root);
        let focus = cx.focus_handle();
        focus.focus(w, cx);
        let mut this = Self {
            mode,
            root,
            _lock: lock,
            focus,
            tx: tx.clone(),
            worker: None,
            devices: BTreeMap::new(),
            selected: mode.id(),
            focused: 0,
            sheet: if matches!(mode, Mode::Config(_)) {
                Sheet::Settings
            } else {
                Sheet::Info
            },
            dialog: None,
            pinned: false,
            hidden: args.iter().any(|s| s == "--headless"),
            quality: None,
            queue: VecDeque::new(),
            next_start: now,
            start_all: args.iter().any(|s| s == "--start-all"),
            first_sync: true,
            rail,
            expanded: if rail == MINI { RAIL } else { rail },
            resizing: false,
            adapters: vec![],
            fps: String::new(),
            toast: None,
            closing: false,
            close_seconds: 0,
            again: false,
            epoch: native::display_epoch(),
            reduced: native::reduced_motion(),
            entrance: MotionState::default(),
            start: now,
            setup: None,
            prefer_aspect: PORTRAIT,
        };
        let weak = cx.weak_entity();
        w.on_window_should_close(cx, move |w, cx| {
            let _ = weak.update(cx, |app, cx| app.act(Cmd::Quit, w, cx));
            false
        });
        cx.spawn_in(w, async move |weak, cx| {
            while let Ok(event) = rx.recv().await {
                if cx
                    .update(|w, cx| {
                        weak.update(cx, |this, cx| {
                            this.receive(event, w, cx);
                            for _ in 0..30 {
                                if let Ok(extra) = rx.try_recv() {
                                    this.receive(extra, w, cx)
                                } else {
                                    break;
                                }
                            }
                        })
                    })
                    .is_err()
                {
                    break;
                }
            }
        })
        .detach();
        if mode.setup() {
            this.setup = Some(Setup::new(&this.root, mode, &args, &tx));
        } else {
            match Bridge::start(&this.root, &args, tx) {
                Ok(bridge) => {
                    this.worker = Some(bridge);
                }
                Err(e) => this.dialog = Some(Dialog::Error(format!("{e:#}"))),
            }
        }
        this
    }
    fn send(&self, v: Value) {
        if let Some(b) = &self.worker {
            b.send(v);
        }
    }
    fn tell(&self, id: u8, cmd: &str) {
        if let Some(d) = self.devices.get(&id) {
            self.send(json!({"id":id,"cmd":cmd,"generation":d.generation}));
        }
    }
    fn notify(&mut self, msg: impl Into<String>, w: &mut Window, cx: &mut Context<Self>) {
        let now = Instant::now();
        self.toast = Some((msg.into(), now));
        cx.spawn_in(w, async move |weak, cx| {
            cx.background_executor()
                .timer(Duration::from_millis(4200))
                .await;
            let _ = weak.update(cx, |this, cx| {
                if this.toast.as_ref().is_some_and(|t| t.1 == now) {
                    this.toast = None;
                    cx.notify();
                }
            });
        })
        .detach();
    }
    fn receive(&mut self, e: Event, w: &mut Window, cx: &mut Context<Self>) {
        let id = e.id;
        let data = e.data;
        let s = data.as_str().unwrap_or_default();
        if e.kind == "close-error" && self.closing {
            self.closing = false;
            self.dialog = Some(Dialog::Error(s.to_owned()));
            cx.notify();
            return;
        }
        if e.kind == "exit" {
            self.worker = None;
            if self.closing {
                if self.mode == Mode::Desk && data.as_i64() != Some(0) {
                    self.closing = false;
                    self.dialog = Some(Dialog::Error(
                        "运行组件异常退出，请重新打开工作台确认实例已停止。".into(),
                    ));
                    cx.notify();
                    return;
                }
                if self.again {
                    self._lock.release();
                    if let Err(err) =
                        bridge::launch(&self.root, &["--instance", &self.mode.id().to_string()])
                    {
                        self.dialog = Some(Dialog::Error(err.to_string()));
                        self.closing = false;
                        cx.notify();
                        return;
                    }
                }
                cx.quit();
            } else if self.dialog.is_none() {
                self.dialog = Some(Dialog::Error(
                    "运行组件已退出，请关闭窗口后重新打开。".into(),
                ));
                cx.notify();
            }
            return;
        }
        if self.closing {
            return;
        }
        if e.generation != 0
            && e.kind != "detached"
            && !self
                .devices
                .get(&id)
                .is_some_and(|d| d.generation == e.generation)
            && !(self.mode.solo() && e.generation == 1 && id == self.mode.id())
        {
            return;
        }
        match e.kind.as_str() {
            "synced" => {
                if self.first_sync {
                    self.first_sync = false;
                    if self.start_all {
                        self.batch();
                    }
                    cx.notify();
                }
                self.advance(w, cx);
                return;
            }
            "state" => {
                let Ok(st) = serde_json::from_value::<Snapshot>(data) else {
                    return;
                };
                if self.mode == Mode::Desk
                    && self
                        .devices
                        .get(&id)
                        .is_some_and(|d| d.state.ready && d.state.identity != st.identity)
                {
                    self.detach(id);
                }
                let d = self.devices.entry(id).or_default();
                // A telemetry-only refresh must not reconnect a detached display.
                if d.state.identity == st.identity && d.state.health != st.health {
                    d.state.health = st.health.clone();
                    if d.state == st {
                        cx.notify();
                        return;
                    }
                }
                if self.mode.solo() {
                    d.generation = 1;
                }
                if st.running {
                    d.pending = None;
                }
                if d.state.running && !st.running {
                    d.display_error.clear();
                    d.aspect = None;
                    d.hidden = None;
                    d.actual_renderer.clear();
                    if self.focused == id {
                        self.focused = 0;
                    }
                }
                if d.stop_when_running && st.running {
                    d.stop_when_running = false;
                    d.stopping = Some(Instant::now());
                    if let Some(b) = &self.worker {
                        b.send(json!({"cmd":"stop","id":id,"identity":st.identity}));
                    }
                }
                // A manual settings tab belongs to this run only. Never interrupt
                // a field editor or switch tabs on a periodic status refresh.
                if self.mode == Mode::Desk
                    && id == self.selected
                    && self.sheet == Sheet::Settings
                    && (!st.running || !d.state.ready || st.identity != d.state.identity)
                {
                    self.sheet = Sheet::Info;
                }
                d.state = st;
                self.reconcile(id);
            }
            "status" => {
                let d = self.devices.entry(id).or_default();
                let status = data["title"].as_str().unwrap_or_default();
                let detail = data["detail"].as_str().unwrap_or_default();
                d.status = status.into();
                if status == "已连接" && self.mode.solo() {
                    d.actual_renderer = detail.into();
                }
            }
            "surface" => {
                let d = self.devices.entry(id).or_default();
                d.connecting = false;
                match native::Surface::embed(
                    data["hwnd"].as_i64().unwrap_or_default(),
                    data["pid"].as_u64().unwrap_or_default() as u32,
                    w,
                ) {
                    Ok(surface) => {
                        d.surface = Some(surface);
                        d.display_error.clear();
                    }
                    Err(err) => d.display_error = err.to_string(),
                }
            }
            "size" => {
                let ratio =
                    data[0].as_f64().unwrap_or_default() / data[1].as_f64().unwrap_or_default();
                if !(0.1..=10.).contains(&ratio) {
                    return;
                }
                let ratio = ratio as f32;
                self.devices.entry(id).or_default().aspect = Some(ratio);
                if self.mode.solo() && (ratio - self.prefer_aspect).abs() > 0.02 {
                    self.fit_solo(ratio, w);
                }
            }
            "notice" => self.notify(
                if self.mode.solo() {
                    s.to_string()
                } else {
                    format!("{id:02}  ·  {s}")
                },
                w,
                cx,
            ),
            "failed" => {
                let d = self.devices.entry(id).or_default();
                d.surface = None;
                d.connecting = false;
                d.display_error = s.into();
            }
            "detached" => {
                if let Some(d) = self.devices.get_mut(&id)
                    && d.retiring == Some(e.generation)
                {
                    d.retiring = None;
                    self.reconcile(id);
                }
            }
            "adapters" => self.adapters = serde_json::from_value(data).unwrap_or_default(),
            "saved" => self.notify("已保存，下次启动此实例时生效", w, cx),
            "created" => {
                self.show_panel(id, Sheet::Info);
                self.notify(format!("已创建实例 {id:02}"), w, cx);
            }
            "removed" => {
                self.devices.remove(&id);
                if self.selected == id {
                    self.show_panel(0, Sheet::Info);
                }
                self.notify(format!("已移除实例 {id:02}"), w, cx);
            }
            "native" => native::hide(w),
            "existing" => {
                let _ = bridge::launch(&self.root, &["--manager"]);
                self.closing = true;
                cx.quit();
                return;
            }
            "shutdown" => {
                self.close(cx);
                return;
            }
            "error" | "fatal" => {
                if let Some(d) = self.devices.get_mut(&id) {
                    d.pending = None;
                    if d.stopping.is_some() {
                        d.stopping = None;
                        d.restart = None;
                    }
                }
                self.dialog = Some(Dialog::Error(s.to_owned()));
            }
            "offer" | "staged" => {
                if let Some(msg) = data["error"].as_str() {
                    self.dialog = Some(Dialog::Error(msg.into()));
                } else if e.kind == "offer" {
                    self.dialog = Some(Dialog::Offer(data));
                } else if let Some(Dialog::Staging(digest)) = &self.dialog {
                    let stage = data["stage"].as_str().unwrap_or("");
                    match self
                        .check_idle()
                        .and_then(|_| bridge::apply(&self.root, digest, stage))
                    {
                        Ok(()) => {
                            self.dialog = None;
                            self.close(cx);
                            return;
                        }
                        Err(err) => self.dialog = Some(Dialog::Error(err.to_string())),
                    }
                }
            }
            "setup" => {
                if let Some(ui) = self.setup.as_mut() {
                    ui.progress(data);
                }
            }
            _ => return,
        }
        cx.notify();
    }
    fn fit_solo(&mut self, a: f32, w: &Window) {
        self.prefer_aspect = a;
        let (sw, sh) = native::work_area(w);
        let (mw, mh) = (sw - TOOLS - 30., sh - SOLO_HEAD - SOLO_FOOT - 32.);
        let height = mh.min(mw / a).min(if a > 1. { 660. } else { 1050. });
        native::fit_window(
            w,
            (height * a + TOOLS).max(320.),
            (height + SOLO_HEAD + SOLO_FOOT).max(384.),
        );
    }
    fn close(&mut self, cx: &mut Context<Self>) {
        self.begin_close(false, cx);
    }
    fn begin_close(&mut self, stop_workspace: bool, cx: &mut Context<Self>) {
        if self.closing || self.setup.as_ref().is_some_and(|s| s.busy()) {
            return;
        }
        self.closing = true;
        self.queue.clear();
        self.dialog = None;
        for d in self.devices.values_mut() {
            d.surface = None;
        }
        if self.worker.is_some() {
            self.close_seconds = 0;
            self.send(if stop_workspace {
                json!({"cmd":"quit","value":"stop-workspace"})
            } else {
                json!({"cmd":"quit"})
            });
            cx.notify();
            let started = Instant::now();
            // Never block the dispatcher on a renderer or a guest saving data.
            // The controller completes graceful shutdown even if the view leaves early.
            cx.spawn(async move |weak, cx| {
                loop {
                    cx.background_executor().timer(Duration::from_secs(1)).await;
                    let active = weak.update(cx, |this, cx| {
                        if !this.closing || this.worker.is_none() {
                            return false;
                        }
                        this.close_seconds = started.elapsed().as_secs();
                        cx.notify();
                        true
                    });
                    if !matches!(active, Ok(true)) {
                        break;
                    }
                }
            })
            .detach();
        } else {
            cx.quit();
        }
    }
    fn show_panel(&mut self, id: u8, sheet: Sheet) {
        self.selected = id;
        self.sheet = sheet;
        self.start = Instant::now();
        self.entrance = MotionState::default();
    }
    fn reconcile(&mut self, id: u8) {
        if self.mode != Mode::Desk || self.closing {
            return;
        }
        let Some(d) = self.devices.get_mut(&id) else {
            return;
        };
        if !d.want_picture(self.hidden) || d.retiring.is_some() {
            self.detach(id);
            return;
        }
        if d.connecting || d.surface.is_some() || !d.display_error.is_empty() {
            return;
        }
        d.connecting = true;
        d.generation += 1;
        let v =
            json!({"cmd":"attach","id":id,"identity":d.state.identity,"generation":d.generation});
        self.send(v);
    }
    fn detach(&mut self, id: u8) {
        if let Some(d) = self.devices.get_mut(&id)
            && d.retiring.is_none()
            && (d.connecting || d.surface.is_some() || !d.display_error.is_empty())
        {
            d.surface = None;
            d.connecting = false;
            let generation = d.generation;
            d.retiring = Some(generation);
            d.generation += 1;
            d.display_error.clear();
            self.send(json!({"cmd":"detach","id":id,"generation":generation}));
        }
    }
    fn check_idle(&self) -> Result<()> {
        ensure!(
            self.queue.is_empty() && self.devices.values().all(Device::idle),
            "更新前请先停止所有实例，再重新检查更新。"
        );
        Ok(())
    }
    fn start(&mut self, id: u8, how: &str) -> Result<()> {
        let Some(d) = self.devices.get_mut(&id) else {
            bail!("实例已移除")
        };
        ensure!(d.idle(), "实例还在运行或关闭中。");
        d.pending = Some(Instant::now());
        d.status.clear();
        d.display_error.clear();
        d.stop_when_running = false;
        d.hidden = None;
        d.state.failure.clear();
        self.queue.retain(|p| *p != id);
        self.send(json!({"cmd":"launch","id":id,"value":how}));
        Ok(())
    }
    fn launch_mode(&self, id: u8) -> &'static str {
        if self
            .quality
            .unwrap_or_else(|| self.devices.get(&id).is_some_and(|d| d.state.quality))
        {
            "custom"
        } else {
            "default"
        }
    }
    fn batch(&mut self) {
        self.queue = self
            .devices
            .iter()
            .filter(|(_, d)| d.idle())
            .map(|(n, _)| *n)
            .collect();
        self.next_start = Instant::now();
    }
    fn stop(&mut self, id: u8, again: bool) {
        self.queue.retain(|n| *n != id);
        let how = self.launch_mode(id);
        if let Some(d) = self.devices.get_mut(&id) {
            if !d.state.running {
                d.stop_when_running = d.pending.is_some();
                d.restart = (again && d.stop_when_running).then(|| how.into());
                return;
            }
            if d.stopping.is_some() {
                return;
            }
            d.stopping = Some(Instant::now());
            d.restart = again.then(|| {
                if d.state.separate() {
                    "single".to_string()
                } else {
                    how.into()
                }
            });
            let identity = d.state.identity.clone();
            self.detach(id);
            self.send(json!({"cmd":"stop","id":id,"identity":identity}));
        }
    }
    fn advance(&mut self, w: &mut Window, cx: &mut Context<Self>) {
        let now = Instant::now();
        let epoch = native::display_epoch();
        if epoch != self.epoch {
            self.epoch = epoch;
            for (id, d) in &self.devices {
                if d.surface.is_some() {
                    self.tell(*id, "recover");
                }
            }
        }
        if self.mode != Mode::Desk {
            return;
        }
        if self.dialog.is_none() && native::take_update() {
            self.dialog = Some(Dialog::Checking);
            bridge::update(&self.root, self.tx.clone(), None);
            cx.notify();
        }
        let mut again = vec![];
        let mut changed = false;
        let mut timed_out = vec![];
        for (&id, d) in &mut self.devices {
            if d.stopping.is_some() && !d.state.running && d.retiring.is_none() {
                changed = true;
                d.stopping = None;
                if let Some(how) = d.restart.take() {
                    again.push((id, how));
                }
            }
            if d.expire(now) {
                timed_out.push(format!("{id:02}"));
            }
        }
        if !timed_out.is_empty() {
            changed = true;
            self.notify(
                format!("{} 状态未及时更新，请查看启动日志", timed_out.join("、")),
                w,
                cx,
            );
        }
        for (id, how) in again {
            if let Err(e) = self.start(id, &how) {
                self.dialog = Some(Dialog::Error(e.to_string()));
            }
        }
        if now >= self.next_start
            && let Some(id) = self.queue.pop_front()
        {
            if self.devices.get(&id).is_some_and(Device::idle)
                && let Err(e) = self.start(id, self.launch_mode(id))
            {
                self.dialog = Some(Dialog::Error(e.to_string()));
            }
            self.next_start = now + Duration::from_millis(890);
            changed = true;
        }
        if changed {
            cx.notify();
        }
    }
    fn save_width(&mut self) {
        self.resizing = false;
        if self.rail > MINI {
            self.expanded = self.rail;
        }
        let path = self.root.join("data/workspace-width.txt");
        if std::fs::create_dir_all(path.parent().unwrap()).is_ok() {
            let _ = std::fs::write(
                path,
                format!("{:.0}", if self.rail == MINI { 66. } else { self.rail }),
            );
        }
    }
    fn choose(&mut self, id: u8, apk: bool, cx: &mut Context<Self>) {
        let paths = cx.prompt_for_paths(PathPromptOptions {
            files: true,
            directories: false,
            multiple: true,
            prompt: Some(if apk { "安装 APK" } else { "导入文件" }.into()),
        });
        let generation = self.devices.get(&id).map(|d| d.generation);
        cx.spawn(async move |weak, cx| {
            if let Ok(Ok(Some(paths))) = paths.await {
                let _ = weak.update(cx, |this, cx| {
                    if generation != this.devices.get(&id).map(|d| d.generation) {
                        this.dialog = Some(Dialog::Error("设备状态已改变，已取消传输。".into()));
                    } else {
                        this.transfer(id, &paths, Some(apk));
                    }
                    cx.notify();
                });
            }
        })
        .detach();
    }
    fn transfer(&mut self, id: u8, paths: &[PathBuf], force: Option<bool>) {
        if paths.is_empty() {
            return;
        }
        let Some(d) = self.devices.get(&id).filter(|d| d.surface.is_some()) else {
            self.dialog = Some(Dialog::Error("请先连接目标设备画面，再拖入文件。".into()));
            return;
        };
        let apk = force.unwrap_or_else(|| {
            paths
                .iter()
                .all(|p| p.extension().is_some_and(|s| s.eq_ignore_ascii_case("apk")))
        });
        if paths.len() > 128
            || paths.iter().any(|p| {
                !p.is_file()
                    || (apk && !p.extension().is_some_and(|e| e.eq_ignore_ascii_case("apk")))
            })
        {
            self.dialog = Some(Dialog::Error(
                if apk {
                    "每次可安装 1–128 个 APK 文件。"
                } else {
                    "每次可导入 1–128 个文件，请勿选择文件夹。"
                }
                .into(),
            ));
            return;
        }
        self.send(json!({"cmd":if apk{"install"}else{"import"},"id":id,"generation":d.generation,"files":paths}));
    }
    fn act(&mut self, cmd: Cmd, w: &mut Window, cx: &mut Context<Self>) {
        if self.closing {
            if matches!(cmd, Cmd::Quit) && self.mode == Mode::Desk && self.close_seconds >= 3 {
                cx.quit();
            }
            if matches!(cmd, Cmd::Minimize) {
                w.minimize_window();
            }
            return;
        }
        self.focus.focus(w, cx);
        if let Err(e) = self.dispatch(cmd, w, cx) {
            self.dialog = Some(Dialog::Error(format!("{e:#}")));
        }
        cx.notify();
    }
    fn dispatch(&mut self, cmd: Cmd, w: &mut Window, cx: &mut Context<Self>) -> Result<()> {
        use Cmd::*;
        let id = self.selected;
        match cmd {
            Quit => {
                if matches!(self.dialog, Some(Dialog::Staging(_))) {
                    return Ok(());
                }
                self.begin_close(self.mode == Mode::Desk, cx);
            }
            Minimize => w.minimize_window(),
            Zoom => {
                if !self.mode.setup() {
                    w.zoom_window();
                }
            }
            Pin => {
                self.pinned = !self.pinned;
                native::pin(w, self.pinned);
            }
            Cancel => {
                if matches!(self.dialog, Some(Dialog::Staging(_) | Dialog::Checking)) {
                    return Ok(());
                }
                if self.dialog.take().is_none() {
                    if self.sheet == Sheet::Menu || matches!(self.sheet, Sheet::Choices(_)) {
                        let to_picture = self.mode.solo() && self.sheet == Sheet::Menu;
                        self.show_panel(
                            id,
                            if (self.mode == Mode::Desk && self.sheet == Sheet::Menu) || to_picture
                            {
                                Sheet::Info
                            } else {
                                Sheet::Settings
                            },
                        );
                    } else if self.mode == Mode::Desk && self.selected != 0 {
                        self.show_panel(0, Sheet::Info);
                    } else if self.mode == Mode::Config(id) {
                        self.close(cx);
                    } else {
                        self.show_panel(id, Sheet::Info);
                        self.focused = 0;
                    }
                }
            }
            Panel(n) => self.show_panel(n, Sheet::Info),
            Grid => {
                self.focused = 0;
                self.show_panel(0, Sheet::Info);
            }
            Focus(n) => {
                if self.mode != Mode::Desk {
                    return Ok(());
                }
                self.focused = if self.focused == n { 0 } else { n };
                self.show_panel(0, Sheet::Info);
                if let Some(d) = self.devices.get_mut(&n) {
                    d.hidden = Some(false);
                }
                self.reconcile(n);
            }
            New => self.send(json!({"cmd":"create"})),
            Collapse => {
                self.rail = if self.rail == MINI {
                    self.expanded
                } else {
                    MINI
                };
                self.save_width();
            }
            Launch(n, solo) => self.start(n, if solo { "single" } else { self.launch_mode(n) })?,
            StartAll => {
                self.batch();
                self.advance(w, cx);
            }
            HideAll => {
                self.hidden = !self.hidden;
                self.focused = 0;
                for n in self.devices.keys().copied().collect::<Vec<_>>() {
                    if let Some(d) = self.devices.get_mut(&n) {
                        d.hidden = None;
                    }
                    self.reconcile(n);
                }
            }
            Quality => self.show_panel(
                0,
                if self.sheet == Sheet::Quality {
                    Sheet::Info
                } else {
                    Sheet::Quality
                },
            ),
            DefaultQuality(q) => {
                self.quality = q;
                self.show_panel(0, Sheet::Info);
                self.notify("本次工作台后续启动的实例使用新设置", w, cx);
            }
            DeviceMenu(n) => self.show_panel(
                n,
                if self.sheet == Sheet::Menu && id == n {
                    Sheet::Info
                } else {
                    Sheet::Menu
                },
            ),
            Settings => self.show_panel(
                id,
                if self.sheet == Sheet::Settings && self.mode.solo() {
                    Sheet::Info
                } else {
                    Sheet::Settings
                },
            ),
            OpenManager => bridge::launch(&self.root, &["--manager"])?,
            Update => {
                self.dialog = Some(Dialog::Checking);
                bridge::update(&self.root, self.tx.clone(), None);
            }
            Stage => {
                self.check_idle()?;
                if let Some(Dialog::Offer(offer)) = &self.dialog
                    && let Some(digest) = offer["digest"].as_str()
                {
                    bridge::update(&self.root, self.tx.clone(), Some(digest.into()));
                    self.dialog = Some(Dialog::Staging(digest.to_owned()));
                }
            }
            Confirm => {
                if let Some(Dialog::Ask(action, _)) = self.dialog.take() {
                    match action {
                        Delete(n) => {
                            ensure!(
                                n > 1 && self.devices.get(&n).is_some_and(Device::idle),
                                "请先停止目标实例。"
                            );
                            self.send(json!({"cmd":"delete","id":n}));
                        }
                        Stop(n) => self.stop(n, false),
                        StopAll => {
                            self.queue.clear();
                            for n in self.devices.keys().copied().collect::<Vec<_>>() {
                                self.stop(n, false);
                            }
                        }
                        Restart(n) => {
                            if self.mode.solo() {
                                self.again = true;
                                self.close(cx);
                            } else {
                                self.stop(n, true);
                            }
                        }
                        _ => {}
                    }
                }
            }
            Delete(n) => {
                ensure!(
                    n > 1 && self.devices.get(&n).is_some_and(Device::idle),
                    "只能移除已停止的副实例。"
                );
                self.dialog = Some(Dialog::Ask(
                    cmd,
                    format!(
                        "将永久删除实例 {n:02} 的应用、文件、设置和虚拟 SD 卡。此操作无法撤销，其他实例保持不变。"
                    ),
                ));
            }
            Stop(n) => {
                self.dialog = Some(Dialog::Ask(
                    cmd,
                    format!(
                        "将关闭{}，正在进行的自动化任务会中断。已保存的应用和文件将保留。",
                        name(n)
                    ),
                ))
            }
            Restart(n) => {
                self.dialog = Some(Dialog::Ask(
                    cmd,
                    format!("{}将停止并按新配置重新启动，进行中的任务会中断。", name(n)),
                ))
            }
            StopAll => self.dialog = Some(Dialog::Ask(
                cmd,
                "将停止工作台和独立窗口中运行的所有实例，取消排队中的启动。已保存的数据会保留。"
                    .into(),
            )),
            CopyAdb(n) => {
                if let Some(d) = self.devices.get(&n).filter(|d| d.state.ready) {
                    cx.write_to_clipboard(ClipboardItem::new_string(d.state.address()));
                    self.notify(format!("已复制实例 {n:02} 的 ADB 地址"), w, cx);
                }
            }
            Key(n, k) => {
                if let Some(d) = self.devices.get(&n) {
                    self.send(json!({"cmd":"key","id":n,"key":k,"generation":d.generation}));
                }
            }
            Command(n, cmd) => {
                self.tell(n, cmd);
                if self.mode.solo() {
                    self.show_panel(id, Sheet::Info);
                }
            }
            Reconnect(n) => {
                if self.mode == Mode::Desk {
                    self.detach(n);
                    if let Some(d) = self.devices.get_mut(&n) {
                        d.hidden = Some(false);
                    }
                    self.reconcile(n);
                } else {
                    if let Some(d) = self.devices.get_mut(&n) {
                        d.display_error.clear();
                        d.connecting = true;
                    }
                    self.tell(n, "reconnect");
                    self.show_panel(id, Sheet::Info);
                }
            }
            Files(n, apk) => self.choose(n, apk, cx),
            Folder(n, k) => native::open_dir(&match k {
                "pictures" => native::pictures(n)?,
                "app" => home(&self.root, n),
                "frontend" => home(&self.root, n).join("data/logs/frontend"),
                "health" => home(&self.root, n).join("data/logs/health"),
                _ => home(&self.root, n).join("logs"),
            })?,
            Picture(n) => {
                if let Some(d) = self.devices.get_mut(&n) {
                    let hide = d.want_picture(self.hidden);
                    d.hidden = Some(hide);
                    if hide && self.focused == n {
                        self.focused = 0;
                    }
                }
                self.reconcile(n);
            }
            Field(f) => {
                self.fps = self
                    .devices
                    .get(&id)
                    .map(|d| d.state.max_fps.to_string())
                    .unwrap_or_default();
                if f == 4 {
                    self.send(json!({"cmd":"adapters"}));
                }
                self.show_panel(id, Sheet::Choices(f));
            }
            Set(field, value, adapter) => {
                self.send(
                    json!({"cmd":"set","field":field,"id":id,"value":value,"adapter":adapter}),
                );
                if matches!(field, "quality" | "resolution" | "fps") {
                    self.quality = None;
                }
                self.show_panel(id, Sheet::Settings);
            }
            Step(delta) => {
                self.fps = (self.fps.parse::<i32>().unwrap_or_default() + delta)
                    .clamp(1, 240)
                    .to_string()
            }
            Fps => {
                let v = self.fps.parse::<u32>().unwrap_or_default();
                ensure!((1..=240).contains(&v), "请输入 1 至 240 之间的整数。");
                self.dispatch(Set("fps", v.to_string(), String::new()), w, cx)?;
            }
            ChooseDir | Proceed | RunInstalled | License | GoBack | InstallLog => {
                if let Some(ui) = self.setup.as_mut() {
                    ui.action(&cmd, &self.tx, w, cx)?;
                    if matches!(cmd, RunInstalled) {
                        self.close(cx);
                    }
                }
            }
        }
        Ok(())
    }
    fn keyboard(&mut self, e: &KeyDownEvent, w: &mut Window, cx: &mut Context<Self>) {
        let key = e.keystroke.key.as_str();
        if self.dialog.is_some() {
            if key == "escape" {
                self.act(Cmd::Cancel, w, cx);
            }
            return;
        }
        if key == "enter"
            && !e.is_held
            && let Some(cmd) = self.setup.as_ref().and_then(Setup::primary)
        {
            self.act(cmd, w, cx);
            return;
        }
        if self.sheet == Sheet::Choices(3) {
            match key {
                "backspace" => {
                    self.fps.pop();
                }
                "delete" => self.fps.clear(),
                "enter" => {
                    self.act(Cmd::Fps, w, cx);
                    return;
                }
                "escape" => self.act(Cmd::Cancel, w, cx),
                _ if key.len() == 1 && key.as_bytes()[0].is_ascii_digit() && self.fps.len() < 3 => {
                    self.fps.push_str(key)
                }
                _ => return,
            }
            cx.notify();
            return;
        }
        if key == "escape" {
            if self.mode.solo() && self.sheet == Sheet::Info {
                self.act(Cmd::Key(self.selected, 4), w, cx);
            } else if self.mode.setup() {
                self.act(Cmd::Quit, w, cx);
            } else {
                self.act(Cmd::Cancel, w, cx);
            }
            return;
        }
        let n = if self.mode.solo() {
            self.mode.id()
        } else if self.focused > 0 {
            self.focused
        } else {
            self.selected
        };
        if n > 0
            && e.keystroke.modifiers.control
            && self.devices.get(&n).is_some_and(|d| d.surface.is_some())
        {
            let cmd = match key {
                "i" => Cmd::Files(n, true),
                "o" => Cmd::Files(n, false),
                "s" => Cmd::Command(n, "shot"),
                "r" => Cmd::Command(n, "rotate"),
                "h" => Cmd::Key(n, 3),
                "b" => Cmd::Key(n, 4),
                _ => return,
            };
            self.act(cmd, w, cx);
        }
    }
    fn alpha(&mut self, w: &mut Window) -> f32 {
        let motion = Motion::new(Target::default().opacity(1.0))
            .initial(Target::default().opacity(0.12))
            .transition(Transition::Tween(
                Duration::from_millis(145),
                Easing::EaseOut,
            ));
        let frame = self
            .entrance
            .sample(motion, self.start.elapsed(), self.reduced);
        if frame.is_animating() {
            w.request_animation_frame();
        }
        frame.target().alpha()
    }
}
