use super::*;

pub(crate) fn action(
    id: impl Into<SharedString>,
    cmd: Cmd,
    cx: &mut Context<Desktop>,
) -> Stateful<Div> {
    let id: SharedString = id.into();
    row()
        .id(id)
        .cursor_pointer()
        .justify_center()
        .flex_none()
        .rounded(px(8.))
        .hover(|s| s.bg(rgb(HOVER)))
        .active(|s| s.bg(rgb(LINE)))
        .on_click(cx.listener(move |this, _, w, cx| {
            cx.stop_propagation();
            this.act(cmd.clone(), w, cx)
        }))
}
pub(crate) fn hint(btn: Stateful<Div>, s: impl Into<SharedString>) -> Stateful<Div> {
    let tip = s.into();
    btn.tooltip(move |_, cx| cx.new(|_| Tip(tip.clone())).into())
}
pub(crate) fn button(
    id: impl Into<SharedString>,
    ic: &str,
    label: &str,
    cmd: Cmd,
    primary: bool,
    cx: &mut Context<Desktop>,
) -> Stateful<Div> {
    action(id, cmd, cx)
        .px(px(13.))
        .h(px(36.))
        .gap(px(7.))
        .bg(rgb(RAISED))
        .border_1()
        .border_color(rgb(LINE))
        .when(primary, |b| {
            b.bg(gradient(0x3877f6, 0x6058ed))
                .border_color(rgb(0x657ffd))
                .hover(|b| b.bg(gradient(0x5088fa, 0x6b68ff)))
                .active(|b| b.bg(rgb(0x345aca)))
        })
        .when(!ic.is_empty(), |b| {
            b.child(icon(ic, 16., if primary { 0xffffff } else { BLUE }))
        })
        .when(!label.is_empty(), |b| {
            b.child(title(label.to_string(), 13.))
        })
}
pub(crate) fn tool(
    id: impl Into<SharedString>,
    ic: &str,
    desc: &str,
    cmd: Cmd,
    sz: f32,
    color: u32,
    cx: &mut Context<Desktop>,
) -> Stateful<Div> {
    let btn = action(id, cmd, cx)
        .size(px(sz))
        .child(icon(ic, (sz * 0.56).clamp(13., 19.), color));
    if desc.is_empty() {
        btn
    } else {
        hint(btn, desc.to_owned())
    }
}
pub(crate) fn drag() -> Div {
    row()
        .flex_1()
        .min_w(px(5.))
        .h_full()
        .overflow_hidden()
        .window_control_area(WindowControlArea::Drag)
}
pub(crate) fn copy(s: impl Into<SharedString>, size: f32, color: u32) -> Div {
    div()
        .text_color(rgb(color))
        .text_size(px(size))
        .line_height(px(size * 1.7))
        .child(s.into())
}
pub(crate) fn light(d: &Device) -> u32 {
    if !d.display_error.is_empty() || (!d.active() && !d.state.failure.is_empty()) {
        RED
    } else if d.state.ready && d.stopping.is_none() {
        MINT
    } else if d.active() {
        AMBER
    } else {
        DIM
    }
}
impl Desktop {
    pub(super) fn window_controls(&self, w: &Window, cx: &mut Context<Self>) -> Div {
        let pane = self.mode == Mode::Desk || self.mode.solo();
        row()
            .gap(px(2.))
            .flex_none()
            .when(pane, |r| {
                r.child(
                    tool(
                        "pin",
                        "pin",
                        if self.pinned {
                            "取消置顶"
                        } else {
                            "窗口置顶"
                        },
                        Cmd::Pin,
                        30.,
                        if self.pinned { MINT } else { MUTED },
                        cx,
                    )
                    .when(self.pinned, |b| b.bg(rgb(0x123d39))),
                )
            })
            .child(tool(
                "min",
                "minus",
                if self.mode == Mode::Desk {
                    "最小化，保持实例运行"
                } else {
                    "最小化"
                },
                Cmd::Minimize,
                30.,
                MUTED,
                cx,
            ))
            .when(!self.mode.setup(), |r| {
                r.child(tool(
                    "max",
                    if w.is_maximized() {
                        "restore"
                    } else {
                        "window"
                    },
                    "最大化或还原",
                    Cmd::Zoom,
                    30.,
                    MUTED,
                    cx,
                ))
            })
            .when_else(
                self.setup.as_ref().is_some_and(Setup::busy),
                |r| {
                    r.child(hint(
                        row()
                            .id("busy")
                            .size(px(30.))
                            .justify_center()
                            .child(icon("close", 16., DIM)),
                        "正在处理文件，可先最小化窗口",
                    ))
                },
                |r| {
                    r.child(
                        tool(
                            "quit",
                            "close",
                            if self.mode == Mode::Desk {
                                "停止工作台实例并退出"
                            } else {
                                "关闭"
                            },
                            Cmd::Quit,
                            30.,
                            MUTED,
                            cx,
                        )
                        .hover(|b| b.bg(rgb(0xa83246))),
                    )
                },
            )
    }
    pub(super) fn modal(
        &self,
        dialog: &Dialog,
        width: f32,
        height: f32,
        cx: &mut Context<Self>,
    ) -> Div {
        let (title_text, ic, tone, body, ok, confirm) = match dialog {
            Dialog::Ask(cmd, msg) => {
                let (label, ic) = match cmd {
                    Cmd::Delete(_) => ("删除实例", "trash"),
                    Cmd::StopAll => ("全部停止", "stop"),
                    Cmd::Stop(_) => ("停止实例", "power"),
                    _ => ("重启实例", "restart"),
                };
                (
                    label.to_owned(),
                    ic,
                    if ic == "restart" { BLUE } else { RED },
                    msg.clone(),
                    label,
                    Cmd::Confirm,
                )
            }
            Dialog::Error(err) => (
                "操作未完成".to_string(),
                "info",
                RED,
                err.clone(),
                "知道了",
                Cmd::Cancel,
            ),
            Dialog::Checking => (
                "正在检查更新".into(),
                "refresh",
                BLUE,
                format!("当前版本  {VERSION}"),
                "",
                Cmd::Cancel,
            ),
            Dialog::Offer(offer) => {
                let target = offer["target"].as_str().unwrap_or_default();
                if target.is_empty() {
                    (
                        "已是最新版本".into(),
                        "check",
                        MINT,
                        format!("当前版本  {VERSION}"),
                        "完成",
                        Cmd::Cancel,
                    )
                } else {
                    let mb = offer["bytes"].as_f64().unwrap_or_default() / 1_048_576.;
                    let notes = offer["notes"]
                        .as_str()
                        .map(String::from)
                        .unwrap_or_else(|| {
                            offer["notes"]
                                .as_array()
                                .map(|a| {
                                    a.iter()
                                        .filter_map(|s| s.as_str())
                                        .collect::<Vec<_>>()
                                        .join("\n")
                                })
                                .unwrap_or_default()
                        });
                    (
                        format!("更新至 {target}"),
                        "download",
                        BLUE,
                        format!(
                            "{VERSION}  →  {target}     约 {mb:.1} MB\n{notes}\n\n请先停止所有实例，更新时工作台将自动关闭。"
                        ),
                        "下载并安装",
                        Cmd::Stage,
                    )
                }
            }
            Dialog::Staging(_) => (
                "正在准备更新".into(),
                "shield",
                BLUE,
                "正在下载更新并验证文件，请保持窗口打开。".into(),
                "",
                Cmd::Cancel,
            ),
        };
        let size = (width - 36.).min(430.);
        let mut buttons = row().mt(px(20.)).gap(px(10.)).justify_end();
        if !ok.is_empty() {
            if !matches!(confirm, Cmd::Cancel) {
                buttons = buttons.child(button("no", "", "取消", Cmd::Cancel, false, cx));
            }
            buttons = buttons.child(button("yes", "", ok, confirm, true, cx).when(
                tone == RED,
                |b| {
                    b.bg(rgb(0xb7344b))
                        .border_color(rgb(0xce5464))
                        .hover(|b| b.bg(rgb(0xc93c50)))
                },
            ));
        }
        row()
            .absolute()
            .inset_0()
            .justify_center()
            .bg(rgba(0x030609b8))
            .occlude()
            .child(
                col()
                    .w(px(size))
                    .max_h(px(height - 30.))
                    .p(px(22.))
                    .bg(rgb(PANEL))
                    .rounded(px(18.))
                    .border_1()
                    .border_color(rgb(0x384660))
                    .shadow_lg()
                    .child(
                        row()
                            .gap(px(10.))
                            .child(icon(ic, 23., tone))
                            .child(title(title_text, 18.)),
                    )
                    .child(
                        col()
                            .id("modal-scroll")
                            .mt(px(12.))
                            .max_h(px(height * 0.50))
                            .overflow_y_scroll()
                            .child(copy(body, 13., MUTED)),
                    )
                    .child(buttons),
            )
    }
    pub(super) fn visible(&mut self, rects: &[(u8, Rect)], scale: f32) {
        for (&id, d) in &mut self.devices {
            if let Some(s) = &mut d.surface {
                let dest = rects
                    .iter()
                    .find(|(key, _)| *key == id)
                    .map(|(_, r)| r.pixel_box(scale));
                s.place(dest);
            }
        }
    }
    pub(super) fn swapper(&self, rect: Rect, alpha: f32, cx: &mut Context<Self>) -> Div {
        let mut panel = at(rect)
            .bg(rgb(PANEL))
            .border_l_1()
            .border_color(rgb(LINE))
            .overflow_hidden();
        if self.sheet == Sheet::Quality {
            panel = panel.child(self.quality_menu(cx).opacity(alpha));
        } else if let Some(d) = self.devices.get(&self.selected) {
            panel = panel.child(self.inspector(d, rect, cx).opacity(alpha));
        }
        panel
    }
}
impl Render for Desktop {
    fn render(&mut self, w: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
        let vs = w.viewport_size();
        set_scale(w.scale_factor());
        let (width, height) = (f32::from(vs.width), f32::from(vs.height));
        let alpha = self.alpha(w);
        let mut root = div()
            .id("root")
            .size_full()
            .relative()
            .font_family("Microsoft YaHei UI")
            .bg(rgb(BG))
            .text_color(rgb(INK))
            .overflow_hidden()
            .track_focus(&self.focus)
            .on_key_down(cx.listener(Self::keyboard))
            .on_mouse_move(cx.listener(|this, e: &MouseMoveEvent, _, cx| {
                if this.resizing {
                    if e.pressed_button == Some(MouseButton::Left) {
                        let x = f32::from(e.position.x);
                        this.rail = if x < 112. { MINI } else { x.clamp(178., 356.) };
                        cx.notify();
                    } else {
                        this.save_width();
                    }
                }
            }))
            .on_mouse_up(
                MouseButton::Left,
                cx.listener(|this, _, _, _| {
                    if this.resizing {
                        this.save_width();
                    }
                }),
            )
            .on_mouse_up_out(
                MouseButton::Left,
                cx.listener(|this, _, _, _| {
                    if this.resizing {
                        this.save_width();
                    }
                }),
            );
        let mut shown = vec![];
        match self.mode {
            Mode::Desk => root = root.child(self.desk(width, height, alpha, &mut shown, w, cx)),
            Mode::Solo(id) => {
                root = root.child(self.single(id, width, height, alpha, &mut shown, w, cx))
            }
            Mode::Config(_) => {
                root = root
                    .child(
                        row()
                            .h(px(SOLO_HEAD))
                            .px(px(12.))
                            .gap(px(10.))
                            .bg(rgb(PANEL))
                            .child(logo(24.))
                            .child(drag().child(title("实例设置", 14.)))
                            .child(self.window_controls(w, cx)),
                    )
                    .child(self.swapper(
                        Rect::new(0., SOLO_HEAD, width, height - SOLO_HEAD),
                        alpha,
                        cx,
                    ));
            }
            Mode::Install | Mode::Remove => {
                if let Some(ui) = self.setup.as_ref() {
                    root =
                        root.child(ui.view(width, height, alpha, self.window_controls(w, cx), cx));
                }
            }
        }
        if let Some(dialog) = &self.dialog {
            shown.clear();
            root = root.child(self.modal(dialog, width, height, cx));
        }
        if self.closing {
            shown.clear();
            let desk = self.mode == Mode::Desk;
            let status = if self.mode.solo() {
                "正在关闭实例"
            } else if desk {
                "正在关闭工作台"
            } else {
                "正在关闭设置"
            };
            let busy = col()
                .items_center()
                .gap(px(11.))
                .rounded(px(15.))
                .bg(rgb(PANEL))
                .border_1()
                .border_color(rgb(LINE))
                .px(px(24.))
                .py(px(19.))
                .child(
                    row()
                        .gap(px(10.))
                        .child(logo(24.))
                        .child(title(status, 15.))
                        .when(self.close_seconds > 0, |b| {
                            b.child(text(format!("{} 秒", self.close_seconds), 12., MUTED))
                        }),
                )
                .when(desk, |b| {
                    b.child(text("正在停止工作台实例，独立窗口不受影响", 12., MUTED))
                })
                .when(self.close_seconds >= 3, |b| {
                    b.child(if desk {
                        button(
                            "leave",
                            "",
                            "先关闭窗口，后台继续关机",
                            Cmd::Quit,
                            false,
                            cx,
                        )
                    } else {
                        button("min-wait", "minus", "最小化等待", Cmd::Minimize, false, cx)
                    })
                });
            root = root.child(
                row()
                    .absolute()
                    .inset_0()
                    .justify_center()
                    .occlude()
                    .bg(rgba(0x090f1c9c))
                    .child(busy),
            );
        }
        self.visible(&shown, w.scale_factor());
        root
    }
}
