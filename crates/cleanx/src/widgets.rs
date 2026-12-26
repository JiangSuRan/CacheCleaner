//! 自绘小部件：按钮、复选框、分段控件、搜索框、徽章、环形仪表、进度条、卡片。
//!
//! egui 自带控件的样式统一不成一套深色仪表的观感，所以这里一律自己画。
//! 箭头、对勾、关闭这类符号也用线段画，不依赖字体里有没有那个字形。

use std::sync::Arc;

use egui::epaint::Galley;
use egui::{
    Align2, Color32, FontId, Id, Painter, Pos2, Rect, Response, Sense, Shape, Stroke, Ui, Vec2, pos2,
    vec2,
};

use crate::theme::{self, Theme};

/// 量一段文字的宽度，不画出来。
pub fn text_width(ui: &Ui, text: &str, font: FontId) -> f32 {
    ui.fonts(|fonts| {
        fonts
            .layout_no_wrap(text.to_owned(), font, Color32::PLACEHOLDER)
            .size()
            .x
    })
}

fn galley(ui: &Ui, text: &str, font: FontId, color: Color32) -> Arc<Galley> {
    ui.fonts(|fonts| fonts.layout_no_wrap(text.to_owned(), font, color))
}

/// 把一段排好的文字放进矩形，按 `align` 对齐后画出来。
fn text_in_rect(painter: &Painter, rect: Rect, galley: &Arc<Galley>, align: Align2, color: Color32) {
    // 先在矩形里找到锚点，再以锚点为基准摆出文字自己的矩形。
    // 锚点在哪个边上取决于对齐方式（左对齐是左缘、右对齐是右缘），所以不能一律减去半宽。
    let anchor = align.pos_in_rect(&rect);
    let text_rect = align.anchor_size(anchor, galley.size());
    painter.galley(text_rect.min, galley.clone(), color);
}

/// 中间省略：保留开头和结尾，路径用它最合适。
pub fn elide(text: &str, max_chars: usize) -> String {
    let count = text.chars().count();
    if count <= max_chars {
        return text.to_owned();
    }
    let head = (max_chars * 2 / 5).max(1);
    let tail = max_chars.saturating_sub(head + 1);
    let head_text: String = text.chars().take(head).collect();
    let tail_text: String = text.chars().skip(count - tail).collect();
    format!("{head_text}…{tail_text}")
}

// ---------- 按钮 ----------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ButtonKind {
    /// 强调色实心，一屏只放一个。
    Primary,
    /// 深色底加细边。
    Secondary,
    /// 没有底色，悬停才亮。
    Quiet,
    /// 红色调，破坏性操作用。
    Danger,
}

fn button_colors(
    kind: ButtonKind,
    hovered: bool,
    pressed: bool,
    enabled: bool,
) -> (Color32, Color32, Stroke) {
    if !enabled {
        return match kind {
            ButtonKind::Primary | ButtonKind::Danger => (Theme::STROKE, Theme::TEXT_3, Stroke::NONE),
            ButtonKind::Secondary | ButtonKind::Quiet => {
                (Theme::CARD, Theme::TEXT_3, theme::stroke(1.0, Theme::STROKE))
            }
        };
    }
    let darken = |color: Color32| {
        Color32::from_rgb(
            color.r() * 15 / 16,
            color.g() * 15 / 16,
            color.b() * 15 / 16,
        )
    };
    match kind {
        ButtonKind::Primary => {
            let fill = if pressed {
                darken(Theme::ACCENT)
            } else if hovered {
                Theme::ACCENT_HOVER
            } else {
                Theme::ACCENT
            };
            (fill, Theme::ON_ACCENT, Stroke::NONE)
        }
        ButtonKind::Secondary => {
            let fill = if pressed {
                Theme::CARD
            } else if hovered {
                Theme::HOVER
            } else {
                Theme::CARD_RAISED
            };
            (
                fill,
                Theme::TEXT,
                theme::stroke(
                    1.0,
                    if hovered {
                        Theme::STROKE_STRONG
                    } else {
                        Theme::STROKE
                    },
                ),
            )
        }
        ButtonKind::Quiet => (
            if hovered || pressed { Theme::HOVER } else { Color32::TRANSPARENT },
            if hovered { Theme::TEXT } else { Theme::TEXT_2 },
            Stroke::NONE,
        ),
        ButtonKind::Danger => {
            let fill = if pressed {
                Theme::tint(Theme::DANGER, 46)
            } else if hovered {
                Theme::tint(Theme::DANGER, 38)
            } else {
                Theme::tint(Theme::DANGER_DEEP, 96)
            };
            (fill, Theme::DANGER, theme::stroke(1.0, Theme::tint(Theme::DANGER, 96)))
        }
    }
}

