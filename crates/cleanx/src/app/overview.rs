//! 左栏：品牌、磁盘仪表、容量、本次扫描摘要、设置入口。

use egui::{Align, Layout, Margin, Rect, RichText, Sense, pos2, vec2};
use cleanx_model::{format_elapsed, format_size};

use super::{App, UiState, DISCOVERED_CATEGORY};
use crate::theme::{self, Theme};
use crate::widgets as w;

impl App {
    pub(crate) fn frame_overview(&mut self, ctx: &egui::Context, narrow: bool) {
        let width = if narrow { Theme::SIDE_W_NARROW } else { Theme::SIDE_W };
        egui::SidePanel::left("overview")
            .exact_width(width)
            .resizable(false)
            .frame(
                egui::Frame::none()
                    .fill(Theme::PANEL)
                    .inner_margin(Margin::symmetric(
                        Theme::MARGIN_PANEL,
                        Theme::MARGIN_PANEL,
                    )),
            )
            .show(ctx, |ui| self.overview_body(ui, narrow));
    }

    fn overview_body(&mut self, ui: &mut egui::Ui, narrow: bool) {
        // 底部入口的高度先留出来。上面的内容放不下时在它自己那块区域里滚动，按钮不会压住卡片。
        let show_log = !self.is_demo() && cleanx_core::audit_log_dir().is_some_and(|dir| dir.exists());
        let bottom = Theme::BUTTON_H + if show_log { Theme::GAP_SM + Theme::BUTTON_H } else { 0.0 };
        let full = ui.available_rect_before_wrap();
        let top = Rect::from_min_max(full.min, pos2(full.right(), full.bottom() - bottom - Theme::GAP));
        ui.allocate_new_ui(
            egui::UiBuilder::new()
                .max_rect(top)
                .layout(Layout::top_down(Align::Min)),
            |ui| {
                egui::ScrollArea::vertical()
                    .id_salt("overview-scroll")
                    .auto_shrink([false, false])
                    .show(ui, |ui| self.overview_content(ui, narrow));
            },
        );

        // 底部的入口
        ui.with_layout(Layout::bottom_up(Align::Min), |ui| {
            ui.add_space(Theme::GAP_XS);
            let width = ui.available_width();
            if w::button_sized(
                ui,
                if self.show_settings { "返回清理列表" } else { "设置" },
                w::ButtonKind::Secondary,
                true,
                width,
            )
            .clicked()
            {
                self.show_settings = !self.show_settings;
            }
            if show_log {
                if let Some(dir) = cleanx_core::audit_log_dir() {
                    ui.add_space(Theme::GAP_SM);
                    if w::button_sized(ui, "打开清理日志", w::ButtonKind::Quiet, true, width).clicked() {
                        self.open_in_explorer(&dir);
                    }
                }
            }
        });
    }

