//! APF1: independent Zstd streams + a SHA-256 pinned, bounded table at EOF.
//! The GUI pins the complete archive and the Inno engine; the engine also
//! pins the table. Only program files are ever allowed in a transaction.
use anyhow::{Context, Result, bail, ensure};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::HashSet,
    fs::{self, File},
    io::{self, BufWriter, Read, Seek, SeekFrom, Write},
    os::windows::{
        fs::{MetadataExt, OpenOptionsExt},
        io::AsRawHandle,
    },
    path::{Path, PathBuf},
    time::Instant,
};

const BUF: usize = 2 * 1024 * 1024;
const MAX_TABLE: u64 = 8 * 1024 * 1024;
const MAGIC: &[u8; 4] = b"APF1";
#[derive(Serialize, Deserialize, Debug)]
struct Entry {
    path: String,
    size: u64,
    sha: String,
    offset: u64,
    packed: u64,
}

fn valid(path: &str) -> bool {
    (matches!(path, "version.ini" | "ArtemisOS.exe")
        || ["sdk/", "preview/", "licenses/", "update/"]
            .iter()
            .any(|prefix| path.starts_with(prefix)))
        && path.split('/').all(|s| {
            !s.is_empty()
                && !s.ends_with('.')
                && s.bytes()
                    .all(|c| c.is_ascii_alphanumeric() || b"-_+.".contains(&c))
                && !matches!(
                    s.split('.').next().unwrap().to_ascii_uppercase().as_str(),
                    "CON" | "AUX" | "PRN" | "NUL" | "LPT1" | "COM1"
                )
        })
}

fn inspect(p: &Path, dir: bool) -> Result<Option<fs::Metadata>> {
    match p.symlink_metadata() {
        Ok(meta) => {
            ensure!(
                meta.file_attributes() & 0x400 == 0
                    && (if dir { meta.is_dir() } else { meta.is_file() }),
                "unsafe path {}",
                p.display()
            );
            Ok(Some(meta))
        }
        Err(e) if e.kind() == io::ErrorKind::NotFound => Ok(None),
        Err(e) => Err(e.into()),
    }
}
fn open(p: &Path) -> Result<File> {
    inspect(p, false)?;
    Ok(File::options()
        .read(true)
        .share_mode(1)
        .custom_flags(0x08000000)
        .open(p)?)
}
fn collect(root: &Path, dir: &Path, names: &mut Vec<String>) -> Result<()> {
    inspect(dir, true)?;
    for item in fs::read_dir(dir)? {
        let item = item?;
        let path = item.path();
        if item.file_type()?.is_dir() {
            collect(root, &path, names)?;
        } else {
            inspect(&path, false)?;
            let rel = path
                .strip_prefix(root)?
                .to_str()
                .context("invalid path")?
                .replace('\\', "/");
            ensure!(valid(&rel), "out of scope: {rel}");
            names.push(rel);
        }
    }
    Ok(())
}

fn pack(root: &Path, dest: &Path) -> Result<()> {
    let mut names = vec![];
    collect(root, root, &mut names)?;
    names.sort_by_key(|x| (x == "version.ini", x.to_lowercase()));
    ensure!(
        names.iter().any(|p| p == "ArtemisOS.exe")
            && names.last().is_some_and(|p| p == "version.ini"),
        "not an application stage"
    );
    let mut archive = BufWriter::with_capacity(BUF, File::create_new(dest)?);
    let mut entries = Vec::new();
    let mut buf = vec![0; BUF];
    for path in names {
        let mut source = open(&root.join(&path))?;
        let size = source.metadata()?.len();
        let offset = archive.stream_position()?;
        let mut encoder = zstd::stream::Encoder::new(&mut archive, 3)?;
        encoder.set_pledged_src_size(Some(size))?;
        let mut digest = Sha256::new();
        loop {
            let n = source.read(&mut buf)?;
            if n == 0 {
                break;
            }
            digest.update(&buf[..n]);
            encoder.write_all(&buf[..n])?;
        }
        encoder.finish()?;
        let packed = archive.stream_position()? - offset;
        entries.push(Entry {
            path,
            size,
            sha: hex::encode(digest.finalize()),
            offset,
            packed,
        });
    }
    let table = serde_json::to_vec(&entries)?;
    ensure!(table.len() <= MAX_TABLE as usize);
    archive.write_all(&table)?;
    archive.write_all(&(table.len() as u64).to_le_bytes())?;
    archive.write_all(MAGIC)?;
    archive.flush()?;
    println!("IndexSHA={}", hex::encode(Sha256::digest(&table)));
    Ok(())
}