pub fn button(ui: &mut Ui, text: &str, kind: ButtonKind) -> Response {
    button_sized(ui, text, kind, true, 0.0)
}

pub fn button_enabled(ui: &mut Ui, text: &str, kind: ButtonKind, enabled: bool) -> Response {
    button_sized(ui, text, kind, enabled, 0.0)
}

/// `min_width` 大于 0 时按钮至少有这么宽，文字居中。
pub fn button_sized(
    ui: &mut Ui,
    text: &str,
    kind: ButtonKind,
    enabled: bool,
    min_width: f32,
) -> Response {
    let (_, text_color, _) = button_colors(kind, false, false, enabled);
    let font = theme::heading(Theme::FONT_BODY);
    let text_galley = galley(ui, text, font, text_color);
    let width = (text_galley.size().x + 28.0).max(min_width);
    let sense = if enabled { Sense::click() } else { Sense::hover() };
    let (rect, response) = ui.allocate_exact_size(vec2(width, Theme::BUTTON_H), sense);
    if ui.is_rect_visible(rect) {
        let hovered = enabled && response.hovered();
        let pressed = enabled && response.is_pointer_button_down_on();
        let (fill, text_color, stroke) = button_colors(kind, hovered, pressed, enabled);
        // 按下时整体下沉 1 像素，给一点手感。
        let rect = rect.translate(vec2(0.0, if pressed { 1.0 } else { 0.0 }));
        ui.painter().rect(rect, theme::ROUNDING_BUTTON, fill, stroke);
        let text_rect = Rect::from_center_size(rect.center(), text_galley.size());
        let pos = text_rect.min;
        ui.painter().galley(pos, text_galley, text_color);
    }
    response
}

// ---------- 复选框 ----------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Check {
    Off,
    On,
    /// 组里选了一部分。
    Mixed,
}

/// 在指定矩形里画一个复选框。`id_source` 用来区分同一个界面里的各个复选框。
/// 返回 `Some(新状态)` 表示用户点了它。
pub fn checkbox_at(
    ui: &mut Ui,
    id_source: impl std::hash::Hash,
    rect: Rect,
    state: Check,
    enabled: bool,
) -> Option<bool> {
    ui.push_id(id_source, |ui| {
        let sense = if enabled { Sense::click() } else { Sense::hover() };
        let response = ui.interact(rect, ui.id(), sense);
        if ui.is_rect_visible(rect) {
            let hovered = enabled && response.hovered();
            let (fill, stroke) = match state {
                Check::Off => (
                    if hovered { Theme::HOVER } else { Theme::CARD_RAISED },
                    theme::stroke(
                        1.0,
                        if hovered { Theme::ACCENT } else { Theme::STROKE_STRONG },
                    ),
                ),
                _ if enabled => (Theme::ACCENT, Stroke::NONE),
                _ => (Theme::STROKE_STRONG, Stroke::NONE),
            };
            ui.painter().rect(rect, theme::ROUNDING_CTRL, fill, stroke);
            let center = rect.center();
            let color = if enabled { Theme::ON_ACCENT } else { Theme::TEXT_3 };
            match state {
                Check::On => {
                    let points = vec![
                        center + vec2(-4.0, 0.3),
                        center + vec2(-1.2, 3.0),
                        center + vec2(4.2, -3.0),
                    ];
                    ui.painter().add(Shape::line(points, theme::path_stroke(2.0, color)));
                }
                Check::Mixed => {
                    ui.painter().line_segment(
                        [center + vec2(-4.0, 0.0), center + vec2(4.0, 0.0)],
                        theme::path_stroke(2.0, color),
                    );
                }
                Check::Off => {}
            }
        }
        if enabled && response.clicked() {
            Some(state != Check::On)
        } else {
            None
        }
    })
    .inner
}

