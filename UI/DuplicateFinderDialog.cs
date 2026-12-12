using System.Diagnostics;

namespace CacheCleaner;

internal sealed class DuplicateFinderDialog : Form
{
    private readonly TextBox _txtRoot = new() { Width = 340, Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
    private readonly ComboBox _cmbMinSize = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly Button _btnBrowse = new() { Text = "选择目录", AutoSize = true };
    private readonly Button _btnScan = new() { Text = "开始查找", AutoSize = true };
    private readonly Button _btnCancel = new() { Text = "取消", AutoSize = true, Enabled = false };
    private readonly Button _btnSelectOld = new() { Text = "保留最旧并勾选副本", AutoSize = true, Enabled = false };
    private readonly Button _btnSelectNew = new() { Text = "保留最新并勾选副本", AutoSize = true, Enabled = false };
    private readonly Button _btnDelete = new() { Text = "移至回收站", AutoSize = true, Enabled = false };
    private readonly Label _lblStatus = new() { Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(10, 8, 10, 4), AutoEllipsis = true };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = Color.White,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        RowTemplate = { Height = 28 }
    };

    private List<DuplicateGroup> _groups = [];
    private CancellationTokenSource? _cts;

    internal DuplicateFinderDialog()
    {
        Text = "重复大文件查找（三级哈希校验）";
        Size = new Size(1060, 680);
        MinimumSize = new Size(860, 500);
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font(Theme.FontFamily, 9.5F);
        BackColor = Color.White;

        _cmbMinSize.Items.AddRange(["≥ 1 MB", "≥ 10 MB", "≥ 50 MB", "≥ 100 MB"]);
        _cmbMinSize.SelectedIndex = 1;

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 76,
            Padding = new Padding(10, 8, 10, 4),
            WrapContents = true
        };
        top.Controls.AddRange([
            new Label { Text = "目录:", AutoSize = true, Padding = new Padding(0, 6, 0, 0) },
            _txtRoot, _btnBrowse,
            new Label { Text = "最小体积:", AutoSize = true, Padding = new Padding(8, 6, 0, 0) },
            _cmbMinSize, _btnScan, _btnCancel, _btnSelectOld, _btnSelectNew, _btnDelete
        ]);

        var hint = new Label
        {
            Dock = DockStyle.Top,
            Height = 28,
            Padding = new Padding(12, 4, 12, 0),
            ForeColor = Theme.TextSub,
            Text = "采用「体积 → 头尾 8KB 快速指纹 → 全量 SHA-256」三级校验，确保内容完全一致；删除操作默认移至回收站以便反悔。"
        };

        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Checked", HeaderText = "删除", Width = 54, FillWeight = 8 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Group", HeaderText = "重复组", ReadOnly = true, FillWeight = 12 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Size", HeaderText = "单文件大小", ReadOnly = true, FillWeight = 14 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Modified", HeaderText = "修改时间", ReadOnly = true, FillWeight = 18 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Path", HeaderText = "文件路径", ReadOnly = true, FillWeight = 48 });

