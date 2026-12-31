use crate::native;
use anyhow::{Context as _, Result, ensure};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    io::{BufRead, BufReader, Write},
    path::{Path, PathBuf},
    process::Stdio,
    sync::mpsc,
    thread,
    time::Duration,
};

pub type Tx = async_channel::Sender<Event>;
#[derive(Deserialize, Debug)]
pub struct Event {
    pub kind: String,
    #[serde(default)]
    pub id: u8,
    #[serde(default)]
    pub data: Value,
    #[serde(default)]
    pub generation: i32,
}
pub fn emit(tx: &Tx, kind: &str, data: Value) {
    let _ = tx.try_send(Event {
        kind: kind.into(),
        id: 0,
        data,
        generation: 0,
    });
}

pub fn worker(root: &Path) -> PathBuf {
    root.join("update/frontend/ArtemisFrontend.exe")
}

// A workspace launches independent Android owners. Pipe EOF is not a
// process-lifetime signal on Windows because a descendant can keep a copy.
// The worker process determines lifetime. Its last messages get a bounded
// drain window even if a grandchild never closes its inherited handle.
fn supervise(
    output: impl std::io::Read + Send + 'static,
    wait_for_exit: impl FnOnce() -> i32 + Send + 'static,
    tx: Tx,
) {
    let (drained, done) = mpsc::channel();
    let reader = tx.clone();
    thread::spawn(move || {
        for line in BufReader::new(output).lines().map_while(Result::ok) {
            if line.is_empty() {
                continue;
            }
            if let Ok(event) = serde_json::from_str::<Event>(&line)
                && reader.try_send(event).is_err()
            {
                break;
            }
        }
        let _ = drained.send(());
    });
    thread::spawn(move || {
        let result = wait_for_exit();
        let _ = done.recv_timeout(Duration::from_millis(160));
        emit(&tx, "exit", json!(result));
    });
}

#[test]
fn desk_exit_does_not_wait_for_a_live_instance_to_close_its_pipe() -> Result<()> {
    let (read, mut write) = std::io::pipe()?;
    let inherited = write.try_clone()?;
    let (tx, rx) = async_channel::unbounded();
    writeln!(
        write,
        "{}",
        json!({"kind":"detached","id":2,"generation":17})
    )?;
    drop(write);
    let (owner, receive) = mpsc::channel();
    supervise(read, || 0, tx);
    thread::spawn(move || {
        while let Ok(e) = rx.recv_blocking() {
            let exiting = e.kind == "exit";
            if owner.send(e).is_err() || exiting {
                break;
            }
        }
    });
    let final_event = receive.recv_timeout(Duration::from_secs(2))?;
    assert_eq!(
        (
            final_event.kind.as_str(),
            final_event.id,
            final_event.generation
        ),
        ("detached", 2, 17)
    );
    let exit = receive.recv_timeout(Duration::from_secs(2))?;
    assert_eq!(exit.kind, "exit");
    assert_eq!(exit.data, 0);
    drop(inherited);
    Ok(())
}
pub struct Bridge(mpsc::Sender<Value>);
impl Bridge {
    pub fn start(root: &Path, arguments: &[String], tx: Tx) -> Result<Self> {
        let path = worker(root);
        ensure!(
            path.is_file(),
            "缺少 Android 运行组件，请在原安装目录执行修复安装。"
        );
        let mut process = native::process(path)
            .current_dir(root)
            .arg("--control")
            .arg(std::process::id().to_string())
            .args(arguments)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .spawn()
            .context("无法启动 Android 运行组件")?;
        let mut input = process.stdin.take().unwrap();
        let output = process.stdout.take().unwrap();
        let (write, read) = mpsc::channel::<Value>();
        thread::spawn(move || {
            loop {
                let request = match read.recv_timeout(Duration::from_millis(1100)) {
                    Ok(v) => v,
                    Err(mpsc::RecvTimeoutError::Timeout) => json!({"cmd":"sync"}),
                    Err(_) => break,
                };
                if writeln!(input, "{request}").is_err() || request["cmd"] == "quit" {
                    break;
                }
            }
        });
        supervise(
            output,
            move || {
                process
                    .wait()
                    .ok()
                    .and_then(|status| status.code())
                    .unwrap_or(-1)
            },
            tx,
        );
        Ok(Self(write))
    }
    pub fn send(&self, request: Value) {
        let _ = self.0.send(request);
    }
}
pub fn launch(root: &Path, args: &[&str]) -> Result<()> {
    native::process(root.join("ArtemisOS.exe"))
        .current_dir(root)
        .args(args)
        .spawn()?;
    Ok(())
}

pub fn update(root: &Path, tx: Tx, digest: Option<String>) {
    let root = root.to_path_buf();
    thread::spawn(move || {
        let run = || -> Result<Value> {
            let mut command = update_command(&root);
            if let Some(d) = &digest {
                ensure!(is_digest(d), "更新标识错误");
                command.args(["-Mode", "Stage", "-Expected", d]);
            } else {
                command.args(["-Mode", "Check"]);
            }
            let out = command.output()?;
            let reply: Value = serde_json::from_slice(&out.stdout)
                .context("更新组件未返回可用结果，请查看运行日志或系统脚本策略。")?;
            if let Some(msg) = reply["error"].as_str() {
                anyhow::bail!("{msg}");
            }
            ensure!(out.status.success(), "检查更新失败");
            Ok(reply)
        };
        emit(
            &tx,
            if digest.is_some() { "staged" } else { "offer" },
            run().unwrap_or_else(|e| json!({"error":e.to_string()})),
        );
    });
}
fn is_digest(s: &str) -> bool {
    s.len() == 64 && s.bytes().all(|b| b.is_ascii_hexdigit())
}
#[test]
fn only_complete_sha256_values_are_accepted() {
    assert!(is_digest(&"aBcDeF09".repeat(8)));
    assert!(!is_digest(&"a".repeat(63)));
    assert!(!is_digest(&"a".repeat(65)));
    assert!(!is_digest(&"x".repeat(64)));
    assert!(!is_digest(&format!("{} ", "0".repeat(63))));
}
fn update_command(root: &Path) -> std::process::Command {
    let windir = std::env::var_os("WINDIR").unwrap_or_else(|| r"C:\Windows".into());
    let mut cmd = native::process(
        PathBuf::from(windir).join("System32/WindowsPowerShell/v1.0/powershell.exe"),
    );
    cmd.current_dir(root)
        .args(["-NoLogo", "-NoProfile", "-NonInteractive", "-File"])
        .arg(root.join("update/frontend/workspace-update.ps1"));
    cmd
}
pub fn apply(root: &Path, digest: &str, stage: &str) -> Result<()> {
    ensure!(
        is_digest(digest)
            && stage
                .strip_prefix("staged-")
                .is_some_and(|s| s.len() == 32 && s.bytes().all(|b| b.is_ascii_hexdigit())),
        "更新交接信息不完整"
    );
    let ticks = native::started()?;
    update_command(root)
        .args([
            "-Mode",
            "Apply",
            "-Expected",
            digest,
            "-StageName",
            stage,
            "-OwnerId",
            &std::process::id().to_string(),
            "-OwnerTicks",
            &ticks.to_string(),
        ])
        .spawn()?;
    Ok(())
}
