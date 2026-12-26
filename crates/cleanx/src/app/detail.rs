//! 右栏：选中条目的详情；没选中时显示这次扫描的概览。
//!
//! 宽窗口里它是一块常驻的侧栏，窄窗口里点某一行才从右边浮出来。

use egui::{Align, Align2, Id, Layout, Order, Rect, RichText, Sense, Stroke, pos2, vec2};
use cleanx_model::{format_count, format_size, CleanAction, RuleStat};

use super::{App, UiState, DISCOVERED_CATEGORY};
use crate::app::list::risk_color;
use crate::theme::{self, Theme};
use crate::widgets as w;

impl App {
    pub(crate) fn frame_detail(&mut self, ctx: &egui::Context, narrow: bool) {
        if self.show_settings {
            return;
        }
        let stat = self.detail_stat();
        if narrow {
            let Some(stat) = stat else { return };
            let screen = ctx.screen_rect();
            let drawer = egui::Area::new(Id::new("detail_drawer"))
                .order(Order::Foreground)
                .fixed_pos(pos2(screen.right() - Theme::GAP, screen.top() + Theme::GAP))
                .pivot(Align2::RIGHT_TOP)
                .show(ctx, |ui| {
                    ui.set_width(Theme::DETAIL_W + Theme::GAP_SM);
                    ui.set_max_height(screen.height() - Theme::GAP * 2.0);
                    egui::Frame::none()
                        .fill(Theme::DIALOG)
                        .stroke(theme::stroke(1.0, Theme::STROKE_STRONG))
                        .rounding(theme::ROUNDING_CARD)
                        .inner_margin(egui::Margin::same(Theme::MARGIN_PANEL))
                        .shadow(egui::epaint::Shadow {
                            offset: egui::vec2(0.0, 16.0),
                            blur: 40.0,
                            spread: 4.0,
                            color: egui::Color32::from_black_alpha(140),
                        })
                        .show(ui, |ui| self.detail_body(ui, &stat, true));
                });
            // 点到抽屉外面就收起来。
            let inside = ctx.input(|input| {
                input
                    .pointer
                    .interact_pos()
                    .is_some_and(|position| drawer.response.rect.contains(position))
            });
            if ctx.input(|input| input.pointer.any_pressed()) && !inside {
                self.detail_rule = None;
            }
            return;
        }
        egui::SidePanel::right("detail")
            .exact_width(Theme::DETAIL_W)
            .resizable(false)
            .frame(
                egui::Frame::none()
                    .fill(Theme::PANEL)
                    .inner_margin(egui::Margin::symmetric(
                        Theme::MARGIN_PANEL,
                        Theme::MARGIN_PANEL,
                    )),
            )
            .show(ctx, |ui| match &stat {
                Some(stat) => self.detail_body(ui, stat, false),
                None => self.summary_body(ui),
            });
    }

