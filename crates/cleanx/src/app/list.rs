//! 中央区：空闲首页、结果页的标题与提示条、工具行、按分类分组的列表。

use egui::{Align, Layout, Rect, RichText, Sense, Stroke, pos2, vec2};
use cleanx_model::{
    format_count, format_datetime, format_elapsed, format_size, CleanAction, ItemOutcome,
    ItemStatus, RiskLevel, RuleStat,
};

use super::{App, Filter, UiState, DISCOVERED_CATEGORY};
use crate::theme::{self, Theme};
use crate::widgets as w;

impl App {
    pub(crate) fn frame_central(&mut self, ctx: &egui::Context, narrow: bool) {
        egui::CentralPanel::default()
            .frame(
                egui::Frame::none()
                    .fill(Theme::WINDOW_BG)
                    .inner_margin(egui::Margin::symmetric(
                        Theme::MARGIN_WINDOW,
                        Theme::MARGIN_WINDOW - Theme::GAP_XS,
                    )),
            )
            .show(ctx, |ui| {
                if self.show_settings {
                    self.settings_page(ui);
                } else if self.state == UiState::Idle {
                    self.idle_hero(ui, narrow);
                } else {
                    self.results_page(ui, narrow);
                }
            });
    }

    // ---------- 空闲首页 ----------

    fn idle_hero(&mut self, ui: &mut egui::Ui, narrow: bool) {
        let available = ui.available_height();
        ui.vertical_centered(|ui| {
            ui.add_space((available * 0.16).max(24.0));
            w::logo_mark(ui, 64.0);
            ui.add_space(Theme::GAP + Theme::GAP_XS);
            ui.label(RichText::new("扫描系统盘，找出可以清理的空间")
                    .size(Theme::FONT_TITLE)
                    .font(theme::heading(Theme::FONT_TITLE))
                    .color(Theme::TEXT),
            );
            ui.add_space(Theme::GAP_SM);
            ui.set_max_width(if narrow { 420.0 } else { 540.0 });
            ui.add(
                egui::Label::new(
                    RichText::new(
                        "先按规则清单逐项核对，再按目录形态和内容特征，把规则没登记的新软件留下的缓存也找出来。",
                    )
                    .size(Theme::FONT_BODY)
                    .color(Theme::TEXT_2),
                )
                .wrap(),
            );
            ui.add_space(Theme::GAP + Theme::GAP_XS);

            if !narrow {
                // 三张卡片作为一组居中：egui 的主轴居中对自绘的块不生效，所以先量出总宽，在左边留出空隙再横排。
                let total = FEATURE_TILES.len() as f32 * TILE_W + (FEATURE_TILES.len() - 1) as f32 * Theme::GAP;
                ui.allocate_new_ui(
                    egui::UiBuilder::new()
                        .max_rect(Rect::from_min_size(ui.cursor().min, vec2(ui.available_width(), TILE_H)))
                        .layout(Layout::left_to_right(Align::Min)),
                    |ui| {
                        ui.add_space(((ui.available_width() - total) / 2.0).max(0.0));
                        ui.horizontal(|ui| {
                            ui.spacing_mut().item_spacing.x = Theme::GAP;
                            for (title, body) in FEATURE_TILES {
                                tile(ui, title, body);
                            }
                        });
                    },
                );
                ui.add_space(Theme::GAP + Theme::GAP_XS);
            }

            if w::button_sized(ui, "开始扫描", w::ButtonKind::Primary, true, 168.0).clicked() {
                self.begin_scan();
            }
            ui.add_space(Theme::GAP_SM);
            ui.add(w::caption("扫描是只读的，不会改动任何文件"));
        });
    }

    // ---------- 结果页 ----------

    fn results_page(&mut self, ui: &mut egui::Ui, narrow: bool) {
        let report = self.report.clone();
        let scanning = self.scanning.clone();
        match &report {
            Some(report) => self.results_body(ui, narrow, Some(report.as_ref()), &report.stats),
            None => self.results_body(ui, narrow, None, &scanning),
        }
    }

