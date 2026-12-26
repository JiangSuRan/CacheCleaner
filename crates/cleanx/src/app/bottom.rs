//! 底部操作条：左边是当前状态和进度，右边是这一步能做的事。一屏只有一两个按钮，不让人挑花眼。

use egui::{Align, Layout, Rect, RichText, Sense, pos2, vec2};
use cleanx_model::format_size;

use super::{App, UiState};
use crate::theme::{self, Theme};
use crate::widgets as w;

impl App {
    pub(crate) fn frame_bottom(&mut self, ctx: &egui::Context) {
        egui::TopBottomPanel::bottom("bottom_bar")
            .exact_height(Theme::BOTTOM_BAR_H)
            .resizable(false)
            .frame(
                egui::Frame::none()
                    .fill(Theme::PANEL)
                    .inner_margin(egui::Margin::symmetric(Theme::MARGIN_WINDOW, 0.0)),
            )
            .show(ctx, |ui| self.bottom_body(ui));
    }

    fn bottom_body(&mut self, ui: &mut egui::Ui) {
        let (rect, _) = ui.allocate_exact_size(vec2(ui.available_width(), Theme::BOTTOM_BAR_H), Sense::hover());
        let middle = rect.center().x;
        // 左右两半各占一半宽度，内容分别靠左、靠右。
        let left = Rect::from_min_max(rect.min, pos2(middle, rect.max.y));
        let right = Rect::from_min_max(pos2(middle, rect.min.y), rect.max);
        ui.allocate_new_ui(egui::UiBuilder::new().max_rect(left), |ui| {
            ui.horizontal_centered(|ui| self.bottom_left(ui));
        });
        ui.allocate_new_ui(egui::UiBuilder::new().max_rect(right), |ui| {
            ui.with_layout(Layout::right_to_left(Align::Center), |ui| self.bottom_right(ui));
        });
    }

    fn bottom_left(&mut self, ui: &mut egui::Ui) {
        ui.spacing_mut().item_spacing.x = Theme::GAP;
        if self.show_settings {
            ui.label(RichText::new("设置").size(Theme::FONT_BODY).color(Theme::TEXT));
            if self.is_demo() {
                ui.add(w::caption("演示模式下不会保存"));
            } else {
                ui.add(w::caption("改动会自动保存"));
            }
            return;
        }
        match self.state {
            UiState::Idle => {
                status_dot(ui, Theme::SUCCESS);
                ui.label(RichText::new("就绪").size(Theme::FONT_BODY).color(Theme::TEXT));
                ui.add(w::caption("扫描是只读的，不会改动任何文件"));
            }
            UiState::Scanning => {
                let total = self.scan_total;
                let done = self.scanning.len();
                if total > 0 {
                    w::progress_bar(ui, 220.0, done as f32 / total as f32);
                } else {
                    w::indeterminate_bar(ui, 220.0);
                }
                ui.label(RichText::new(format!("{done} / {total}"))
                        .size(Theme::FONT_BODY)
                        .font(theme::mono(Theme::FONT_BODY))
                        .color(Theme::TEXT),
                );
                ui.add(w::caption("项"));
                let current = self.scan_current.display().to_string();
                if !current.is_empty() {
                    ui.add(w::caption(w::elide(&current, 48)));
                }
            }
            UiState::Results => {
                let count = self.selected_count();
                let selected = self.selected_size();
                let releasable = self.report().map(|report| report.selectable_size()).unwrap_or(0);
                ui.label(RichText::new("已选").size(Theme::FONT_BODY).color(Theme::TEXT_2));
                ui.label(RichText::new(format_size(selected))
                        .size(Theme::FONT_BODY)
                        .font(theme::mono(Theme::FONT_BODY))
                        .color(if count == 0 { Theme::TEXT_3 } else { Theme::TEXT }),
                );
                ui.add(w::caption(format!("· {count} 项")));
                ui.add(w::caption(format!("共可清理 {}", format_size(releasable))));
            }
            UiState::Cleaning => {
                let fraction = self.clean_fraction();
                w::progress_bar(ui, 220.0, fraction);
                ui.label(RichText::new(format!("{}%", (fraction * 100.0) as i64))
                        .size(Theme::FONT_BODY)
                        .font(theme::mono(Theme::FONT_BODY))
                        .color(Theme::TEXT),
                );
                let name = self
                    .clean_current
                    .as_ref()
                    .and_then(|id| {
                        self.report()
                            .and_then(|report| report.find(id))
                            .map(|stat| stat.name.clone())
                    })
                    .unwrap_or_default();
                let verb = if self.settings.preview_mode { "正在预览" } else { "正在清理" };
                ui.add(w::caption(if name.is_empty() {
                    verb.to_string()
                } else {
                    format!("{verb} {name}")
                }));
            }
            UiState::Done => {
                let freed = self.clean_report.as_ref().map(|report| report.bytes_freed()).unwrap_or(0);
                status_dot(ui, Theme::SUCCESS);
                ui.label(RichText::new(format_size(freed))
                        .size(Theme::FONT_BODY)
                        .font(theme::mono(Theme::FONT_BODY))
                        .color(Theme::TEXT),
                );
                ui.add(w::caption("已释放。列表里的数字是清理之前的"));
            }
        }
    }

    fn bottom_right(&mut self, ui: &mut egui::Ui) {
        ui.spacing_mut().item_spacing.x = Theme::GAP;
        if self.show_settings {
            if w::button(ui, "返回清理列表", w::ButtonKind::Primary).clicked() {
                self.show_settings = false;
            }
            return;
        }
        match self.state {
            UiState::Idle => {
                if w::button(ui, "开始扫描", w::ButtonKind::Primary).clicked() {
                    self.begin_scan();
                }
            }
            UiState::Scanning => {
                if w::button(ui, "取消", w::ButtonKind::Secondary).clicked() {
                    self.cancel_running();
                }
            }
            UiState::Results => {
                let preview = self.settings.preview_mode;
                let enabled = self.selected_count() > 0;
                let label = if preview { "预览清理" } else { "开始清理" };
                if w::button_enabled(ui, label, w::ButtonKind::Primary, enabled).clicked() {
                    self.request_clean();
                }
                if w::button(ui, "重新扫描", w::ButtonKind::Secondary).clicked() {
                    self.begin_scan();
                }
            }
            UiState::Cleaning => {
                if w::button(ui, "取消", w::ButtonKind::Secondary).clicked() {
                    self.cancel_running();
                }
            }
            UiState::Done => {
                if w::button(ui, "重新扫描", w::ButtonKind::Primary).clicked() {
                    self.close_done();
                    self.begin_scan();
                }
                if w::button(ui, "返回列表", w::ButtonKind::Secondary).clicked() {
                    self.close_done();
                }
            }
        }
    }
}

fn status_dot(ui: &mut egui::Ui, color: egui::Color32) {
    let (rect, _) = ui.allocate_exact_size(vec2(10.0, 10.0), Sense::hover());
    w::dot(ui.painter(), rect.center(), 4.0, color);
}