    fn detail_header(&mut self, ui: &mut egui::Ui, narrow: bool) {
        ui.horizontal(|ui| {
            ui.add(w::caption("详情"));
            ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                if w::close_button(ui).clicked() {
                    self.detail_rule = None;
                }
            });
        });
        if narrow {
            // 抽屉里加一行提示，告诉用户点外面也能关掉。
            ui.add_space(Theme::GAP_XS);
            ui.add(w::caption("点击抽屉外面的位置也可以关闭"));
        }
    }

    fn detail_body(&mut self, ui: &mut egui::Ui, stat: &RuleStat, narrow: bool) {
        self.detail_header(ui, narrow);
        ui.add_space(Theme::GAP_SM);
        ui.label(RichText::new(&stat.category)
                .size(Theme::FONT_CAPTION)
                .color(Theme::ACCENT),
        );
        ui.add(
            egui::Label::new(
                RichText::new(&stat.name)
                    .size(Theme::FONT_SUBTITLE)
                    .font(theme::heading(Theme::FONT_SUBTITLE))
                    .color(Theme::TEXT),
            )
            .wrap(),
        );
        ui.add_space(Theme::GAP_SM);

        // 大数字
        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = Theme::GAP_SM;
            ui.label(RichText::new(format_size(stat.size))
                    .size(Theme::FONT_DISPLAY - 4.0)
                    .font(theme::heading(Theme::FONT_DISPLAY - 4.0))
                    .color(Theme::TEXT),
            );
            ui.add(w::caption(&format!("{} 个文件", format_count(stat.file_count))));
        });
        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = Theme::GAP_SM;
            w::badge(ui, stat.risk.label(), risk_color(stat.risk));
            if stat.needs_admin {
                w::badge(ui, "需要管理员", Theme::WARN);
            }
            if stat.action == CleanAction::ReportOnly {
                w::badge(ui, "仅报告", Theme::TEXT_3);
            }
            if stat.category == DISCOVERED_CATEGORY {
                w::badge(ui, "自动识别", Theme::ACCENT);
            }
        });
        ui.add_space(Theme::GAP);
        w::hline(ui);

        // 给底下的按钮留出位置。不限制高度的话，滚动区会占满剩余空间，按钮被挤到面板外面。
        let reserve = Theme::GAP + Theme::BUTTON_H;
        egui::ScrollArea::vertical()
            .id_salt("detail-scroll")
            .max_height((ui.available_height() - reserve).max(0.0))
            .auto_shrink([false, false])
            .show(ui, |ui| self.detail_sections(ui, stat));

        ui.add_space(Theme::GAP);
        let target = stat.targets.first().cloned();
        let enabled = target.is_some();
        if w::button_sized(
            ui,
            "打开所在位置",
            w::ButtonKind::Secondary,
            enabled,
            ui.available_width(),
        )
        .clicked()
        {
            if let Some(target) = target {
                self.open_in_explorer(&target);
            }
        }
    }

    fn detail_sections(&self, ui: &mut egui::Ui, stat: &RuleStat) {
        body(ui, "说明", &stat.desc);

        // 判定依据的开头就是那句说明，上面已经展示过了。先把说明整句去掉再按分号拆：
        // 说明文字自己也可能带分号（四十多条规则是这样），直接拆会把它切成几截混进依据里。
        let remaining = stat.reason.replace(stat.desc.as_str(), "");
        let parts: Vec<&str> = remaining.split('；').filter(|part| !part.trim().is_empty()).collect();
        if !parts.is_empty() {
            ui.add_space(Theme::GAP);
            w::section_title(ui, "判定依据");
            for part in parts {
                ui.add(
                    egui::Label::new(
                        RichText::new(format!("· {part}"))
                            .size(Theme::FONT_SMALL)
                            .color(Theme::TEXT_2),
                    )
                    .wrap(),
                );
            }
        }

        if !stat.targets.is_empty() {
            ui.add_space(Theme::GAP);
            w::section_title(ui, &format!("清理目标（{} 处）", stat.targets.len()));
            for target in stat.targets.iter().take(8) {
                ui.add(
                    egui::Label::new(
                        RichText::new(target.display().to_string())
                            .size(Theme::FONT_CAPTION)
                            .font(egui::FontId::monospace(Theme::FONT_CAPTION))
                            .color(Theme::TEXT_2),
                    )
                    .wrap(),
                );
            }
            if stat.targets.len() > 8 {
                ui.add(w::caption(format!("还有 {} 处没有列出", stat.targets.len() - 8)));
            }
        }

        if stat.kept_size > 0 {
            ui.add_space(Theme::GAP);
            w::key_value(ui, "保留期内不动", &format_size(stat.kept_size), Theme::TEXT_2);
        }

        if let Some(reason) = &stat.blocked {
            ui.add_space(Theme::GAP);
            body_colored(ui, "暂时不能清理", reason, Theme::WARN);
        }

        if !stat.samples.is_empty() {
            ui.add_space(Theme::GAP);
            w::section_title(ui, "最大的文件");
            let mut samples = stat.samples.clone();
            samples.sort_by(|a, b| b.size.cmp(&a.size));
            let largest = samples[0].size.max(1);
            let width = ui.available_width();
            for sample in samples.iter().take(6) {
                ui.horizontal(|ui| {
                    ui.spacing_mut().item_spacing.x = Theme::GAP_SM;
                    ui.label(RichText::new(format_size(sample.size))
                            .size(Theme::FONT_CAPTION)
                            .font(egui::FontId::monospace(Theme::FONT_CAPTION))
                            .color(Theme::TEXT),
                    );
                    let name = sample
                        .path
                        .file_name()
                        .map(|name| name.to_string_lossy().into_owned())
                        .unwrap_or_else(|| sample.path.display().to_string());
                    ui.add(
                        egui::Label::new(RichText::new(name).size(Theme::FONT_CAPTION).color(Theme::TEXT_3))
                            .truncate(),
                    )
                    .on_hover_text(sample.path.display().to_string());
                });
                let (bar, _) = ui.allocate_exact_size(vec2(width, 4.0), Sense::hover());
                let filled = Rect::from_min_max(
                    bar.min,
                    pos2(bar.left() + bar.width() * (sample.size as f32 / largest as f32), bar.bottom()),
                );
                ui.painter().rect(bar, egui::Rounding::same(2.0), Theme::STROKE, Stroke::NONE);
                ui.painter().rect(filled, egui::Rounding::same(2.0), Theme::STROKE_STRONG, Stroke::NONE);
                ui.add_space(Theme::GAP_SM);
            }
        }
    }

    /// 没有选中任何一行时，右栏显示这次扫描的构成。
    fn summary_body(&self, ui: &mut egui::Ui) {
        ui.horizontal(|ui| {
            ui.add(w::caption("概览"));
            ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                ui.add(w::caption("点列表里的任意一行看详情"));
            });
        });
        ui.add_space(Theme::GAP);
        let Some(report) = self.report() else {
            ui.add(w::caption("扫描完成后，这里会显示这次扫描的构成。"));
            return;
        };
        let scanning = self.state == UiState::Scanning;

        title(ui, "按风险");
        let mut safe = 0u64;
        let mut warn = 0u64;
        let mut danger = 0u64;
        for stat in &report.stats {
            match stat.risk {
                cleanx_model::RiskLevel::Safe => safe += stat.size,
                cleanx_model::RiskLevel::Warn => warn += stat.size,
                cleanx_model::RiskLevel::Danger => danger += stat.size,
            }
        }
        let largest = safe.max(warn).max(danger).max(1);
        for (label, size, color) in [
            ("安全", safe, Theme::SUCCESS),
            ("需注意", warn, Theme::WARN),
            ("高风险", danger, Theme::DANGER),
        ] {
            split_bar(ui, label, size, color, largest);
        }

        ui.add_space(Theme::GAP);
        title(ui, "按分类");
        let mut categories: Vec<(&str, u64)> = Vec::new();
        for stat in &report.stats {
            match categories.iter_mut().find(|(name, _)| *name == stat.category) {
                Some((_, size)) => *size += stat.size,
                None => categories.push((stat.category.as_str(), stat.size)),
            }
        }
        categories.sort_by(|a, b| b.1.cmp(&a.1));
        let largest = categories.first().map(|(_, size)| *size).unwrap_or(1).max(1);
        for (name, size) in categories.iter().take(7) {
            split_bar(ui, name, *size, Theme::ACCENT, largest);
        }

        let discovered: Vec<_> = report
            .stats
            .iter()
            .filter(|stat| stat.category == DISCOVERED_CATEGORY)
            .collect();
        if !discovered.is_empty() {
            ui.add_space(Theme::GAP);
            title(ui, "关于自动识别");
            ui.add(
                egui::Label::new(
                    RichText::new(
                        "这些缓存不在规则清单里，是按目录名和内容结构认出来的，按应用归了组。它们一律不默认勾选，清理之前还会再核对一遍目录内容。",
                    )
                    .size(Theme::FONT_SMALL)
                    .color(Theme::TEXT_2),
                )
                .wrap(),
            );
        }
        if scanning {
            ui.add_space(Theme::GAP);
            ui.add(w::caption("扫描还在进行，数字会继续变化。"));
        }
    }
}

