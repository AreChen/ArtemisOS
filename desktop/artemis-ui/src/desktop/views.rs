use super::controls::*;
use super::*;

impl Desktop {
    fn masthead(&self, l: Layout, w: &Window, cx: &mut Context<Self>) -> Div {
        let room = l.center.w + l.panel.unwrap_or_default().w;
        let thin = l.rail < 178.;
        let active = self.devices.values().filter(|d| d.active()).count();
        let ready = self.devices.values().filter(|d| d.state.ready).count();
        let can_start = self.devices.values().any(Device::idle) && self.queue.is_empty();
        let mut brand = row()
            .w(px(l.rail))
            .flex_none()
            .h_full()
            .border_r_1()
            .border_color(rgb(LINE))
            .gap(px(9.))
            .window_control_area(WindowControlArea::Drag)
            .when(thin, |b| b.justify_center())
            .when(!thin, |b| b.pl(px(16.)))
            .child(logo(32.));
        if !thin {
            brand = brand
                .child(
                    title("ArtemisOS", 17.)
                        .font_family("Segoe UI")
                        .font_weight(FontWeight::BOLD),
                )
                .child(chip("17", BLUE));
        }
        let mut controls = row().gap(px(8.)).flex_none();
        let quality = match self.quality {
            Some(false) => "720p · 20 FPS",
            Some(true) => "按实例配置",
            None => {
                if self.devices.values().any(|d| d.state.quality) {
                    "按实例策略"
                } else {
                    "720p · 20 FPS"
                }
            }
        };
        if room >= 860. {
            controls = controls.child(hint(
                action("quality", Cmd::Quality, cx)
                    .h(px(34.))
                    .px(px(12.))
                    .gap(px(8.))
                    .bg(rgb(RAISED))
                    .border_1()
                    .border_color(rgb(LINE))
                    .child(icon("quality", 16., BLUE))
                    .child(text(quality, 12., INK))
                    .child(icon("down", 13., MUTED)),
                "批量启动时的分辨率与帧率",
            ));
        } else {
            controls = controls.child(tool(
                "quality",
                "quality",
                "多开画质",
                Cmd::Quality,
                30.,
                MUTED,
                cx,
            ));
        }
        let hide = if self.hidden {
            ("eye", "显示画面")
        } else {
            ("hidden", "隐藏画面")
        };
        controls = controls.child(if room > 970. {
            button("hide", hide.0, hide.1, Cmd::HideAll, false, cx)
        } else {
            tool("hide", hide.0, hide.1, Cmd::HideAll, 31., BLUE, cx)
        });
        if active > 0 || !self.queue.is_empty() {
            controls = controls.child(
                tool("stopall", "stop", "全部停止", Cmd::StopAll, 32., RED, cx).bg(rgb(0x2b202d)),
            );
        }
        if can_start {
            let label = if active > 0 {
                "启动剩余"
            } else {
                "全部启动"
            };
            controls = controls.child(if room >= 654. {
                button("startall", "playall", label, Cmd::StartAll, true, cx)
            } else {
                tool("startall", "playall", label, Cmd::StartAll, 32., INK, cx).bg(rgb(0x405cdb))
            });
        }
        row()
            .w_full()
            .h(px(l.body.y))
            .bg(rgb(PANEL))
            .border_b_1()
            .border_color(rgb(LINE))
            .child(brand)
            .child(row().pl(px(10.)).child(tool(
                "collapse",
                "sidebar",
                "收起或展开侧栏",
                Cmd::Collapse,
                30.,
                MUTED,
                cx,
            )))
            .child(
                drag()
                    .pl(px(10.))
                    .gap(px(12.))
                    .child(title(
                        if self.focused == 0 {
                            "多开工作台"
                        } else {
                            "单台画面"
                        },
                        if room > 660. { 18. } else { 15. },
                    ))
                    .when(room >= 728., |el| {
                        el.child(dot(if ready > 0 { MINT } else { DIM }))
                            .child(text(
                                format!("{ready} 台就绪"),
                                12.,
                                if ready > 0 { MINT } else { MUTED },
                            ))
                    }),
            )
            .child(controls)
            .child(div().h(px(22.)).w(px(1.)).mx(px(10.)).bg(rgb(LINE)))
            .pr(px(9.))
            .child(self.window_controls(w, cx))
    }
    fn rail_view(&self, l: Layout, cx: &mut Context<Self>) -> Div {
        let thin = l.rail < 178.;
        let full = l.rail >= 210.;
        let active = self.focused == 0 && self.selected == 0 && self.sheet != Sheet::Quality;
        let pad = if thin { 8. } else { 12. };
        let mut list = col()
            .id("scroll-devices")
            .overflow_y_scroll()
            .flex_1()
            .min_h(px(0.))
            .gap(px(5.));
        for (&n, d) in &self.devices {
            let selected = self.selected == n || (self.selected == 0 && self.focused == n);
            let mut name_action = action(format!("device{n}"), Cmd::Panel(n), cx)
                .flex_1()
                .min_w(px(0.))
                .flex_shrink(1.)
                .gap(px(9.))
                .h_full()
                .when(!thin, |a| a.justify_start().pl(px(7.)))
                .child(badge(n, if thin { 34. } else { 30. }));
            let phase = if self.queue.contains(&n) {
                "排队中"
            } else {
                d.phase()
            };
            if thin {
                name_action = hint(
                    name_action.relative().child(
                        div()
                            .absolute()
                            .right(px(6.))
                            .bottom(px(3.))
                            .child(dot(light(d))),
                    ),
                    format!("{} · {phase}", name(n)),
                );
            } else {
                name_action = name_action.child(
                    col().gap(px(2.)).child(title(name(n), 13.)).child(
                        row()
                            .gap(px(5.))
                            .child(dot(light(d)))
                            .child(text(phase, 11., MUTED)),
                    ),
                );
            }
            let mut line = row()
                .w_full()
                .h(px(if thin { 50. } else { 60. * l.scale }))
                .rounded(px(10.))
                .flex_none()
                .when(selected, |r| {
                    r.bg(rgb(ACTIVE)).border_1().border_color(rgb(0x41588f))
                })
                .child(name_action);
            if !thin {
                let (ic, cmd, tint, tip) = if d.active() || self.queue.contains(&n) {
                    ("power", Cmd::Stop(n), MUTED, "停止")
                } else {
                    ("run", Cmd::Launch(n, false), BLUE, "启动")
                };
                line =
                    line.pr(px(3.))
                        .child(tool(format!("switch{n}"), ic, tip, cmd, 26., tint, cx));
                if full {
                    line = line.child(tool(
                        format!("more{n}"),
                        "more",
                        "实例操作",
                        Cmd::DeviceMenu(n),
                        26.,
                        MUTED,
                        cx,
                    ));
                }
            }
            list = list.child(line);
        }
        let all = action("grid", Cmd::Grid, cx)
            .w_full()
            .h(px(41.))
            .gap(px(12.))
            .when(!thin, |g| g.pl(px(13.)).justify_start())
            .when(active, |g| {
                g.bg(rgb(ACTIVE)).border_1().border_color(rgb(0x354c80))
            })
            .child(icon("grid", 18., BLUE))
            .when(!thin, |g| g.child(title("全部画面", 13.)));
        let new_instance = if thin {
            tool("new", "plus", "新建实例", Cmd::New, 42., INK, cx).bg(rgb(0x405cdb))
        } else {
            button("new", "plus", "新建实例", Cmd::New, true, cx)
                .w_full()
                .h(px(40.))
        };
        at(Rect::new(0., l.body.y, l.rail, l.body.h))
            .bg(rgb(PANEL))
            .border_r_1()
            .border_color(rgb(LINE))
            .flex()
            .flex_col()
            .px(px(pad))
            .py(px(14.))
            .gap(px(12.))
            .overflow_hidden()
            .child(all)
            .when(!thin, |r| {
                r.child(
                    row()
                        .px(px(7.))
                        .mt(px(4.))
                        .justify_between()
                        .child(text("设备列表", 12., MUTED))
                        .child(text(format!("{} 台", self.devices.len()), 12., MUTED)),
                )
            })
            .child(list)
            .when(self.devices.len() < 16, |r| r.child(new_instance))
    }
    fn foot(&self, l: Layout) -> (String, u32, &'static str) {
        if let Some((t, _)) = &self.toast {
            return (t.to_owned(), BLUE, "info");
        }
        if !self.queue.is_empty() {
            return (
                format!("依次启动设备 · 还剩 {} 台", self.queue.len()),
                BLUE,
                "playall",
            );
        }
        if self.focused != 0 {
            return (
                "单台视图中其他实例保持运行，可从左侧返回全部画面".into(),
                MUTED,
                "grid",
            );
        }
        if l.center.w < 310. {
            return ("关闭即停机，最小化保留".into(), MUTED, "info");
        }
        (
            "关闭工作台将停止工作台实例，最小化可保持运行".into(),
            MUTED,
            "info",
        )
    }
    fn empty(&self, area: Rect, cx: &mut Context<Self>) -> Div {
        let busy = self.devices.values().any(Device::active);
        let art_w = (area.w - 36.).min((area.h - 178.) * 1.30).clamp(98., 330.);
        let mut center = at(area)
            .flex()
            .flex_col()
            .items_center()
            .justify_center()
            .overflow_hidden()
            .child(art(art_w))
            .child(title(
                if busy {
                    "画面尚未连接"
                } else {
                    "启动你的 Android 设备"
                },
                if area.w > 360. { 22. } else { 17. },
            ));
        let label = if self.first_sync {
            "正在读取设备…"
        } else if busy {
            "选择实例，连接设备画面"
        } else if area.w > 390. {
            "从左侧选择设备，或新建独立的测试环境"
        } else {
            "从左侧选择或新建设备"
        };
        center = center.child(text(label, 13., MUTED).mt(px(8.)));
        if !self.first_sync {
            let (id, cmd, ic, str) = if busy {
                if self.hidden {
                    ("show", Cmd::HideAll, "eye", "显示画面")
                } else {
                    (
                        "pick",
                        Cmd::Panel(
                            self.devices
                                .iter()
                                .find(|(_, d)| d.active())
                                .map(|(n, _)| *n)
                                .unwrap_or(1),
                        ),
                        "phone",
                        "查看实例",
                    )
                }
            } else {
                ("primary", Cmd::Launch(1, false), "run", "启动主实例")
            };
            center = center.child(
                button(id, ic, str, cmd, true, cx)
                    .mt(px(21.))
                    .px(px(24.))
                    .h(px(40.)),
            );
        }
        center
    }
    pub(super) fn desk(
        &self,
        width: f32,
        height: f32,
        alpha: f32,
        shown: &mut Vec<(u8, Rect)>,
        w: &Window,
        cx: &mut Context<Self>,
    ) -> Div {
        let l = Layout::new(
            width,
            height,
            self.rail,
            self.selected != 0 || self.sheet == Sheet::Quality,
        );
        let list: Vec<_> = self
            .devices
            .iter()
            .filter(|(k, d)| {
                d.active()
                    && (self.focused == 0 || self.focused == **k)
                    && !d.hidden.unwrap_or(self.hidden || d.state.separate())
            })
            .map(|(&n, d)| (n, d.aspect()))
            .collect();
        let slots = tiles(l.center, &list, l.scale);
        let mut content = div()
            .size_full()
            .relative()
            .child(self.masthead(l, w, cx))
            .child(self.rail_view(l, cx));
        if slots.is_empty() {
            content = content.child(self.empty(l.center, cx));
        }
        for slot in slots {
            let d = &self.devices[&slot.id];
            if d.surface.is_some() {
                shown.push((slot.id, slot.video));
            }
            content = content.child(self.tile(slot, d, cx));
        }
        if let Some(inspector) = l.panel {
            content = content.child(self.swapper(inspector, alpha, cx));
        }
        let resize = at(Rect::new(l.rail - 3., l.body.y, 7., l.body.h))
            .id("divider")
            .cursor_col_resize()
            .hover(|c| c.bg(rgba(0x537bf880)))
            .when(self.resizing, |r| r.bg(rgba(0x668fff99)))
            .on_mouse_down(
                MouseButton::Left,
                cx.listener(|this, e: &MouseDownEvent, _, cx| {
                    if e.click_count >= 2 {
                        this.rail = RAIL;
                        this.save_width();
                    } else {
                        this.resizing = true;
                    }
                    cx.notify();
                }),
            );
        let (label, c, ic) = self.foot(l);
        content.child(resize).child(
            at(Rect::new(
                0.,
                l.body.bottom(),
                width,
                height - l.body.bottom(),
            ))
            .flex()
            .items_center()
            .bg(rgb(PANEL))
            .border_t_1()
            .border_color(rgb(LINE))
            .gap(px(8.))
            .px(px(14.))
            .child(icon(ic, 14., c))
            .child(text(label, 11.8, c).flex_1().truncate())
            .child(text(format!("Android 17   /   v{VERSION}"), 12., MUTED).font_family("Segoe UI"))
            .child(
                action("update", Cmd::Update, cx)
                    .px(px(8.))
                    .gap(px(6.))
                    .h_full()
                    .child(icon("download", 14., BLUE))
                    .child(text("检查更新", 12., BLUE)),
            ),
        )
    }
    fn tile(&self, s: Slot, d: &Device, cx: &mut Context<Self>) -> Stateful<Div> {
        let n = s.id;
        let r = s.card;
        let focus = self.focused == n;
        let accent = if self.selected == n {
            0x567ad7
        } else {
            0x344057
        };
        let mut head = row()
            .h(px(s.head))
            .w_full()
            .px(px(if r.w > 95. { 7. } else { 2. }))
            .gap(px(5.));
        head = head
            .child(hint(
                action(format!("title{n}"), Cmd::Panel(n), cx)
                    .h_full()
                    .flex_1()
                    .flex_shrink(1.)
                    .min_w(px(0.))
                    .overflow_hidden()
                    .justify_start()
                    .gap(px(7.))
                    .child(badge(n, (s.head - 6.).min(26.)))
                    .when(r.w >= 106., |r| r.child(dot(light(d))))
                    .when(r.w >= 158. && d.state.ready, |r| {
                        r.child(text(format!("ADB {}", d.state.port + 1), 12., INK))
                    })
                    .when(r.w >= 217. && d.state.ready, |r| {
                        r.child(text(format!("·  {} FPS", d.state.fps), 12., MUTED))
                    })
                    .when(r.w >= 158. && !d.state.ready, |r| {
                        r.child(text(d.phase(), 11., MUTED))
                    }),
                "查看实例设置",
            ))
            .child(tool(
                format!("focus{n}"),
                if focus { "shrink" } else { "expand" },
                if focus {
                    "全部画面"
                } else {
                    "放大画面"
                },
                Cmd::Focus(n),
                s.head.min(27.),
                MUTED,
                cx,
            ));
        let mut foot = row()
            .absolute()
            .bottom_0()
            .h(px(s.foot))
            .w_full()
            .justify_evenly();
        if d.surface.is_some() {
            let unit = (r.w / 4. - 2.).min(31.).min(s.foot - 1.);
            for (ic, tip, cmd) in [
                ("back", "返回", Cmd::Key(n, 4)),
                ("home", "主页", Cmd::Key(n, 3)),
                ("recent", "最近任务", Cmd::Key(n, 187)),
                ("rotate", "旋转", Cmd::Command(n, "rotate")),
            ] {
                foot = foot.child(tool(format!("{ic}{n}"), ic, tip, cmd, unit, MUTED, cx));
            }
        } else if !d.display_error.is_empty() {
            foot = foot.child(
                action(format!("reload{n}"), Cmd::Reconnect(n), cx)
                    .h_full()
                    .w_full()
                    .gap(px(6.))
                    .child(icon("refresh", 14., BLUE))
                    .when(r.w >= 110., |r| r.child(text("重新连接", 12., BLUE))),
            );
        } else {
            foot = foot.child(text(d.phase(), 11., MUTED));
        }
        let mut canvas = at(Rect::new(0., s.head, r.w - 2., s.video.h))
            .flex()
            .flex_col()
            .justify_center()
            .items_center()
            .overflow_hidden()
            .bg(rgb(0x080d17));
        if d.surface.is_none() {
            canvas = canvas.child(logo((s.video.h * 0.33).min(54.).min(r.w - 18.)));
            if s.video.h >= 135. && r.w > 100. {
                let status = if !d.display_error.is_empty() {
                    "画面连接失败"
                } else if d.status.is_empty() {
                    d.phase()
                } else {
                    &d.status
                };
                canvas = canvas.child(
                    text(status.to_string(), 12., MUTED)
                        .mt(px(11.))
                        .max_w(px(r.w - 18.))
                        .truncate(),
                );
            }
        }
        at(r)
            .id(format!("tile-{n}"))
            .bg(rgb(0x192132))
            .border_1()
            .border_color(rgb(accent))
            .rounded(px(12.))
            .overflow_hidden()
            .on_drop(cx.listener(move |this, paths: &ExternalPaths, _, cx| {
                this.transfer(n, paths.paths(), None);
                cx.stop_propagation();
                cx.notify();
            }))
            .child(head)
            .child(canvas)
            .child(foot)
    }
    fn solo_controls(&self, id: u8, height: f32, cx: &mut Context<Self>) -> Div {
        let buttons = [
            ("back", "返回  Esc", Cmd::Key(id, 4)),
            ("home", "主页  Ctrl+H", Cmd::Key(id, 3)),
            ("recent", "最近任务", Cmd::Key(id, 187)),
            ("volumeup", "音量加", Cmd::Key(id, 24)),
            ("volumedown", "音量减", Cmd::Key(id, 25)),
            ("power", "电源", Cmd::Key(id, 26)),
            ("rotate", "旋转  Ctrl+R", Cmd::Command(id, "rotate")),
            ("shot", "截图  Ctrl+S", Cmd::Command(id, "shot")),
            ("apk", "安装 APK  Ctrl+I", Cmd::Files(id, true)),
            ("import", "导入文件  Ctrl+O", Cmd::Files(id, false)),
            ("settings", "实例设置", Cmd::Settings),
            ("more", "更多操作", Cmd::DeviceMenu(id)),
        ];
        let compact = height < 447.;
        let size = ((height - 42.) / 12.).clamp(24., 36.);
        let mut bar = col()
            .w(px(TOOLS))
            .h(px(height))
            .items_center()
            .py(px(6.))
            .gap(px(if compact { 1. } else { 4. }))
            .bg(rgb(PANEL))
            .border_l_1()
            .border_color(rgb(LINE));
        for (i, (ic, label, cmd)) in buttons.into_iter().enumerate() {
            if compact && matches!(i, 5 | 8 | 9) {
                continue;
            }
            if matches!(i, 3 | 6 | 10) && height >= 508. {
                bar = bar.child(
                    div()
                        .bg(rgb(LINE))
                        .my(px(4.))
                        .w(px(24.))
                        .h(px(1.))
                        .flex_none(),
                );
            }
            let on = (i == 10 && matches!(self.sheet, Sheet::Settings | Sheet::Choices(_)))
                || (i == 11 && self.sheet == Sheet::Menu);
            bar = bar.child(
                tool(
                    format!("solo-{ic}"),
                    ic,
                    label,
                    cmd,
                    size,
                    if on { BLUE } else { MUTED },
                    cx,
                )
                .when(on, |b| b.bg(rgb(ACTIVE))),
            );
        }
        bar
    }
    #[allow(clippy::too_many_arguments)]
    pub(super) fn single(
        &self,
        id: u8,
        width: f32,
        height: f32,
        alpha: f32,
        shown: &mut Vec<(u8, Rect)>,
        w: &Window,
        cx: &mut Context<Self>,
    ) -> Div {
        let area = Rect::new(0., SOLO_HEAD, width - TOOLS, height - SOLO_HEAD - SOLO_FOOT);
        let default = Device::default();
        let d = self.devices.get(&id).unwrap_or(&default);
        let mut pane = div()
            .size_full()
            .bg(rgb(0x05080e))
            .relative()
            .child(
                row()
                    .bg(rgb(PANEL))
                    .w_full()
                    .h(px(SOLO_HEAD))
                    .px(px(9.))
                    .gap(px(8.))
                    .child(logo(26.))
                    .child(
                        drag()
                            .gap(px(7.))
                            .child(title("ArtemisOS 17", 14.).font_family("Segoe UI"))
                            .when(id > 1, |r| r.child(chip(format!("{id:02}"), BLUE)))
                            .when(width > 370., |r| {
                                r.child(text(format!("v{VERSION}"), 11., DIM))
                            }),
                    )
                    .child(self.window_controls(w, cx)),
            )
            .child(
                at(Rect::new(area.right(), area.y, TOOLS, area.h))
                    .child(self.solo_controls(id, area.h, cx)),
            );
        if self.sheet != Sheet::Info {
            let size = area.w.min(460.);
            pane = pane.child(self.swapper(
                Rect::new((area.w - size) / 2., area.y, size, area.h),
                alpha,
                cx,
            ));
        } else if d.surface.is_some() {
            shown.push((id, area.fit(d.aspect())));
            pane = pane.child(at(area).id("screen-drop").on_drop(cx.listener(
                move |this, p: &ExternalPaths, _, cx| {
                    this.transfer(id, p.paths(), None);
                    cx.notify();
                },
            )));
        } else {
            let error = &d.display_error;
            let mut splash = at(area.inset(14.))
                .flex()
                .flex_col()
                .justify_center()
                .items_center()
                .gap(px(12.));
            if error.is_empty() {
                let label = if d.status.is_empty() {
                    "正在启动 Android 17"
                } else {
                    &d.status
                };
                splash = splash
                    .child(logo(68.))
                    .child(text(label.to_string(), 14., MUTED));
            } else {
                splash = splash
                    .child(icon("info", 32., RED))
                    .child(title("设备暂时不可用", 17.))
                    .child(
                        col()
                            .id("err")
                            .w_full()
                            .max_h(px(area.h - 165.))
                            .overflow_y_scroll()
                            .child(copy(error.clone(), 12., MUTED)),
                    )
                    .child(
                        row()
                            .gap(px(6.))
                            .child(button(
                                "logs",
                                "folder",
                                "日志",
                                Cmd::Folder(id, "logs"),
                                false,
                                cx,
                            ))
                            .child(button(
                                "try",
                                "refresh",
                                if d.state.ready { "重连" } else { "重启" },
                                if d.state.ready {
                                    Cmd::Reconnect(id)
                                } else {
                                    Cmd::Restart(id)
                                },
                                true,
                                cx,
                            )),
                    );
            }
            pane = pane.child(splash);
        }
        let renderer = if !d.actual_renderer.is_empty() {
            d.actual_renderer.clone()
        } else {
            d.state.renderer.clone()
        };
        let (phase, accent) = if d.surface.is_some() {
            ("已连接", MINT)
        } else if !d.display_error.is_empty() {
            ("连接失败", RED)
        } else {
            ("连接中", AMBER)
        };
        let mut foot = at(Rect::new(0., area.bottom(), width, SOLO_FOOT))
            .bg(rgb(PANEL))
            .border_t_1()
            .border_color(rgb(LINE))
            .flex()
            .items_center()
            .px(px(11.))
            .gap(px(7.));
        if let Some((toast, _)) = &self.toast {
            foot = foot.child(text(toast.clone(), 12., BLUE).flex_1().truncate());
        } else {
            foot = foot
                .child(dot(accent))
                .child(text(phase, 11., accent))
                .child(text(renderer, 11., MUTED).flex_1().truncate());
            if d.state.ready {
                foot = foot.child(hint(
                    action("port", Cmd::CopyAdb(id), cx).h_full().child(text(
                        format!("ADB {}", d.state.port + 1),
                        11.,
                        MUTED,
                    )),
                    "复制 ADB 地址",
                ));
            }
        }
        pane.child(foot)
    }
}