// ---------- 分段控件 ----------

/// 一组互斥的选项。选中块滑到新位置用 200ms。
pub fn segmented<T: Copy + PartialEq>(
    ui: &mut Ui,
    id: &str,
    options: &[(&str, T)],
    selected: T,
) -> Option<T> {
    let font = theme::text(Theme::FONT_SMALL);
    let pad_x = 12.0;
    let widths: Vec<f32> = options
        .iter()
        .map(|(label, _)| text_width(ui, label, font.clone()) + pad_x * 2.0)
        .collect();
    let total = widths.iter().sum::<f32>() + 4.0;
    let (rect, _) = ui.allocate_exact_size(vec2(total, 32.0), Sense::hover());
    let mut clicked = None;
    if !ui.is_rect_visible(rect) {
        return clicked;
    }
    let painter = ui.painter();
    painter.rect(
        rect,
        egui::Rounding::same(9.0),
        Theme::INPUT,
        theme::stroke(1.0, Theme::STROKE),
    );
    let inner = rect.shrink(2.0);
    let selected_index = options
        .iter()
        .position(|(_, value)| *value == selected)
        .unwrap_or(0);
    let target_x = inner.left() + widths[..selected_index].iter().sum::<f32>();
    let current_x = ui.ctx().animate_value_with_time(
        Id::new(("segmented", id)),
        target_x,
        theme::anim_time(theme::DUR_MID),
    );
    let selected_rect = Rect::from_min_size(
        pos2(current_x, inner.top()),
        vec2(widths[selected_index], inner.height()),
    );
    painter.rect(
        selected_rect,
        egui::Rounding::same(7.0),
        Theme::CARD_RAISED,
        theme::stroke(1.0, Theme::STROKE_STRONG),
    );

    let mut x = inner.left();
    for (index, (label, value)) in options.iter().enumerate() {
        let part = Rect::from_min_size(pos2(x, inner.top()), vec2(widths[index], inner.height()));
        let response = ui.interact(part, Id::new(("segmented", id, index)), Sense::click());
        if response.clicked() {
            clicked = Some(*value);
        }
        let is_selected = index == selected_index;
        if !is_selected && response.hovered() {
            painter.rect(part, egui::Rounding::same(7.0), Theme::HOVER, Stroke::NONE);
        }
        let color = if is_selected {
            Theme::TEXT
        } else if response.hovered() {
            Theme::TEXT_2
        } else {
            Theme::TEXT_3
        };
        let label_galley = ui.fonts(|fonts| fonts.layout_no_wrap((*label).to_owned(), font.clone(), color));
        text_in_rect(&painter, part, &label_galley, Align2::CENTER_CENTER, color);
        x += widths[index];
    }
    clicked
}

// ---------- 搜索框 ----------

