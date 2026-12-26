//! 两个模态对话框：清理前确认、清理后汇报。
//!
//! 自己画而不用 egui 的窗口，是为了统一深色卡片、圆角和投影，并且把落在遮罩上的点击挡住，不穿透到底下的列表。

use egui::{Align2, Id, Margin, Order, Rect, RichText, pos2, vec2};
use cleanx_model::{format_count, format_elapsed, format_size, DeleteMode, ItemStatus};

use super::App;
use crate::app::list::{right_text, status_chip};
use crate::theme::{self, Theme};
use crate::widgets as w;

/// 居中的模态框：先压暗并挡住后面的界面，再浮出一张卡片。
fn modal(
    app: &mut App,
    ctx: &egui::Context,
    id: &'static str,
    width: f32,
    body: impl FnOnce(&mut App, &mut egui::Ui),
) {
    let screen = ctx.screen_rect();
    egui::Area::new(Id::new((id, "dim")))
        .order(Order::Middle)
        .fixed_pos(screen.min)
        .interactable(true)
        .show(ctx, |ui| {
            let (rect, _) = ui.allocate_exact_size(screen.size(), egui::Sense::click());
            ui.painter().rect_filled(rect, 0.0, Theme::OVERLAY);
        });
    egui::Area::new(Id::new(id))
        .order(Order::Foreground)
        .fixed_pos(screen.center())
        .pivot(Align2::CENTER_CENTER)
        .interactable(true)
        .show(ctx, |ui| {
            let shown = ctx.animate_bool_with_time(
                Id::new((id, "shown")),
                true,
                theme::anim_time(theme::DUR_MID),
            );
            ui.set_opacity(shown);
            ui.set_width(width);
            ui.set_max_height(screen.height() - 96.0);
            egui::Frame::none()
                .fill(Theme::DIALOG)
                .stroke(theme::stroke(1.0, Theme::STROKE_STRONG))
                .rounding(theme::ROUNDING_DIALOG)
                .inner_margin(Margin::same(24.0))
                .shadow(egui::epaint::Shadow {
                    offset: egui::vec2(0.0, 24.0),
                    blur: 48.0,
                    spread: 4.0,
                    color: egui::Color32::from_black_alpha(150),
                })
                .show(ui, |ui| body(app, ui));
        });
}

/// 确认对话框要用的数字。进对话框之前一次算好，免得一边画一边翻报告。
struct ConfirmData {
    ids: Vec<String>,
    count: usize,
    files: u64,
    size: u64,
    safe: u64,
    warn: u64,
    danger: u64,
    danger_names: Vec<String>,
    discovered: usize,
}

impl App {
    pub(crate) fn frame_dialogs(&mut self, ctx: &egui::Context) {
        if self.show_confirm {
            let data = self.confirm_data();
            modal(self, ctx, "confirm", 560.0, |app, ui| app.confirm_body(ui, &data));
        }
        if self.show_done {
            if let Some(report) = self.clean_report.clone() {
                modal(self, ctx, "done", 640.0, |app, ui| app.done_body(ui, &report));
            }
        }
    }

    fn confirm_data(&self) -> ConfirmData {
        let ids = self.selected_ids();
        let mut data = ConfirmData {
            count: 0,
            files: 0,
            size: 0,
            safe: 0,
            warn: 0,
            danger: 0,
            danger_names: Vec::new(),
            discovered: 0,
            ids: Vec::new(),
        };
        if let Some(report) = self.report() {
            for id in &ids {
                let Some(stat) = report.find(id) else { continue };
                data.count += 1;
                data.files += stat.file_count;
                data.size += stat.size;
                match stat.risk {
                    cleanx_model::RiskLevel::Safe => data.safe += stat.size,
                    cleanx_model::RiskLevel::Warn => data.warn += stat.size,
                    cleanx_model::RiskLevel::Danger => {
                        data.danger += stat.size;
                        data.danger_names.push(stat.name.clone());
                    }
                }
                if stat.rule_id.starts_with("auto:") {
                    data.discovered += 1;
                }
            }
        }
        data.ids = ids;
        data
    }

