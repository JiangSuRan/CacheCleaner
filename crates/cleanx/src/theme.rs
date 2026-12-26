//! 主题：颜色、字号、圆角、间距全部集中在这里，界面代码不得散落魔数。
//! 取值来自设计规范：深色仪表型，4pt 网格，三级底色，三级文本。

use std::sync::atomic::{AtomicBool, Ordering};

use egui::epaint::PathStroke;
use egui::{Color32, FontId, FontFamily, Rounding, Shadow, Stroke, TextStyle};

use crate::fonts;

pub struct Theme;

impl Theme {
    // ---------- 底色，由深到浅 ----------
    /// 窗口底，中央列表区的背景。
    pub const WINDOW_BG: Color32 = Color32::from_rgb(0x0B, 0x13, 0x26);
    /// 左右栏与底部操作条。
    pub const PANEL: Color32 = Color32::from_rgb(0x13, 0x1B, 0x2E);
    /// 列表行、卡片。
    pub const CARD: Color32 = Color32::from_rgb(0x17, 0x1F, 0x33);
    /// 选中的行、分段控件里选中的那段。
    pub const CARD_RAISED: Color32 = Color32::from_rgb(0x1D, 0x26, 0x3C);
    pub const HOVER: Color32 = Color32::from_rgb(0x22, 0x2A, 0x3D);
    /// 对话框。
    pub const DIALOG: Color32 = Color32::from_rgb(0x2D, 0x34, 0x49);
    /// 输入框：比窗口底更深，一眼看出是凹进去的。
    pub const INPUT: Color32 = Color32::from_rgb(0x0E, 0x16, 0x28);
    /// 遮罩对话框后面的界面。
    pub const OVERLAY: Color32 = Color32::from_rgba_premultiplied(0x04, 0x08, 0x14, 150);

    // ---------- 线 ----------
    pub const STROKE: Color32 = Color32::from_rgb(0x2A, 0x35, 0x50);
    pub const STROKE_STRONG: Color32 = Color32::from_rgb(0x3C, 0x4A, 0x6B);
    pub const DIVIDER: Color32 = Color32::from_rgb(0x22, 0x2C, 0x44);

    // ---------- 文本 ----------
    pub const TEXT: Color32 = Color32::from_rgb(0xDA, 0xE2, 0xFD);
    pub const TEXT_2: Color32 = Color32::from_rgb(0xC4, 0xC7, 0xC8);
    pub const TEXT_3: Color32 = Color32::from_rgb(0x6B, 0x72, 0x80);

    // ---------- 强调色 ----------
    pub const ACCENT: Color32 = Color32::from_rgb(0xAD, 0xC9, 0xEB);
    /// 强调色底上的字。
    pub const ON_ACCENT: Color32 = Color32::from_rgb(0x14, 0x32, 0x4E);
    pub const ACCENT_HOVER: Color32 = Color32::from_rgb(0xD0, 0xE4, 0xFF);

    // ---------- 仪表 ----------
    pub const GAUGE_FREE: Color32 = Color32::from_rgb(0x1F, 0x28, 0x3D);
    pub const GAUGE_USED: Color32 = Color32::from_rgb(0x6C, 0x83, 0xA6);

    // ---------- 语义色 ----------
    pub const SUCCESS: Color32 = Color32::from_rgb(0x7D, 0xD3, 0xA0);
    pub const WARN: Color32 = Color32::from_rgb(0xE8, 0xB4, 0x5A);
    pub const DANGER: Color32 = Color32::from_rgb(0xFF, 0xB4, 0xAB);
    pub const DANGER_DEEP: Color32 = Color32::from_rgb(0x93, 0x00, 0x0A);

    // ---------- 字号 ----------
    pub const FONT_DISPLAY: f32 = 32.0;
    pub const FONT_TITLE: f32 = 20.0;
    pub const FONT_SUBTITLE: f32 = 16.0;
    pub const FONT_BODY: f32 = 14.0;
    pub const FONT_SMALL: f32 = 13.0;
    pub const FONT_CAPTION: f32 = 12.0;

    // ---------- 间距，4pt 网格 ----------
    pub const MARGIN_WINDOW: f32 = 24.0;
    pub const MARGIN_PANEL: f32 = 20.0;
    pub const PAD_CARD: f32 = 16.0;
    pub const GAP: f32 = 12.0;
    pub const GAP_SM: f32 = 8.0;
    pub const GAP_XS: f32 = 4.0;

    // ---------- 尺寸 ----------
    pub const BUTTON_H: f32 = 36.0;
    pub const ROW_H: f32 = 56.0;
    pub const GROUP_HEAD_H: f32 = 44.0;
    pub const BOTTOM_BAR_H: f32 = 72.0;
    pub const SIDE_W: f32 = 296.0;
    pub const SIDE_W_NARROW: f32 = 236.0;
    pub const DETAIL_W: f32 = 312.0;
    pub const GAUGE_D: f32 = 168.0;
    pub const GAUGE_D_NARROW: f32 = 128.0;

    /// 同一种颜色调淡，做徽章和提示条的底色。
    pub fn tint(color: Color32, alpha: u8) -> Color32 {
        let [r, g, b, _] = color.to_array();
        // 必须用“未预乘”的构造：分量比 alpha 大的预乘色是非法的，渲染出来会发黑。
        Color32::from_rgba_unmultiplied(r, g, b, alpha)
    }
}

pub const ROUNDING_CTRL: Rounding = Rounding::same(6.0);
pub const ROUNDING_BUTTON: Rounding = Rounding::same(8.0);
pub const ROUNDING_CARD: Rounding = Rounding::same(12.0);
pub const ROUNDING_DIALOG: Rounding = Rounding::same(16.0);

