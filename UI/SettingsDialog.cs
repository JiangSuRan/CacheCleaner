using System.Diagnostics;

namespace CacheCleaner;

internal sealed class SettingsDialog : Form
{
    private readonly ComboBox _cmbTempDays = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
    private readonly CheckBox _chkRebootDelete = new() { Text = "允许登记被占用文件在下次重启时自动删除（MoveFileEx）", AutoSize = true };
    private readonly CheckBox _chkWinapp2 = new() { Text = "启用 Winapp2.ini 社区规则扩展包（自动经安全白名单与保护路径双重过滤）", AutoSize = true };
    private readonly Label _lblWinapp2Status = new() { AutoSize = true, ForeColor = Theme.TextSub };
    private readonly ListBox _lstExclusions = new() { Height = 150, Width = 540 };

    public bool RulesChanged { get; private set; }

    internal SettingsDialog()
    {
        Text = "设置与规则管理";
        Size = new Size(640, 560);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font(Theme.FontFamily, 9.5F);
        BackColor = Color.White;

        var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(18) };

        int y = 14;
        panel.Controls.Add(new Label { Text = "临时文件保留天数（Windows / 系统 Temp）", Location = new Point(18, y), AutoSize = true, Font = Theme.BodyBoldFont });
        y += 28;
        _cmbTempDays.Items.AddRange([
            "0 天（清理全部未占用临时文件）",
            "1 天（默认，24 小时前）",
            "3 天（3 天前）",
            "7 天（保守，7 天前）"
        ]);
        _cmbTempDays.SelectedIndex = AppSettings.TempRetentionDays switch
        {
            0 => 0,
            1 => 1,
            3 => 2,
            _ => 3
        };
        _cmbTempDays.Location = new Point(18, y);
        panel.Controls.Add(_cmbTempDays);

        y += 40;
        _chkRebootDelete.Checked = AppSettings.EnableRebootDelete;
        _chkRebootDelete.Location = new Point(18, y);
        panel.Controls.Add(_chkRebootDelete);

        y += 34;
        _chkWinapp2.Checked = AppSettings.EnableWinapp2;
        _chkWinapp2.Location = new Point(18, y);
        panel.Controls.Add(_chkWinapp2);

        y += 28;
        _lblWinapp2Status.Location = new Point(38, y);
        var btnImportWinapp2 = new Button { Text = "导入 Winapp2.ini...", Location = new Point(440, y - 4), Width = 142, Height = 28 };
        btnImportWinapp2.Click += (_, _) => ImportWinapp2();
        panel.Controls.Add(_lblWinapp2Status);
        panel.Controls.Add(btnImportWinapp2);
        RefreshWinapp2Status();

        y += 42;
        panel.Controls.Add(new Label { Text = "排除路径白名单（扫描与清理均永久跳过这些目录或文件）", Location = new Point(18, y), AutoSize = true, Font = Theme.BodyBoldFont });
        y += 26;
        _lstExclusions.Location = new Point(18, y);
        RefreshExclusions();
        panel.Controls.Add(_lstExclusions);

        y += _lstExclusions.Height + 10;
        var btnAddExcl = new Button { Text = "添加目录...", Location = new Point(18, y), Width = 100, Height = 28 };
        var btnRemoveExcl = new Button { Text = "移除选中", Location = new Point(126, y), Width = 92, Height = 28 };
        var btnOpenLogs = new Button { Text = "打开日志目录", Location = new Point(352, y), Width = 108, Height = 28 };
        var btnOpenData = new Button { Text = "打开配置目录", Location = new Point(468, y), Width = 108, Height = 28 };

        btnAddExcl.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "选择要永久排除的目录" };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                AppSettings.AddExclusion(dlg.SelectedPath);
                RefreshExclusions();
                RulesChanged = true;
            }
        };
        btnRemoveExcl.Click += (_, _) =>
        {
            if (_lstExclusions.SelectedItem is string p)
            {
                AppSettings.RemoveExclusion(p);
                RefreshExclusions();
                RulesChanged = true;
            }
        };
        btnOpenLogs.Click += (_, _) => OpenFolder(CleanLog.LogDir);
        btnOpenData.Click += (_, _) => OpenFolder(AppSettings.DataDir);
        panel.Controls.AddRange([btnAddExcl, btnRemoveExcl, btnOpenLogs, btnOpenData]);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 54, BackColor = Color.FromArgb(248, 250, 254) };
        var btnOk = new Button
        {
            Text = "保存",
            Width = 92,
            Height = 32,
            Location = new Point(416, 11),
            BackColor = Theme.Primary,
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        btnOk.FlatAppearance.BorderSize = 0;
        var btnCancel = new Button { Text = "取消", Width = 86, Height = 32, Location = new Point(518, 11) };

        btnOk.Click += (_, _) =>
        {
            int days = _cmbTempDays.SelectedIndex switch { 0 => 0, 1 => 1, 2 => 3, _ => 7 };
            if (days != AppSettings.TempRetentionDays || _chkWinapp2.Checked != AppSettings.EnableWinapp2)
                RulesChanged = true;

            AppSettings.TempRetentionDays = days;
            AppSettings.EnableRebootDelete = _chkRebootDelete.Checked;
            AppSettings.EnableWinapp2 = _chkWinapp2.Checked;
            AppSettings.Persist();
            DialogResult = DialogResult.OK;
            Close();
        };
        btnCancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        bottom.Controls.AddRange([btnOk, btnCancel]);

        Controls.Add(panel);
        Controls.Add(bottom);
        AcceptButton = btnOk;
        CancelButton = btnCancel;
    }

    private void RefreshExclusions()
    {
        _lstExclusions.Items.Clear();
        foreach (var p in AppSettings.ExcludedPaths.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            _lstExclusions.Items.Add(p);
    }

    private void RefreshWinapp2Status()
    {
        int count = Winapp2Importer.LoadActiveRules().Count;
        _lblWinapp2Status.Text = count > 0
            ? $"已加载 {count} 条 Winapp2.ini 扩展规则"
            : "当前未导入 Winapp2.ini（支持从开源社区下载后一键导入）";
    }

    private void ImportWinapp2()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "选择 Winapp2.ini 规则文件",
            Filter = "Winapp2 规则文件 (*.ini)|*.ini|所有文件 (*.*)|*.*"
        };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            int count = Winapp2Importer.ImportFromFile(ofd.FileName);
            MessageBox.Show(this, $"成功导入 Winapp2.ini，共解析 {count} 条规则。", "导入成功",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            _chkWinapp2.Checked = true;
            RulesChanged = true;
            RefreshWinapp2Status();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"导入失败：{ex.Message}", "导入失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start("explorer.exe", path);
        }
        catch { }
    }
}