    fn results_body(
        &mut self,
        ui: &mut egui::Ui,
        narrow: bool,
        report: Option<&cleanx_model::ScanReport>,
        stats: &[RuleStat],
    ) {
        self.page_header(ui, report, stats.len());
        ui.add_space(Theme::GAP);
        if self.banners(ui, report) {
            ui.add_space(Theme::GAP);
        }
        self.toolbar(ui, narrow);
        ui.add_space(Theme::GAP);
        self.group_list(ui, narrow, stats);
    }

    fn page_header(&self, ui: &mut egui::Ui, report: Option<&cleanx_model::ScanReport>, count: usize) {
        let scanning = self.state == UiState::Scanning;
        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = 10.0;
            ui.label(RichText::new(if scanning { "正在扫描" } else { "扫描结果" })
                    .size(Theme::FONT_TITLE)
                    .font(theme::heading(Theme::FONT_TITLE))
                    .color(Theme::TEXT),
            );
            if scanning {
                ui.add_space(Theme::GAP_XS);
                w::spinner(ui, 16.0);
            }
            let sub = match (scanning, report) {
                (true, _) => format!(
                    "已完成 {count} 项 · 用了 {} 秒",
                    self.scan_started.elapsed().as_secs()
                ),
                (false, Some(report)) => format!(
                    "{} 项 · 耗时 {} · {}",
                    report.stats.len(),
                    format_elapsed(report.elapsed),
                    format_datetime(report.started_at)
                ),
                (false, None) => String::new(),
            };
            ui.add(w::caption(&sub));
        });
    }

    /// 标题下面的提示条。返回有没有画。
    fn banners(&mut self, ui: &mut egui::Ui, report: Option<&cleanx_model::ScanReport>) -> bool {
        let Some(report) = report else {
            return false;
        };
        let mut shown = false;
        if !report.elevated {
            let locked: u64 = report
                .stats
                .iter()
                .filter(|stat| stat.needs_admin && stat.blocked.as_deref() == Some("需要管理员权限"))
                .map(|stat| stat.size)
                .sum();
            if locked > 0 {
                shown = true;
                let text = format!("还有 {} 的内容要管理员权限才能清理", format_size(locked));
                if w::banner(ui, w::BannerKind::Warning, &text, Some("提权重启"))
                    .is_some_and(|response| response.clicked())
                {
                    if let Err(error) = self.backend_relaunch() {
                        self.set_toast(format!("提权重启失败：{error}"));
                    }
                }
            }
        }
        if report.cancelled {
            shown = true;
            if w::banner(ui, w::BannerKind::Info, "上次扫描被取消，列表并不完整", Some("重新扫描"))
                .is_some_and(|response| response.clicked())
            {
                self.begin_scan();
            }
        } else if self.report_stale {
            shown = true;
            if w::banner(
                ui,
                w::BannerKind::Info,
                "已经清理过一轮。下面的数字是清理之前扫描的，重新扫描才是现在的结果。",
                Some("重新扫描"),
            )
            .is_some_and(|response| response.clicked())
            {
                self.begin_scan();
            }
        }
        if report.incomplete > 0 && !shown {
            ui.add(w::caption(format!(
                "有 {} 项因为读不到而没能完整统计",
                report.incomplete
            )));
        }
        shown
    }

    fn toolbar(&mut self, ui: &mut egui::Ui, narrow: bool) {
        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = Theme::GAP;
            let search_width = if narrow { 148.0 } else { 240.0 };
            w::search_field(ui, &mut self.search, search_width, "搜索名称或路径");
            let options: [(&str, Filter); 5] = [
                ("全部", Filter::All),
                ("安全", Filter::Safe),
                ("需注意", Filter::Warn),
                ("高风险", Filter::Danger),
                ("仅报告", Filter::ReportOnly),
            ];
            if let Some(filter) = w::segmented(ui, "filter", &options, self.filter) {
                self.filter = filter;
            }
            if !narrow {
                // 和筛选之间多留一点，不然“仅报告”和“排序”读起来像连在一起的一个词。
                ui.add_space(Theme::GAP_SM);
                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                    if w::button(
                        ui,
                        if self.sort_by_size { "按体积" } else { "按名称" },
                        w::ButtonKind::Quiet,
                    )
                    .clicked()
                    {
                        self.sort_by_size = !self.sort_by_size;
                    }
                    ui.add(w::caption("排序"));
                });
            }
        });
    }

    // ---------- 列表 ----------

    fn group_list(&mut self, ui: &mut egui::Ui, narrow: bool, stats: &[RuleStat]) {
        let visible = self.visible(stats);
        let groups = group(&visible);
        let searching = !self.search.trim().is_empty();
        let scanning = self.state == UiState::Scanning;
        egui::ScrollArea::vertical()
            .auto_shrink([false, false])
            .show(ui, |ui| {
                ui.spacing_mut().item_spacing.y = 0.0;
                if visible.is_empty() {
                    if scanning {
                        self.skeleton(ui);
                    } else {
                        self.empty_state(ui);
                    }
                }
                for group in &groups {
                    self.group_header(ui, narrow, group, searching);
                    if self.group_expanded(group.category) {
                        for stat in &group.items {
                            ui.add_space(Theme::GAP_XS);
                            self.row(ui, narrow, stat);
                        }
                    }
                    ui.add_space(Theme::GAP);
                }
                if scanning && !visible.is_empty() {
                    ui.add_space(Theme::GAP_SM);
                    ui.horizontal(|ui| {
                        ui.spacing_mut().item_spacing.x = Theme::GAP_SM;
                        w::spinner(ui, 14.0);
                        ui.add(w::caption("还在扫描，列表会不断补充"));
                    });
                }
                ui.add_space(Theme::GAP);
            });
    }

    /// 搜索时一律展开，点分类头也不收起；其余时候点一下切换折叠。
    fn group_header(&mut self, ui: &mut egui::Ui, narrow: bool, group: &Group<'_>, searching: bool) {
        let expanded = self.group_expanded(group.category);
        let selectable: Vec<&RuleStat> = group
            .items
            .iter()
            .copied()
            .filter(|stat| stat.selectable && stat.blocked.is_none())
            .collect();
        let checked = selectable.iter().filter(|stat| self.is_checked(stat)).count();
        let check_state = if checked == 0 {
            w::Check::Off
        } else if checked == selectable.len() {
            w::Check::On
        } else {
            w::Check::Mixed
        };
        let max_risk = group.items.iter().map(|stat| stat.risk).max().unwrap_or(RiskLevel::Safe);
        let report_only = group.report_only;

        let (rect, _) =
            ui.allocate_exact_size(vec2(ui.available_width(), Theme::GROUP_HEAD_H), Sense::hover());
        let response = ui.interact(rect, ui.id().with(("group", group.category)), Sense::click());
        if response.clicked() && !searching {
            self.toggle_group(group.category);
        }
        let center_y = rect.center().y;
        {
            // Painter 借用着 Ui。背景和箭头画完就放开它，再去画会动用可变借用的复选框。
            let painter = ui.painter();
            if response.hovered() && !self.posed {
                painter.rect(rect, egui::Rounding::same(8.0), Theme::HOVER, Stroke::NONE);
            }
            w::chevron_at(
                &painter,
                Rect::from_center_size(pos2(rect.left() + 14.0, center_y), vec2(20.0, 20.0)),
                expanded,
            );
        }
        if !selectable.is_empty() {
            let check_rect = Rect::from_center_size(pos2(rect.left() + 40.0, center_y), vec2(18.0, 18.0));
            if let Some(on) = w::checkbox_at(
                ui,
                ("group-check", group.category),
                check_rect,
                check_state,
                true,
            ) {
                self.set_group_checked(&selectable, on);
            }
        }
        let painter = ui.painter();

        // 右侧：体积，必要时加风险徽章
        let mut right = rect.right() - Theme::PAD_CARD;
        let size_galley = ui.fonts(|fonts| {
            fonts.layout_no_wrap(format_size(group.size), theme::mono(Theme::FONT_BODY), Theme::TEXT)
        });
        let size_width = size_galley.size().x;
        painter.galley(pos2(right - size_width, center_y - size_galley.size().y / 2.0), size_galley, Theme::TEXT);
        right -= size_width + Theme::GAP;
        if !narrow && max_risk != RiskLevel::Safe && !report_only {
            let badge = w::badge_size(ui, max_risk.label());
            let badge_rect = Rect::from_center_size(pos2(right - badge.x / 2.0, center_y), badge);
            w::badge_at(ui, badge_rect, max_risk.label(), risk_color(max_risk));
            right -= badge.x + Theme::GAP;
        }

        // 左侧：分类名，后面跟着条数
        let mut x = rect.left() + 56.0;
        let name_galley = ui.fonts(|fonts| {
            fonts.layout_no_wrap(group.category.to_owned(), theme::heading(Theme::FONT_BODY), Theme::TEXT)
        });
        painter.galley(pos2(x, center_y - name_galley.size().y / 2.0), name_galley.clone(), Theme::TEXT);
        x += name_galley.size().x + Theme::GAP_SM;
        let mut note = format!("{} 项 · {} 个文件", group.items.len(), format_count(group.files));
        if group.category == DISCOVERED_CATEGORY {
            note.push_str(" · 规则清单之外，按特征识别");
        }
        if report_only {
            note.push_str(" · 只统计体积，不清理");
        }
        let note_galley = w::galley_fitting(
            ui,
            &note,
            theme::text(Theme::FONT_CAPTION),
            Theme::TEXT_3,
            (right - x).max(0.0),
        );
        painter.galley(pos2(x, center_y - note_galley.size().y / 2.0), note_galley, Theme::TEXT_3);
    }

    fn row(&mut self, ui: &mut egui::Ui, narrow: bool, stat: &RuleStat) {
        let report_only = stat.action == CleanAction::ReportOnly;
        let enabled = stat.selectable && stat.blocked.is_none();
        let checked = self.is_checked(stat);
        let is_detail = self.detail_rule.as_deref() == Some(stat.rule_id.as_str());
        let outcome = self.clean_done.get(&stat.rule_id).cloned();
        let running = self.clean_current.as_deref() == Some(stat.rule_id.as_str());

        let (rect, _) = ui.allocate_exact_size(vec2(ui.available_width(), Theme::ROW_H), Sense::hover());
        let response = ui.interact(rect, ui.id().with(("row", &stat.rule_id)), Sense::click());
        if response.double_clicked() {
            if let Some(target) = stat.targets.first() {
                self.open_in_explorer(target);
            }
        } else if response.clicked() {
            self.detail_rule = Some(stat.rule_id.clone());
        }
        let center_y = rect.center().y;
        // 摆状态时鼠标可能恰好停在列表上，不让它把某一行的悬停底色带进画面。
        let hovered = response.hovered() && !self.posed;
        let fill = if is_detail {
            Theme::CARD_RAISED
        } else if hovered {
            Theme::HOVER
        } else {
            Theme::CARD
        };
        {
            // Painter 借用着 Ui。底色画完就放开它，再去画会动用可变借用的复选框。
            let painter = ui.painter();
            painter.rect(
                rect,
                egui::Rounding::same(8.0),
                fill,
                theme::stroke(1.0, if is_detail { Theme::ACCENT } else { Theme::STROKE }),
            );
            if is_detail {
                let bar = Rect::from_min_max(
                    pos2(rect.left() + 1.0, rect.top() + Theme::GAP_SM),
                    pos2(rect.left() + 4.0, rect.bottom() - Theme::GAP_SM),
                );
                painter.rect(bar, egui::Rounding::same(2.0), Theme::ACCENT, Stroke::NONE);
            }
        }

        // 复选框。只读报告的条目没有复选框，但缩进保持一致。
        if !report_only {
            let check_rect = Rect::from_center_size(pos2(rect.left() + 24.0, center_y), vec2(18.0, 18.0));
            if let Some(on) = w::checkbox_at(
                ui,
                ("row-check", &stat.rule_id),
                check_rect,
                if checked { w::Check::On } else { w::Check::Off },
                enabled,
            ) {
                self.set_checked(&stat.rule_id, on);
            }
        }
        let painter = ui.painter();

        // 右侧从右往左：体积、文件数、风险、清理时的状态
        let mut right = rect.right() - Theme::PAD_CARD;
        let (next, _) = right_text(
            ui,
            right,
            center_y,
            &format_size(stat.size),
            theme::mono(Theme::FONT_BODY),
            Theme::TEXT,
        );
        right = next - Theme::GAP;
        if !narrow {
            if stat.file_count > 0 {
                let (next, _) = right_text(
                    ui,
                    right,
                    center_y,
                    &format!("{} 个文件", format_count(stat.file_count)),
                    theme::text(Theme::FONT_CAPTION),
                    Theme::TEXT_3,
                );
                right = next - Theme::GAP;
            }
            if !report_only {
                let (next, _) = right_text(
                    ui,
                    right,
                    center_y,
                    stat.risk.label(),
                    theme::text(Theme::FONT_CAPTION),
                    risk_color(stat.risk),
                );
                right = next - Theme::GAP;
            }
        }
        if let Some(outcome) = &outcome {
            let (label, color) = status_chip(outcome);
            let badge = w::badge_size(ui, &label);
            let badge_rect = Rect::from_center_size(pos2(right - badge.x / 2.0, center_y), badge);
            w::badge_at(ui, badge_rect, &label, color);
            right -= badge.x + Theme::GAP;
        } else if running {
            w::spinner_at(ui, Rect::from_center_size(pos2(right - 7.0, center_y), vec2(14.0, 14.0)));
            right -= 14.0 + Theme::GAP_SM;
            let (next, _) = right_text(
                ui,
                right,
                center_y,
                "清理中",
                theme::text(Theme::FONT_CAPTION),
                Theme::ACCENT,
            );
            right = next - Theme::GAP;
        }

        // 左侧：名称和徽章
        let text_left = rect.left() + 44.0;
        let text_right = right - Theme::GAP;
        let mut x = text_left;
        let name_galley = w::galley_fitting(
            ui,
            &stat.name,
            theme::heading(Theme::FONT_BODY),
            Theme::TEXT,
            (text_right - x).max(40.0),
        );
        painter.galley(pos2(x, rect.top() + 9.0), name_galley.clone(), Theme::TEXT);
        x += name_galley.size().x + Theme::GAP_SM;
        let tag = |ui: &egui::Ui, x: &mut f32, text: &str, color: egui::Color32| {
            let size = w::badge_size(ui, text);
            if *x + size.x > text_right {
                return;
            }
            w::badge_at(ui, Rect::from_center_size(pos2(*x + size.x / 2.0, rect.top() + 18.0), size), text, color);
            *x += size.x + Theme::GAP_SM;
        };
        if !narrow {
            if stat.needs_admin {
                tag(ui, &mut x, "需管理员", Theme::WARN);
            }
            if report_only {
                tag(ui, &mut x, "仅报告", Theme::TEXT_3);
            }
            if stat.category == DISCOVERED_CATEGORY {
                tag(ui, &mut x, "自动识别", Theme::ACCENT);
            }
        }

        // 第二行：路径，或者为什么不能清理，或者清理时留下的说明
        let (meta, meta_color) = match (&stat.blocked, &outcome) {
            (Some(reason), _) if !report_only => (
                reason.clone(),
                if reason.contains("正在运行") || reason.contains("管理员") {
                    Theme::WARN
                } else {
                    Theme::TEXT_3
                },
            ),
            (_, Some(outcome)) => (
                outcome.notes.first().cloned().unwrap_or_default(),
                Theme::TEXT_3,
            ),
            _ => (target_label(stat), Theme::TEXT_3),
        };
        let meta_galley = w::galley_fitting(
            ui,
            &meta,
            theme::text(Theme::FONT_CAPTION),
            meta_color,
            (text_right - text_left).max(40.0),
        );
        painter.galley(pos2(text_left, rect.top() + 31.0), meta_galley, meta_color);

        let full = stat.targets.iter().map(|path| path.display().to_string()).collect::<Vec<_>>().join("\n");
        if !full.is_empty() && !self.posed {
            response.on_hover_text(full);
        }
    }

    fn empty_state(&mut self, ui: &mut egui::Ui) {
        ui.add_space(48.0);
        ui.vertical_centered(|ui| {
            ui.label(RichText::new("没有符合条件的条目").size(Theme::FONT_SUBTITLE).color(Theme::TEXT_2));
            ui.add_space(Theme::GAP_XS);
            ui.add(w::caption("换个筛选条件，或者清空搜索词"));
            if self.filter != Filter::All || !self.search.is_empty() {
                ui.add_space(Theme::GAP);
                if w::button(ui, "清除筛选", w::ButtonKind::Secondary).clicked() {
                    self.filter = Filter::All;
                    self.search.clear();
                }
            }
        });
    }

    /// 扫描刚开始、一条结果都还没有时，先摆几行占位，让人知道列表正在加载。
    fn skeleton(&self, ui: &mut egui::Ui) {
        let width = ui.available_width();
        let time = ui.input(|input| input.time) as f32;
        for index in 0..6 {
            let (rect, _) = ui.allocate_exact_size(vec2(width, Theme::ROW_H), Sense::hover());
            if !ui.is_rect_visible(rect) {
                continue;
            }
            let painter = ui.painter();
            painter.rect(rect, egui::Rounding::same(8.0), Theme::CARD, Stroke::NONE);
            let sweep = ((time * 0.55 + index as f32 * 0.08) % 1.6) - 0.3;
            let shine_x = rect.left() + rect.width() * sweep;
            for (top, ratio, height) in [(12.0, 0.34, 10.0), (32.0, 0.62, 8.0)] {
                let bar = Rect::from_min_size(
                    pos2(rect.left() + 44.0, rect.top() + top),
                    vec2((rect.width() - 60.0) * ratio, height),
                );
                painter.rect(bar, egui::Rounding::same(3.0), Theme::STROKE, Stroke::NONE);
                let shine = Rect::from_min_max(pos2(shine_x - 48.0, bar.top()), pos2(shine_x + 48.0, bar.bottom()));
                painter.rect(
                    bar.intersect(shine),
                    egui::Rounding::same(3.0),
                    Theme::STROKE_STRONG,
                    Stroke::NONE,
                );
            }
        }
        ui.ctx().request_repaint();
    }
}