fn index(file: &mut File, expected: &str) -> Result<Vec<Entry>> {
    let end = file.seek(SeekFrom::End(-12))?;
    let mut trailer = [0; 12];
    file.read_exact(&mut trailer)?;
    let length = u64::from_le_bytes(trailer[..8].try_into()?);
    ensure!(
        &trailer[8..] == MAGIC && length <= MAX_TABLE && length <= end,
        "bad trailer"
    );
    file.seek(SeekFrom::Start(end - length))?;
    let mut data = vec![0; length as usize];
    file.read_exact(&mut data)?;
    ensure!(
        hex::encode(Sha256::digest(&data)) == expected,
        "invalid index hash"
    );
    let entries: Vec<Entry> = serde_json::from_slice(&data)?;
    let mut keys = HashSet::new();
    let mut next = 0;
    for e in &entries {
        ensure!(
            valid(&e.path)
                && keys.insert(e.path.to_ascii_lowercase())
                && e.offset == next
                && e.packed > 0
                && e.sha.len() == 64,
            "bad entry"
        );
        next = e.offset.checked_add(e.packed).context("invalid extent")?;
    }
    ensure!(
        next == end - length
            && keys.contains("artemisos.exe")
            && entries.last().is_some_and(|e| e.path == "version.ini"),
        "incomplete table"
    );
    Ok(entries)
}

fn progress(pct: u64) {
    println!("ArtemisProgress={pct}");
}
struct Gauge {
    base: u64,
    width: u64,
    total: u64,
    done: u64,
    shown: u64,
}
impl Gauge {
    fn new(base: u64, width: u64, total: u64) -> Self {
        Self {
            base,
            width,
            total: total.max(1),
            done: 0,
            shown: 0,
        }
    }
    fn add(&mut self, n: u64) {
        self.done += n;
        let percent = self.base + self.width * self.done / self.total;
        if percent > self.shown {
            progress(percent);
            self.shown = percent;
        }
    }
}
fn matches(path: &Path, entry: &Entry, buffer: &mut [u8], g: &mut Gauge) -> Result<bool> {
    let mut file = open(path)?;
    if file.metadata()?.len() != entry.size {
        return Ok(false);
    }
    let mut digest = Sha256::new();
    loop {
        let n = file.read(buffer)?;
        if n == 0 {
            break;
        }
        digest.update(&buffer[..n]);
        g.add(n as u64);
    }
    Ok(hex::encode(digest.finalize()) == entry.sha)
}

// Hint NTFS that materialized zeros may be omitted, only for a newly
// created, verified system image. On unsupported filesystems write normally.
fn sparse(file: &File) -> bool {
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn DeviceIoControl(
            file: *mut std::ffi::c_void,
            code: u32,
            input: *const u8,
            ilen: u32,
            output: *mut u8,
            olen: u32,
            count: *mut u32,
            over: *mut u8,
        ) -> i32;
    }
    let mut written = 0;
    unsafe {
        DeviceIoControl(
            file.as_raw_handle(),
            0x900c4,
            std::ptr::null(),
            0,
            std::ptr::null_mut(),
            0,
            &mut written,
            std::ptr::null_mut(),
        ) != 0
    }
}
fn materialize(
    archive: &mut File,
    e: &Entry,
    path: &Path,
    buf: &mut [u8],
    g: &mut Gauge,
) -> Result<()> {
    archive.seek(SeekFrom::Start(e.offset))?;
    let mut source = zstd::stream::Decoder::new(archive.take(e.packed))?;
    source.window_log_max(26)?;
    let mut out = File::create_new(path)?;
    let gaps = e.path.ends_with("/system.img") && sparse(&out);
    let mut digest = Sha256::new();
    let mut remaining = e.size;
    while remaining > 0 {
        let n = remaining.min(buf.len() as u64) as usize;
        source.read_exact(&mut buf[..n])?;
        digest.update(&buf[..n]);
        if gaps
            && buf[..n]
                .chunks(65536)
                .any(|block| block.iter().all(|&b| b == 0))
        {
            let mut start = 0;
            for (i, block) in buf[..n].chunks(65536).enumerate() {
                let pos = i * 65536;
                if block.iter().all(|&b| b == 0) {
                    if start < pos {
                        out.write_all(&buf[start..pos])?;
                    }
                    out.seek(SeekFrom::Current(block.len() as i64))?;
                    start = pos + block.len();
                }
            }
            out.write_all(&buf[start..n])?;
        } else {
            out.write_all(&buf[..n])?;
        }
        remaining -= n as u64;
        g.add(n as u64);
    }
    ensure!(
        source.read(&mut buf[..1])? == 0 && hex::encode(digest.finalize()) == e.sha,
        "payload mismatch for {}",
        e.path
    );
    out.set_len(e.size)?;
    out.sync_all()?;
    Ok(())
}

