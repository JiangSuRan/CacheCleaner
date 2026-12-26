//! 字体：西文、数字和路径用 OpenMono，汉字回退到微软雅黑。
//!
//! OpenMono 装在当前用户的字体目录里（只给当前用户安装的字体不进 `C:\Windows\Fonts`），
//! 换一台没装它的机器就自动退回 Segoe UI。它没有汉字，所以中文一律由微软雅黑出字形。
//!
//! egui 0.29 的 `.strong()` 只把颜色调亮，并不换字重。所以标题和按钮要真的加粗，
//! 得单独注册一个粗体家族 [`bold`]。读不到某个字体文件就跳过它，最后总有一层默认字体兜底，不会崩溃。

use std::path::{Path, PathBuf};

use egui::{FontData, FontDefinitions, FontFamily};

/// 加粗家族的名字，标题与按钮用。
pub const BOLD: &str = "cleanx-bold";

/// 读入一个字体文件，登记为 `key`。读不到返回 `None`。
fn load(fonts: &mut FontDefinitions, key: &str, path: &Path) -> Option<String> {
    let bytes = match std::fs::read(path) {
        Ok(bytes) => bytes,
        Err(_) => {
            log::info!("未找到字体 {}，跳过", path.display());
            return None;
        }
    };
    fonts.font_data.insert(key.to_string(), FontData::from_owned(bytes));
    Some(key.to_string())
}

/// 加粗家族。没有读到粗体字体文件时，egui 会让它落回常规字体。
pub fn bold() -> FontFamily {
    FontFamily::Name(BOLD.into())
}

pub fn install(ctx: &egui::Context) {
    let mut fonts = FontDefinitions::default();
    // egui 自带的字体留在每条队列的末尾，给符号和 emoji 兜底。
    let fallback = |family: &FontFamily| fonts.families.get(family).cloned().unwrap_or_default();
    let fallback_proportional = fallback(&FontFamily::Proportional);
    let fallback_monospace = fallback(&FontFamily::Monospace);

    let system = Path::new(r"C:\Windows\Fonts");
    let segoe = load(&mut fonts, "segoe-ui", &system.join("segoeui.ttf"));
    let segoe_bold = load(&mut fonts, "segoe-ui-bold", &system.join("segoeuib.ttf"));
    let yahei = load(&mut fonts, "yahei", &system.join("msyh.ttc"));
    let yahei_bold = load(&mut fonts, "yahei-bold", &system.join("msyhbd.ttc"));
    let monospace = ["CascadiaMono.ttf", "consola.ttf"]
        .into_iter()
        .find_map(|file| load(&mut fonts, file, &system.join(file)));

    let user_fonts = std::env::var_os("LOCALAPPDATA")
        .map(|root| PathBuf::from(root).join(r"Microsoft\Windows\Fonts"));
    let openmono = user_fonts.as_deref().and_then(|dir| load(&mut fonts, "openmono", &dir.join("OpenMono-Regular.ttf")));
    let openmono_bold =
        user_fonts.as_deref().and_then(|dir| load(&mut fonts, "openmono-bold", &dir.join("OpenMono-Bold.ttf")));
    if openmono.is_none() {
        log::info!("未找到 OpenMono，西文退回 Segoe UI");
    }

    if yahei.is_none() {
        log::warn!("未找到微软雅黑，中文可能显示成方框");
    }

    let mut proportional = Vec::new();
    proportional.extend(openmono.clone());
    proportional.extend(segoe.clone());
    proportional.extend(yahei.clone());
    proportional.extend(fallback_proportional.clone());

    let mut mono = Vec::new();
    mono.extend(openmono);
    mono.extend(monospace);
    mono.extend(segoe);
    mono.extend(yahei.clone());
    mono.extend(fallback_monospace);

    let mut bold = Vec::new();
    bold.extend(openmono_bold);
    bold.extend(segoe_bold);
    bold.extend(yahei_bold);
    if !bold.is_empty() {
        bold.extend(proportional.iter().cloned());
        fonts.families.insert(FontFamily::Name(BOLD.into()), bold);
    }

    fonts.families.insert(FontFamily::Proportional, proportional);
    fonts.families.insert(FontFamily::Monospace, mono);
    ctx.set_fonts(fonts);
}
