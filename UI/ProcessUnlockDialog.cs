namespace CacheCleaner;

internal enum ProcessUnlockAction
{
    Cancel,
    SkipLocked,
    CloseSelectedAndClean
}

internal sealed class ProcessUnlockDialog : Form
{
    private readonly DataGridView _grid;
    private readonly CheckBox _chkForce;
    private readonly List<string> _selectedProcesses = [];

    public ProcessUnlockAction Action { get; private set; } = ProcessUnlockAction.Cancel;
    public IReadOnlyList<string> ProcessesToClose => _selectedProcesses;
    public bool ForceKillAfterGraceful => _chkForce.Checked;

    internal ProcessUnlockDialog(List<(string ProcessName, List<CacheItem> BlockedItems)> blockers)
    {
        Text = "检测到程序占用待清理缓存";
        Size = new Size(760, 440);
        MinimumSize = new Size(640, 360);
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font(Theme.FontFamily, 9.5F);
        BackColor = Color.White;

        var totalBlocked = blockers.SelectMany(b => b.BlockedItems).Distinct().Sum(i => i.SizeBytes);

        var header = new Label
        {
            Dock = DockStyle.Top,
            Height = 58,
            Padding = new Padding(14, 12, 14, 6),
            Text = $"以下正在运行的程序会锁定您已勾选的缓存（合计约 {CacheScanner.FormatSize(totalBlocked)}）。\n勾选要自动关闭的程序后点击「关闭并清理」，或选择「跳过这些项继续」。",
            ForeColor = Theme.TextMain
        };

        _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BackgroundColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            RowTemplate = { Height = 30 }
        };
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Close", HeaderText = "关闭", Width = 54, FillWeight = 10 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Proc", HeaderText = "进程名", ReadOnly = true, FillWeight = 22 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Size", HeaderText = "受阻空间", ReadOnly = true, FillWeight = 18 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Items", HeaderText = "受影响的缓存项", ReadOnly = true, FillWeight = 50 });

        foreach (var (proc, items) in blockers)
        {
            bool safe = ProcessLockDetector.IsSafeToClose(proc);
            long size = items.Sum(i => i.SizeBytes);
            string summary = string.Join("、", items.Take(3).Select(i => i.Name)) + (items.Count > 3 ? $" 等 {items.Count} 项" : "");
            int idx = _grid.Rows.Add(safe, proc, CacheScanner.FormatSize(size), summary);
            _grid.Rows[idx].Tag = proc;
            if (!safe)
            {
                _grid.Rows[idx].Cells["Close"].ReadOnly = true;
                _grid.Rows[idx].DefaultCellStyle.ForeColor = Theme.TextSub;
            }
        }

        _chkForce = new CheckBox
        {
            Text = "若程序 3.5 秒内未响应优雅退出，则强制结束进程",
            AutoSize = true,
            Checked = false,
            Location = new Point(14, 14)
        };

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Color.FromArgb(248, 250, 254) };
        var btnCloseAndClean = new Button
        {
            Text = "关闭所选程序并清理",
            Width = 158,
            Height = 32,
            BackColor = Theme.Primary,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        btnCloseAndClean.FlatAppearance.BorderSize = 0;

        var btnSkip = new Button
        {
            Text = "跳过占用项继续",
            Width = 132,
            Height = 32,
            FlatStyle = FlatStyle.System,
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };

        var btnCancel = new Button
        {
            Text = "取消",
            Width = 82,
            Height = 32,
            FlatStyle = FlatStyle.System,
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };

        bottom.Resize += (_, _) =>
        {
            btnCancel.Location = new Point(bottom.Width - btnCancel.Width - 14, 12);
            btnSkip.Location = new Point(btnCancel.Left - btnSkip.Width - 8, 12);
            btnCloseAndClean.Location = new Point(btnSkip.Left - btnCloseAndClean.Width - 8, 12);
        };

        btnCloseAndClean.Click += (_, _) =>
        {
            _grid.EndEdit();
            _selectedProcesses.Clear();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.Cells["Close"].Value is true && row.Tag is string proc)
                    _selectedProcesses.Add(proc);
            }
            Action = _selectedProcesses.Count > 0
                ? ProcessUnlockAction.CloseSelectedAndClean
                : ProcessUnlockAction.SkipLocked;
            DialogResult = DialogResult.OK;
            Close();
        };

        btnSkip.Click += (_, _) =>
        {
            Action = ProcessUnlockAction.SkipLocked;
            DialogResult = DialogResult.OK;
            Close();
        };

        btnCancel.Click += (_, _) =>
        {
            Action = ProcessUnlockAction.Cancel;
            DialogResult = DialogResult.Cancel;
            Close();
        };

        bottom.Controls.AddRange([_chkForce, btnCloseAndClean, btnSkip, btnCancel]);

        var gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 0, 14, 8) };
        gridHost.Controls.Add(_grid);

        Controls.Add(gridHost);
        Controls.Add(header);
        Controls.Add(bottom);
        CancelButton = btnCancel;
    }
}