struct Transaction<'a> {
    root: &'a Path,
    dir: PathBuf,
    entries: &'a [Entry],
}
fn unlink(p: &Path) -> Result<()> {
    if inspect(p, false)?.is_some() {
        fs::remove_file(p)?;
    }
    Ok(())
}
impl Transaction<'_> {
    fn target(&self, e: &Entry) -> Result<PathBuf> {
        let target = self.root.join(&e.path);
        for p in target
            .parent()
            .unwrap()
            .ancestors()
            .take_while(|p| p.starts_with(self.root))
        {
            inspect(p, true)?;
        }
        inspect(&target, false)?;
        Ok(target)
    }
    fn finish(&self, accept: bool) -> Result<()> {
        if inspect(&self.dir, true)?.is_none() {
            return Ok(());
        }
        let marker = self.dir.join("complete");
        if accept && inspect(&marker, false)?.is_none() {
            File::create_new(&marker)?.sync_all()?;
        }
        let keep = inspect(&marker, false)?.is_some();
        // Idempotent cleanup, even if the previous installer was interrupted.
        // No wildcards: only the known entries from the pinned index.
        for (i, e) in self.entries.iter().enumerate().rev() {
            let backup = self.dir.join(format!("{i}.bak"));
            let staged = self.dir.join(format!("{i}.new"));
            let added = self.dir.join(format!("{i}.add"));
            if inspect(&backup, false)?.is_some() {
                if keep {
                    unlink(&backup)?
                } else {
                    fs::rename(&backup, self.target(e)?)?;
                }
            }
            if !keep && inspect(&added, false)?.is_some() && inspect(&staged, false)?.is_none() {
                let target = self.target(e)?;
                if inspect(&target, false)?.is_some() {
                    ensure!(
                        matches(&target, e, &mut vec![0; BUF], &mut Gauge::new(0, 0, 1))?,
                        "unexpected new file"
                    );
                    unlink(&target)?;
                }
            }
            unlink(&added)?;
            unlink(&staged)?;
        }
        unlink(&marker)?;
        fs::remove_dir(&self.dir)?;
        Ok(())
    }
    fn apply(&self, archive: &mut File) -> Result<()> {
        let t = Instant::now();
        self.finish(false)?;
        let mut buffer = vec![0; BUF];
        let mut candidates = Vec::new();
        let mut to_check = 0;
        for (i, e) in self.entries.iter().enumerate() {
            let path = self.target(e)?;
            let meta = inspect(&path, false)?;
            if meta.as_ref().is_some_and(|m| m.len() == e.size) {
                to_check += e.size;
            }
            candidates.push((i, e, path, meta.map(|m| m.len())));
        }
        let mut check = Gauge::new(0, if to_check == 0 { 0 } else { 38 }, to_check);
        let mut changes = Vec::new();
        let mut bytes = 0;
        for (i, e, p, existing) in candidates {
            if existing == Some(e.size) && matches(&p, e, &mut buffer, &mut check)? {
                continue;
            }
            bytes += e.size;
            changes.push((i, e, p, existing.is_some()));
        }
        println!(
            "ArtemisPlan files={} changed={} bytes={} scan_ms={}",
            self.entries.len(),
            changes.len(),
            bytes,
            t.elapsed().as_millis()
        );
        if changes.is_empty() {
            progress(99);
            return Ok(());
        }
        fs::create_dir_all(self.root)?;
        fs::create_dir(&self.dir)?;
        let mut install = Gauge::new(check.width, 94 - check.width, bytes);
        let result = (|| -> Result<()> {
            for (i, e, _, _) in &changes {
                let staged = self.dir.join(format!("{i}.new"));
                materialize(archive, e, &staged, &mut buffer, &mut install)
                    .with_context(|| format!("unpack {}", e.path))?;
            }
            // Commit after the last changed file has verified. The version
            // marker sorts last. Keep backups until Inno reports success.
            for (i, e, path, existing) in &changes {
                let _ = self.target(e)?;
                fs::create_dir_all(path.parent().unwrap())?;
                if *existing {
                    fs::rename(path, self.dir.join(format!("{i}.bak")))?;
                } else {
                    ensure!(!path.try_exists()?, "destination changed");
                    File::create_new(self.dir.join(format!("{i}.add")))?;
                }
                fs::rename(self.dir.join(format!("{i}.new")), path)?;
                println!("ArtemisReplaced={}", e.path);
            }
            Ok(())
        })();
        if let Err(err) = result {
            self.finish(false).context("could not roll back")?;
            return Err(err);
        }
        progress(99);
        println!("ArtemisApplied ms={}", t.elapsed().as_millis());
        Ok(())
    }
}
fn run() -> Result<()> {
    let args: Vec<_> = std::env::args_os().collect();
    if args.len() == 4 && args[1] == "pack" {
        return pack(Path::new(&args[2]), Path::new(&args[3]));
    }
    ensure!(
        args.len() == 5,
        "usage: action archive index-hash directory"
    );
    let mut file = open(Path::new(&args[2]))?;
    let digest = args[3].to_str().context("invalid digest")?;
    let table = index(&mut file, digest)?;
    let root = Path::new(&args[4]);
    ensure!(
        root.is_absolute() && root.parent().is_some(),
        "invalid path"
    );
    for p in root.ancestors() {
        inspect(p, true)?;
    }
    let t = Transaction {
        root,
        dir: root.join(format!(".artemis-stage-{}", &digest[..24])),
        entries: &table,
    };
    match args[1].to_str() {
        Some("apply") => t.apply(&mut file),
        Some("rollback") => t.finish(false),
        Some("finish") => t.finish(true),
        _ => bail!("invalid operation"),
    }
}
fn main() {
    if let Err(err) = run() {
        println!("ArtemisEngineError={err:#}");
        std::process::exit(
            if err
                .downcast_ref::<io::Error>()
                .is_some_and(|e| e.raw_os_error() == Some(112))
            {
                112
            } else {
                1
            },
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_unmanaged_targets() {
        for p in [
            "data/profile",
            "instances/02/disk",
            "sdk/../version.ini",
            "sdk/.",
            "update/stream:ads",
            "sdk/CON.txt",
            "/update/x",
            "sdk//x",
        ] {
            assert!(!valid(p), "{p}");
        }
    }

    #[test]
    fn rollback_repair_and_corrupt_data() -> Result<()> {
        let base = std::env::temp_dir().join(format!(
            "artemis-apf-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)?
                .as_nanos()
        ));
        fs::create_dir(&base)?;
        let src = base.join("app");
        let root = base.join("destination");
        fs::create_dir(&src)?;
        fs::create_dir(&root)?;
        let exe = root.join("ArtemisOS.exe");
        let config = root.join("user.txt");
        let marker = root.join("version.ini");
        fs::write(src.join("ArtemisOS.exe"), "new")?;
        fs::write(src.join("version.ini"), "2")?;
        fs::write(&exe, "old")?;
        fs::write(&config, "mine")?;
        let bin = base.join("payload");
        pack(&src, &bin)?;
        let bytes = fs::read(&bin)?;
        let end = bytes.len() - 12;
        let size = u64::from_le_bytes(bytes[end..end + 8].try_into()?) as usize;
        let hash = hex::encode(Sha256::digest(&bytes[end - size..end]));
        let mut f = open(&bin)?;
        assert!(index(&mut f, "incorrect").is_err());
        let table = index(&mut f, &hash)?;
        let tx = Transaction {
            root: &root,
            dir: root.join(".staging"),
            entries: &table,
        };
        tx.apply(&mut f)?;
        assert_eq!(fs::read(&exe)?, b"new");
        tx.finish(false)?;
        assert_eq!(fs::read(&exe)?, b"old");
        assert!(!marker.exists());
        tx.apply(&mut f)?;
        tx.finish(true)?;
        tx.apply(&mut f)?;
        assert!(!tx.dir.exists());
        fs::write(&exe, "bad")?;
        tx.apply(&mut f)?;
        assert!(tx.dir.join("0.bak").exists());
        assert!(!tx.dir.join("1.bak").exists());
        // A new attempt rolls back an uncommitted predecessor first.
        tx.apply(&mut f)?;
        tx.finish(false)?;
        assert_eq!(fs::read(&exe)?, b"bad");
        drop(f);
        File::options().write(true).open(&bin)?.write_all(&[0; 4])?;
        assert!(tx.apply(&mut open(&bin)?).is_err());
        assert_eq!(fs::read(&exe)?, b"bad");
        assert_eq!(fs::read(&config)?, b"mine");
        assert!(!tx.dir.exists());
        for p in [
            exe,
            config,
            marker,
            bin,
            src.join("ArtemisOS.exe"),
            src.join("version.ini"),
        ] {
            fs::remove_file(p)?;
        }
        for p in [src, root, base] {
            fs::remove_dir(p)?;
        }
        Ok(())
    }
}
