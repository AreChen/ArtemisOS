//! Win32 host integration. No pixel read-back or polling of the viewer texture.
use anyhow::{Result, bail, ensure};
use gpui::Window;
use raw_window_handle::{HasWindowHandle, RawWindowHandle};
use sha2::{Digest, Sha256};
use std::{
    ffi::OsStr,
    os::windows::{ffi::OsStrExt, process::CommandExt},
    path::{Path, PathBuf},
    process::Command,
    ptr::{null, null_mut},
    sync::atomic::{AtomicU32, Ordering},
};
use windows_sys::Win32::{
    Foundation::*,
    Graphics::{Dwm::DwmSetWindowAttribute, Gdi::*},
    System::Com::CoTaskMemFree,
    System::Threading::*,
    UI::{
        Shell::{
            DefSubclassProc, FOLDERID_Pictures, RemoveWindowSubclass, SHGetKnownFolderPath,
            SetWindowSubclass,
        },
        WindowsAndMessaging::*,
    },
};
pub fn wide(s: impl AsRef<OsStr>) -> Vec<u16> {
    s.as_ref().encode_wide().chain([0]).collect()
}
pub fn process(path: impl AsRef<OsStr>) -> Command {
    let mut c = Command::new(path);
    c.creation_flags(CREATE_NO_WINDOW);
    c
}
pub fn pictures(id: u8) -> Result<PathBuf> {
    use std::os::windows::ffi::OsStringExt;
    let mut dir = null_mut();
    unsafe {
        ensure!(
            SHGetKnownFolderPath(&FOLDERID_Pictures, 0, null_mut(), &mut dir) >= 0,
            "无法获取图片目录"
        );
        let mut n = 0;
        while *dir.add(n) != 0 {
            n += 1;
        }
        let p = std::ffi::OsString::from_wide(std::slice::from_raw_parts(dir, n));
        CoTaskMemFree(dir.cast());
        let mut path = PathBuf::from(p).join("ArtemisOS");
        if id > 1 {
            path.push(format!("Instance-{id:02}"))
        }
        Ok(path)
    }
}
pub fn open_dir(p: &Path) -> Result<()> {
    std::fs::create_dir_all(p)?;
    process(
        std::env::var_os("WINDIR")
            .map(PathBuf::from)
            .unwrap_or_default()
            .join("explorer.exe"),
    )
    .arg(p)
    .spawn()?;
    Ok(())
}
pub fn error(msg: &str) {
    unsafe {
        MessageBoxW(
            null_mut(),
            wide(msg).as_ptr(),
            wide("ArtemisOS 17").as_ptr(),
            MB_OK | MB_ICONERROR,
        );
    }
}
pub fn hwnd(w: &Window) -> HWND {
    match HasWindowHandle::window_handle(w).unwrap().as_raw() {
        RawWindowHandle::Win32(h) => h.hwnd.get() as HWND,
        _ => unreachable!(),
    }
}
static CHANGES: AtomicU32 = AtomicU32::new(0);
const ASK_UPDATE: u32 = WM_APP + 417;
static REQUEST_UPDATE: AtomicU32 = AtomicU32::new(0);
pub fn request_update() {
    REQUEST_UPDATE.store(1, Ordering::Relaxed);
}
pub fn take_update() -> bool {
    REQUEST_UPDATE.swap(0, Ordering::Relaxed) > 0
}
pub fn display_epoch() -> u32 {
    CHANGES.load(Ordering::Relaxed)
}
unsafe extern "system" fn monitor(
    h: HWND,
    msg: u32,
    wp: WPARAM,
    lp: LPARAM,
    id: usize,
    _: usize,
) -> LRESULT {
    unsafe {
        if msg == WM_DISPLAYCHANGE {
            CHANGES.fetch_add(1, Ordering::Relaxed);
        }
        if msg == ASK_UPDATE {
            request_update();
            return 0;
        }
        if msg == WM_NCDESTROY {
            RemoveWindowSubclass(h, Some(monitor), id);
        }
        DefSubclassProc(h, msg, wp, lp)
    }
}
pub fn prepare(w: &Window, tag: &[u16]) {
    let h = hwnd(w);
    unsafe {
        SetPropW(h, tag.as_ptr(), 1usize as HANDLE);
        SetWindowSubclass(h, Some(monitor), 417, 0);
        for (key, val) in [(20u32, 1u32), (33, 2), (34, 0x003c3026)] {
            DwmSetWindowAttribute(h, key, (&val as *const u32).cast(), 4);
        }
        let style = GetWindowLongPtrW(h, GWL_STYLE);
        SetWindowLongPtrW(h, GWL_STYLE, style | WS_CLIPCHILDREN as isize);
    }
}
pub fn reduced_motion() -> bool {
    let mut b = 1_i32;
    unsafe {
        SystemParametersInfoW(
            SPI_GETCLIENTAREAANIMATION,
            0,
            (&mut b as *mut i32).cast(),
            0,
        );
    }
    b == 0
}
pub fn pin(w: &Window, top: bool) {
    unsafe {
        SetWindowPos(
            hwnd(w),
            if top { HWND_TOPMOST } else { HWND_NOTOPMOST },
            0,
            0,
            0,
            0,
            SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE,
        );
    }
}
pub fn hide(w: &Window) {
    unsafe {
        ShowWindowAsync(hwnd(w), SW_HIDE);
    }
}
pub fn started() -> Result<u64> {
    let [mut start, mut exit, mut kernel, mut user] = [FILETIME::default(); 4];
    unsafe {
        ensure!(
            GetProcessTimes(
                GetCurrentProcess(),
                &mut start,
                &mut exit,
                &mut kernel,
                &mut user
            ) != 0,
            "无法确认当前启动时间"
        );
    }
    Ok(
        ((start.dwHighDateTime as u64) << 32 | start.dwLowDateTime as u64)
            + 504_911_232_000_000_000,
    )
}
pub fn work_area(w: &Window) -> (f32, f32) {
    unsafe {
        let monitor = MonitorFromWindow(hwnd(w), MONITOR_DEFAULTTONEAREST);
        let mut info = MONITORINFO {
            cbSize: std::mem::size_of::<MONITORINFO>() as u32,
            ..Default::default()
        };
        if GetMonitorInfoW(monitor, &mut info) != 0 {
            let r = info.rcWork;
            (
                (r.right - r.left) as f32 / w.scale_factor(),
                (r.bottom - r.top) as f32 / w.scale_factor(),
            )
        } else {
            (1280., 720.)
        }
    }
}
pub fn fit_window(w: &Window, width: f32, height: f32) {
    if w.is_maximized() {
        return;
    }
    unsafe {
        let h = hwnd(w);
        let mut frame = RECT::default();
        let mut client = RECT::default();
        let mut info = MONITORINFO {
            cbSize: std::mem::size_of::<MONITORINFO>() as u32,
            ..Default::default()
        };
        if GetWindowRect(h, &mut frame) == 0
            || GetClientRect(h, &mut client) == 0
            || GetMonitorInfoW(MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST), &mut info) == 0
        {
            return;
        }
        let area = info.rcWork;
        let ww =
            ((width * w.scale_factor()).round() as i32 + frame.right - frame.left - client.right)
                .min(area.right - area.left);
        let hh =
            ((height * w.scale_factor()).round() as i32 + frame.bottom - frame.top - client.bottom)
                .min(area.bottom - area.top);
        let x = ((frame.right + frame.left - ww) / 2).clamp(area.left, area.right - ww);
        let y = ((frame.bottom + frame.top - hh) / 2).clamp(area.top, area.bottom - hh);
        SetWindowPos(
            h,
            null_mut(),
            x,
            y,
            ww,
            hh,
            SWP_NOACTIVATE | SWP_NOZORDER | SWP_ASYNCWINDOWPOS,
        );
    }
}
pub struct Ticket {
    guard: HANDLE,
    pub name: Vec<u16>,
}
impl Drop for Ticket {
    fn drop(&mut self) {
        self.release();
    }
}
unsafe extern "system" fn find(h: HWND, l: LPARAM) -> i32 {
    unsafe {
        if !GetPropW(h, l as *const u16).is_null() {
            if IsIconic(h) != 0 {
                ShowWindowAsync(h, SW_RESTORE);
            }
            SetForegroundWindow(h);
            if take_update() {
                PostMessageW(h, ASK_UPDATE, 0, 0);
            }
            return 0;
        }
    }
    1
}
impl Ticket {
    pub fn release(&mut self) {
        if !self.guard.is_null() {
            unsafe {
                CloseHandle(self.guard);
            }
            self.guard = null_mut();
        }
    }
    pub fn acquire(root: &Path, mode: &str) -> Result<Option<Self>> {
        let digest = Sha256::digest(root.to_string_lossy().to_uppercase().as_bytes());
        let key = format!("ArtemisOS17-{mode}-{}", hex::encode(&digest[..16]));
        let name = wide(&key);
        unsafe {
            let guard = CreateMutexW(null(), 0, wide(format!("Local\\{key}")).as_ptr());
            ensure!(!guard.is_null(), "窗口互斥锁创建失败");
            if GetLastError() == ERROR_ALREADY_EXISTS {
                CloseHandle(guard);
                for _ in 0..15 {
                    if EnumWindows(Some(find), name.as_ptr() as LPARAM) == 0 {
                        break;
                    }
                    std::thread::sleep(std::time::Duration::from_millis(90));
                }
                return Ok(None);
            }
            Ok(Some(Self { guard, name }))
        }
    }
}

