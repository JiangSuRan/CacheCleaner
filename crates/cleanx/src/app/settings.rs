//! 设置页。改动自动保存。

use std::path::PathBuf;

use egui::{Align, Layout, Rect, RichText, pos2, vec2};
use cleanx_model::DeleteMode;

use super::App;
use crate::theme::{self, Theme};
use crate::widgets as w;

impl App {
    pub(crate) fn settings_page(&mut self, ui: &mut egui::Ui) {
        egui::ScrollArea::vertical()
            .auto_shrink([false, false])
            .show(ui, |ui| {
                ui.set_max_width(680.0);
                ui.label(RichText::new("设置")
                        .size(Theme::FONT_TITLE)
                        .font(theme::heading(Theme::FONT_TITLE))
                        .color(Theme::TEXT),
                );
                let note = if self.is_demo() {
                    "演示模式下不会保存".to_string()
                } else {
                    format!("改动自动保存到 {}", cleanx_model::Settings::path().display())
                };
                ui.add(w::caption(&note));
                ui.add_space(Theme::GAP);

                w::card(ui, |ui| {
                    ui.set_min_width(ui.available_width());
                    card_title(ui, "清理");
                    toggle_row(
                        ui,
                        "预览模式",
                        "只演算能释放多少空间，不真的删除",
                        &mut self.settings.preview_mode,
                    );
                    toggle_row(
                        ui,
                        "清理前确认",
                        "点“开始清理”之后先弹出一个确认框，列清楚要删什么",
                        &mut self.settings.confirm_before_clean,
                    );
                    option_row(
                        ui,
                        "缺省删除方式",
                        "确认框里每次都还能改",
                        |ui| {
                            let options: [(&str, DeleteMode); 2] = [
                                ("移到回收站", DeleteMode::RecycleBin),
                                ("永久删除", DeleteMode::Permanent),
                            ];
                            if let Some(mode) = w::segmented(ui, "default-mode", &options, self.settings.delete_mode) {
                                self.settings.delete_mode = mode;
                            }
                        },
                    );
                });
                ui.add_space(Theme::GAP);

                w::card(ui, |ui| {
                    ui.set_min_width(ui.available_width());
                    card_title(ui, "扫描与列表");
                    option_row(ui, "临时文件保留天数", "最近这些天里改动过的临时文件不会动", |ui| {
                        ui.add(
                            egui::DragValue::new(&mut self.settings.temp_retention_days)
                                .range(0..=365)
                                .suffix(" 天"),
                        );
                    });
                    option_row(ui, "扫描并行度", "0 表示自动，最多 8 个线程", |ui| {
                        ui.add(
                            egui::DragValue::new(&mut self.settings.scan_threads)
                                .range(0..=8)
                                .suffix(" 线程"),
                        );
                    });
                    toggle_row(
                        ui,
                        "显示仅报告的条目",
                        "这些只统计体积，永远不清理",
                        &mut self.settings.show_report_only,
                    );
                });
                ui.add_space(Theme::GAP);

                w::card(ui, |ui| {
                    ui.set_min_width(ui.available_width());
                    card_title(ui, "界面");
                    toggle_row(ui, "减少动效", "关掉数字滚动和滑块过渡", &mut self.settings.reduce_motion);
                });
                ui.add_space(Theme::GAP);

                w::card(ui, |ui| {
                    ui.set_min_width(ui.available_width());
                    card_title(ui, "排除路径");
                    ui.add(w::caption(
                        "这些目录和它们下面的一切都不会被扫描，也不会被清理。",
                    ));
                    ui.add_space(Theme::GAP_SM);
                    let mut remove = None;
                    for (index, path) in self.settings.excluded_paths.iter().enumerate() {
                        ui.horizontal(|ui| {
                            ui.spacing_mut().item_spacing.x = Theme::GAP_SM;
                            ui.label(RichText::new(path.display().to_string())
                                    .size(Theme::FONT_SMALL)
                                    .font(egui::FontId::monospace(Theme::FONT_SMALL))
                                    .color(Theme::TEXT_2),
                            );
                            if w::button(ui, "移除", w::ButtonKind::Quiet).clicked() {
                                remove = Some(index);
                            }
                        });
                    }
                    if let Some(index) = remove {
                        self.settings.excluded_paths.remove(index);
                    }
                    ui.horizontal(|ui| {
                        ui.spacing_mut().item_spacing.x = Theme::GAP_SM;
                        let response = ui.add(
                            egui::TextEdit::singleline(&mut self.exclude_input)
                                .hint_text(r"填一个目录，比如 C:\Projects")
                                .desired_width(360.0),
                        );
                        let enter = response.lost_focus()
                            && ui.input(|input| input.key_pressed(egui::Key::Enter));
                        if (w::button(ui, "添加", w::ButtonKind::Secondary).clicked() || enter)
                            && !self.exclude_input.trim().is_empty()
                        {
                            let path = PathBuf::from(self.exclude_input.trim());
                            if !self.settings.excluded_paths.iter().any(|existing| existing == &path) {
                                self.settings.excluded_paths.push(path);
                            }
                            self.exclude_input.clear();
                        }
                    });
                });
                ui.add_space(Theme::GAP);
            });
        self.settings_changed();
    }
}