        var ctxMenu = new ContextMenuStrip();
        ctxMenu.Items.Add("在资源管理器中定位文件", null, (_, _) =>
        {
            if (_grid.CurrentRow?.Cells["Path"].Value is string p && File.Exists(p))
                try { Process.Start("explorer.exe", $"/select,\"{p}\""); } catch { }
        });
        ctxMenu.Items.Add("复制文件路径", null, (_, _) =>
        {
            if (_grid.CurrentRow?.Cells["Path"].Value is string p)
                try { Clipboard.SetText(p); } catch { }
        });
        _grid.ContextMenuStrip = ctxMenu;
        Disposed += (_, _) => ctxMenu.Dispose();

        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewCheckBoxCell)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellValueChanged += (_, _) => UpdateSelectionStatus();

        Controls.Add(_grid);
        Controls.Add(hint);
        Controls.Add(top);
        Controls.Add(_lblStatus);

        _btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { InitialDirectory = _txtRoot.Text, Description = "选择要扫描重复文件的目录" };
            if (dlg.ShowDialog(this) == DialogResult.OK) _txtRoot.Text = dlg.SelectedPath;
        };
        _btnScan.Click += async (_, _) => await RunScanAsync();
        _btnCancel.Click += (_, _) => _cts?.Cancel();
        _btnSelectOld.Click += (_, _) => SmartSelect(keepOldest: true);
        _btnSelectNew.Click += (_, _) => SmartSelect(keepOldest: false);
        _btnDelete.Click += (_, _) => DeleteSelectedToRecycleBin();

        FormClosing += (_, _) => _cts?.Cancel();
    }

    private long SelectedMinBytes => _cmbMinSize.SelectedIndex switch
    {
        0 => 1L * 1024 * 1024,
        1 => 10L * 1024 * 1024,
        2 => 50L * 1024 * 1024,
        _ => 100L * 1024 * 1024
    };

    private async Task RunScanAsync()
    {
        if (_cts != null) return;
        string root = _txtRoot.Text.Trim();
        if (!Directory.Exists(root))
        {
            MessageBox.Show(this, "所选目录不存在。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _cts = new CancellationTokenSource();
        SetBusy(true);
        _grid.Rows.Clear();
        _groups = [];
        _lblStatus.Text = "正在初始化重复文件扫描...";

        try
        {
            long minBytes = SelectedMinBytes;
            var progress = new Progress<string>(msg => { if (!IsDisposed) _lblStatus.Text = msg; });
            _groups = await Task.Run(() => DuplicateFileScanner.Scan(root, minBytes, progress, _cts.Token));

            int groupId = 0;
            foreach (var g in _groups)
            {
                groupId++;
                var bg = (groupId % 2 == 0) ? Color.FromArgb(248, 251, 255) : Color.White;
                foreach (var file in g.Files)
                {
                    DateTime mtime = DateTime.MinValue;
                    try { mtime = File.GetLastWriteTime(file); } catch { }
                    int idx = _grid.Rows.Add(false, $"第 {groupId} 组 ({g.Files.Count} 份)", CacheScanner.FormatSize(g.FileSize),
                        mtime == DateTime.MinValue ? "-" : mtime.ToString("yyyy-MM-dd HH:mm"), file);
                    _grid.Rows[idx].Tag = (GroupIndex: groupId, Size: g.FileSize, Modified: mtime, Path: file);
                    _grid.Rows[idx].DefaultCellStyle.BackColor = bg;
                }
            }

            long reclaim = _groups.Sum(g => g.ReclaimableBytes);
            _lblStatus.Text = _groups.Count == 0
                ? "未发现符合条件的重复文件。"
                : $"发现 {_groups.Count} 组重复文件（共 {_groups.Sum(g => g.Files.Count)} 份），最高可回收 {CacheScanner.FormatSize(reclaim)}。";
        }
        catch (OperationCanceledException) { _lblStatus.Text = "已取消扫描。"; }
        catch (Exception ex) { _lblStatus.Text = $"扫描失败：{ex.Message}"; }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
        }
    }

    private void SmartSelect(bool keepOldest)
    {
        var rowsByGroup = _grid.Rows.Cast<DataGridViewRow>()
            .Where(r => r.Tag is ValueTuple<int, long, DateTime, string>)
            .GroupBy(r => ((int GroupIndex, long Size, DateTime Modified, string Path))r.Tag!);

        var grouped = _grid.Rows.Cast<DataGridViewRow>()
            .Where(r => r.Tag != null)
            .GroupBy(r => (((int, long, DateTime, string))r.Tag!).Item1);

        foreach (var grp in grouped)
        {
            var ordered = keepOldest
                ? grp.OrderBy(r => (((int, long, DateTime, string))r.Tag!).Item3).ToList()
                : grp.OrderByDescending(r => (((int, long, DateTime, string))r.Tag!).Item3).ToList();
            for (int i = 0; i < ordered.Count; i++)
                ordered[i].Cells["Checked"].Value = i > 0;
        }
        _grid.EndEdit();
        UpdateSelectionStatus();
    }

    private void UpdateSelectionStatus()
    {
        int count = 0;
        long bytes = 0;
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Cells["Checked"].Value is true && row.Tag is ValueTuple<int, long, DateTime, string> info)
            {
                count++;
                bytes += info.Item2;
            }
        }
        _btnDelete.Enabled = _cts == null && count > 0;
        if (count > 0)
            _lblStatus.Text = $"已勾选 {count} 个重复副本（将回收 {CacheScanner.FormatSize(bytes)}，删除后可在系统回收站恢复）";
    }

    private void DeleteSelectedToRecycleBin()
    {
        _grid.EndEdit();
        var targets = new List<(DataGridViewRow Row, string Path, long Size)>();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Cells["Checked"].Value is true && row.Tag is ValueTuple<int, long, DateTime, string> info)
                targets.Add((row, info.Item4, info.Item2));
        }
        if (targets.Count == 0) return;

        // 防止用户误把某组所有副本全部删光
        var checkedByGroup = _grid.Rows.Cast<DataGridViewRow>()
            .Where(r => r.Tag != null)
            .GroupBy(r => (((int, long, DateTime, string))r.Tag!).Item1)
            .Where(g => g.All(r => r.Cells["Checked"].Value is true))
            .Count();

        string extraWarn = checkedByGroup > 0
            ? $"\n\n警告：有 {checkedByGroup} 个重复组的所有副本都被勾选，确认不保留任何一份吗？"
            : "";

        long totalBytes = targets.Sum(t => t.Size);
        if (MessageBox.Show(this,
                $"确认将 {targets.Count} 个重复文件（共 {CacheScanner.FormatSize(totalBytes)}）移至系统回收站？{extraWarn}",
                "确认移至回收站", MessageBoxButtons.OKCancel,
                checkedByGroup > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.OK)
            return;

        int moved = 0, failed = 0;
        long freed = 0;
        foreach (var (row, path, size) in targets)
        {
            if (DuplicateFileScanner.MoveToRecycleBin(path))
            {
                moved++;
                freed += size;
                _grid.Rows.Remove(row);
            }
            else
            {
                failed++;
            }
        }

        _lblStatus.Text = $"已将 {moved} 个重复文件移至回收站，释放 {CacheScanner.FormatSize(freed)}" + (failed > 0 ? $"（{failed} 个失败/受保护）" : "");
        UpdateSelectionStatus();
    }

    private void SetBusy(bool busy)
    {
        _txtRoot.Enabled = _cmbMinSize.Enabled = _btnBrowse.Enabled = _btnScan.Enabled = !busy;
        _btnCancel.Enabled = busy;
        bool hasRows = !busy && _grid.Rows.Count > 0;
        _btnSelectOld.Enabled = _btnSelectNew.Enabled = hasRows;
        UpdateSelectionStatus();
    }
}
