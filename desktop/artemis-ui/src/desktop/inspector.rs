use super::controls::*;
use super::*;
const PROFILES: &[(&str, &str, &str)] = &[
    ("low", "节能", "2 核 · 4 GB，适合多开与轻量测试"),
    ("medium", "均衡", "4 核 · 4 GB，适合日常应用"),
    ("high", "高性能", "6 核 · 8 GB，适合较重负载"),
];
const SIZES: &[(&str, &str, &str)] = &[
    ("auto", "自动适配", "根据显示器可用空间与缩放选择"),
    ("720p", "720 × 1600", "竖屏 9:20 · 多开默认"),
    ("900p", "900 × 2000", "竖屏 9:20"),
    ("1080p", "1080 × 2400", "竖屏 9:20"),
    ("720x1280", "720 × 1280", "竖屏 9:16"),
    ("1080x1920", "1080 × 1920", "竖屏 9:16"),
    ("1280x720", "1280 × 720", "横屏 16:9"),
    ("1920x1080", "1920 × 1080", "横屏 16:9"),
];
const RENDERERS: &[(&str, &str, &str)] = &[
    ("auto", "自动选择", "优先使用硬件 Vulkan"),
    ("vulkan", "硬件 Vulkan", "使用系统选定的显卡"),
    (
        "vulkan_intel",
        "Intel Vulkan",
        "自动选择唯一可用的 Intel 设备",
    ),
    ("vulkan_amd", "AMD Vulkan", "自动选择唯一可用的 AMD 设备"),
    ("lavapipe", "软件渲染", "Lavapipe · 使用 CPU，负载较高"),
];
const CARRIERS: &[(&str, &str, &str)] = &[
    ("mobile", "中国移动", "LTE"),
    ("telecom", "中国电信", "LTE"),
    ("unicom", "中国联通", "LTE"),
];
const FRONTENDS: &[(&str, &str, &str)] = &[
    ("artemis", "ArtemisOS", "自定义单机窗口"),
    ("native", "Android Emulator", "原生单机窗口"),
];
const WORKSPACE: &[(&str, &str, &str)] = &[
    ("0", "节能", "使用 720 × 1600，20 FPS"),
    ("1", "跟随实例", "使用下方设置的分辨率和帧率"),
];
const VIDEO: &[(&str, &str, &str)] = &[
    (
        "1",
        "软件解码（推荐）",
        "关闭模拟器视频硬解，不影响 Vulkan 图形渲染",
    ),
    ("0", "系统默认", "由 Android 选择解码器，可能仍使用软件解码"),
];
const CLEAN: &[(&str, &str, &str)] = &[
    ("1", "精简", "停用可选的 Google 预装应用"),
    ("0", "保留", "启用可选的 Google 预装应用"),
];
type Options = &'static [(&'static str, &'static str, &'static str)];
const FIELDS: [(&str, &str, &str, Options); 9] = [
    ("quality", "多开画质", "quality", WORKSPACE),
    ("profile", "性能配置", "cpu", PROFILES),
    ("resolution", "分辨率", "monitor", SIZES),
    ("fps", "帧率上限", "speed", &[]),
    ("graphics", "渲染后端", "gpu", RENDERERS),
    ("frontend", "单机窗口", "window", FRONTENDS),
    ("carrier", "模拟运营商", "sim", CARRIERS),
    ("video", "视频解码", "video", VIDEO),
    ("cleanup", "预装应用", "phone", CLEAN),
];
fn value(st: &Snapshot, f: usize) -> &str {
    let bit = |b| if b { "1" } else { "0" };
    match f {
        0 => bit(st.quality),
        1 => &st.profile,
        2 => &st.resolution,
        4 => &st.graphics,
        5 => &st.frontend,
        6 => &st.carrier,
        7 => bit(st.video),
        8 => bit(st.cleanup),
        _ => "",
    }
}
fn label(st: &Snapshot, f: usize) -> String {
    if f == 3 {
        return format!("{} FPS", st.max_fps);
    }
    let v = value(st, f);
    if f == 1 {
        return match v {
            "high" => "6 核 · 8 GB",
            "medium" => "4 核 · 4 GB",
            _ => "2 核 · 4 GB",
        }
        .to_owned();
    }
    FIELDS[f]
        .3
        .iter()
        .find(|s| s.0 == v)
        .map(|t| t.1)
        .unwrap_or("自动")
        .to_owned()
}
fn option(
    id: impl Into<SharedString>,
    label: &str,
    note: &str,
    active: bool,
    cmd: Cmd,
    cx: &mut Context<Desktop>,
) -> Stateful<Div> {
    action(id, cmd, cx)
        .w_full()
        .px(px(12.))
        .py(px(10.))
        .justify_between()
        .gap(px(6.))
        .bg(rgb(if active { ACTIVE } else { RAISED }))
        .border_1()
        .border_color(rgb(if active { 0x4665ac } else { LINE }))
        .child(
            col()
                .flex_1()
                .min_w(px(0.))
                .gap(px(3.))
                .child(title(label.to_owned(), 13.).truncate())
                .when(!note.is_empty(), |r| {
                    r.child(copy(note.to_owned(), 11.8, MUTED))
                }),
        )
        .child(if active {
            icon("check", 16., BLUE)
        } else {
            icon("home", 15., DIM)
        })
}
impl Desktop {
    fn health_card(&self, d: &Device, cx: &mut Context<Self>) -> Stateful<Div> {
        let mut content = col().w_full().gap(px(5.));
        let mut heading = row().w_full().justify_between().child(
            row()
                .gap(px(6.))
                .child(icon("speed", 15., BLUE))
                .child(text("运行监测", 12., INK)),
        );
        heading = heading.child(
            row()
                .gap(px(3.))
                .child(text("诊断日志", 11.5, BLUE))
                .child(icon("next", 12., BLUE)),
        );
        content = content.child(heading);
        if let Some(h) = &d.state.health {
            let cpu = if h.cpu < 0 {
                "—".to_owned()
            } else {
                format!("{}%", h.cpu)
            };
            let available = format!(
                "可用 {:.1} / {:.1} GiB",
                h.available as f32 / 1024.,
                h.total as f32 / 1024.
            );
            content = content.child(
                row()
                    .w_full()
                    .justify_between()
                    .child(text(
                        format!("CPU {cpu}"),
                        12.,
                        if h.busy { AMBER } else { INK },
                    ))
                    .child(text(available, 12., INK)),
            );
            let count = format!("ANR {}  ·  解码错误 {}", h.anrs, h.decoder_errors);
            content = content.child(
                row()
                    .w_full()
                    .justify_between()
                    .child(text(count, 11.5, MUTED))
                    .when(h.busy, |r| r.child(text("高负载", 11.5, AMBER))),
            );
            if !h.last.is_empty() {
                content = content.child(text(format!("最近  {}", h.last), 11.5, MUTED).truncate());
            }
        } else {
            content = content.child(text("暂无采样数据", 12., MUTED));
        }
        hint(
            action("health", Cmd::Folder(self.selected, "health"), cx)
                .w_full()
                .p(px(10.))
                .bg(rgb(0x171f30))
                .border_1()
                .border_color(rgb(LINE))
                .child(content),
            "Android 实例内的 CPU 和可用内存，约每 10 秒刷新。计数为本次运行捕获的异常记录。",
        )
    }

