#[derive(Copy, Clone, Debug, Default, PartialEq)]
pub struct Rect {
    pub x: f32,
    pub y: f32,
    pub w: f32,
    pub h: f32,
}
impl Rect {
    pub fn new(x: f32, y: f32, w: f32, h: f32) -> Self {
        Self {
            x,
            y,
            w: w.max(0.),
            h: h.max(0.),
        }
    }
    pub fn right(self) -> f32 {
        self.x + self.w
    }
    pub fn bottom(self) -> f32 {
        self.y + self.h
    }
    pub fn inset(self, n: f32) -> Self {
        Self::new(self.x + n, self.y + n, self.w - 2. * n, self.h - 2. * n)
    }
    pub fn fit(self, aspect: f32) -> Self {
        let w = (aspect * self.h).min(self.w);
        let h = w / aspect;
        Self::new(
            self.x + (self.w - w) * 0.5,
            self.y + (self.h - h) * 0.5,
            w,
            h,
        )
    }
    pub fn pixel_box(self, dpi: f32) -> [i32; 4] {
        let x = (self.x * dpi).round() as i32;
        let y = (self.y * dpi).round() as i32;
        [
            x,
            y,
            (self.right() * dpi).round() as i32 - x,
            (self.bottom() * dpi).round() as i32 - y,
        ]
    }
}
#[derive(Copy, Clone, Debug)]
pub struct Slot {
    pub id: u8,
    pub card: Rect,
    pub video: Rect,
    pub head: f32,
    pub foot: f32,
}
pub const PORTRAIT: f32 = 0.45;
pub const RAIL: f32 = 218.;
pub const MINI: f32 = 68.;
pub const FOOT: f32 = 36.;
pub const TOP: f32 = 64.;
pub const SOLO_HEAD: f32 = 46.;
pub const SOLO_FOOT: f32 = 32.;
pub const TOOLS: f32 = 50.;

#[derive(Clone, Copy, Debug)]
pub struct Layout {
    pub rail: f32,
    pub scale: f32,
    pub center: Rect,
    pub panel: Option<Rect>,
    pub body: Rect,
}
impl Layout {
    pub fn new(width: f32, height: f32, rail: f32, open: bool) -> Self {
        let scale = (height / 690.).min(width / 1080.).clamp(0.83, 1.);
        let top = TOP * scale;
        let bottom = FOOT * scale;
        let body = Rect::new(0., top, width, height - top - bottom);
        let panel_w = if open {
            (width * 0.27).clamp(308. * scale, 354.)
        } else {
            0.
        };
        let max = (width - panel_w - 304. * scale).clamp(MINI, 356.);
        let rail = rail.min(max).max(MINI);
        let center = Rect::new(rail, top, width - panel_w - rail, body.h);
        let panel = open.then(|| Rect::new(center.right(), top, panel_w, body.h));
        Self {
            rail,
            scale,
            center,
            panel,
            body,
        }
    }
}
// Choose the number of columns that shows the most actual video pixels. Penalize
// unfair allocations to keep narrow or rotated screens usable. Center each row.
pub fn tiles(area: Rect, devices: &[(u8, f32)], scale: f32) -> Vec<Slot> {
    if devices.is_empty() {
        return vec![];
    }
    let gap = if devices.len() > 6 { 8. } else { 14. } * scale;
    let outer = area.inset(gap);
    let mut best = (0., vec![]);
    for cols in 1..=devices.len() {
        let rows = devices.len().div_ceil(cols);
        let h = (outer.h - gap * (rows - 1) as f32) / rows as f32;
        if h < 66. * scale {
            continue;
        }
        let head = if h < 245. { 26. } else { 39. * scale };
        let foot = if h < 245. { 26. } else { 38. * scale };
        let mut out = vec![];
        let mut min = f32::MAX;
        let mut score = 0.;
        for (row, items) in devices.chunks(cols).enumerate() {
            let n = items.len() as f32;
            let width = (outer.w - gap * (n - 1.)) / n;
            if width < 68. * scale {
                out.clear();
                break;
            }
            let sizes: Vec<_> = items
                .iter()
                .map(|(_, a)| Rect::new(0., 0., width - 2., h - head - foot - 2.).fit(*a))
                .collect();
            let total = sizes
                .iter()
                .map(|r| (r.w + 2.).max(92. * scale).min(width))
                .sum::<f32>()
                + gap * (n - 1.);
            let mut x = outer.x + (outer.w - total) / 2.;
            for (&(id, _), v) in items.iter().zip(sizes) {
                let w = (v.w + 2.).max(92. * scale).min(width);
                let y = outer.y + (h + gap) * row as f32 + (h - v.h - head - foot - 2.) / 2.;
                let card = Rect::new(x, y, w, v.h + head + foot + 2.);
                let video = Rect::new(x + (w - v.w) / 2., y + head + 1., v.w, v.h);
                out.push(Slot {
                    id,
                    card,
                    video,
                    head,
                    foot,
                });
                let pixels = v.w * v.h;
                min = min.min(pixels);
                score += pixels;
                x += w + gap;
            }
        }
        if out.len() == devices.len() {
            score += min * devices.len() as f32 * 0.66;
            if score > best.0 {
                best = (score, out);
            }
        }
    }
    best.1
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn layouts_do_not_overlap() {
        for (w, h) in [(820., 570.), (1080., 680.), (1536., 864.), (2400., 1200.)] {
            for rail in [MINI, RAIL, 356.] {
                for open in [false, true] {
                    let l = Layout::new(w, h, rail, open);
                    for count in 1..=16 {
                        for ratio in [PORTRAIT, 16. / 9., 1. / PORTRAIT] {
                            let list: Vec<_> = (1..=count)
                                .map(|id| (id, if id % 3 == 0 { ratio } else { PORTRAIT }))
                                .collect();
                            let t = tiles(l.center, &list, l.scale);
                            assert_eq!(t.len(), list.len(), "{l:?} {count}");
                            for (i, s) in t.iter().enumerate() {
                                assert!(
                                    s.card.x >= l.center.x - 0.01
                                        && s.card.right() <= l.center.right() + 0.01
                                );
                                assert!(
                                    s.card.y >= l.center.y - 0.01
                                        && s.card.bottom() <= l.center.bottom() + 0.01
                                );
                                assert!((s.video.w / s.video.h - list[i].1).abs() < 0.001);
                                for other in &t[i + 1..] {
                                    assert!(
                                        s.card.right() < other.card.x
                                            || s.card.bottom() < other.card.y
                                    );
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