/// 深色凹底的搜索框，左侧放大镜，有内容时右侧出现清除按钮。
pub fn search_field(ui: &mut Ui, text: &mut String, width: f32, hint: &str) -> Response {
    let (outer, _) = ui.allocate_exact_size(vec2(width, Theme::BUTTON_H), Sense::hover());
    let has_text = !text.is_empty();
    {
        // Painter 借用着 Ui，底框和放大镜画完就放开它。
        let painter = ui.painter();
        painter.rect(
            outer,
            theme::ROUNDING_BUTTON,
            Theme::INPUT,
            theme::stroke(1.0, Theme::STROKE),
        );
        // 放大镜
        let lens = pos2(outer.left() + 16.0, outer.center().y - 1.0);
        painter.circle_stroke(lens, 4.5, theme::stroke(1.5, Theme::TEXT_3));
        painter.line_segment(
            [lens + vec2(3.4, 3.4), lens + vec2(7.2, 7.2)],
            theme::stroke(1.5, Theme::TEXT_3),
        );
    }

    let inner = Rect::from_min_max(
        pos2(outer.left() + 32.0, outer.top() + 3.0),
        pos2(
            outer.right() - if has_text { 32.0 } else { Theme::GAP },
            outer.bottom() - 3.0,
        ),
    );
    let edit = egui::TextEdit::singleline(text)
        .hint_text(hint)
        .frame(false)
        .desired_width(inner.width())
        .margin(vec2(0.0, 0.0))
        .vertical_align(egui::Align::Center)
        .font(egui::TextStyle::Body);
    let response = ui
        .allocate_new_ui(egui::UiBuilder::new().max_rect(inner), |ui| ui.add_sized(inner.size(), edit))
        .inner;

    let clear = if has_text {
        let clear_rect = Rect::from_center_size(pos2(outer.right() - 16.0, outer.center().y), vec2(20.0, 20.0));
        Some(ui.interact(clear_rect, ui.id().with("clear"), Sense::click()))
    } else {
        None
    };
    let painter = ui.painter();
    if let Some(clear) = clear {
        let clear_rect = Rect::from_center_size(pos2(outer.right() - 16.0, outer.center().y), vec2(20.0, 20.0));
        let color = if clear.hovered() { Theme::TEXT } else { Theme::TEXT_3 };
        let center = clear_rect.center();
        let arm = 3.6;
        for signs in [vec2(-1.0, -1.0), vec2(1.0, -1.0)] {
            painter.line_segment(
                [center + signs * arm, center - signs * arm],
                theme::stroke(1.6, color),
            );
        }
        if clear.clicked() {
            text.clear();
        }
    }
    if response.has_focus() {
        painter.rect_stroke(
            outer,
            theme::ROUNDING_BUTTON,
            theme::stroke(1.0, Theme::ACCENT),
        );
    }
    response
}

// ---------- 徽章、卡片、分隔线 ----------

/// 徽章的尺寸，先量再定位时用。
pub fn badge_size(ui: &Ui, text: &str) -> Vec2 {
    vec2(text_width(ui, text, theme::text(Theme::FONT_CAPTION)) + 12.0, 20.0)
}

/// 在指定矩形里画徽章。
pub fn badge_at(ui: &Ui, rect: Rect, text: &str, color: Color32) {
    if !ui.is_rect_visible(rect) {
        return;
    }
    let painter = ui.painter();
    painter.rect(
        rect,
        egui::Rounding::same(5.0),
        Theme::tint(color, 44),
        Stroke::NONE,
    );
    let label = galley(ui, text, theme::text(Theme::FONT_CAPTION), color);
    text_in_rect(&painter, rect, &label, Align2::CENTER_CENTER, color);
}

/// 小圆角标签：同色淡化做底，字用原色。
pub fn badge(ui: &mut Ui, text: &str, color: Color32) {
    let (rect, _) = ui.allocate_exact_size(badge_size(ui, text), Sense::hover());
    badge_at(ui, rect, text, color);
}

/// 卡片容器。
pub fn card<R>(ui: &mut Ui, add: impl FnOnce(&mut Ui) -> R) -> R {
    egui::Frame::none()
        .fill(Theme::CARD)
        .stroke(theme::stroke(1.0, Theme::STROKE))
        .rounding(theme::ROUNDING_CARD)
        .inner_margin(egui::Margin::same(Theme::PAD_CARD))
        .show(ui, add)
        .inner
}

pub fn hline(ui: &mut Ui) {
    let (rect, _) = ui.allocate_exact_size(vec2(ui.available_width(), 1.0), Sense::hover());
    if ui.is_rect_visible(rect) {
        ui.painter().rect_filled(rect, 0.0, Theme::DIVIDER);
    }
}

/// “键在左、值在右”的一行。
pub fn key_value(ui: &mut Ui, key: &str, value: &str, value_color: Color32) {
    let height = 24.0;
    let (rect, _) = ui.allocate_exact_size(vec2(ui.available_width(), height), Sense::hover());
    if !ui.is_rect_visible(rect) {
        return;
    }
    let painter = ui.painter();
    let key_galley = galley(ui, key, theme::text(Theme::FONT_BODY), Theme::TEXT_2);
    text_in_rect(&painter, rect, &key_galley, Align2::LEFT_CENTER, Theme::TEXT_2);
    let value_galley = galley(ui, value, theme::mono(Theme::FONT_BODY), value_color);
    text_in_rect(&painter, rect, &value_galley, Align2::RIGHT_CENTER, value_color);
}

