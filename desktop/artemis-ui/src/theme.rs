use gpui::{prelude::*, *};
use std::{
    cell::{Cell, RefCell},
    collections::HashMap,
    sync::Arc,
};
include!(concat!(env!("OUT_DIR"), "/ui_assets.rs"));
thread_local! {
    static SCALE:Cell<f32>=const{Cell::new(1.)};
    static ASSETS:RefCell<HashMap<usize,Arc<Image>>>=RefCell::new(HashMap::new());
}
pub fn set_scale(factor: f32) {
    SCALE.set(factor);
}
fn sized_image(width: f32, steps: &'static [(f32, &'static [u8])]) -> Img {
    let target = width * SCALE.get();
    let (_, data) = steps
        .iter()
        .min_by(|(x, _), (y, _)| (target - x).abs().total_cmp(&(target - y).abs()))
        .unwrap();
    let source = ASSETS.with(|map| {
        map.borrow_mut()
            .entry(data.as_ptr() as usize)
            .or_insert_with(|| Arc::new(Image::from_bytes(ImageFormat::Png, data.to_vec())))
            .clone()
    });
    img(source)
}
pub const BG: u32 = 0x0c1019;
pub const PANEL: u32 = 0x131926;
pub const RAISED: u32 = 0x1b2435;
pub const LINE: u32 = 0x283247;
pub const INK: u32 = 0xf3f6ff;
pub const MUTED: u32 = 0xa0adc7;
pub const DIM: u32 = 0x7989a7;
pub const BLUE: u32 = 0x8faeff;
pub const MINT: u32 = 0x49dbb1;
pub const RED: u32 = 0xff8b98;
pub const AMBER: u32 = 0xffc37a;
pub const ACTIVE: u32 = 0x202e50;
pub const HOVER: u32 = 0x26334a;
pub const TINTS: [u32; 6] = [0x8cafff, 0x68e1d6, 0xc3a5ff, 0xffbc87, 0xf08bbb, 0x82dab3];