    fn overview_content(&mut self, ui: &mut egui::Ui, narrow: bool) {
        // 品牌行
        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = 10.0;
            w::logo_mark(ui, if narrow { 24.0 } else { 28.0 });
            ui.label(RichText::new("CleanX")
                    .size(Theme::FONT_TITLE)
                    .font(theme::heading(Theme::FONT_TITLE))
                    .color(Theme::TEXT),
            );
        });
        let mut tags: Vec<(&str, egui::Color32)> = Vec::new();
        if self.is_demo() {
            tags.push(("演示数据", Theme::WARN));
        }
        if self.is_elevated() {
            tags.push(("管理员", Theme::SUCCESS));
        }
        if !tags.is_empty() {
            ui.add_space(Theme::GAP_XS);
            ui.horizontal(|ui| {
                ui.spacing_mut().item_spacing.x = Theme::GAP_SM;
                for (text, color) in tags {
                    w::badge(ui, text, color);
                }
            });
        }
        ui.add_space(Theme::GAP);

        self.gauge(ui, narrow);
        if !narrow {
            ui.add_space(Theme::GAP_XS);
            self.legend(ui);
        }
        ui.add_space(Theme::GAP);
        self.disk_card(ui);
        self.scan_card(ui, narrow);
    }

    /// 环形仪表。空闲时显示系统盘用了多少；扫描之后中间的数字是已勾选的量，弧段跟着勾选变化。
    fn gauge(&mut self, ui: &mut egui::Ui, narrow: bool) {
        let disk = self
            .report()
            .map(|report| report.disk_before.clone())
            .unwrap_or_else(|| self.system_disk.clone());
        let total = disk.total.max(1);
        let used_ratio = disk.used() as f32 / total as f32;
        let selected = match self.state {
            UiState::Results | UiState::Cleaning => self.selected_size(),
            UiState::Done => self.clean_report.as_ref().map(|report| report.bytes_freed()).unwrap_or(0),
            _ => 0,
        };
        // 数字和弧段一起平滑地变过去。
        let animated = ui.ctx().animate_value_with_time(
            egui::Id::new("gauge_selected"),
            selected as f32 / total as f32,
            theme::anim_time(theme::DUR_SLOW),
        );
        let diameter = if narrow { Theme::GAUGE_D_NARROW } else { Theme::GAUGE_D };
        let (rect, _) = ui.allocate_exact_size(vec2(diameter, diameter), Sense::hover());
        w::ring_gauge(
            ui.painter(),
            rect,
            w::Gauge {
                used: used_ratio,
                free: animated,
                free_progress: 1.0,
            },
        );

        let (value, caption) = match self.state {
            UiState::Idle => (format!("{:.0}%", used_ratio * 100.0), "系统盘已用".to_string()),
            UiState::Scanning => (format!("{:.0}%", used_ratio * 100.0), "正在扫描…".to_string()),
            UiState::Results | UiState::Cleaning => {
                if self.selected_count() == 0 {
                    ("0 B".to_string(), "还没有勾选".to_string())
                } else {
                    (format_size((animated * total as f32) as u64), "已勾选清理".to_string())
                }
            }
            UiState::Done => (format_size(selected), "已释放".to_string()),
        };
        let painter = ui.painter();
        let inner = rect.shrink(30.0);
        let value_galley = ui.fonts(|fonts| {
            fonts.layout_no_wrap(value, theme::heading(if narrow { 22.0 } else { 28.0 }), Theme::TEXT)
        });
        let value_pos = inner.center() - value_galley.size() / 2.0 + egui::vec2(0.0, -8.0);
        painter.galley(value_pos, value_galley, Theme::TEXT);
        let caption_galley =
            ui.fonts(|fonts| fonts.layout_no_wrap(caption, theme::text(Theme::FONT_CAPTION), Theme::TEXT_3));
        let caption_pos = inner.center() - caption_galley.size() / 2.0 + egui::vec2(0.0, 16.0);
        painter.galley(caption_pos, caption_galley, Theme::TEXT_3);
    }

    fn legend(&self, ui: &mut egui::Ui) {
        // 先占住一行固定高度的矩形，再在这一行里居中。
        // 不能直接把剩余区域交给子界面去居中：那个区域一直延伸到面板底部，图例会被推到面板正中间，后面的卡片全被挤出去。
        let (row, _) = ui.allocate_exact_size(egui::vec2(ui.available_width(), 16.0), Sense::hover());
        ui.allocate_new_ui(
            egui::UiBuilder::new()
                .max_rect(row)
                .layout(Layout::left_to_right(Align::Center).with_main_align(Align::Center)),
            |ui| {
                ui.spacing_mut().item_spacing.x = Theme::GAP + 4.0;
                for (label, color) in [
                    ("已占用", Theme::GAUGE_USED),
                    ("已勾选", Theme::ACCENT),
                    ("可用", Theme::STROKE_STRONG),
                ] {
                    let (rect, _) = ui.allocate_exact_size(egui::vec2(8.0, 8.0), Sense::hover());
                    w::dot(ui.painter(), rect.center(), 4.0, color);
                    ui.add(w::caption(label));
                }
            },
        );
    }

    fn disk_card(&self, ui: &mut egui::Ui) {
        let disk = self
            .report()
            .map(|report| report.disk_before.clone())
            .unwrap_or_else(|| self.system_disk.clone());
        w::card(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.add(w::caption(&format!("系统盘 {}", disk.root)));
            ui.add_space(Theme::GAP_XS);
            w::key_value(ui, "总容量", &format_size(disk.total), Theme::TEXT);
            w::key_value(ui, "已用", &format_size(disk.used()), Theme::TEXT_2);
            w::key_value(ui, "剩余", &format_size(disk.free), Theme::ACCENT);
        });
    }

    /// 扫描之后这张卡说明扫出了什么；扫描中显示进度。
    fn scan_card(&self, ui: &mut egui::Ui, narrow: bool) {
        if narrow {
            return;
        }
        let Some(report) = self.report() else {
            if self.state == UiState::Scanning {
                ui.add_space(Theme::GAP);
                let done = self.scanning.len();
                let elapsed = self.scan_started.elapsed().as_secs();
                w::card(ui, |ui| {
                    ui.set_min_width(ui.available_width());
                    ui.add(w::caption("正在扫描"));
                    ui.add_space(Theme::GAP_XS);
                    w::key_value(ui, "已完成", &format!("{done} 项"), Theme::TEXT);
                    w::key_value(ui, "用时", &format!("{elapsed} 秒"), Theme::TEXT_2);
                });
            }
            return;
        };
        if self.state == UiState::Idle {
            return;
        }
        let discovered: Vec<_> = report
            .stats
            .iter()
            .filter(|stat| stat.category == DISCOVERED_CATEGORY)
            .collect();
        let discovered_size: u64 = discovered.iter().map(|stat| stat.size).sum();
        ui.add_space(Theme::GAP);
        w::card(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.add(w::caption("本次扫描"));
            ui.add_space(Theme::GAP_XS);
            w::key_value(ui, "可清理", &format_size(report.selectable_size()), Theme::TEXT);
            w::key_value(
                ui,
                "条目",
                &format!("{} 项 · {}", report.stats.len(), format_elapsed(report.elapsed)),
                Theme::TEXT_2,
            );
            w::key_value(
                ui,
                "默认勾选",
                &format_size(report.default_checked_size()),
                Theme::TEXT_2,
            );
            if !discovered.is_empty() {
                w::key_value(
                    ui,
                    "自动识别",
                    &format!("{} 项 · {}", discovered.len(), format_size(discovered_size)),
                    Theme::ACCENT,
                );
            }
        });
    }
}