/// 一条横贯的细线分隔的标题。
pub fn section_title(ui: &mut Ui, title: &str) {
    ui.add_space(Theme::GAP_SM);
    ui.label(
        egui::RichText::new(title)
            .size(Theme::FONT_CAPTION)
            .color(Theme::TEXT_3),
    );
    ui.add_space(Theme::GAP_XS);
}

/// 固定高度的一行，内容靠右排。
/// 不能直接把剩余区域交给靠右布局：那个区域一直延伸到底部，这一行会被撑得很高，把整张卡片拉长。
pub fn right_row<R>(ui: &mut Ui, height: f32, add: impl FnOnce(&mut Ui) -> R) -> R {
    let (row, _) = ui.allocate_exact_size(vec2(ui.available_width(), height), Sense::hover());
    ui.allocate_new_ui(
        egui::UiBuilder::new()
            .max_rect(row)
            .layout(egui::Layout::right_to_left(egui::Align::Center)),
        add,
    )
    .inner
}

/// 说明文字：12 号灰字。
pub fn caption(text: impl Into<String>) -> egui::Label {
    egui::Label::new(
        egui::RichText::new(text)
            .size(Theme::FONT_CAPTION)
            .color(Theme::TEXT_3),
    )
}

// ---------- 提示条 ----------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum BannerKind {
    Info,
    Warning,
    Danger,
}

/// 顶部提示条。右侧可以带一个按钮，返回它的 `Response`。
pub fn banner(ui: &mut Ui, kind: BannerKind, text: &str, action: Option<&str>) -> Option<Response> {
    let color = match kind {
        BannerKind::Info => Theme::ACCENT,
        BannerKind::Warning => Theme::WARN,
        BannerKind::Danger => Theme::DANGER,
    };
    let mut action_response = None;
    egui::Frame::none()
        .fill(Theme::tint(color, 22))
        .stroke(theme::stroke(1.0, Theme::tint(color, 80)))
        .rounding(theme::ROUNDING_BUTTON)
        .inner_margin(egui::Margin::symmetric(14.0, 10.0))
        .show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.horizontal(|ui| {
                ui.spacing_mut().item_spacing.x = 10.0;
                let (bar, _) = ui.allocate_exact_size(vec2(3.0, 16.0), Sense::hover());
                ui.painter().rect(bar, egui::Rounding::same(2.0), color, Stroke::NONE);
                ui.add(egui::Label::new(
                    egui::RichText::new(text)
                        .size(Theme::FONT_BODY)
                        .color(Theme::TEXT),
                ));
                if let Some(label) = action {
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        action_response = Some(button(ui, label, ButtonKind::Secondary));
                    });
                }
            });
        });
    action_response
}

// ---------- 展开箭头、转圈 ----------

/// 在指定位置画展开与收起的箭头。给整行可点的表头用。
pub fn chevron_at(painter: &Painter, rect: Rect, open: bool) {
    let center = rect.center();
    let points = if open {
        vec![
            center + vec2(-4.0, -2.0),
            center + vec2(0.0, 2.0),
            center + vec2(4.0, -2.0),
        ]
    } else {
        vec![
            center + vec2(-2.0, -4.0),
            center + vec2(2.0, 0.0),
            center + vec2(-2.0, 4.0),
        ]
    };
    painter.add(Shape::line(points, theme::path_stroke(1.6, Theme::TEXT_2)));
}

/// 开关。返回的 `Response` 在用户拨动它时 `changed()`。
pub fn switch(ui: &mut Ui, on: &mut bool) -> Response {
    let (rect, mut response) = ui.allocate_exact_size(vec2(40.0, 22.0), Sense::click());
    let track = Rect::from_center_size(rect.center(), vec2(36.0, 20.0));
    // 滑块滑到另一头用 150ms。
    let position = ui.ctx().animate_bool_with_time(response.id, *on, theme::anim_time(0.15));
    let fill = if *on { Theme::ACCENT } else { Theme::STROKE_STRONG };
    let hover_fill = if *on { Theme::ACCENT_HOVER } else { Theme::TEXT_3 };
    ui.painter().rect(
        track,
        egui::Rounding::same(10.0),
        if response.hovered() { hover_fill } else { fill },
        Stroke::NONE,
    );
    let knob_x = track.left() + 10.0 + (track.width() - 20.0) * position;
    let knob_color = if *on { Theme::ON_ACCENT } else { Theme::TEXT };
    ui.painter().circle_filled(pos2(knob_x, track.center().y), 7.0, knob_color);
    if response.clicked() {
        *on = !*on;
        response.mark_changed();
    }
    response
}