/// 一个分类和它下面的条目。
struct Group<'a> {
    category: &'a str,
    items: Vec<&'a RuleStat>,
    size: u64,
    files: u64,
    /// 整组都是只读报告：只统计体积，清理不了。
    report_only: bool,
}

fn group<'a>(stats: &'a [&'a RuleStat]) -> Vec<Group<'a>> {
    let mut groups: Vec<Group> = Vec::new();
    for stat in stats {
        match groups.iter_mut().find(|group| group.category == stat.category) {
            Some(group) => {
                group.items.push(stat);
                group.size += stat.size;
                group.files += stat.file_count;
                group.report_only &= stat.action == CleanAction::ReportOnly;
            }
            None => groups.push(Group {
                category: &stat.category,
                items: vec![stat],
                size: stat.size,
                files: stat.file_count,
                report_only: stat.action == CleanAction::ReportOnly,
            }),
        }
    }
    // 只读报告排在最后：它再大也清理不了，不该把能动手的分类挤到下面去。
    groups.sort_by(|a, b| {
        a.report_only
            .cmp(&b.report_only)
            .then_with(|| b.size.cmp(&a.size))
            .then_with(|| a.category.cmp(&b.category))
    });
    groups
}

/// 把一段文字贴着 `right` 左对齐排下，垂直居中于 `center_y`。返回（下一个右边界，这段文字的左边缘）。
pub(super) fn right_text(
    ui: &egui::Ui,
    right: f32,
    center_y: f32,
    text: &str,
    font: egui::FontId,
    color: egui::Color32,
) -> (f32, f32) {
    let galley = ui.fonts(|fonts| fonts.layout_no_wrap(text.to_owned(), font, color));
    let width = galley.size().x;
    let pos = pos2(right - width, center_y - galley.size().y / 2.0);
    ui.painter().galley(pos, galley, color);
    (right - width, right - width)
}

fn target_label(stat: &RuleStat) -> String {
    match stat.targets.first() {
        Some(first) if stat.targets.len() == 1 => first.display().to_string(),
        Some(first) => format!("{}  等 {} 处", first.display(), stat.targets.len()),
        None => String::new(),
    }
}

pub(crate) fn risk_color(risk: RiskLevel) -> egui::Color32 {
    match risk {
        RiskLevel::Safe => Theme::SUCCESS,
        RiskLevel::Warn => Theme::WARN,
        RiskLevel::Danger => Theme::DANGER,
    }
}

pub(crate) fn status_chip(outcome: &ItemOutcome) -> (String, egui::Color32) {
    match outcome.status {
        ItemStatus::Cleaned => (
            if outcome.bytes_freed > 0 {
                format!("已清理 {}", format_size(outcome.bytes_freed))
            } else {
                "已处理".to_string()
            },
            Theme::SUCCESS,
        ),
        ItemStatus::DryRun => (format!("预计 {}", format_size(outcome.bytes_freed)), Theme::ACCENT),
        ItemStatus::Partial => ("部分完成".to_string(), Theme::WARN),
        ItemStatus::Skipped => ("已跳过".to_string(), Theme::TEXT_3),
        ItemStatus::Failed => ("失败".to_string(), Theme::DANGER),
    }
}

/// 首页特性卡片：标题与正文。
const FEATURE_TILES: [(&str, &str); 3] = [
    ("规则加特征识别", "一百多条规则管已知的，特征识别管没见过的。"),
    ("先扫描，后确认", "默认只勾选安全项，其余由你逐项决定。"),
    ("默认进回收站", "放不下会如实报错，不会偷偷改成永久删除。"),
];
/// 一张特性卡片的尺寸。
const TILE_W: f32 = 188.0;
const TILE_H: f32 = 104.0;

/// 首页的一张特性卡片。它排在横排的父界面里，必须自己开一块竖排的区域，否则标题和正文会排成一行。
fn tile(ui: &mut egui::Ui, title: &str, body: &str) {
    let origin = ui.cursor().min;
    ui.allocate_new_ui(
        egui::UiBuilder::new()
            .max_rect(Rect::from_min_size(origin, vec2(TILE_W, TILE_H)))
            .layout(Layout::top_down(Align::Min)),
        |ui| {
            egui::Frame::none()
                .fill(Theme::CARD)
                .stroke(theme::stroke(1.0, Theme::STROKE))
                .rounding(theme::ROUNDING_CARD)
                .inner_margin(egui::Margin::same(Theme::PAD_CARD))
                .show(ui, |ui| {
                    ui.set_min_height(TILE_H - 2.0 * Theme::PAD_CARD);
                    ui.label(RichText::new(title)
                        .size(Theme::FONT_BODY)
                        .font(theme::heading(Theme::FONT_BODY))
                        .color(Theme::TEXT),
                    );
                    ui.add_space(Theme::GAP_XS);
                    ui.add(w::caption(body).wrap());
                });
        },
    );
}