pub struct Surface {
    handle: HWND,
    pid: u32,
    parent: HWND,
    last: Option<[i32; 4]>,
}
impl Surface {
    fn valid(&self) -> bool {
        unsafe {
            let mut pid = 0;
            GetWindowThreadProcessId(self.handle, &mut pid);
            pid == self.pid && GetParent(self.handle) == self.parent
        }
    }
    pub fn embed(handle: i64, pid: u32, w: &Window) -> Result<Self> {
        let h = handle as HWND;
        let parent = hwnd(w);
        unsafe {
            let mut actual = 0;
            GetWindowThreadProcessId(h, &mut actual);
            ensure!(
                actual != 0 && actual == pid && actual != std::process::id(),
                "显示进程已退出"
            );
            let style = GetWindowLongPtrW(h, GWL_STYLE);
            SetWindowLongPtrW(
                h,
                GWL_STYLE,
                (style & 0x7f30ffff) | ((WS_CHILD | WS_CLIPSIBLINGS) as isize),
            );
            SetParent(h, parent);
            if GetParent(h) != parent {
                bail!("画面嵌入失败，请重新连接")
            }
            ShowWindowAsync(h, SW_HIDE);
        }
        Ok(Self {
            handle: h,
            pid,
            parent,
            last: None,
        })
    }
    pub fn place(&mut self, rect: Option<[i32; 4]>) {
        let rect = rect.filter(|r| r[2] > 1 && r[3] > 1);
        if self.last == rect || !self.valid() {
            return;
        }
        self.last = rect;
        unsafe {
            if let Some([x, y, w, h]) = rect {
                SetWindowPos(
                    self.handle,
                    HWND_TOP,
                    x,
                    y,
                    w,
                    h,
                    SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_ASYNCWINDOWPOS,
                );
            } else {
                ShowWindowAsync(self.handle, SW_HIDE);
            }
        }
    }
}
impl Drop for Surface {
    fn drop(&mut self) {
        self.place(None);
    }
}