fn card_title(ui: &mut egui::Ui, text: &str) {
    ui.label(RichText::new(text)
            .size(Theme::FONT_BODY)
            .font(theme::heading(Theme::FONT_BODY))
            .color(Theme::TEXT),
    );
    ui.add_space(Theme::GAP_XS);
}

/// 一行设置：左边是名称和说明，右边是一个开关。点文字也能拨动。
fn toggle_row(ui: &mut egui::Ui, label: &str, description: &str, value: &mut bool) {
    let (rect, _) = ui.allocate_exact_size(vec2(ui.available_width(), 48.0), egui::Sense::hover());
    let text_rect = Rect::from_min_max(rect.min, pos2(rect.right() - 64.0, rect.bottom()));
    let hit = ui.interact(text_rect, ui.id().with(label), egui::Sense::click());
    if hit.clicked() {
        *value = !*value;
    }
    if hit.hovered() {
        ui.painter().rect(
            rect,
            egui::Rounding::same(8.0),
            Theme::HOVER,
            egui::Stroke::NONE,
        );
    }
    ui.allocate_new_ui(egui::UiBuilder::new().max_rect(text_rect), |ui| {
        ui.vertical(|ui| {
            ui.spacing_mut().item_spacing.y = 0.0;
            ui.label(RichText::new(label).size(Theme::FONT_BODY).color(Theme::TEXT));
            ui.add(w::caption(description));
        });
    });
    let switch_rect = Rect::from_center_size(pos2(rect.right() - 22.0, rect.center().y), vec2(40.0, 22.0));
    ui.allocate_new_ui(egui::UiBuilder::new().max_rect(switch_rect), |ui| {
        w::switch(ui, value);
    });
    ui.add_space(Theme::GAP_SM);
}

/// 一行设置：左边是名称和说明，右边是调用方自己画的控件。
fn option_row(ui: &mut egui::Ui, label: &str, description: &str, control: impl FnOnce(&mut egui::Ui)) {
    let (rect, _) = ui.allocate_exact_size(vec2(ui.available_width(), 48.0), egui::Sense::hover());
    let text_rect = Rect::from_min_max(rect.min, pos2(rect.right() - 220.0, rect.bottom()));
    ui.allocate_new_ui(egui::UiBuilder::new().max_rect(text_rect), |ui| {
        ui.vertical(|ui| {
            ui.spacing_mut().item_spacing.y = 0.0;
            ui.label(RichText::new(label).size(Theme::FONT_BODY).color(Theme::TEXT));
            ui.add(w::caption(description));
        });
    });
    let control_rect = Rect::from_min_max(pos2(rect.right() - 216.0, rect.top()), rect.max);
    ui.allocate_new_ui(egui::UiBuilder::new().max_rect(control_rect), |ui| {
        ui.with_layout(Layout::right_to_left(Align::Center), control);
    });
    ui.add_space(Theme::GAP_SM);
}