    fn confirm_body(&mut self, ui: &mut egui::Ui, data: &ConfirmData) {
        let preview = self.settings.preview_mode;
        ui.label(RichText::new(if preview { "确认预览" } else { "确认清理" })
                .size(Theme::FONT_TITLE)
                .font(theme::heading(Theme::FONT_TITLE))
                .color(Theme::TEXT),
        );
        ui.add_space(Theme::GAP_SM);
        ui.label(RichText::new(format!(
                "将处理 {} 项、共 {} 个文件，预计释放 {}。",
                data.count,
                format_count(data.files),
                format_size(data.size)
            ))
            .size(Theme::FONT_BODY)
            .color(Theme::TEXT_2),
        );
        ui.add_space(Theme::GAP);
        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = Theme::GAP_SM;
            for (label, size, color) in [
                ("安全", data.safe, Theme::SUCCESS),
                ("需注意", data.warn, Theme::WARN),
                ("高风险", data.danger, Theme::DANGER),
            ] {
                stat_tile(ui, label, size, color);
            }
        });

        if !data.danger_names.is_empty() {
            ui.add_space(Theme::GAP);
            w::banner(
                ui,
                w::BannerKind::Danger,
                &format!("其中有 {} 项高风险，删掉之后可能找不回来", data.danger_names.len()),
                None,
            );
            for name in data.danger_names.iter().take(4) {
                ui.add(w::caption(format!("· {name}")));
            }
            if data.danger_names.len() > 4 {
                ui.add(w::caption(format!("……另有 {} 项", data.danger_names.len() - 4)));
            }
        }

        if data.discovered > 0 {
            ui.add_space(Theme::GAP);
            ui.add(
                egui::Label::new(
                    RichText::new(format!(
                        "其中 {} 项是自动识别出的缓存，不在规则清单里。动手之前会逐个再核对一遍目录内容，对不上的会跳过。",
                        data.discovered
                    ))
                    .size(Theme::FONT_SMALL)
                    .color(Theme::TEXT_2),
                )
                .wrap(),
            );
        }

        ui.add_space(Theme::GAP);
        w::section_title(ui, "删除方式");
        let mut mode = self.confirm_mode;
        ui.horizontal(|ui| {
            let options: [(&str, DeleteMode); 2] = [
                ("移到回收站", DeleteMode::RecycleBin),
                ("永久删除", DeleteMode::Permanent),
            ];
            if let Some(picked) = w::segmented(ui, "delete-mode", &options, mode) {
                mode = picked;
            }
        });
        if mode != self.confirm_mode {
            self.confirm_mode = mode;
            self.settings.delete_mode = mode;
            self.settings_changed();
        }
        ui.add_space(Theme::GAP_XS);
        let note = if mode == DeleteMode::RecycleBin {
            (
                "移到回收站的文件还能找回。回收站放不下时会如实报错，不会改成直接删除。".to_string(),
                Theme::TEXT_3,
            )
        } else {
            ("直接删除，找不回来。".to_string(), Theme::DANGER)
        };
        ui.add(
            egui::Label::new(
                RichText::new(&note.0)
                    .size(Theme::FONT_CAPTION)
                    .color(note.1),
            )
            .wrap(),
        );
        if preview {
            ui.add_space(Theme::GAP_SM);
            ui.add(w::caption("预览模式已开启：这次只演算能释放多少，不会真的删除。"));
        }

        ui.add_space(Theme::GAP + Theme::GAP_XS);
        w::right_row(ui, Theme::BUTTON_H, |ui| {
            let label = if preview { "开始预览" } else { "确认清理" };
            // 选了永久删除，确认按钮换成红色，和上面那句提醒对得上。
            let kind = if mode == DeleteMode::Permanent && !preview {
                w::ButtonKind::Danger
            } else {
                w::ButtonKind::Primary
            };
            if w::button(ui, label, kind).clicked() {
                let ids = data.ids.clone();
                self.begin_clean(ids);
            }
            if w::button(ui, "取消", w::ButtonKind::Secondary).clicked() {
                self.show_confirm = false;
            }
        });
    }

    fn done_body(&mut self, ui: &mut egui::Ui, report: &cleanx_model::CleanReport) {
        let preview = report.dry_run;
        let freed = report.bytes_freed();
        let delta = report.disk_free_delta();
        ui.label(RichText::new(if preview { "预览完成" } else { "清理完成" })
                .size(Theme::FONT_TITLE)
                .font(theme::heading(Theme::FONT_TITLE))
                .color(Theme::TEXT),
        );
        ui.add_space(Theme::GAP_XS);
        ui.label(RichText::new(if preview {
                format!("预计可以释放 {}", format_size(freed))
            } else {
                format!("已释放 {}", format_size(freed))
            })
            .size(Theme::FONT_DISPLAY)
            .font(theme::heading(Theme::FONT_DISPLAY))
            .color(Theme::ACCENT),
        );
        ui.add_space(Theme::GAP_SM);
        ui.label(RichText::new(format!(
                "删除 {} 个文件 · 耗时 {}",
                format_count(report.files_deleted()),
                format_elapsed(report.elapsed)
            ))
            .size(Theme::FONT_BODY)
            .color(Theme::TEXT_2),
        );
        if !preview {
            let delta_text = if delta >= 0 {
                format!("+{}", format_size(delta as u64))
            } else {
                format!("-{}", format_size((-delta) as u64))
            };
            ui.add(w::caption(format!("磁盘可用空间 {delta_text}")));
            // 两边差得太多时提醒一句，免得用户以为统计错了。
            let mismatch = (delta as f64 - freed as f64).abs() > freed.max(1) as f64 * 0.2;
            if mismatch {
                ui.add(w::caption("回收站里的东西还占着空间，或者别的程序同时写了文件；以磁盘的实际变化为准。"));
            }
        }
        ui.add_space(Theme::GAP);

        let count = |status: ItemStatus| report.items.iter().filter(|item| item.status == status).count();
        // 徽章可能有七八个，一行放不下就自动折到下一行，不能伸出对话框。
        ui.horizontal_wrapped(|ui| {
            ui.spacing_mut().item_spacing = egui::vec2(Theme::GAP_SM, Theme::GAP_XS);
            let preview_count = count(ItemStatus::DryRun);
            if preview_count > 0 {
                w::badge(ui, &format!("预览 {preview_count}"), Theme::ACCENT);
            }
            let cleaned = count(ItemStatus::Cleaned);
            if cleaned > 0 {
                w::badge(ui, &format!("完成 {cleaned}"), Theme::SUCCESS);
            }
            let partial = count(ItemStatus::Partial);
            if partial > 0 {
                w::badge(ui, &format!("部分完成 {partial}"), Theme::WARN);
            }
            let skipped = count(ItemStatus::Skipped);
            if skipped > 0 {
                w::badge(ui, &format!("已跳过 {skipped}"), Theme::TEXT_3);
            }
            let failed = count(ItemStatus::Failed);
            if failed > 0 {
                w::badge(ui, &format!("失败 {failed}"), Theme::DANGER);
            }
            if report.files_locked() > 0 {
                w::badge(ui, &format!("被占用 {} 个", format_count(report.files_locked())), Theme::WARN);
            }
            if report.files_kept() > 0 {
                w::badge(ui, &format!("刻意保留 {} 个", format_count(report.files_kept())), Theme::TEXT_3);
            }
        });
        if report.cancelled {
            ui.add_space(Theme::GAP_SM);
            ui.add(w::caption("清理被取消了，后面的条目没有处理。"));
        }

        ui.add_space(Theme::GAP);
        w::section_title(ui, "逐项结果");
        egui::ScrollArea::vertical()
            .max_height(260.0)
            .auto_shrink([false, false])
            .show(ui, |ui| {
                ui.spacing_mut().item_spacing.y = 0.0;
                for item in &report.items {
                    let (label, color) = status_chip(item);
                    let show_note = !matches!(item.status, ItemStatus::Cleaned | ItemStatus::DryRun);
                    let note = if show_note { item.notes.first().cloned().unwrap_or_default() } else { String::new() };
                    let height = if note.is_empty() { 32.0 } else { 48.0 };
                    let (rect, _) = ui.allocate_exact_size(vec2(ui.available_width(), height), egui::Sense::hover());
                    if !ui.is_rect_visible(rect) {
                        continue;
                    }
                    let badge = w::badge_size(ui, &label);
                    let badge_rect = Rect::from_center_size(
                        pos2(rect.left() + badge.x / 2.0, rect.top() + 16.0),
                        badge,
                    );
                    w::badge_at(ui, badge_rect, &label, color);
                    let (next, _) = right_text(
                        ui,
                        rect.right(),
                        rect.top() + 16.0,
                        &format_size(item.bytes_freed),
                        theme::mono(Theme::FONT_SMALL),
                        Theme::TEXT,
                    );
                    let name = w::galley_fitting(
                        ui,
                        &item.name,
                        theme::text(Theme::FONT_BODY),
                        Theme::TEXT,
                        (next - rect.left() - badge.x.max(84.0) - Theme::GAP).max(40.0),
                    );
                    ui.painter().galley(pos2(rect.left() + badge.x.max(84.0) + Theme::GAP, rect.top() + 8.0), name, Theme::TEXT);
                    if !note.is_empty() {
                        let note_galley = w::galley_fitting(
                            ui,
                            &note,
                            theme::text(Theme::FONT_CAPTION),
                            Theme::TEXT_3,
                            (rect.width() - badge.x.max(84.0) - Theme::GAP).max(40.0),
                        );
                        ui.painter().galley(
                            pos2(rect.left() + badge.x.max(84.0) + Theme::GAP, rect.top() + 28.0),
                            note_galley,
                            Theme::TEXT_3,
                        );
                    }
                }
            });

        ui.add_space(Theme::GAP + Theme::GAP_XS);
        w::right_row(ui, Theme::BUTTON_H, |ui| {
            if w::button(ui, "重新扫描", w::ButtonKind::Primary).clicked() {
                self.close_done();
                self.begin_scan();
            }
            if w::button(ui, "返回列表", w::ButtonKind::Secondary).clicked() {
                self.close_done();
            }
        });
        // 打开日志放在左侧，和两个主操作分开。
        if !self.is_demo() {
            if let Some(dir) = cleanx_core::audit_log_dir() {
                if dir.exists() && w::button(ui, "打开清理日志", w::ButtonKind::Quiet).clicked() {
                    self.open_in_explorer(&dir);
                }
            }
        }
    }
}

/// 风险小计用的小块。
fn stat_tile(ui: &mut egui::Ui, label: &str, size: u64, color: egui::Color32) {
    egui::Frame::none()
        .fill(Theme::tint(color, 18))
        .stroke(theme::stroke(1.0, Theme::tint(color, 72)))
        .rounding(theme::ROUNDING_BUTTON)
        .inner_margin(Margin::symmetric(14.0, 10.0))
        .show(ui, |ui| {
            ui.vertical(|ui| {
                ui.spacing_mut().item_spacing.y = 2.0;
                // 标签用这种风险自己的颜色：灰色的小字压在同色淡底上几乎看不清。
                ui.label(RichText::new(label).size(Theme::FONT_CAPTION).color(color));
                ui.label(RichText::new(format_size(size))
                        .size(Theme::FONT_SUBTITLE)
                        .font(theme::mono(Theme::FONT_SUBTITLE))
                        .color(Theme::TEXT),
                );
            });
        });
    ui.add_space(Theme::GAP_SM);
}