    fn quick_actions(&self, d: &Device, mut list: Div, small: bool, cx: &mut Context<Self>) -> Div {
        let n = self.selected;
        list = list.child(self.health_card(d, cx));
        if d.surface.is_none() {
            return list
                .child(copy(
                    "连接画面后可使用按键、旋转、截图和文件操作。",
                    12.,
                    MUTED,
                ))
                .child(self.operations(d, cx));
        }
        for (section, pairs) in [
            (
                "画面",
                [
                    [
                        ("rotate", "旋转屏幕", Cmd::Command(n, "rotate")),
                        ("monitor", "自动旋转", Cmd::Command(n, "auto")),
                    ],
                    [
                        ("shot", "保存截图", Cmd::Command(n, "shot")),
                        ("refresh", "重新连接", Cmd::Reconnect(n)),
                    ],
                ],
            ),
            (
                "应用与文件",
                [
                    [
                        ("apk", "安装 APK", Cmd::Files(n, true)),
                        ("import", "导入文件", Cmd::Files(n, false)),
                    ],
                    [
                        ("folder", "截图目录", Cmd::Folder(n, "pictures")),
                        ("folder", "实例目录", Cmd::Folder(n, "app")),
                    ],
                ],
            ),
            (
                "设备按键",
                [
                    [
                        ("volumeup", "音量加", Cmd::Key(n, 24)),
                        ("volumedown", "音量减", Cmd::Key(n, 25)),
                    ],
                    [
                        ("power", "电源键", Cmd::Key(n, 26)),
                        ("home", "主屏幕", Cmd::Key(n, 3)),
                    ],
                ],
            ),
            (
                "导航与日志",
                [
                    [
                        ("return", "返回", Cmd::Key(n, 4)),
                        ("recent", "最近任务", Cmd::Key(n, 187)),
                    ],
                    [
                        ("terminal", "启动日志", Cmd::Folder(n, "logs")),
                        ("terminal", "显示日志", Cmd::Folder(n, "frontend")),
                    ],
                ],
            ),
        ] {
            list = list.child(text(section, 12., MUTED).mt(px(5.)));
            for pair in pairs {
                let mut line = row().w_full().gap(px(7.));
                for (ic, label, cmd) in pair {
                    line = line.child(
                        action(format!("quick-{n}-{label}"), cmd, cx)
                            .flex_1()
                            .min_w(px(0.))
                            .flex_shrink(1.)
                            .h(px(if small { 36. } else { 42. }))
                            .bg(rgb(RAISED))
                            .gap(px(6.))
                            .child(icon(ic, 16., BLUE))
                            .child(text(label, 12.5, INK)),
                    );
                }
                list = list.child(line);
            }
        }
        list
    }
    fn settings_list(&self, d: &Device, small: bool, cx: &mut Context<Self>) -> Div {
        let id = self.selected;
        let mut list = col().w_full().gap(px(7.)).flex_none();
        if self.mode == Mode::Desk {
            let mut actions = row().w_full().gap(px(6.));
            if d.active() {
                actions = actions
                    .child(
                        button("restart", "restart", "重启", Cmd::Restart(id), false, cx)
                            .flex_1()
                            .flex_shrink(1.),
                    )
                    .child(
                        button("off", "stop", "停止", Cmd::Stop(id), false, cx)
                            .flex_1()
                            .flex_shrink(1.),
                    );
                if d.state.ready {
                    list = list.child(
                        row()
                            .w_full()
                            .gap(px(6.))
                            .child(
                                button(
                                    "picture",
                                    if d.want_picture(self.hidden) {
                                        "hidden"
                                    } else {
                                        "eye"
                                    },
                                    if d.want_picture(self.hidden) {
                                        "隐藏画面"
                                    } else {
                                        "连接画面"
                                    },
                                    Cmd::Picture(id),
                                    true,
                                    cx,
                                )
                                .flex_1()
                                .flex_shrink(1.),
                            )
                            .child(
                                tool(
                                    "focusdev",
                                    "expand",
                                    "放大画面",
                                    Cmd::Focus(id),
                                    34.,
                                    BLUE,
                                    cx,
                                )
                                .bg(rgb(ACTIVE)),
                            ),
                    );
                }
            } else {
                actions = actions
                    .child(
                        button("startup", "run", "启动", Cmd::Launch(id, false), true, cx)
                            .flex_1()
                            .flex_shrink(1.),
                    )
                    .child(
                        button("solo", "window", "单开", Cmd::Launch(id, true), false, cx)
                            .flex_1()
                            .flex_shrink(1.),
                    );
            }
            list = list.child(
                actions.child(
                    tool(
                        "ops",
                        "more",
                        "更多操作",
                        Cmd::DeviceMenu(id),
                        34.,
                        MUTED,
                        cx,
                    )
                    .bg(rgb(RAISED)),
                ),
            );
            if d.state.ready {
                list = list.child(hint(
                    action("copy", Cmd::CopyAdb(id), cx)
                        .w_full()
                        .h(px(31.))
                        .justify_between()
                        .gap(px(6.))
                        .px(px(8.))
                        .child(text("ADB", 12., MUTED))
                        .child(text(d.state.address(), 12., INK).font_family("Consolas"))
                        .child(icon("copy", 14., BLUE)),
                    "复制 ADB 地址",
                ));
                if !d.state.renderer.is_empty() {
                    list = list.child(copy(
                        format!("{}  ·  {} FPS", d.state.renderer, d.state.fps),
                        11.5,
                        MUTED,
                    ));
                }
            }
            if !d.display_error.is_empty() || (!d.active() && !d.state.failure.is_empty()) {
                let message = if !d.display_error.is_empty() {
                    &d.display_error
                } else {
                    &d.state.failure
                };
                list = list
                    .child(
                        copy(message.clone(), 12., RED)
                            .p(px(9.))
                            .rounded(px(8.))
                            .bg(rgb(0x33202c)),
                    )
                    .child(button(
                        "errorlogs",
                        "folder",
                        "打开日志",
                        Cmd::Folder(id, "logs"),
                        false,
                        cx,
                    ));
            }
        }
        if self.mode == Mode::Desk
            && d.state.ready
            && d.stopping.is_none()
            && self.sheet == Sheet::Info
        {
            return self.quick_actions(d, list, small, cx);
        }
        let mut group = col();
        for (f, (_, field, ic, _)) in FIELDS.iter().enumerate() {
            if f == 0 || f == 5 {
                group = col()
                    .w_full()
                    .flex_none()
                    .bg(rgb(0x171f30))
                    .border_1()
                    .border_color(rgb(LINE))
                    .rounded(px(11.))
                    .p(px(3.));
                list = list.child(
                    text(
                        if f == 0 {
                            "性能与画面"
                        } else {
                            "系统与应用"
                        },
                        12.,
                        MUTED,
                    )
                    .mt(px(5.)),
                );
            }
            let mut val = label(&d.state, f);
            if f == 4 && !d.state.adapter.is_empty() {
                val += " · 已指定";
            }
            group = group.child(
                action(format!("field-{f}"), Cmd::Field(f), cx)
                    .justify_start()
                    .w_full()
                    .gap(px(7.))
                    .px(px(if small { 6. } else { 9. }))
                    .h(px(if small { 35. } else { 40. }))
                    .child(icon(ic, 16., BLUE))
                    .child(text(field.to_string(), 12., INK))
                    .child(text(val, 12., MUTED).flex_1().text_right().truncate())
                    .child(icon("next", 12., DIM)),
            );
            if f == 4 || f == 8 {
                list = list.child(std::mem::replace(&mut group, col()));
            }
        }
        let note = if self.mode == Mode::Desk && !self.quality.unwrap_or(d.state.quality) {
            "多开默认 720p · 20 FPS。修改分辨率或帧率后会切换为跟随实例。"
        } else {
            "设置自动保存，在下次启动实例时生效。"
        };
        list = list.child(copy(note, 11.5, MUTED).mt(px(3.)));
        if self.mode == Mode::Desk && id > 1 && d.idle() {
            list = list.child(
                action("remove", Cmd::Delete(id), cx)
                    .mt(px(8.))
                    .w_full()
                    .h(px(37.))
                    .gap(px(8.))
                    .bg(rgb(0x291e2b))
                    .child(icon("trash", 15., RED))
                    .child(text("删除实例", 12.5, RED)),
            );
        }
        list
    }
    fn choices(&self, d: &Device, f: usize, cx: &mut Context<Self>) -> Div {
        let (field, _, _, choices) = FIELDS[f];
        let mut list = col().w_full().flex_none().gap(px(7.));
        if f == 3 {
            list = list
                .child(text("键入帧率，范围 1–240 FPS", 12., MUTED))
                .child(
                    row()
                        .w_full()
                        .gap(px(7.))
                        .child(
                            tool("less", "minus", "减少一帧", Cmd::Step(-1), 34., MUTED, cx)
                                .bg(rgb(RAISED)),
                        )
                        .child(
                            row()
                                .flex_1()
                                .h(px(40.))
                                .rounded(px(8.))
                                .justify_center()
                                .gap(px(6.))
                                .bg(rgb(BG))
                                .border_1()
                                .border_color(rgb(BLUE))
                                .child(title(self.fps.clone(), 18.).font_family("Consolas"))
                                .child(text("FPS", 12., BLUE)),
                        )
                        .child(
                            tool("more", "plus", "增加一帧", Cmd::Step(1), 34., MUTED, cx)
                                .bg(rgb(RAISED)),
                        ),
                )
                .child(button("savefps", "check", "保存帧率", Cmd::Fps, true, cx).w_full())
                .child(text("常用帧率", 12., MUTED).mt(px(14.)));
            for n in [20, 30, 60, 90, 120, 144] {
                list = list.child(option(
                    format!("fps{n}"),
                    &format!("{n} FPS"),
                    "",
                    n == d.state.max_fps,
                    Cmd::Set("fps", n.to_string(), String::new()),
                    cx,
                ));
            }
            list = list.child(copy(
                "更高的帧率可能增加 CPU 和编码负载，实际帧率取决于应用与设备。",
                12.,
                MUTED,
            ));
        }
        for (i, (v, label, note)) in choices.iter().enumerate() {
            let active = value(&d.state, f) == *v && !(f == 4 && !d.state.adapter.is_empty());
            list = list.child(option(
                format!("choice{f}-{i}"),
                label,
                note,
                active,
                Cmd::Set(field, v.to_string(), String::new()),
                cx,
            ));
        }
        if f == 4 {
            let mut pairs = self.adapters.iter().filter(|a| a.available).peekable();
            if pairs.peek().is_some() {
                list = list.child(text("指定显卡", 12., MUTED).mt(px(7.)));
            }
            for (i, a) in pairs.enumerate() {
                list = list.child(option(
                    format!("gpu-{i}"),
                    &a.name,
                    &a.id,
                    a.id.eq_ignore_ascii_case(&d.state.adapter),
                    Cmd::Set(field, a.mode.clone(), a.id.clone()),
                    cx,
                ));
            }
        }
        list
    }
    fn operations(&self, d: &Device, cx: &mut Context<Self>) -> Div {
        let n = self.selected;
        let mut list = col().gap(px(6.)).flex_none();
        let mut items = vec![];
        if d.surface.is_some() {
            for (ic, label, cmd) in [
                ("refresh", "重新连接画面", Cmd::Reconnect(n)),
                ("rotate", "旋转屏幕", Cmd::Command(n, "rotate")),
                ("monitor", "恢复应用自动旋转", Cmd::Command(n, "auto")),
                ("shot", "保存截图", Cmd::Command(n, "shot")),
                ("apk", "安装 APK", Cmd::Files(n, true)),
                ("import", "导入文件", Cmd::Files(n, false)),
                ("volumeup", "音量加", Cmd::Key(n, 24)),
                ("volumedown", "音量减", Cmd::Key(n, 25)),
                ("power", "电源键", Cmd::Key(n, 26)),
            ] {
                items.push((ic, label, cmd));
            }
        }
        if self.mode.solo() {
            items.push(("grid", "多开工作台", Cmd::OpenManager));
            items.push(("restart", "重启实例", Cmd::Restart(n)));
        }
        items.push(("folder", "打开截图目录", Cmd::Folder(n, "pictures")));
        items.push(("folder", "打开实例目录", Cmd::Folder(n, "app")));
        items.push(("terminal", "打开启动日志", Cmd::Folder(n, "logs")));
        items.push(("terminal", "打开显示日志", Cmd::Folder(n, "frontend")));
        items.push(("speed", "打开诊断日志", Cmd::Folder(n, "health")));
        if self.mode.solo() {
            items.push(("power", "退出 ArtemisOS", Cmd::Quit));
        }
        if n > 1 && d.idle() && self.mode == Mode::Desk {
            items.push(("trash", "删除实例", Cmd::Delete(n)));
        }
        for (k, (ic, label, cmd)) in items.into_iter().enumerate() {
            list = list.child(
                action(format!("op{k}"), cmd, cx)
                    .h(px(38.))
                    .w_full()
                    .bg(rgb(RAISED))
                    .pl(px(12.))
                    .justify_start()
                    .gap(px(9.))
                    .child(icon(ic, 16., if ic == "trash" { RED } else { BLUE }))
                    .child(text(label, 13., if ic == "trash" { RED } else { INK })),
            );
        }
        list
    }
    pub(super) fn quality_menu(&self, cx: &mut Context<Self>) -> Div {
        let mut list = col().size_full().p(px(16.)).gap(px(10.)).child(
            row()
                .mb(px(8.))
                .justify_between()
                .child(title("多开画质", 16.))
                .child(tool("cls", "close", "关闭", Cmd::Quality, 26., MUTED, cx)),
        );
        for (i, (key, label, note)) in [
            (None, "按实例策略", "各台使用已保存的多开画质"),
            (Some(false), "统一节能", "全部使用 720 × 1600，20 FPS"),
            (Some(true), "统一跟随实例", "分别使用自己的分辨率和帧率"),
        ]
        .into_iter()
        .enumerate()
        {
            list = list.child(option(
                format!("quality{i}"),
                label,
                note,
                self.quality == key,
                Cmd::DefaultQuality(key),
                cx,
            ));
        }
        list.child(copy(
            "只影响本次工作台后续启动的实例。重新打开工作台后按各台已保存的策略运行。",
            12.,
            MUTED,
        ))
    }
    pub(super) fn inspector(&self, d: &Device, r: Rect, cx: &mut Context<Self>) -> Div {
        let id = self.selected;
        let detail = match self.sheet {
            Sheet::Menu => Some("更多操作"),
            Sheet::Choices(f) => Some(FIELDS[f].1),
            _ => None,
        };
        let mut head = row()
            .h(px(64.))
            .flex_none()
            .border_b_1()
            .border_color(rgb(LINE))
            .px(px(13.))
            .gap(px(10.));
        if let Some(label) = detail {
            head = head
                .child(tool("back", "back", "返回", Cmd::Cancel, 28., BLUE, cx))
                .child(title(label, 16.).flex_1())
                .child(badge(id, 29.));
        } else {
            head = head.child(badge(id, 36.)).child(
                col()
                    .flex_1()
                    .gap(px(3.))
                    .child(title(name(id), 15.))
                    .child(row().gap(px(6.)).child(dot(light(d))).child(text(
                        d.phase(),
                        11.,
                        MUTED,
                    ))),
            );
            if !matches!(self.mode, Mode::Config(_)) {
                head = head.child(tool(
                    "close-info",
                    "close",
                    "关闭面板",
                    Cmd::Cancel,
                    28.,
                    MUTED,
                    cx,
                ));
            }
        }
        let rows = match self.sheet {
            Sheet::Choices(f) => self.choices(d, f, cx),
            Sheet::Menu => self.operations(d, cx),
            _ => self.settings_list(d, r.h < 762. || r.w < 309., cx),
        };
        let mut pane = col().size_full().child(head);
        let live = self.mode == Mode::Desk && d.state.ready && d.stopping.is_none();
        if live && detail.is_none() {
            let mut tabs = row()
                .flex_none()
                .mx(px(13.))
                .mt(px(11.))
                .p(px(3.))
                .rounded(px(10.))
                .bg(rgb(0x0d121e))
                .gap(px(3.));
            for (ic, label, cmd, selected) in [
                (
                    "grid",
                    "快捷操作",
                    Cmd::Panel(id),
                    self.sheet == Sheet::Info,
                ),
                (
                    "settings",
                    "实例设置",
                    Cmd::Settings,
                    self.sheet == Sheet::Settings,
                ),
            ] {
                tabs = tabs.child(
                    action(format!("tab-{ic}"), cmd, cx)
                        .flex_1()
                        .flex_shrink(1.)
                        .h(px(32.))
                        .gap(px(6.))
                        .when(selected, |b| b.bg(rgb(ACTIVE)))
                        .child(icon(ic, 15., if selected { BLUE } else { MUTED }))
                        .child(text(label, 12.5, if selected { INK } else { MUTED })),
                );
            }
            pane = pane.child(tabs);
        }
        pane = pane.child(
            col()
                .id(format!("options{id}-{live}-{:?}", self.sheet))
                .flex_1()
                .min_h(px(0.))
                .overflow_y_scroll()
                .px(px(13.))
                .py(px(13.))
                .child(rows),
        );
        if matches!(self.mode, Mode::Config(_))
            && let Some((msg, _)) = &self.toast
        {
            pane = pane.child(text(msg.clone(), 12., BLUE).p(px(10.)).truncate());
        }
        pane
    }
}