/// 动效时长（秒）：悬停、切换、仪表出场。
pub const DUR_FAST: f32 = 0.1;
pub const DUR_MID: f32 = 0.2;
pub const DUR_SLOW: f32 = 0.3;

static REDUCE_MOTION: AtomicBool = AtomicBool::new(false);

/// 记下“减少动效”这个设置，供自绘部件取用。
pub fn set_reduce_motion(reduce: bool) {
    REDUCE_MOTION.store(reduce, Ordering::Relaxed);
}

/// 一条描边。宽度统一在这里落成 f32。
pub fn stroke(width: f32, color: Color32) -> Stroke {
    Stroke::new(width, color)
}

/// 一条路径描边（折线、弧）。
pub fn path_stroke(width: f32, color: Color32) -> PathStroke {
    PathStroke::new(width, color)
}

/// 动效时长；开了“减少动效”就归零，状态直接跳到终值。
pub fn anim_time(seconds: f32) -> f32 {
    if REDUCE_MOTION.load(Ordering::Relaxed) {
        0.0
    } else {
        seconds
    }
}

/// 常规字。
pub fn text(size: f32) -> FontId {
    FontId::proportional(size)
}

/// 粗体字，给标题和按钮。
pub fn heading(size: f32) -> FontId {
    FontId::new(size, fonts::bold())
}

/// 等宽字，给数字和路径。
pub fn mono(size: f32) -> FontId {
    FontId::new(size, FontFamily::Monospace)
}

/// 把主题应用到 ctx。
pub fn install(ctx: &egui::Context) {
    let mut style = (*ctx.style()).clone();
    let v = &mut style.visuals;
    v.dark_mode = true;
    v.panel_fill = Theme::WINDOW_BG;
    v.window_fill = Theme::DIALOG;
    v.window_rounding = ROUNDING_DIALOG;
    v.window_stroke = stroke(1.0, Theme::STROKE_STRONG);
    v.window_shadow = Shadow {
        offset: egui::vec2(0.0, 24.0),
        blur: 48.0,
        spread: 4.0,
        color: Color32::from_black_alpha(150),
    };
    v.popup_shadow = Shadow {
        offset: egui::vec2(0.0, 12.0),
        blur: 24.0,
        spread: 2.0,
        color: Color32::from_black_alpha(120),
    };
    v.faint_bg_color = Theme::CARD;
    v.extreme_bg_color = Theme::INPUT;
    v.code_bg_color = Theme::CARD_RAISED;
    v.hyperlink_color = Theme::ACCENT;
    v.override_text_color = None;
    v.clip_rect_margin = 2.0;
    // 可点的东西一律用手形指针。
    v.interact_cursor = Some(egui::CursorIcon::PointingHand);
    v.selection.bg_fill = Theme::tint(Theme::ACCENT, 60);
    v.selection.stroke = stroke(1.0, Theme::ACCENT);

    let widgets = &mut v.widgets;
    for visual in [
        &mut widgets.noninteractive,
        &mut widgets.inactive,
        &mut widgets.hovered,
        &mut widgets.active,
    ] {
        visual.rounding = ROUNDING_CTRL;
        visual.expansion = 0.0;
    }
    // 分隔线、面板边线用的是 noninteractive 的描边。
    widgets.noninteractive.bg_fill = Theme::PANEL;
    widgets.noninteractive.bg_stroke = stroke(1.0, Theme::DIVIDER);
    widgets.noninteractive.fg_stroke = stroke(1.0, Theme::TEXT);

    widgets.inactive.bg_fill = Theme::INPUT;
    widgets.inactive.weak_bg_fill = Theme::CARD_RAISED;
    widgets.inactive.bg_stroke = stroke(1.0, Theme::STROKE);
    widgets.inactive.fg_stroke = stroke(1.0, Theme::TEXT);

    widgets.hovered.bg_fill = Theme::CARD_RAISED;
    widgets.hovered.weak_bg_fill = Theme::HOVER;
    widgets.hovered.bg_stroke = stroke(1.0, Theme::STROKE_STRONG);
    widgets.hovered.fg_stroke = stroke(1.0, Theme::TEXT);

    widgets.active.bg_fill = Theme::CARD_RAISED;
    widgets.active.weak_bg_fill = Theme::HOVER;
    widgets.active.bg_stroke = stroke(1.5, Theme::ACCENT);
    widgets.active.fg_stroke = stroke(1.0, Theme::TEXT);

    style.text_styles = [
        (TextStyle::Heading, heading(Theme::FONT_TITLE)),
        (TextStyle::Body, text(Theme::FONT_BODY)),
        (TextStyle::Button, text(Theme::FONT_BODY)),
        (TextStyle::Small, text(Theme::FONT_SMALL)),
        (TextStyle::Monospace, mono(Theme::FONT_SMALL)),
    ]
    .into_iter()
    .collect();
    style.spacing.item_spacing = egui::vec2(Theme::GAP_SM, Theme::GAP_SM);
    style.spacing.button_padding = egui::vec2(Theme::GAP, 6.0);
    style.spacing.indent = Theme::GAP;
    style.animation_time = DUR_FAST;
    // 滚动条：常驻的细条，悬停时变粗变亮。egui 默认的浮动滚动条在没悬停时是透明的，
    // 长列表里看不出还能往下滚。
    style.spacing.scroll = egui::style::ScrollStyle {
        foreground_color: true,
        dormant_handle_opacity: 0.22,
        active_handle_opacity: 0.45,
        interact_handle_opacity: 0.85,
        dormant_background_opacity: 0.0,
        active_background_opacity: 0.2,
        interact_background_opacity: 0.4,
        ..egui::style::ScrollStyle::thin()
    };
    ctx.set_style(style);
}
