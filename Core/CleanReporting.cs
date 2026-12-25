namespace CacheCleaner;

/// <summary>失败原因分类：被占用 / 权限或系统保护 / 其它</summary>
public enum FailureKind
{
    Locked,
    Denied,
    Other
}

/// <summary>
/// 按目录聚合的失败分组：把「失败明细」从逐文件噪声（Defender 保护目录动辄上百条）
/// 收敛为一组一行、带数量和至多 3 条示例的可读汇总。对受保护目录只做诚实报告。
/// </summary>
public readonly record struct FailureGroup(FailureKind Kind, string Directory, int Count, IReadOnlyList<string> Samples)
{
    public string KindLabel => Kind switch
    {
        FailureKind.Locked => "被占用",
        FailureKind.Denied => "权限或系统保护",
        _ => "其它失败"
    };
}
