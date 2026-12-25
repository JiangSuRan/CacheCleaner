namespace CacheCleaner.Presentation;

/// <summary>界面数字/日期短格式。</summary>
public static class SizeFormat
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>
    /// 自适应大小：≤3 位有效数字（100 以上取整、10 以上一位小数、其余两位，并去掉尾随 0）。
    /// 字节区间是精确整数，不做有效位截断。incomplete 时前缀「≥」表示统计不完整。
    /// </summary>
    public static string Adaptive(long bytes, bool incomplete = false)
    {
        if (bytes <= 0) return "0 B";
        int unitIndex = 0;
        double size = bytes;
        while (size >= 1024 && unitIndex < Units.Length - 1)
        {
            size /= 1024;
            unitIndex++;
        }

        // 三选一精度后去尾随 0：1.50 -> 1.5，1.00 -> 1
        string text = (size >= 100 ? size.ToString("F0") : size >= 10 ? size.ToString("F1") : size.ToString("F2"))
            .TrimEnd('0').TrimEnd('.');
        return (incomplete ? "≥" : "") + text + " " + Units[unitIndex];
    }

    /// <summary>短日期：12-22 14:05。</summary>
    public static string ShortDate(DateTime time) => time.ToString("MM-dd HH:mm");
}