/// 排一段文字，超过 `max_width` 就在末尾截断加省略号。
pub fn galley_fitting(ui: &Ui, text: &str, font: FontId, color: Color32, max_width: f32) -> Arc<Galley> {
    let full = galley(ui, text, font.clone(), color);
    if full.size().x <= max_width {
        return full;
    }
    let chars: Vec<char> = text.chars().collect();
    let mut low = 0;
    let mut high = chars.len();
    while low < high {
        let middle = (low + high + 1) / 2;
        let candidate: String = chars[..middle].iter().collect::<String>() + "…";
        if text_width(ui, &candidate, font.clone()) <= max_width {
            low = middle;
        } else {
            high = middle - 1;
        }
    }
    let shortened: String = chars[..low].iter().collect::<String>() + "…";
    galley(ui, &shortened, font, color)
}

/// 正在工作的小转圈。会自己请求重绘。
pub fn spinner(ui: &mut Ui, size: f32) -> Response {
    let (rect, response) = ui.allocate_exact_size(vec2(size, size), Sense::hover());
    spinner_at(ui, rect);
    ui.ctx().request_repaint();
    response
}

/// 在指定位置画小转圈。给需要自己排版的地方用。
pub fn spinner_at(ui: &Ui, rect: Rect) {
    if !ui.is_rect_visible(rect) {
        return;
    }
    let time = ui.input(|input| input.time) as f32;
    let start = time * 4.0 % std::f32::consts::TAU;
    arc(
        ui.painter(),
        rect.center(),
        rect.width() / 2.0 - 1.5,
        2.0,
        start,
        std::f32::consts::TAU * 0.28,
        Theme::ACCENT,
        true,
    );
}

/// 关闭按钮：悬停时亮起一个圆底叉。
pub fn close_button(ui: &mut Ui) -> Response {
    let (rect, response) = ui.allocate_exact_size(vec2(28.0, 28.0), Sense::click());
    if ui.is_rect_visible(rect) {
        let painter = ui.painter();
        let hovered = response.hovered();
        if hovered {
            painter.rect(rect, egui::Rounding::same(8.0), Theme::HOVER, Stroke::NONE);
        }
        let color = if hovered { Theme::TEXT } else { Theme::TEXT_3 };
        let center = rect.center();
        for signs in [vec2(-1.0, -1.0), vec2(1.0, -1.0)] {
            painter.line_segment([center + signs * 4.0, center - signs * 4.0], theme::stroke(1.6, color));
        }
    }
    response
}

// ---------- 进度条 ----------

/// 6 像素高的进度条。
pub fn progress_bar(ui: &mut Ui, width: f32, fraction: f32) -> Response {
    let (rect, response) = ui.allocate_exact_size(vec2(width, 6.0), Sense::hover());
    if ui.is_rect_visible(rect) {
        let painter = ui.painter();
        painter.rect(rect, egui::Rounding::same(3.0), Theme::GAUGE_FREE, Stroke::NONE);
        let fill = fraction.clamp(0.0, 1.0);
        if fill > 0.0 {
            let filled = Rect::from_min_max(rect.min, pos2(rect.left() + rect.width() * fill, rect.bottom()));
            painter.rect(filled, egui::Rounding::same(3.0), Theme::ACCENT, Stroke::NONE);
        }
    }
    response
}

