//! 回归测试：每一条对应一个真实出现过的缺陷。测试名后面注明它守的是什么。

mod common;

use std::path::{Path, PathBuf};
use std::sync::Mutex;

use cleanx_core::sysctx::SystemCtx;
use cleanx_core::{catalog, safety};
use cleanx_model::{CleanAction, DeleteMode, ItemStatus, RuleBase, RuleKind, ScanOptions};

use common::*;

// ---------- 仅报告的条目 ----------

#[test]
fn report_only_rules_are_listed_with_their_size() {
    // 曾有的缺陷：仅报告规则的目标被登记成保护根，扫描校验把规则自己挡掉，20 条规则全部消失。
    let root = temp_root("report-only-listed");
    let ctx = SystemCtx::fake(&root);
    let target = ctx.base(RuleBase::UserProfile).unwrap().join("models");
    write_file(&target.join("weights.bin"), 500);

    let mut only = spec("模型权重", RuleBase::UserProfile, "models");
    only.clean = CleanAction::ReportOnly;
    let rule = rule("builtin:1", &ctx, RuleBase::UserProfile, "models", only);
    let mut ctx = ctx;
    ctx.protected_roots.push(target.clone()); // 规则加载器就是这么做的

    let (report, _) = scan(&[rule], &ctx, ScanOptions::default());
    let stat = report.stats.first().expect("仅报告规则必须出现在结果里");
    assert_eq!(stat.size, 500);
    assert!(!stat.selectable);
    assert_eq!(stat.blocked.as_deref(), Some("仅报告，不清理"));
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn report_only_rules_are_never_cleaned() {
    // 守的是：哪怕有人手工把仅报告条目的 id 传进清理请求，也一个字节都不删。
    let root = temp_root("report-only-clean");
    let ctx = SystemCtx::fake(&root);
    let target = ctx.base(RuleBase::UserProfile).unwrap().join("models");
    write_file(&target.join("weights.bin"), 500);
    let mut only = spec("模型权重", RuleBase::UserProfile, "models");
    only.clean = CleanAction::ReportOnly;
    let rule = rule("builtin:1", &ctx, RuleBase::UserProfile, "models", only);

    let (report, _) = clean(&[rule], &ctx, &request(&["builtin:1"], DeleteMode::Permanent, false), &no_recycle);
    assert_eq!(report.items[0].status, ItemStatus::Skipped);
    assert!(report.items[0].notes.iter().any(|note| note.contains("仅报告")));
    assert!(target.join("weights.bin").exists(), "受保护的文件必须原样保留");
    std::fs::remove_dir_all(&root).ok();
}

// ---------- 保护下沉到条目 ----------

fn protected_layout(root: &Path) -> (SystemCtx, PathBuf) {
    let ctx = SystemCtx::fake(root);
    let cache = ctx.base(RuleBase::UserProfile).unwrap().join("cli-cache");
    write_file(&cache.join("a.bin"), 30);
    write_file(&cache.join("sub").join("b.bin"), 20);
    // 保护根藏在被清理目录的深处：直接子目录，以及更深一层。
    write_file(&cache.join("weights").join("model.bin"), 900);
    write_file(&cache.join("sub").join("keep").join("state.db"), 700);
    // 编辑器的本地历史，按路径段保护。
    write_file(&cache.join("sub").join("LocalHistory").join("x"), 50);
    let mut ctx = ctx;
    ctx.protected_roots.push(cache.join("weights"));
    ctx.protected_roots.push(cache.join("sub").join("keep"));
    (ctx, cache)
}

#[test]
fn scan_size_excludes_protected_content() {
    // 守的是：扫描报出的“可清理”体积必须是真能删掉的量，不含受保护的数据。
    let root = temp_root("protected-scan");
    let (ctx, _) = protected_layout(&root);
    let rule = rule("builtin:1", &ctx, RuleBase::UserProfile, "cli-cache", spec("缓存", RuleBase::UserProfile, "cli-cache"));
    let (report, _) = scan(&[rule], &ctx, ScanOptions::default());
    let stat = &report.stats[0];
    assert_eq!(stat.size, 50, "只计 a.bin 与 sub/b.bin");
    assert!(stat.reason.contains("受保护"), "{}", stat.reason);
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn permanent_clean_keeps_protected_content() {
    // 曾有的缺陷：保护只做在规则目标这一层，整棵目录会被删掉，模型权重和本地历史一起没了。
    let root = temp_root("protected-permanent");
    let (ctx, cache) = protected_layout(&root);
    let rule = rule("builtin:1", &ctx, RuleBase::UserProfile, "cli-cache", spec("缓存", RuleBase::UserProfile, "cli-cache"));
    let (report, _) = clean(&[rule], &ctx, &request(&["builtin:1"], DeleteMode::Permanent, false), &no_recycle);
    assert_eq!(report.items[0].files_deleted, 2);
    assert!(!cache.join("a.bin").exists());
    assert!(!cache.join("sub").join("b.bin").exists());
    assert!(cache.join("weights").join("model.bin").exists(), "保护根内的文件不能删");
    assert!(cache.join("sub").join("keep").join("state.db").exists(), "深层保护根内的文件不能删");
    assert!(cache.join("sub").join("LocalHistory").join("x").exists(), "LocalHistory 不能删");
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn recycle_clean_never_ships_protected_content() {
    // 守的是：送回收站时含受保护内容的子目录不能被整体送走。
    let root = temp_root("protected-recycle");
    let (ctx, cache) = protected_layout(&root);
    let rule = rule("builtin:1", &ctx, RuleBase::UserProfile, "cli-cache", spec("缓存", RuleBase::UserProfile, "cli-cache"));
    let stash = root.join("stash");
    std::fs::create_dir_all(&stash).unwrap();
    let sent = Mutex::new(Vec::new());
    let recycle = stash_recycle(&stash, &sent);
    let (report, _) = clean(&[rule], &ctx, &request(&["builtin:1"], DeleteMode::RecycleBin, false), &recycle);

    assert!(cache.join("weights").join("model.bin").exists(), "保护根内的文件不能进回收站");
    assert!(cache.join("sub").join("keep").join("state.db").exists());
    assert!(cache.join("sub").join("LocalHistory").join("x").exists());
    assert!(!cache.join("a.bin").exists());
    assert!(!cache.join("sub").join("b.bin").exists());
    assert_eq!(report.items[0].files_deleted, 2);
    let sent = sent.lock().unwrap();
    assert_eq!(sent.len(), 2, "只送走两个可清理的文件：{sent:?}");
    let stashed: Vec<_> = std::fs::read_dir(&stash).unwrap().flatten().collect();
    assert_eq!(stashed.len(), 2);
    for item in stashed {
        assert!(item.file_type().unwrap().is_file(), "不能把含受保护内容的目录整体送走");
    }
    std::fs::remove_dir_all(&root).ok();
}

// ---------- 保留期 ----------

fn temp_layout(root: &Path) -> (SystemCtx, PathBuf) {
    let ctx = SystemCtx::fake(root);
    let temp = ctx.base(RuleBase::UserProfile).unwrap().join("Temp");
    write_file(&temp.join("sub").join("old.tmp"), 10);
    write_file(&temp.join("sub").join("new.tmp"), 10);
    age_file(&temp.join("sub").join("old.tmp"), 3);
    (ctx, temp)
}

#[test]
fn recycle_clean_keeps_recent_files_even_inside_directories() {
    // 曾有的缺陷：未到期的文件被正确跳过，但轮到它所在的目录时，整个目录被送进了回收站。
    let root = temp_root("retention-recycle");
    let (ctx, temp) = temp_layout(&root);
    let rule = rule("builtin:1", &ctx, RuleBase::UserProfile, "Temp", spec("临时文件", RuleBase::UserProfile, "Temp"));
    let stash = root.join("stash");
    std::fs::create_dir_all(&stash).unwrap();
    let sent = Mutex::new(Vec::new());
    let recycle = stash_recycle(&stash, &sent);
    let (report, _) = clean(&[rule], &ctx, &request(&["builtin:1"], DeleteMode::RecycleBin, false), &recycle);

    assert!(temp.join("sub").join("new.tmp").exists(), "保留期内的文件不能进回收站");
    assert!(!temp.join("sub").join("old.tmp").exists());
    assert_eq!(report.items[0].files_deleted, 1);
    assert_eq!(report.items[0].files_kept, 1);
    let sent = sent.lock().unwrap();
    assert_eq!(sent.len(), 1, "只送走过期的那一个文件：{sent:?}");
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn temp_retention_setting_can_only_be_more_conservative() {
    // 守的是：设置里的“临时文件保留天数”对自带 minAgeDays 的 Temp 规则也要生效，且只会更保守。
    let root = temp_root("retention-setting");
    let (ctx, _) = temp_layout(&root);
    let mut with_own_days = spec("临时文件", RuleBase::UserProfile, "Temp");
    with_own_days.min_age_days = Some(1);
    let rule = rule("builtin:1", &ctx, RuleBase::UserProfile, "Temp", with_own_days);

    let seven_days = ScanOptions { temp_retention_days: 7, ..ScanOptions::default() };
    let (report, _) = scan(&[rule], &ctx, seven_days);
    let stat = &report.stats[0];
    assert!(!stat.selectable);
    assert_eq!(stat.blocked.as_deref(), Some("最近 7 天的文件已保留"), "3 天前的文件在 7 天保留期内");
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn kept_message_uses_the_rule_own_days() {
    // 曾有的缺陷：所有规则一律显示“最近 1 天”，30 天的规则也这么写。
    let root = temp_root("retention-message");
    let ctx = SystemCtx::fake(&root);
    let target = ctx.base(RuleBase::UserProfile).unwrap().join("sessions");
    write_file(&target.join("a.jsonl"), 10);
    age_file(&target.join("a.jsonl"), 3);
    let mut thirty = spec("会话", RuleBase::UserProfile, "sessions");
    thirty.min_age_days = Some(30);
    let rule = rule("builtin:1", &ctx, RuleBase::UserProfile, "sessions", thirty);

    let (report, _) = scan(&[rule], &ctx, ScanOptions::default());
    assert_eq!(report.stats[0].blocked.as_deref(), Some("最近 30 天的文件已保留"));
    assert!(report.stats[0].reason.contains("只清理 30 天前"), "{}", report.stats[0].reason);
    std::fs::remove_dir_all(&root).ok();
}

// ---------- 结构不变量 ----------

#[test]
fn personal_folder_root_cannot_be_a_directory_target() {
    // 守的是：一条“删目录内容”的规则若指向桌面本身，会清空整个桌面。
    let root = temp_root("folder-root");
    let ctx = SystemCtx::fake(&root);
    let desktop = ctx.base(RuleBase::Desktop).unwrap();
    write_file(&desktop.join("report.docx"), 100);

    let as_directory = spec("桌面", RuleBase::Desktop, "");
    let verdict = safety::check_target(&rule("r", &ctx, RuleBase::Desktop, "", as_directory), desktop, &[], &ctx);
    assert_eq!(verdict, safety::Verdict::Deny("个人文件夹的根目录本身".to_string()));

    // “只删匹配文件”的规则可以把文件夹当目标，因为它只碰匹配到的文件。
    let mut files_only = spec("桌面缩略图", RuleBase::Desktop, "");
    files_only.clean = CleanAction::Files;
    files_only.files_patterns = vec!["Thumbs.db".into()];
    let verdict = safety::check_target(&rule("r", &ctx, RuleBase::Desktop, "", files_only), desktop, &[], &ctx);
    assert_eq!(verdict, safety::Verdict::Allow);
    assert!(desktop.join("report.docx").exists());
    std::fs::remove_dir_all(&root).ok();
}

// ---------- 清理前置条件 ----------

#[test]
fn clean_skips_rules_that_need_admin_when_not_elevated() {
    // 曾有的缺陷：清理时不复查管理员权限，未提权去清系统目录只会得到一堆“拒绝访问”。
    let root = temp_root("clean-admin");
    let mut ctx = SystemCtx::fake(&root);
    ctx.elevated = false;
    let target = ctx.base(RuleBase::Windows).unwrap().join("Temp");
    write_file(&target.join("x.tmp"), 10);
    let mut rule = rule("builtin:1", &ctx, RuleBase::Windows, "Temp", spec("系统临时文件", RuleBase::Windows, "Temp"));
    rule.needs_admin = true;

    let (report, _) = clean(&[rule], &ctx, &request(&["builtin:1"], DeleteMode::Permanent, false), &no_recycle);
    assert_eq!(report.items[0].status, ItemStatus::Skipped);
    assert!(report.items[0].notes.iter().any(|note| note.contains("管理员")));
    assert!(target.join("x.tmp").exists());
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn winsxs_never_goes_through_file_deletion() {
    // 曾有的缺陷：WinSxS 规则没有 command 字段，会落到“删目录”分支，被安全校验拦住才没出事。
    let root = temp_root("winsxs");
    let mut ctx = SystemCtx::fake(&root);
    ctx.elevated = false;
    let target = ctx.base(RuleBase::Windows).unwrap().join("WinSxS");
    write_file(&target.join("component.dll"), 100);
    let mut spec = spec("Windows 组件存储 (WinSxS)", RuleBase::Windows, "WinSxS");
    spec.skip_size = true;
    let mut rule = rule("builtin:1", &ctx, RuleBase::Windows, "WinSxS", spec);
    // 真实的规则加载器会给系统目录下的规则置这个标志；未提权时正是靠它拦住。
    rule.needs_admin = true;

    // 未提权：直接跳过，不会碰任何文件，也不会去跑 DISM。
    let (report, _) = clean(&[rule.clone()], &ctx, &request(&["builtin:1"], DeleteMode::Permanent, false), &no_recycle);
    assert_eq!(report.items[0].status, ItemStatus::Skipped);
    assert!(target.join("component.dll").exists());
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn winsxs_is_handed_to_dism_and_nothing_else() {
    // 曾有的缺陷：WinSxS 在按路径的安全校验里被当成系统关键子树拒掉，提权之后也永远走不到 DISM。
    let root = temp_root("winsxs-dism");
    let mut ctx = SystemCtx::fake(&root);
    ctx.elevated = true;
    let target = ctx.base(RuleBase::Windows).unwrap().join("WinSxS");
    write_file(&target.join("component.dll"), 100);
    let mut spec = spec("Windows 组件存储 (WinSxS)", RuleBase::Windows, "WinSxS");
    spec.skip_size = true;
    let rule = rule("builtin:1", &ctx, RuleBase::Windows, "WinSxS", spec);

    let ran = Mutex::new(Vec::new());
    let runner = |command: &str, _timeout: std::time::Duration, _cancel: &std::sync::atomic::AtomicBool| {
        ran.lock().unwrap().push(command.to_string());
        cleanx_core::clean::CommandOutcome {
            exit_code: Some(0),
            timed_out: false,
            output: String::new(),
        }
    };
    let (report, _) = clean_with_runner(
        &[rule],
        &ctx,
        &request(&["builtin:1"], DeleteMode::Permanent, false),
        &no_recycle,
        &runner,
    );
    assert_eq!(report.items[0].status, ItemStatus::Cleaned);
    assert_eq!(*ran.lock().unwrap(), vec!["Dism /Online /Cleanup-Image /StartComponentCleanup".to_string()]);
    assert!(target.join("component.dll").exists(), "除了 DISM，任何代码都不能碰 WinSxS 里的文件");
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn preview_matches_scan_numbers() {
    // 守的是：预览演算与扫描走同一个计量函数，两者报出的体积必须一致。
    let root = temp_root("preview-matches");
    let (ctx, _) = temp_layout(&root);
    let rule = rule("builtin:1", &ctx, RuleBase::UserProfile, "Temp", spec("临时文件", RuleBase::UserProfile, "Temp"));
    let (scan_report, _) = scan(&[rule.clone()], &ctx, ScanOptions::default());
    let (clean_report, _) = clean(&[rule], &ctx, &request(&["builtin:1"], DeleteMode::RecycleBin, true), &no_recycle);
    assert_eq!(clean_report.items[0].status, ItemStatus::DryRun);
    assert_eq!(clean_report.items[0].bytes_freed, scan_report.stats[0].size);
    assert_eq!(clean_report.items[0].files_kept, 1);
    std::fs::remove_dir_all(&root).ok();
}

// ---------- 规则加载 ----------

#[test]
fn recycle_bin_only_targets_the_current_user() {
    // 曾有的缺陷：把 $Recycle.Bin 下所有读得到的 SID 目录都当作目标，提权时会连别人的回收站一起处理。
    let root = temp_root("recycle-own-sid");
    let mut ctx = SystemCtx::fake(&root);
    let bin = root.join("$Recycle.Bin");
    let mine = bin.join("S-1-5-21-1");
    let theirs = bin.join("S-1-5-21-2");
    write_file(&mine.join("$Rabc"), 10);
    write_file(&theirs.join("$Rxyz"), 10);
    let _ = catalog::load_rules(&mut ctx);
    let rules = catalog::load_rules(&mut ctx);
    let recycle = rules.iter().find(|rule| rule.spec.name == "回收站").expect("回收站规则应存在");
    assert!(!recycle.needs_admin, "清空自己的回收站不需要管理员");
    assert_eq!(recycle.targets.len(), 1, "只指向当前用户的 SID 目录");
    assert!(recycle.targets[0].starts_with(&bin));
    assert_ne!(recycle.targets[0], theirs);
    std::fs::remove_dir_all(&root).ok();
}

#[test]
fn every_loaded_target_passes_or_is_report_only() {
    // 守的是：内置规则与保护根保持一致——除了仅报告规则和有专门处理器的特殊规则，
    // 任何规则的目标都必须通过按路径的安全校验。
    let root = temp_root("rules-consistent");
    let mut ctx = SystemCtx::fake(&root);
    ctx.elevated = true;
    let rules = catalog::load_rules(&mut ctx);
    let mut checked = 0;
    for rule in &rules {
        if rule.spec.clean == CleanAction::ReportOnly
            || rule.spec.kind == RuleKind::Special
            || catalog::special_kind(&rule.spec).is_some()
        {
            continue;
        }
        for target in &rule.targets {
            let verdict = safety::check_target(rule, target, &[], &ctx);
            assert_eq!(
                verdict,
                safety::Verdict::Allow,
                "{} 的目标 {} 没有通过安全校验",
                rule.spec.name,
                target.display()
            );
            checked += 1;
        }
    }
    assert!(checked > 150, "应当检查了上百个目标，实际 {checked}");
    std::fs::remove_dir_all(&root).ok();
}