fn title(ui: &mut egui::Ui, text: &str) {
    ui.label(RichText::new(text)
            .size(Theme::FONT_BODY)
            .font(theme::heading(Theme::FONT_BODY))
            .color(Theme::TEXT),
    );
    ui.add_space(Theme::GAP_XS);
}

fn body(ui: &mut egui::Ui, heading: &str, text: &str) {
    w::section_title(ui, heading);
    ui.add(
        egui::Label::new(RichText::new(text).size(Theme::FONT_SMALL).color(Theme::TEXT_2)).wrap(),
    );
}

fn body_colored(ui: &mut egui::Ui, heading: &str, text: &str, color: egui::Color32) {
    w::section_title(ui, heading);
    ui.add(egui::Label::new(RichText::new(text).size(Theme::FONT_SMALL).color(color)).wrap());
}

/// “名称、体积、一根按比例的横条”这样的一行。
fn split_bar(ui: &mut egui::Ui, label: &str, size: u64, color: egui::Color32, largest: u64) {
    let width = ui.available_width();
    ui.horizontal(|ui| {
        ui.add(w::caption(label));
        ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
            ui.label(RichText::new(format_size(size))
                    .size(Theme::FONT_SMALL)
                    .font(egui::FontId::monospace(Theme::FONT_SMALL))
                    .color(Theme::TEXT_2),
            );
        });
    });
    let (bar, _) = ui.allocate_exact_size(vec2(width, 6.0), Sense::hover());
    ui.painter().rect(bar, egui::Rounding::same(3.0), Theme::GAUGE_FREE, Stroke::NONE);
    let ratio = size as f32 / largest as f32;
    if ratio > 0.0 {
        let filled = Rect::from_min_max(bar.min, pos2(bar.left() + bar.width() * ratio, bar.bottom()));
        ui.painter().rect(filled, egui::Rounding::same(3.0), color, Stroke::NONE);
    }
    ui.add_space(Theme::GAP_SM);
}
