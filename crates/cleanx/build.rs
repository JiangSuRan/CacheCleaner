//! 把图标和版本信息嵌进可执行文件（仅 Windows）。
//!
//! 直接调用 Windows SDK 自带的资源编译器 rc.exe，不引入额外的 crate。
//! 找不到 rc.exe 或 app.ico 时只给一条警告并跳过：程序照常能编译运行，只是 exe 用系统默认图标、
//! 文件属性里没有版本信息。

use std::env;
use std::fs;
use std::path::{Path, PathBuf};
use std::process::Command;

fn main() {
    println!("cargo:rerun-if-changed=build.rs");
    println!("cargo:rerun-if-changed=../../app.ico");
    println!("cargo:rerun-if-changed=../../version.rc.in");

    if env::var("CARGO_CFG_TARGET_OS").as_deref() != Ok("windows") {
        return;
    }
    let manifest_dir = PathBuf::from(env::var("CARGO_MANIFEST_DIR").expect("CARGO_MANIFEST_DIR"));
    let out_dir = PathBuf::from(env::var("OUT_DIR").expect("OUT_DIR"));
    let icon = manifest_dir.join("../../app.ico");
    let template = manifest_dir.join("../../version.rc.in");
    if !icon.exists() || !template.exists() {
        println!("cargo:warning=未找到 app.ico 或 version.rc.in，可执行文件不带图标与版本信息");
        return;
    }

    let version = env::var("CARGO_PKG_VERSION").expect("CARGO_PKG_VERSION");
    let comma = version_comma(&version);
    // .rc 文件的引号字符串里反斜杠是转义符，路径必须写成双反斜杠，否则 \t、\a 这类会被吃掉。
    let icon_escaped = icon.display().to_string().replace('/', "\\").replace('\\', "\\\\");
    let rc_text = fs::read_to_string(&template)
        .expect("读取 version.rc.in")
        .replace("@ICON@", &icon_escaped)
        .replace("@VERSION_COMMA@", &comma)
        .replace("@VERSION@", &version);
    let rc_file = out_dir.join("cleanx.rc");
    fs::write(&rc_file, rc_text).expect("写入 cleanx.rc");

    let Some(rc_exe) = find_rc_exe() else {
        println!("cargo:warning=未找到 Windows SDK 的 rc.exe，可执行文件不带图标与版本信息");
        return;
    };
    let res = out_dir.join("cleanx.res");
    // rc.exe 的规矩：开关都在前，输入的 .rc 文件必须放最后；开关区分大小写（加搜索路径是小写的 /i）。
    // 它自己不知道 SDK 的头文件在哪：rc.exe 在 bin\<版本>\<架构>\ 下，头文件在同级版本的 Include\<版本>\{um,shared}\ 下。
    // .rc 文件是 UTF-8 的，里面有中文，要用 /c 65001 告诉它。
    let mut command = Command::new(&rc_exe);
    command.args(["/nologo", "/c", "65001", "/fo"]).arg(&res);
    for include in sdk_includes(&rc_exe) {
        command.arg("/i").arg(include);
    }
    // rc.exe 的输出是本机代码页（GBK），不是 UTF-8。
    let output = command.arg(&rc_file).current_dir(&out_dir).output();
    match output {
        Ok(output) if output.status.success() => {
            println!("cargo:rustc-link-arg-bins={}", res.display());
        }
        Ok(output) => {
            // rc.exe 按本机代码页输出，中文说明可能变成替换字符，但错误代码和路径是 ASCII 的，够定位问题。
            println!(
                "cargo:warning=资源编译失败，可执行文件不带图标与版本信息：{}",
                String::from_utf8_lossy(&output.stdout).trim()
            );
        }
        Err(error) => println!("cargo:warning=无法运行 rc.exe（{error}），可执行文件不带图标与版本信息"),
    }
}

/// 版本号转成资源文件要求的“四个 16 位数、逗号分隔”：`8.0.0` → `8,0,0,0`。
/// 预发布后缀之类不是数字的部分一律记 0。
fn version_comma(version: &str) -> String {
    let mut numbers: Vec<String> = version
        .split(['.', '-', '+'])
        .map(|part| part.parse::<u16>().unwrap_or(0).to_string())
        .collect();
    numbers.resize(4, "0".into());
    numbers.join(",")
}

/// rc.exe 在 `<SDK 根>\bin\<版本>\<架构>\rc.exe`，对应的头文件在 `<SDK 根>\Include\<版本>\{um,shared}\`。
fn sdk_includes(rc_exe: &Path) -> Vec<PathBuf> {
    // 从 rc.exe 往上：bin\<版本>\<架构> → bin\<版本> → bin → SDK 根。
    let Some(version_dir) = rc_exe.parent().and_then(Path::parent) else { return Vec::new() };
    let Some(version) = version_dir.file_name() else { return Vec::new() };
    let Some(sdk_root) = version_dir.parent().and_then(Path::parent) else { return Vec::new() };
    let include = sdk_root.join("Include").join(version);
    [include.join("um"), include.join("shared")].into_iter().filter(|path| path.exists()).collect()
}

/// 在 Windows SDK 里找当前目标架构的资源编译器。装了多个版本时取版本号最大的。
fn find_rc_exe() -> Option<PathBuf> {
    let arch = match env::var("CARGO_CFG_TARGET_ARCH").as_deref() {
        Ok("x86") => "x86",
        Ok("aarch64") => "arm64",
        _ => "x64",
    };
    let roots = [
        Path::new(r"C:\Program Files (x86)\Windows Kits\10\bin"),
        Path::new(r"C:\Program Files\Windows Kits\10\bin"),
    ];
    let mut newest: Option<(Vec<u32>, PathBuf)> = None;
    for root in roots {
        for entry in fs::read_dir(root).into_iter().flatten().flatten() {
            // 目录名是版本号（如 10.0.26100.0），其它的跳过。
            let Some(numbers) = entry
                .file_name()
                .to_str()
                .map(|name| name.split('.').map(|part| part.parse::<u32>().ok()).collect::<Option<Vec<_>>>())
                .flatten()
            else {
                continue;
            };
            let candidate = entry.path().join(arch).join("rc.exe");
            if candidate.exists() && newest.as_ref().is_none_or(|(current, _)| &numbers > current) {
                newest = Some((numbers, candidate));
            }
        }
    }
    newest.map(|(_, path)| path)
}