/// 不知道总量时用的进度条：一小段来回移动。
pub fn indeterminate_bar(ui: &mut Ui, width: f32) -> Response {
    let (rect, response) = ui.allocate_exact_size(vec2(width, 6.0), Sense::hover());
    if ui.is_rect_visible(rect) {
        let painter = ui.painter();
        painter.rect(rect, egui::Rounding::same(3.0), Theme::GAUGE_FREE, Stroke::NONE);
        let time = ui.input(|input| input.time) as f32;
        let mut phase = (time * 0.7) % 2.0;
        if phase > 1.0 {
            phase = 2.0 - phase;
        }
        let segment = rect.width() * 0.28;
        let x = rect.left() + (rect.width() - segment) * phase;
        painter.rect(
            Rect::from_min_max(pos2(x, rect.top()), pos2(x + segment, rect.bottom())),
            egui::Rounding::same(3.0),
            Theme::ACCENT,
            Stroke::NONE,
        );
    }
    ui.ctx().request_repaint();
    response
}

// ---------- 环形仪表 ----------

/// 环形仪表要画的三段。比例都是相对整块盘。
#[derive(Debug, Clone, Copy)]
pub struct Gauge {
    /// 已占用，含可释放的部分。
    pub used: f32,
    /// 其中可以释放的部分。
    pub free: f32,
    /// 可释放那一段的出场进度，0 到 1。
    pub free_progress: f32,
}

/// 环形仪表：轨道是可用空间，灰蓝是已占用，强调色是可释放。12 点方向起，顺时针。
pub fn ring_gauge(painter: &Painter, rect: Rect, gauge: Gauge) {
    let center = rect.center();
    let radius = rect.width().min(rect.height()) / 2.0 - 8.0;
    let width = 12.0;
    let start = -std::f32::consts::FRAC_PI_2;
    let tau = std::f32::consts::TAU;
    arc(painter, center, radius, width, start, tau, Theme::GAUGE_FREE, false);

    let progress = gauge.free_progress.clamp(0.0, 1.0);
    let used = gauge.used.clamp(0.0, 1.0);
    let free = gauge.free.clamp(0.0, used) * progress;
    // 可释放的那段再短也给一点看得见的长度（全周的 3%），否则几个 GB 挂在几百 GB 的盘上根本看不见。准确的数字写在环心。
    // 但一项都没勾时不画，不能凭空留一条弧。
    let free_drawn = if free > 0.0 { free.max(0.03 * progress) } else { 0.0 };
    let fixed = (used - free).max(0.0) - (free_drawn - free);
    let fixed = fixed.max(0.0);
    arc(painter, center, radius, width, start, tau * fixed, Theme::GAUGE_USED, false);
    arc(
        painter,
        center,
        radius,
        width,
        start + tau * fixed,
        tau * free_drawn,
        Theme::ACCENT,
        true,
    );
}

/// 沿圆周采样画一段弧。egui 0.29 的描边没有圆头，想要圆头就在两端各补一个小圆。
fn arc(painter: &Painter, center: Pos2, radius: f32, width: f32, start: f32, sweep: f32, color: Color32, round_caps: bool) {
    if sweep <= 0.0005 {
        return;
    }
    let steps = ((sweep / std::f32::consts::TAU) * 120.0).ceil().max(2.0) as usize;
    let points = (0..=steps)
        .map(|step| {
            let angle = start + sweep * step as f32 / steps as f32;
            center + vec2(angle.cos(), angle.sin()) * radius
        })
        .collect();
    painter.add(Shape::line(points, theme::path_stroke(width, color)));
    if round_caps {
        for angle in [start, start + sweep] {
            painter.circle_filled(center + vec2(angle.cos(), angle.sin()) * radius, width / 2.0, color);
        }
    }
}

/// 品牌标记：强调色圆角方块里一枚深色圆环。
pub fn logo_mark(ui: &mut Ui, size: f32) {
    let (rect, _) = ui.allocate_exact_size(vec2(size, size), Sense::hover());
    if !ui.is_rect_visible(rect) {
        return;
    }
    let painter = ui.painter();
    painter.rect(
        rect,
        egui::Rounding::same(size * 0.28),
        Theme::ACCENT,
        Stroke::NONE,
    );
    painter.circle_stroke(
        rect.center(),
        size * 0.22,
        theme::stroke(size * 0.11, Theme::ON_ACCENT),
    );
}

/// 状态小圆点。
pub fn dot(painter: &Painter, center: Pos2, radius: f32, color: Color32) {
    painter.circle_filled(center, radius, color);
}
