use std::{env, fs, path::PathBuf};

// These images are much larger than the widgets. A single bilinear sample
// from a 256 px icon drops its fine strokes. Build the common DPI steps once.
fn raster_assets() {
    use image::imageops::{FilterType, resize};
    use resvg::{tiny_skia, usvg};
    let out = PathBuf::from(env::var_os("OUT_DIR").unwrap());
    let original = "../frontend/assets/ArtemisOS17-256.png";
    println!("cargo:rerun-if-changed={original}");
    println!("cargo:rerun-if-changed=assets/orbit.svg");
    let icon = image::open(original).unwrap().to_rgba8();
    let tree = usvg::Tree::from_data(
        &fs::read("assets/orbit.svg").unwrap(),
        &usvg::Options::default(),
    )
    .unwrap();
    let mut source = String::new();
    for (key, steps) in [
        (
            "ICON",
            &[24u32, 26, 30, 32, 36, 40, 45, 48, 54, 64, 72, 80, 108][..],
        ),
        ("ORBIT", &[208, 256, 296, 352, 444, 592, 744][..]),
    ] {
        source.push_str(&format!("static {key}_STEPS:&[(f32,&[u8])]=&[\n"));
        for &w in steps {
            let file = format!("{key}-{w}.png");
            let image = if key == "ICON" {
                resize(&icon, w, w, FilterType::Lanczos3)
            } else {
                let h = w * 3 / 4;
                let mut pix = tiny_skia::Pixmap::new(w * 3, h * 3).unwrap();
                let f = w as f32 * 3. / tree.size().width();
                resvg::render(
                    &tree,
                    tiny_skia::Transform::from_scale(f, f),
                    &mut pix.as_mut(),
                );
                let raw = image::RgbaImage::from_raw(w * 3, h * 3, pix.take()).unwrap();
                let mut small = resize(&raw, w, h, FilterType::Lanczos3);
                for pixel in small.pixels_mut() {
                    let a = pixel[3] as u32;
                    if a > 0 && a < 255 {
                        for v in &mut pixel.0[..3] {
                            *v = ((*v as u32 * 255 + a / 2) / a).min(255) as u8;
                        }
                    }
                }
                small
            };
            image.save(out.join(&file)).unwrap();
            source.push_str(&format!("({w}.,include_bytes!(\"{file}\")),\n"));
        }
        source.push_str("];\n");
    }
    fs::write(out.join("ui_assets.rs"), source).unwrap();
}
fn main() {
    let installer = env::var_os("CARGO_FEATURE_INSTALLER").is_some();
    if installer {
        for key in ["ARTEMIS_ENGINE_SHA", "ARTEMIS_PAYLOAD_SHA"] {
            let s = env::var(key).expect("build the offline installer via Build-GpuiUi.ps1");
            assert!(
                s.len() == 64 && s.bytes().all(|n| n.is_ascii_hexdigit()),
                "invalid {key}"
            );
        }
        assert!(
            env::var("ARTEMIS_PAYLOAD_SIZE")
                .ok()
                .and_then(|s| s.parse::<u64>().ok())
                .is_some_and(|n| n > 0),
            "missing archive size"
        );
    }
    let internal = if installer {
        "ArtemisOS-Setup"
    } else {
        "ArtemisOS"
    };
    raster_assets();
    let version = env!("CARGO_PKG_VERSION");
    let icon = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../frontend/assets/ArtemisOS17.ico");
    let manifest = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("ui.manifest");
    println!("cargo:rerun-if-changed={}", icon.display());
    println!("cargo:rerun-if-changed={}", manifest.display());
    for key in [
        "ARTEMIS_PAYLOAD_SHA",
        "ARTEMIS_ENGINE_SHA",
        "ARTEMIS_PAYLOAD_SIZE",
        "ARTEMIS_TEST_PRODUCT",
    ] {
        println!("cargo:rerun-if-env-changed={key}");
    }
    let output = PathBuf::from(env::var_os("OUT_DIR").unwrap()).join("ui.rc");
    let ver = version.replace('.', ",");
    fs::write(
        &output,
        format!(
            r#"
1 ICON "{}"
1 24 "{}"
1 VERSIONINFO
FILEVERSION {ver},0
PRODUCTVERSION {ver},0
FILEOS 0x40004
FILETYPE 1
BEGIN
 BLOCK "StringFileInfo"
 BEGIN
  BLOCK "040904B0"
  BEGIN
   VALUE "FileDescription", "{internal} 17\0"
   VALUE "InternalName", "{internal}\0"
   VALUE "CompanyName", "ArtemisOS\0"
   VALUE "FileVersion", "{version}\0"
   VALUE "ProductName", "ArtemisOS 17\0"
   VALUE "ProductVersion", "{version}\0"
  END
 END
 BLOCK "VarFileInfo"
 BEGIN
  VALUE "Translation", 0x0409, 1200
 END
END
"#,
            icon.display().to_string().replace('\\', "/"),
            manifest.display().to_string().replace('\\', "/")
        ),
    )
    .unwrap();
    embed_resource::compile_for_everything(output, embed_resource::NONE)
        .manifest_required()
        .unwrap();
}