pub fn icon(name: &str, size: f32, tint: u32) -> Svg {
    let d = match name {
        "grid" => "M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z",
        "menu" => "M3 6h18M3 12h14M3 18h18",
        "sidebar" => "M4 4h16q1 0 1 2v12q0 2-2 2H5q-2 0-2-2V6q0-2 1-2ZM9 4v16",
        "plus" => "M4 12h16M12 4v16",
        "minus" => "M5 12h14",
        "more" => "M4 11a1 1 0 1 0 .01 0M12 11a1 1 0 1 0 .01 0M20 11a1 1 0 1 0 .01 0",
        "run" => "M7 4.4a.7.7 0 0 1 1-.6l12 7.6a.7.7 0 0 1 0 1.2L8 20.2a.7.7 0 0 1-1-.6z",
        "stop" => "M6 5h12q1 0 1 1v12q0 1-1 1H6q-1 0-1-1V6q0-1 1-1Z",
        "playall" => "M3 5l10 7-10 7zM12 5l9 7-9 7",
        "power" => "M12 2v10M6 5.5a9 9 0 1 0 12 0",
        "restart" => "M20 10a8 8 0 1 0-.5 6M20 4v6h-6",
        "refresh" => "M3 10a9 9 0 0 1 16-4l2 3m0-6v6h-6m6 5a9 9 0 0 1-16 4l-2-3m0 6v-6h6",
        "return" => "M10 5l-7 7 7 7M3 12h18",
        "back" => "M16 4l-8 8 8 8",
        "next" => "M9 5l7 7-7 7",
        "down" => "M5 9l7 7 7-7",
        "home" => "M12 3a9 9 0 1 0 .01 0z",
        "recent" => "M7 4h10q3 0 3 3v10q0 3-3 3H7q-3 0-3-3V7q0-3 3-3z",
        "pin" => "M14 2l8 8-2 2-2-1-5 5v4l-9-9h4l5-5-1-2zM9 15l-6 6",
        "window" => "M4 4h16v16H4z",
        "restore" => "M4 8h12v12H4zM8 8V4h12v12h-4",
        "close" => "M5 5l14 14M19 5L5 19",
        "full" => "M4 10V4h6M14 4h6v6M20 14v6h-6M10 20H4v-6",
        "shrink" => "M10 4v6H4M20 10h-6V4M14 20v-6h6M4 14h6v6",
        "expand" => "M14 4h6v6m0-6L4 20m6 0H4v-6",
        "eye" => "M2 12C7 2 17 2 22 12 17 22 7 22 2 12ZM12 9a3 3 0 1 0 .01 0",
        "hidden" => "M3 3l18 18M6 6.5Q3 9 2 12q5 10 14 6M10 5q8-1 12 7l-2 3m-10-5a3 3 0 0 0 4 4",
        "monitor" => "M4 4h16q1 0 1 2v9q0 1-1 1H4q-1 0-1-1V6q0-2 1-2ZM12 16v4M8 20h8",
        "phone" => "M8 2h8q2 0 2 2v16q0 2-2 2H8q-2 0-2-2V4q0-2 2-2ZM11 18h2",
        "settings" => {
            "M12 8.5a3.5 3.5 0 1 0 .01 0ZM9 3l1-1h4l1 2 2 1 2-.3 2.4 4-1.5 2v2.6l1.5 2-2.4 4-2-.3-2 1-1 2h-4l-1-2-2-1-2 .3-2.4-4 1.5-2v-2.6l-1.5-2 2.4-4L7 5l2-1Z"
        }
        "cpu" => "M5 5h14v14H5z M9 9h6v6H9zM9 2v3m6-3v3m-6 14v3m6-3v3M2 9h3m-3 6h3m14-6h3m-3 6h3",
        "quality" => "M4 3h16v18H4zM8 15v-3m4 3V8m4 7v-5",
        "speed" => "M4 18a9.5 9.5 0 1 1 16 0zM12 13l4-5M6 12h1m5-7v1m6 6h1",
        "gpu" => "M2 5h20v13H2zM8 9a3 3 0 1 0 .01 0ZM15 10h3m-3 4h3M7 18v2h6v-2",
        "sim" => "M6 9l6-6h6q1 0 1 1v16q0 1-1 1H6q-1 0-1-1V10ZM9 11h6v6H9z",
        "video" => "M3 6h13v12H3zM16 10l5-3v10l-5-3",
        "trash" => "M3 6h18M9 6V3h6v3M6 7l1 14h10l1-14M10 10v7m4-7v7",
        "copy" => "M8 8h12v13H8zM4 16H3V3h12v1",
        "rotate" => "M9 2h6v10H9zM5 5a9 9 0 0 0 0 14m-4-1 4 1v-4m14-10a9 9 0 0 1 0 14m-9-3h6v5h-6z",
        "volumeup" => "M3 9h4l5-5v16l-5-5H3ZM15 8q4 4 0 8M18 5q7 7 0 14",
        "volumedown" => "M3 9h4l5-5v16l-5-5H3ZM16 12h5",
        "shot" => "M3 9V4h5m8 0h5v5m0 6v5h-5m-8 0H3v-5M12 8a4 4 0 1 0 .01 0Z",
        "apk" => "M3 7l9-5 9 5v10l-9 5-9-5ZM3 7l9 5 9-5m-9 5v10M8 4.5l9 5",
        "import" => "M4 15v5h16v-5M12 16V3m-5 5 5-5 5 5",
        "folder" => "M2 6q0-2 2-2h5l3 3h8q2 0 2 2v9q0 2-2 2H4q-2 0-2-2zM2 10h20",
        "download" => "M4 16v4h16v-4M12 15V3M7 10l5 5 5-5",
        "check" => "M4 12l5 5L20 6",
        "shield" => "M12 2l8 3v6q0 7-8 11-8-4-8-11V5ZM8 11l3 3 5-5",
        "info" => "M12 2a10 10 0 1 0 .01 0ZM12 11v5m0-9v.5",
        "terminal" => "M5 6l6 6-6 6m8 0h6",
        "bolt" => "M13 2L4 14h7l-1 8 10-13h-8z",
        _ => "M12 2a10 10 0 1 0 .01 0ZM12 7v6m0 3v.5",
    };
    let data = format!(
        r#"<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" width="24" height="24"><path d="{d}" stroke="black" fill="none" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>"#
    );
    svg()
        .data(data.as_bytes())
        .size(px(size))
        .text_color(rgb(tint))
        .flex_none()
}
pub fn logo(size: f32) -> Img {
    sized_image(size, ICON_STEPS).size(px(size)).flex_none()
}
pub fn art(width: f32) -> Img {
    sized_image(width, ORBIT_STEPS)
        .w(px(width))
        .h(px(width * 0.75))
        .flex_none()
}
pub fn row() -> Div {
    div().flex().flex_row().items_center()
}
pub fn col() -> Div {
    div().flex().flex_col()
}
pub fn at(rect: crate::layout::Rect) -> Div {
    div()
        .absolute()
        .left(px(rect.x))
        .top(px(rect.y))
        .w(px(rect.w))
        .h(px(rect.h))
}
pub fn text(s: impl Into<SharedString>, sz: f32, c: u32) -> Div {
    div()
        .text_size(px(sz))
        .line_height(px((sz * 1.48).ceil()))
        .text_color(rgb(c))
        .whitespace_nowrap()
        .child(s.into())
}
pub fn title(s: impl Into<SharedString>, sz: f32) -> Div {
    text(s, sz, INK).font_weight(FontWeight::SEMIBOLD)
}
pub fn dot(color: u32) -> Div {
    div().size(px(7.)).rounded_full().bg(rgb(color)).flex_none()
}
pub fn chip(s: impl Into<SharedString>, color: u32) -> Div {
    text(s, 11., color)
        .font_weight(FontWeight::SEMIBOLD)
        .rounded(px(6.))
        .px(px(7.))
        .py(px(3.))
        .bg(rgba((color << 8) | 28))
        .flex_none()
}
pub fn badge(id: u8, size: f32) -> Div {
    let c = TINTS[(id as usize - 1) % TINTS.len()];
    row()
        .justify_center()
        .flex_none()
        .size(px(size))
        .bg(rgba((c << 8) | 30))
        .border_1()
        .border_color(rgba((c << 8) | 45))
        .rounded(px(size * 0.29))
        .child(
            text(format!("{id:02}"), size * 0.41, c)
                .font_family("Segoe UI")
                .font_weight(FontWeight::BOLD),
        )
}
pub fn gradient(from: u32, to: u32) -> Background {
    linear_gradient(
        116.,
        linear_color_stop(rgb(from), 0.),
        linear_color_stop(rgb(to), 1.),
    )
}
pub struct Tip(pub SharedString);
impl Render for Tip {
    fn render(&mut self, _: &mut Window, _: &mut Context<Self>) -> impl IntoElement {
        text(self.0.clone(), 12., INK)
            .font_family("Microsoft YaHei UI")
            .px(px(10.))
            .py(px(6.))
            .bg(rgb(0x253149))
            .border_1()
            .border_color(rgb(0x44526c))
            .rounded(px(7.))
    }
}
