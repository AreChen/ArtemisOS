use crate::layout::{MINI, PORTRAIT, RAIL};
use crate::native::Surface;
use anyhow::{Result, ensure};
use serde::Deserialize;
use serde_json::Value;
use std::path::{Path, PathBuf};
use std::time::{Duration, Instant};

#[derive(Clone, Copy, PartialEq, Debug)]
pub enum Mode {
    Desk,
    Solo(u8),
    Config(u8),
    Install,
    Remove,
}
impl Mode {
    pub fn from_args(args: &[String]) -> Result<Self> {
        let mut id = 1;
        if let Some(i) = args.iter().position(|s| s == "--instance") {
            id = args.get(i + 1).and_then(|s| s.parse().ok()).unwrap_or(0);
        }
        ensure!((1..=16).contains(&id), "实例编号应在 01 到 16 之间。");
        Ok(
            if args.iter().any(|a| a == "--manager" || a == "--start-all") {
                Self::Desk
            } else if args.iter().any(|a| a == "--configure") {
                Self::Config(id)
            } else {
                Self::Solo(id)
            },
        )
    }
    pub fn tag(self) -> String {
        match self {
            Self::Desk => "desk".into(),
            Self::Solo(i) => format!("single-{i}"),
            Self::Config(i) => format!("config-{i}"),
            Self::Install => "install".into(),
            Self::Remove => "remove".into(),
        }
    }
    pub fn size(self) -> (f32, f32, f32, f32) {
        match self {
            Self::Desk => (1480., 920., 820., 570.),
            Self::Config(_) => (450., 730., 368., 548.),
            Self::Solo(_) => (460., 988., 320., 384.),
            Self::Install | Self::Remove => (768., 488., 630., 414.),
        }
    }
    pub fn title(self) -> String {
        let detail = match self {
            Self::Desk => "多开工作台".into(),
            Self::Solo(i) => name(i),
            Self::Config(i) => format!("{}设置", name(i)),
            Self::Install => "安装".into(),
            Self::Remove => "卸载".into(),
        };
        format!("ArtemisOS 17  ·  {detail}  ·  {}", crate::VERSION)
    }
    pub fn setup(self) -> bool {
        matches!(self, Self::Install | Self::Remove)
    }
    pub fn solo(self) -> bool {
        matches!(self, Self::Solo(_))
    }
    pub fn id(self) -> u8 {
        match self {
            Self::Solo(n) | Self::Config(n) => n,
            _ => 0,
        }
    }
}
pub fn name(id: u8) -> String {
    if id == 1 {
        "主实例".into()
    } else {
        format!("实例 {id:02}")
    }
}
pub fn home(root: &Path, id: u8) -> PathBuf {
    if id > 1 {
        root.join(format!("instances/{id:02}"))
    } else {
        root.to_owned()
    }
}
pub fn read_rail(root: &Path) -> f32 {
    std::fs::read_to_string(root.join("data/workspace-width.txt"))
        .ok()
        .and_then(|s| s.trim().parse::<u16>().ok())
        .map(|v| match v {
            66 | 68 => MINI,
            178..=360 => v.min(356) as f32,
            _ => RAIL,
        })
        .unwrap_or(RAIL)
}
#[derive(Deserialize, Debug, Clone, PartialEq)]
pub struct Health {
    pub cpu: i32,
    pub available: u32,
    pub total: u32,
    pub anrs: u32,
    #[serde(rename = "decoderErrors")]
    pub decoder_errors: u32,
    pub busy: bool,
    pub last: String,
}
#[derive(Deserialize, Debug, Clone, Default, PartialEq)]
#[serde(default)]
pub struct Snapshot {
    pub health: Option<Health>,
    pub running: bool,
    pub ready: bool,
    pub identity: String,
    pub mode: String,
    pub port: u16,
    pub fps: i32,
    pub renderer: String,
    pub failure: String,
    pub quality: bool,
    pub profile: String,
    pub resolution: String,
    pub max_fps: i32,
    pub graphics: String,
    pub adapter: String,
    pub carrier: String,
    pub frontend: String,
    pub video: bool,
    pub cleanup: bool,
}
impl Snapshot {
    pub fn separate(&self) -> bool {
        self.mode == "运行中"
    }
    pub fn address(&self) -> String {
        format!("127.0.0.1:{}", self.port + 1)
    }
    pub fn aspect(&self) -> f32 {
        match self.resolution.as_str() {
            "720x1280" | "1080x1920" => 9. / 16.,
            "1280x720" | "1920x1080" => 16. / 9.,
            _ => PORTRAIT,
        }
    }
}
#[derive(Default)]
pub struct Device {
    pub state: Snapshot,
    pub surface: Option<Surface>,
    pub generation: i32,
    pub connecting: bool,
    pub hidden: Option<bool>,
    pub aspect: Option<f32>,
    pub status: String,
    pub display_error: String,
    pub actual_renderer: String,
    pub pending: Option<Instant>,
    pub stopping: Option<Instant>,
    pub restart: Option<String>,
    pub retiring: Option<i32>,
    pub stop_when_running: bool,
}
impl Device {
    pub fn active(&self) -> bool {
        self.state.running || self.pending.is_some() || self.stopping.is_some()
    }
    pub fn idle(&self) -> bool {
        !self.active() && self.retiring.is_none() && self.surface.is_none() && !self.connecting
    }
    pub fn aspect(&self) -> f32 {
        self.aspect.unwrap_or_else(|| {
            if self.state.mode == "工作台" {
                PORTRAIT
            } else {
                self.state.aspect()
            }
        })
    }
    pub fn phase(&self) -> &'static str {
        if self.restart.is_some() {
            "重启中"
        } else if self.stopping.is_some() {
            "正在停止"
        } else if !self.active() {
            if self.state.failure.is_empty() {
                "已停止"
            } else {
                "启动失败"
            }
        } else if !self.state.ready {
            "启动中"
        } else if !self.display_error.is_empty() {
            "画面中断"
        } else if self.surface.is_some() {
            "已连接"
        } else if self.state.separate() {
            "独立窗口"
        } else if self.connecting {
            "连接中"
        } else {
            "后台运行"
        }
    }
    pub fn want_picture(&self, hide_all: bool) -> bool {
        self.state.ready
            && self.stopping.is_none()
            && !self.hidden.unwrap_or(hide_all || self.state.separate())
    }
    pub fn expire(&mut self, now: Instant) -> bool {
        if self
            .pending
            .is_some_and(|p| now.saturating_duration_since(p) > Duration::from_secs(12))
        {
            self.pending = None;
            self.stop_when_running = false;
            self.restart = None;
            return true;
        }
        if self
            .stopping
            .is_some_and(|p| now.saturating_duration_since(p) > Duration::from_secs(90))
        {
            self.stopping = None;
            self.restart = None;
            return true;
        }
        false
    }
}
#[derive(Clone, Debug)]
pub enum Cmd {
    Quit,
    Minimize,
    Zoom,
    Pin,
    Panel(u8),
    Grid,
    Focus(u8),
    New,
    Collapse,
    Launch(u8, bool),
    StartAll,
    HideAll,
    Quality,
    DeviceMenu(u8),
    Settings,
    OpenManager,
    Update,
    Stage,
    Confirm,
    Cancel,
    Stop(u8),
    Restart(u8),
    StopAll,
    Delete(u8),
    CopyAdb(u8),
    Command(u8, &'static str),
    Key(u8, i32),
    Files(u8, bool),
    Folder(u8, &'static str),
    Picture(u8),
    Field(usize),
    Set(&'static str, String, String),
    Step(i32),
    Fps,
    DefaultQuality(Option<bool>),
    Reconnect(u8),
    ChooseDir,
    Proceed,
    RunInstalled,
    License,
    GoBack,
    InstallLog,
}
#[derive(Clone, Debug)]
pub enum Dialog {
    Ask(Cmd, String),
    Error(String),
    Checking,
    Offer(Value),
    Staging(String),
}
#[derive(Clone, Copy, PartialEq, Debug)]
pub enum Sheet {
    Info,
    Choices(usize),
    Menu,
    Quality,
    Settings,
}
#[derive(Deserialize, Default, Clone)]
pub struct Adapter {
    pub name: String,
    pub mode: String,
    pub id: String,
    pub available: bool,
}

#[cfg(test)]
mod tests {
    use super::*;
    fn mode(s: &str) -> Result<Mode> {
        Mode::from_args(&s.split_whitespace().map(String::from).collect::<Vec<_>>())
    }

    #[test]
    fn worker_health_is_optional_and_preserves_warmup_and_counts() {
        let old: Snapshot = serde_json::from_str(r#"{"ready":true}"#).unwrap();
        assert!(old.health.is_none());
        let idle: Snapshot = serde_json::from_str(r#"{"health":null}"#).unwrap();
        assert!(idle.health.is_none());
        let live: Snapshot = serde_json::from_str(
            r#"{"health":{"cpu":-1,"available":1024,"total":4096,"anrs":1,"decoderErrors":2,"busy":false,"last":"23:24:55  应用无响应"}}"#,
        )
        .unwrap();
        let h = live.health.unwrap();
        assert_eq!((h.cpu, h.anrs, h.decoder_errors), (-1, 1, 2));
        assert!(h.last.ends_with("应用无响应"));
    }

    #[test]
    fn routes_shortcuts_and_bounds_instance_ids() {
        assert_eq!(mode("").unwrap(), Mode::Solo(1));
        assert_eq!(mode("--manager").unwrap(), Mode::Desk);
        assert_eq!(mode("--start-all").unwrap(), Mode::Desk);
        assert_eq!(mode("--instance 02 --configure").unwrap(), Mode::Config(2));
        assert_eq!(mode("--instance 16").unwrap(), Mode::Solo(16));
        for invalid in ["", "0", "17", "-1", "256", "foo"] {
            assert!(mode(&format!("--instance {invalid}")).is_err());
        }
    }
    #[test]
    fn old_instance_paths_do_not_alias() {
        let root = Path::new(r"C:\ArtemisOS 17");
        assert_eq!(home(root, 1), root);
        for id in 2..=16 {
            assert_eq!(
                home(root, id),
                root.join("instances").join(format!("{id:02}"))
            );
        }
        let desktop = Snapshot {
            port: 5584,
            mode: "工作台".into(),
            ..Snapshot::default()
        };
        assert_eq!(desktop.address(), "127.0.0.1:5585");
    }
    #[test]
    fn a_start_or_disconnect_is_not_a_stopped_device() {
        let now = Instant::now();
        let mut d = Device {
            pending: Some(now),
            stop_when_running: true,
            ..Device::default()
        };
        assert!(!d.idle());
        assert_eq!(d.phase(), "启动中");
        assert!(!d.want_picture(false));
        assert!(!d.expire(now + Duration::from_secs(10)));
        assert!(d.expire(now + Duration::from_secs(13)));
        assert!(d.idle() && !d.stop_when_running);
        d.retiring = Some(2);
        assert!(!d.idle());
        d.retiring = None;
        assert!(d.idle());
    }
    #[test]
    fn separate_window_and_explicit_show_never_override_stop() {
        let mut d = Device {
            state: Snapshot {
                running: true,
                ready: true,
                mode: "运行中".into(),
                resolution: "1920x1080".into(),
                ..Snapshot::default()
            },
            ..Device::default()
        };
        assert_eq!(d.aspect(), 16. / 9.);
        assert_eq!(d.phase(), "独立窗口");
        assert!(!d.want_picture(false));
        d.hidden = Some(false);
        assert!(d.want_picture(false));
        d.stopping = Some(Instant::now());
        d.restart = Some("workspace".into());
        assert_eq!(d.phase(), "重启中");
        assert!(!d.want_picture(false));
        assert!(d.expire(Instant::now() + Duration::from_secs(91)));
        assert_eq!(d.phase(), "独立窗口");
        d.state.mode = "工作台".into();
        d.hidden = None;
        assert_eq!(d.aspect(), PORTRAIT);
        assert!(!d.want_picture(true));
        assert!(d.want_picture(false));
    }
}
