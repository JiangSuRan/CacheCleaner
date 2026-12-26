//! 展示用的格式化函数，界面和命令行共用同一套，保证数字口径一致。

use std::time::Duration;

use chrono::TimeZone;

/// 字节数转人类可读。十进制单位，与 Windows 资源管理器一致，如 `6.6 GB`、`812 KB`。
/// 最多一位小数，整数部分为零头时也不补零。
pub fn format_size(bytes: u64) -> String {
    humansize::format_size(bytes, humansize::DECIMAL.decimal_places(1).decimal_zeroes(0))
        .to_string()
        .replacen("kB", "KB", 1)
}

/// 整数加千位分隔符，如 `1,204`。
pub fn format_count(n: u64) -> String {
    let digits = n.to_string();
    let mut out = String::with_capacity(digits.len() + digits.len() / 3);
    for (index, ch) in digits.chars().enumerate() {
        if index > 0 && (digits.len() - index) % 3 == 0 {
            out.push(',');
        }
        out.push(ch);
    }
    out
}

/// Unix 毫秒转本地时间 `YYYY-MM-DD HH:MM`。
pub fn format_datetime(unix_ms: i64) -> String {
    chrono::Local
        .timestamp_millis_opt(unix_ms)
        .single()
        .map(|time| time.format("%Y-%m-%d %H:%M").to_string())
        .unwrap_or_else(|| "—".to_string())
}

pub fn now_unix_ms() -> i64 {
    chrono::Utc::now().timestamp_millis()
}

/// 把比例（0.0 到 1.0）写成百分数。
pub fn format_ratio(ratio: f32) -> String {
    format!("{}%", (ratio.clamp(0.0, 1.0) * 100.0).round() as u32)
}

/// 时长转人类可读：`0.8 秒`、`12 秒`、`2 分 05 秒`。
pub fn format_elapsed(elapsed: Duration) -> String {
    let secs = elapsed.as_secs_f64();
    if secs < 10.0 {
        format!("{secs:.1} 秒")
    } else if secs < 60.0 {
        format!("{} 秒", secs as u64)
    } else {
        format!("{} 分 {:02} 秒", secs as u64 / 60, secs as u64 % 60)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn elapsed_has_sensible_precision() {
        assert_eq!(format_elapsed(Duration::from_millis(840)), "0.8 秒");
        assert_eq!(format_elapsed(Duration::from_millis(12_400)), "12 秒");
        assert_eq!(format_elapsed(Duration::from_millis(125_000)), "2 分 05 秒");
    }

    #[test]
    fn size_uses_decimal_units() {
        assert_eq!(format_size(0), "0 B");
        assert_eq!(format_size(999), "999 B");
        assert_eq!(format_size(1_000), "1 KB");
        assert_eq!(format_size(812_000), "812 KB");
        assert_eq!(format_size(1_000_000_000), "1 GB");
        assert_eq!(format_size(6_600_000_000), "6.6 GB");
        assert_eq!(format_size(12_300_000_000), "12.3 GB");
    }

    #[test]
    fn count_has_separators() {
        assert_eq!(format_count(0), "0");
        assert_eq!(format_count(999), "999");
        assert_eq!(format_count(1_204), "1,204");
        assert_eq!(format_count(1_234_567_890), "1,234,567,890");
    }

    #[test]
    fn datetime_is_never_empty() {
        assert!(!format_datetime(0).is_empty());
        assert!(!format_datetime(253_402_300_799_999).is_empty());
        assert_eq!(format_datetime(i64::MAX), "—");
    }

    #[test]
    fn ratio_rounds_and_clamps() {
        assert_eq!(format_ratio(0.0), "0%");
        assert_eq!(format_ratio(0.436), "44%");
        assert_eq!(format_ratio(1.5), "100%");
    }
}
