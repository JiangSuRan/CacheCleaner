using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace CacheCleaner;

public class MainForm : Form
{
    private UiState _state = UiState.Idle;

    private SoftPanel _titleBar = null!;
    private SoftPanel _headerTitle = null!;
    private SoftPanel _headerToolbar = null!;
    private SoftPanel _statusArea = null!;
    private SoftPanel contentPanel = null!;

    private Label lblBarTitle = null!;
    private CaptionButton btnMin = null!;
    private CaptionButton btnMax = null!;
    private CaptionButton btnClose = null!;

    private Label lblTitle = null!;
    private Label lblSubTitle = null!;
    private DriveSpaceBar _driveSpaceBar = null!;

    private GradientButton btnScan = null!;
    private GradientButton btnClean = null!;
    private GradientButton btnSelectAll = null!;
    private GradientButton btnSelectNone = null!;
    private GradientButton btnSafePreset = null!;
    private GradientButton btnCancel = null!;
    private GradientButton btnTrend = null!;
    private GradientButton btnGrowth = null!;

    private AnimeDataGridView dgv = null!;
    private Label lblSection = null!;
    private Label lblFound = null!;
    private Label lblEmpty = null!;
    private ComboBox _cmbCategory = null!;
    private TextBox _txtSearch = null!;
    private CheckBox _chkOnlyChecked = null!;

    private Label lblStateDot = null!;
    private Label lblCount = null!;
    private Label lblStateTitle = null!;
    private Label lblStateDetail = null!;
    private Label lblReclaim = null!;
    private Label lblSelected = null!;
    private CheckBox chkPreview = null!;

    private ProgressLite progress = null!;

    private CancellationTokenSource? _cts;
    private int _hoverRow = -1;
    private bool _layoutReady;
    private bool _suppressFilter;

    public MainForm()
    {
        SetupForm();
        SetupControls();
        _layoutReady = true;
        LayoutUI();
        SetControlsEnabled(true);
        RefreshDriveSpace();

        AppSettings.Load();
        chkPreview.Checked = AppSettings.PreviewMode;
        FormClosing += (_, _) =>
        {
            var names = new List<string>();
            for (int i = 0; i < dgv.Rows.Count; i++)
                if (dgv.Rows[i].Cells["Checked"].Value is true && dgv.Rows[i].Tag is CacheItem item && !item.NeverAutoCheck)
                    names.Add(item.Name);
            AppSettings.Save(chkPreview.Checked, names);
        };
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 0x2;
    private const int WM_NCHITTEST = 0x84;
    private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

    private void TitleBar_MouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (e.Clicks == 2)
        {
            ToggleMaximize();
            return;
        }
        ReleaseCapture();
        SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero);
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        btnMax.SetGlyph(WindowState == FormWindowState.Maximized ? '' : '');
        LayoutUI();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            var pt = PointToClient(new Point((int)(m.LParam.ToInt64() & 0xFFFF), (int)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
            const int grip = 6;
            bool left = pt.X <= grip;
            bool right = pt.X >= ClientSize.Width - grip;
            bool top = pt.Y <= grip;
            bool bottom = pt.Y >= ClientSize.Height - grip;

            if (top && left) { m.Result = (IntPtr)HTTOPLEFT; return; }
            if (top && right) { m.Result = (IntPtr)HTTOPRIGHT; return; }
            if (bottom && left) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
            if (bottom && right) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
            if (left) { m.Result = (IntPtr)HTLEFT; return; }
            if (right) { m.Result = (IntPtr)HTRIGHT; return; }
            if (top) { m.Result = (IntPtr)HTTOP; return; }
            if (bottom) { m.Result = (IntPtr)HTBOTTOM; return; }
        }
        base.WndProc(ref m);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutUI();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int round = 2;
            DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        }
        catch { }
    }

    private const int BarH = 40;
    private const int TitleH = 60;
    private const int ToolbarH = 46;
    private const int StatusH = 46;
    private const int ProgressH = 6;

    private void SetupForm()
    {
        Text = "Cache Cleaner v6.0";
        FormBorderStyle = FormBorderStyle.None;
        Size = new Size(1220, 760);
        MinimumSize = new Size(1060, 660);
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = true;
        BackColor = Theme.PageBg;
        DoubleBuffered = true;
    }

    private void SetupControls()
    {
        _titleBar = new SoftPanel { VeilAlpha = 170 };
        _titleBar.MouseDown += TitleBar_MouseDown;

        lblBarTitle = new Label
        {
            Text = "◇  C盘缓存清理 v6.0",
            Font = new Font(Theme.FontFamily, 11F, FontStyle.Bold),
            ForeColor = Theme.TextMain,
            AutoSize = true,
            BackColor = Color.Transparent
        };
        _titleBar.Controls.Add(lblBarTitle);
        lblBarTitle.MouseDown += TitleBar_MouseDown;

        btnMin = new CaptionButton('', CaptionKind.Minimize);
        btnMax = new CaptionButton('', CaptionKind.Maximize);
        btnClose = new CaptionButton('', CaptionKind.Close);
        btnMax.Click += (_, _) => ToggleMaximize();
        _titleBar.Controls.AddRange([btnMin, btnMax, btnClose]);
        Controls.Add(_titleBar);

        _headerTitle = new SoftPanel { VeilAlpha = 170 };

        lblTitle = new Label
        {
            Text = "C盘缓存清理",
            Font = new Font(Theme.FontFamily, 18.5F, FontStyle.Bold),
            ForeColor = Theme.TextMain,
            AutoSize = true,
            BackColor = Color.Transparent
        };
        lblSubTitle = new Label
        {
            Text = "Cache Cleaner v6.0",
            Font = Theme.SubTitleFont,
            ForeColor = Theme.TextSub,
            AutoSize = true,
            BackColor = Color.Transparent
        };
        _driveSpaceBar = new DriveSpaceBar();
        _headerTitle.Controls.AddRange([lblTitle, lblSubTitle, _driveSpaceBar]);
        Controls.Add(_headerTitle);

        _headerToolbar = new SoftPanel { VeilAlpha = 190 };

        btnScan = MakeButton("扫描缓存", '', ButtonStyle.Primary);
        btnClean = MakeButton("清理选中", '', ButtonStyle.Secondary);
        btnSelectAll = MakeButton("全选", '', ButtonStyle.Ghost);
        btnSelectNone = MakeButton("取消选择", '', ButtonStyle.Ghost);
        btnSafePreset = MakeButton("仅选安全项", '', ButtonStyle.Ghost);
        btnCancel = MakeButton("取消扫描", '', ButtonStyle.Ghost);
        btnGrowth = MakeButton("增长诊断", '', ButtonStyle.Secondary);
        btnTrend = MakeButton("更多工具", '', ButtonStyle.Secondary);

        btnScan.Click += BtnScan_Click;
        btnClean.Click += BtnClean_Click;
        btnSelectAll.Click += (_, _) => SetAllChecked(true);
        btnSelectNone.Click += (_, _) => SetAllChecked(false);
        btnSafePreset.Click += (_, _) => ApplySafePreset();
        btnCancel.Click += (_, _) => _cts?.Cancel();
        btnGrowth.Click += (_, _) => { using var dialog = new GrowthDialog(); dialog.ShowDialog(this); };

        var toolsMenu = new ContextMenuStrip();
        toolsMenu.Items.Add("全盘占用扫描", null, (_, _) =>
        {
            using var dialog = new DiskUsageDialog(dgv.Rows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<CacheItem>().ToList());
            dialog.ShowDialog(this);
        });
        toolsMenu.Items.Add("选择项目目录扫描", null, BtnProjectScan_Click);
        toolsMenu.Items.Add("重复大文件查找", null, (_, _) =>
        {
            using var dialog = new DuplicateFinderDialog();
            dialog.ShowDialog(this);
            RefreshDriveSpace();
        });
        toolsMenu.Items.Add(new ToolStripSeparator());
        toolsMenu.Items.Add("设置与规则管理...", null, (_, _) => OpenSettingsDialog());
        toolsMenu.Items.Add("导入 Winapp2.ini 社区规则...", null, (_, _) => ImportWinapp2Quick());
        toolsMenu.Items.Add("打开审计日志目录", null, (_, _) =>
        {
            try { Directory.CreateDirectory(CleanLog.LogDir); Process.Start("explorer.exe", CleanLog.LogDir); } catch { }
        });

        btnTrend.ContextMenuStrip = toolsMenu;
        btnTrend.Click += (_, _) => toolsMenu.Show(btnTrend, new Point(0, btnTrend.Height));
        Disposed += (_, _) => toolsMenu.Dispose();

        foreach (var b in new[] { btnScan, btnClean, btnSelectAll, btnSelectNone, btnSafePreset, btnCancel, btnGrowth, btnTrend })
        {
            FitButton(b);
            if (b.Width < 84) b.Width = 84;
        }

        _headerToolbar.Controls.AddRange([btnScan, btnClean, btnSelectAll, btnSelectNone, btnSafePreset, btnCancel, btnGrowth, btnTrend]);
        Controls.Add(_headerToolbar);

        contentPanel = new SoftPanel { VeilAlpha = _state.VeilAlpha() };

        lblSection = new Label
        {
            Text = "扫描结果",
            Font = Theme.BodyBoldFont,
            ForeColor = Theme.TextMain,
            AutoSize = true,
            BackColor = Color.Transparent
        };
        lblFound = new Label
        {
            Text = "",
            Font = Theme.SmallFont,
            ForeColor = Theme.TextSub,
            AutoSize = true,
            BackColor = Color.Transparent
        };
        lblEmpty = new Label
        {
            Text = "还没有扫描缓存\n点击「扫描缓存」，看看 C 盘藏了什么",
            Font = new Font(Theme.FontFamily, 13F),
            ForeColor = Theme.TextSub,
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Color.Transparent,
            Visible = true
        };

        var listPanel = new RoundedContainer { Dock = DockStyle.Fill, Padding = new Padding(1) };
        contentPanel.Controls.Add(listPanel);
        Controls.Add(contentPanel);

        dgv = new AnimeDataGridView(this)
        {
            Dock = DockStyle.Fill,
            BackgroundColor = Color.White,
            BorderStyle = BorderStyle.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            GridColor = Color.FromArgb(0xE8, 0xEE, 0xF6),
            EnableHeadersVisualStyles = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            ReadOnly = false,
            MultiSelect = false,
            ShowCellToolTips = true,
            Font = new Font(Theme.FontFamily, 11F),
            ColumnHeadersDefaultCellStyle =
            {
                BackColor = Color.FromArgb(0xF2, 0xF6, 0xFB),
                ForeColor = Theme.TextMain,
                Font = new Font(Theme.FontFamily, 11F, FontStyle.Bold),
                Alignment = DataGridViewContentAlignment.MiddleLeft,
                SelectionBackColor = Color.FromArgb(0xF2, 0xF6, 0xFB),
                SelectionForeColor = Theme.TextMain
            },
            ColumnHeadersHeight = 34,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            DefaultCellStyle =
            {
                BackColor = Color.White,
                ForeColor = Theme.TextMain,
                SelectionBackColor = Color.FromArgb(0xEA, 0xF2, 0xFF),
                SelectionForeColor = Theme.TextMain,
                Padding = new Padding(Theme.SpaceS, 0, Theme.SpaceS, 0),
                WrapMode = DataGridViewTriState.False
            },
            AlternatingRowsDefaultCellStyle =
            {
                BackColor = Color.FromArgb(0xFA, 0xFC, 0xFF),
                ForeColor = Theme.TextMain,
                SelectionBackColor = Color.FromArgb(0xEA, 0xF2, 0xFF),
                SelectionForeColor = Theme.TextMain,
                Padding = new Padding(Theme.SpaceS, 0, Theme.SpaceS, 0),
                WrapMode = DataGridViewTriState.False
            },
            RowTemplate = { Height = 36 }
        };

        var colCheck = new DataGridViewCheckBoxColumn
        {
            Name = "Checked", HeaderText = "", Width = 42,
            TrueValue = true, FalseValue = false, IndeterminateValue = false
        };
        var colName = new DataGridViewTextBoxColumn
        {
            Name = "Name", HeaderText = "缓存项目", ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 44,
            SortMode = DataGridViewColumnSortMode.Automatic
        };
        var colCategory = new DataGridViewTextBoxColumn
        {
            Name = "Category", HeaderText = "分类", Width = 92, ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.Automatic,
            DefaultCellStyle = new DataGridViewCellStyle { ForeColor = Theme.TextSub }
        };
        var colSize = new DataGridViewTextBoxColumn
        {
            Name = "Size", HeaderText = "大小", Width = 112, ReadOnly = true,
            DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight }
        };
        var colDesc = new DataGridViewTextBoxColumn
        {
            Name = "Desc", HeaderText = "说明", ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 56,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };
        var colRisk = new DataGridViewTextBoxColumn
        {
            Name = "Risk", HeaderText = "风险", Width = 66, ReadOnly = true,
            DefaultCellStyle = new DataGridViewCellStyle
            {
                Alignment = DataGridViewContentAlignment.MiddleCenter,
                ForeColor = Theme.TextMain
            }
        };
        var colResult = new DataGridViewTextBoxColumn
        {
            Name = "Result", HeaderText = "处理结果", Width = 110, ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };
        var colPath = new DataGridViewTextBoxColumn { Name = "Path", HeaderText = "路径", Visible = false, ReadOnly = true };

        dgv.Columns.AddRange([colCheck, colName, colCategory, colSize, colDesc, colRisk, colResult, colPath]);
        dgv.CellContentClick += Dgv_CellContentClick;
        dgv.CellMouseClick += Dgv_CellMouseClick;
        dgv.CurrentCellDirtyStateChanged += Dgv_CurrentCellDirtyStateChanged;
        dgv.CellFormatting += Dgv_CellFormatting;
        dgv.CellPainting += Dgv_CellPainting;
        dgv.CellMouseEnter += Dgv_CellMouseEnter;
        dgv.CellMouseLeave += Dgv_CellMouseLeave;

        var rowMenu = BuildRowContextMenu();
        dgv.ContextMenuStrip = rowMenu;
        Disposed += (_, _) => rowMenu.Dispose();

        listPanel.Controls.Add(dgv);

        var sectionStrip = new Panel { Dock = DockStyle.Top, Height = 46, BackColor = Color.FromArgb(248, 251, 255) };
        _cmbCategory = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 132,
            Font = Theme.SmallFont
        };
        _cmbCategory.Items.AddRange([
            "全部分类", "系统与驱动", "浏览器", "开发与AI", "常用软件", "项目构建", "SQLite 优化", "Winapp2 社区", "自动发现", "只读报告"
        ]);
        _cmbCategory.SelectedIndex = 0;
        _cmbCategory.SelectedIndexChanged += (_, _) => ApplyFilter();

        _txtSearch = new TextBox
        {
            Width = 220,
            Font = Theme.SmallFont,
            PlaceholderText = "搜索名称 / 路径 / 说明..."
        };
        _txtSearch.TextChanged += (_, _) => ApplyFilter();

        _chkOnlyChecked = new CheckBox
        {
            Text = "仅看已勾选",
            AutoSize = true,
            Font = Theme.SmallFont,
            ForeColor = Theme.TextSub,
            BackColor = Color.Transparent
        };
        _chkOnlyChecked.CheckedChanged += (_, _) => ApplyFilter();

        sectionStrip.Controls.AddRange([lblSection, _cmbCategory, _txtSearch, _chkOnlyChecked, lblFound]);
        void LayoutSectionStrip()
        {
            int s(int v) => (int)Math.Round(v * DeviceDpi / 96d);
            sectionStrip.Height = Math.Max(s(44), _cmbCategory.Height + s(16));
            int hStrip = sectionStrip.Height;
            lblSection.Location = new Point(s(14), (hStrip - lblSection.Height) / 2);
            _cmbCategory.Width = s(126);
            _cmbCategory.Location = new Point(lblSection.Right + s(12), (hStrip - _cmbCategory.Height) / 2);
            _txtSearch.Width = s(220);
            _txtSearch.Location = new Point(_cmbCategory.Right + s(10), (hStrip - _txtSearch.Height) / 2);
            _chkOnlyChecked.Location = new Point(_txtSearch.Right + s(12), (hStrip - _chkOnlyChecked.Height) / 2);
            lblFound.Location = new Point(Math.Max(_chkOnlyChecked.Right + s(12), sectionStrip.Width - lblFound.Width - s(14)),
                (hStrip - lblFound.Height) / 2);
        }
        sectionStrip.Resize += (_, _) => LayoutSectionStrip();
        lblFound.SizeChanged += (_, _) => LayoutSectionStrip();
        LayoutSectionStrip();
        listPanel.Controls.Add(sectionStrip);
        dgv.BringToFront();

        dgv.Controls.Add(lblEmpty);
        dgv.Resize += (_, _) => lblEmpty.Bounds = new Rectangle(24, 50, Math.Max(1, dgv.Width * 2 / 5), Math.Max(1, dgv.Height - 70));

        _statusArea = new SoftPanel { VeilAlpha = 190, ShowTopLine = true };

        lblStateDot = new Label
        {
            Text = "●",
            Font = new Font(Theme.FontFamily, 9F),
            ForeColor = Theme.TextSub,
            AutoSize = true,
            BackColor = Color.Transparent
        };
        lblStateTitle = new Label
        {
            Text = "就绪",
            Font = new Font(Theme.FontFamily, 11.5F, FontStyle.Bold),
            ForeColor = Theme.TextMain,
            AutoSize = true,
            BackColor = Color.Transparent
        };
        lblStateDetail = new Label
        {
            Text = "",
            Font = Theme.SmallFont,
            ForeColor = Theme.TextSub,
            AutoSize = false,
            AutoEllipsis = true,
            BackColor = Color.Transparent
        };
        lblReclaim = new Label
        {
            Text = "",
            Font = Theme.BodyFont,
            ForeColor = Theme.TextMain,
            AutoSize = true,
            BackColor = Color.Transparent
        };
        lblSelected = new Label
        {
            Text = "已选择 0 B",
            Font = Theme.SmallFont,
            ForeColor = Theme.TextSub,
            AutoSize = true,
            BackColor = Color.Transparent
        };
        chkPreview = new CheckBox
        {
            Text = "预览模式",
            Font = Theme.SmallFont,
            ForeColor = Theme.TextSub,
            AutoSize = true,
            BackColor = Color.Transparent
        };
        chkPreview.CheckedChanged += (_, _) => AppSettings.PreviewMode = chkPreview.Checked;

        _statusArea.Controls.Add(lblStateDot);
        _statusArea.Controls.Add(lblStateTitle);
        _statusArea.Controls.Add(lblStateDetail);
        _statusArea.Controls.Add(lblReclaim);
        _statusArea.Controls.Add(lblSelected);
        _headerTitle.Controls.Add(chkPreview);
        _statusArea.Controls.Add(lblCount = new Label { AutoSize = true, Font = Theme.SmallFont, ForeColor = Theme.TextSub, BackColor = Color.Transparent });
        Controls.Add(_statusArea);

        progress = new ProgressLite { Visible = false };
        Controls.Add(progress);
    }

    private ContextMenuStrip BuildRowContextMenu()
    {
        var menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("在资源管理器中打开所在位置");
        var copyItem = new ToolStripMenuItem("复制完整路径");
        var excludeItem = new ToolStripMenuItem("永久排除此路径（加入白名单）");

        openItem.Click += (_, _) =>
        {
            if (dgv.CurrentRow?.Tag is not CacheItem item || string.IsNullOrEmpty(item.Path)) return;
            try
            {
                if (File.Exists(item.Path)) Process.Start("explorer.exe", $"/select,\"{item.Path}\"");
                else if (Directory.Exists(item.Path)) Process.Start("explorer.exe", item.Path);
            }
            catch { }
        };
        copyItem.Click += (_, _) =>
        {
            if (dgv.CurrentRow?.Tag is CacheItem item && !string.IsNullOrEmpty(item.Path))
                try { Clipboard.SetText(item.Path); } catch { }
        };
        excludeItem.Click += (_, _) =>
        {
            if (dgv.CurrentRow?.Tag is not CacheItem item || string.IsNullOrEmpty(item.Path) || item.Path.StartsWith("（", StringComparison.Ordinal))
                return;
            if (MessageBox.Show(this, $"将以下路径加入永久排除白名单？以后扫描与清理均不再触碰：\n\n{item.Path}",
                    "确认加入排除白名单", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;
            AppSettings.AddExclusion(item.Path);
            dgv.Rows.Remove(dgv.CurrentRow);
            UpdateSelected();
            UpdateFoundCount();
            lblStateDetail.Text = $"已将「{item.Name}」加入排除白名单";
            LayoutStatusArea(_statusArea);
        };

        menu.Opening += (_, e) =>
        {
            if (dgv.CurrentRow?.Tag is not CacheItem item) { e.Cancel = true; return; }
            bool hasRealPath = !string.IsNullOrEmpty(item.Path) && !item.Path.StartsWith("（", StringComparison.Ordinal);
            openItem.Enabled = hasRealPath && (Directory.Exists(item.Path) || File.Exists(item.Path));
            copyItem.Enabled = hasRealPath;
            excludeItem.Enabled = hasRealPath;
        };

        menu.Items.AddRange([openItem, copyItem, new ToolStripSeparator(), excludeItem]);
        return menu;
    }

    private void OpenSettingsDialog()
    {
        using var dlg = new SettingsDialog();
        if (dlg.ShowDialog(this) == DialogResult.OK && dlg.RulesChanged)
        {
            lblStateDetail.Text = "设置已保存，重新扫描后按最新规则生效";
            LayoutStatusArea(_statusArea);
        }
    }

    private void ImportWinapp2Quick()
    {
        using var ofd = new OpenFileDialog
        {
            Title = "选择 Winapp2.ini 社区规则文件",
            Filter = "Winapp2 规则文件 (*.ini)|*.ini|所有文件 (*.*)|*.*"
        };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            int count = Winapp2Importer.ImportFromFile(ofd.FileName);
            MessageBox.Show(this, $"成功导入 Winapp2.ini，共解析 {count} 条规则。", "导入成功",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            AppSettings.EnableWinapp2 = true;
            AppSettings.Persist();
            lblStateDetail.Text = $"Winapp2.ini 已导入（{count} 条规则），点击「扫描缓存」立即启用";
            LayoutStatusArea(_statusArea);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"导入失败：{ex.Message}", "导入失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void RefreshDriveSpace()
    {
        var (total, free) = CacheScanner.GetCDriveSpaceInfo();
        _driveSpaceBar.UpdateSpace(total, free);
    }

    private static GradientButton MakeButton(string text, char icon, ButtonStyle style) =>
        new() { Text = text, IconGlyph = icon, Style = style, Size = new Size(106, 36) };

    private void FitButton(GradientButton b)
    {
        int s(int v) => (int)Math.Round(v * DeviceDpi / 96d);
        var iconW = b.IconGlyph != default ? TextRenderer.MeasureText(b.IconGlyph.ToString(), Theme.IconFont).Width + s(5) : 0;
        var textW = TextRenderer.MeasureText(b.Text, b.Font).Width;
        b.Width = Math.Max(s(76), iconW + textW + s(22));
    }

    private void LayoutUI()
    {
        if (!_layoutReady) return;
        var w = ClientSize.Width;
        var h = ClientSize.Height;
        if (w < 100 || h < 100) return;
        int S(int value) => (int)Math.Round(value * DeviceDpi / 96d);

        int y = 0;
        _titleBar.Bounds = new Rectangle(0, y, w, S(BarH));
        y += S(BarH);
        _headerTitle.Bounds = new Rectangle(0, y, w, S(TitleH));
        y += S(TitleH);
        _headerToolbar.Bounds = new Rectangle(0, y, w, S(ToolbarH));

        lblTitle.Location = new Point(S(20), (S(TitleH) - lblTitle.Height) / 2);
        lblSubTitle.Location = new Point(lblTitle.Right + S(12), lblTitle.Bottom - lblSubTitle.Height - S(3));
        chkPreview.Location = new Point(w - chkPreview.Width - S(24), (S(TitleH) - chkPreview.Height) / 2);

        int barMaxRight = chkPreview.Left - S(18);
        int barMinLeft = lblSubTitle.Right + S(20);
        int availBar = Math.Max(0, barMaxRight - barMinLeft);
        int barW = Math.Min(S(420), availBar);
        _driveSpaceBar.Visible = barW >= S(160);
        if (_driveSpaceBar.Visible)
            _driveSpaceBar.Bounds = new Rectangle(barMaxRight - barW, (S(TitleH) - S(40)) / 2, barW, S(40));

        int bx = S(Theme.SpaceXL);
        foreach (var button in new[] { btnScan, btnClean, btnSelectAll, btnSelectNone, btnSafePreset, btnCancel })
        {
            FitButton(button);
            button.Height = S(36);
            button.Location = new Point(bx, S(5));
            bx += button.Width + S(6);
        }

        FitButton(btnTrend);
        FitButton(btnGrowth);
        btnTrend.Height = btnGrowth.Height = S(36);
        btnTrend.Location = new Point(w - btnTrend.Width - S(Theme.SpaceXL), S(5));
        btnGrowth.Location = new Point(btnTrend.Left - btnGrowth.Width - S(6), S(5));
        y += S(ToolbarH);

        int bottomReserve = S(StatusH + ProgressH + Theme.SpaceS * 2);
        contentPanel.Bounds = new Rectangle(S(Theme.SpaceXL), y + S(Theme.SpaceS),
            w - S(Theme.SpaceXL * 2), Math.Max(1, h - y - bottomReserve - S(Theme.SpaceS)));
        contentPanel.Padding = new Padding(0);

        progress.Bounds = new Rectangle(S(Theme.SpaceXL), h - S(StatusH + Theme.SpaceM + ProgressH + 2),
            w - S(Theme.SpaceXL * 2), S(ProgressH));
        _statusArea.Bounds = new Rectangle(S(Theme.SpaceXL), h - S(StatusH + Theme.SpaceM),
            w - S(Theme.SpaceXL * 2), S(StatusH));
        LayoutStatusArea(_statusArea);

        lblBarTitle.Location = new Point(S(Theme.SpaceL), S(10));
        btnClose.Bounds = new Rectangle(w - S(46), 0, S(46), S(BarH));
        btnMax.Bounds = new Rectangle(w - S(92), 0, S(46), S(BarH));
        btnMin.Bounds = new Rectangle(w - S(138), 0, S(46), S(BarH));
    }

    private void LayoutStatusArea(Control sa)
    {
        if (!_layoutReady) return;
        int S(int value) => (int)Math.Round(value * DeviceDpi / 96d);
        lblSelected.Location = new Point(sa.Width - lblSelected.Width - S(12), S(15));
        lblReclaim.Location = new Point(lblSelected.Left - lblReclaim.Width - S(16), S(14));
        lblStateDot.Location = new Point(S(12), S(16));
        lblStateTitle.Location = new Point(S(32), S(14));
        lblStateDetail.Bounds = new Rectangle(lblStateTitle.Right + S(12), S(15),
            Math.Max(0, lblReclaim.Left - lblStateTitle.Right - S(28)), S(24));
        lblCount.Location = new Point(sa.Width - lblCount.Width - S(12), 0);
    }

    private void SetControlsEnabled(bool enabled)
    {
        btnScan.Enabled = enabled;
        btnClean.Enabled = enabled && dgv.Rows.Count > 0;
        btnSelectAll.Enabled = enabled && dgv.Rows.Count > 0;
        btnSelectNone.Enabled = enabled && dgv.Rows.Count > 0;
        btnSafePreset.Enabled = enabled && dgv.Rows.Count > 0;
        btnGrowth.Enabled = enabled;
        btnTrend.Enabled = enabled;
        chkPreview.Enabled = enabled;
        _cmbCategory.Enabled = enabled;
        _txtSearch.Enabled = enabled;
        _chkOnlyChecked.Enabled = enabled;
        dgv.Enabled = enabled;
        btnCancel.Enabled = !enabled;
    }

    private void SetState(UiState state, string? title = null, string? detail = null)
    {
        _state = state;
        btnCancel.Text = state == UiState.Cleaning ? "取消清理" : "取消扫描";
        LayoutUI();
        contentPanel.VeilAlpha = state.VeilAlpha();
        contentPanel.Invalidate();

        lblStateDot.ForeColor = state switch
        {
            UiState.Idle => Theme.TextSub,
            UiState.Scanning or UiState.Cleaning => Theme.Primary,
            UiState.ScanCompleted or UiState.CleanCompleted => Theme.Success,
            UiState.Error => Theme.Risk,
            _ => Theme.Warn
        };
        if (title != null) lblStateTitle.Text = title;
        if (detail != null) lblStateDetail.Text = detail;
        LayoutStatusArea(_statusArea);

        if (state == UiState.ScanCompleted || state == UiState.CleanCompleted)
        {
            btnScan.Style = ButtonStyle.Secondary;
            btnClean.Style = ButtonStyle.Primary;
        }
        else
        {
            btnScan.Style = ButtonStyle.Primary;
            btnClean.Style = ButtonStyle.Secondary;
        }
        btnScan.Invalidate();
        btnClean.Invalidate();

        lblEmpty.Visible = dgv.Rows.Count == 0 && state == UiState.Idle;
    }

    private void ApplyFilter()
    {
        if (_suppressFilter) return;
        string cat = _cmbCategory.SelectedItem?.ToString() ?? "全部分类";
        string query = _txtSearch.Text.Trim();
        bool onlyChecked = _chkOnlyChecked.Checked;

        dgv.SuspendLayout();
        try
        {
            for (int i = 0; i < dgv.Rows.Count; i++)
            {
                var row = dgv.Rows[i];
                if (row.Tag is not CacheItem item) continue;
                bool visible = true;
                if (cat != "全部分类" && !string.Equals(item.Category, cat, StringComparison.OrdinalIgnoreCase))
                    visible = false;
                if (visible && onlyChecked && row.Cells["Checked"].Value is not true)
                    visible = false;
                if (visible && query.Length > 0)
                {
                    visible = item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || item.Path.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || item.Desc.Contains(query, StringComparison.OrdinalIgnoreCase);
                }
                row.Visible = visible;
            }
        }
        finally
        {
            dgv.ResumeLayout();
        }
        UpdateFoundCount();
    }

    private void UpdateFoundCount()
    {
        int visible = 0;
        for (int i = 0; i < dgv.Rows.Count; i++)
            if (dgv.Rows[i].Visible) visible++;
        lblFound.Text = visible == dgv.Rows.Count
            ? $"已发现 {dgv.Rows.Count} 项"
            : $"显示 {visible} / {dgv.Rows.Count} 项";
    }

    private void ApplySafePreset()
    {
        dgv.SuspendLayout();
        try
        {
            for (int i = 0; i < dgv.Rows.Count; i++)
            {
                if (!dgv.Rows[i].Visible) continue;
                if (dgv.Rows[i].Tag is CacheItem item)
                {
                    bool check = item.Risk == RiskLevel.Safe && !item.NeverAutoCheck && CacheScanner.CanClean(item);
                    dgv.Rows[i].Cells["Checked"].Value = check;
                }
            }
        }
        finally
        {
            dgv.ResumeLayout();
        }
        dgv.EndEdit();
        UpdateSelected();
    }

    private void Dgv_CellContentClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex >= 0 && dgv.Columns[e.ColumnIndex].Name == "Checked")
        {
            dgv.EndEdit();
            UpdateSelected();
        }
    }

    private void Dgv_CellMouseClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.RowIndex >= 0 && e.Button == MouseButtons.Right)
        {
            dgv.ClearSelection();
            dgv.Rows[e.RowIndex].Selected = true;
            dgv.CurrentCell = dgv.Rows[e.RowIndex].Cells["Name"];
            return;
        }
        if (e.Button != MouseButtons.Left || e.RowIndex < 0 || e.ColumnIndex < 0) return;
        if (dgv.Columns[e.ColumnIndex].Name != "Checked") return;

        var cell = dgv[e.ColumnIndex, e.RowIndex];
        if (cell.ReadOnly)
        {
            lblStateDetail.Text = $"「{dgv.Rows[e.RowIndex].Cells["Name"].Value}」为只读报告项，工具不代为清理（见说明列）";
            LayoutStatusArea(_statusArea);
            return;
        }

        bool toggledByControl = ReferenceEquals(dgv.CurrentCell, cell) && dgv.IsCurrentCellInEditMode;
        if (!toggledByControl)
        {
            cell.Value = cell.Value is not true;
            dgv.EndEdit();
            UpdateSelected();
        }
    }

    private void Dgv_CurrentCellDirtyStateChanged(object? sender, EventArgs e)
    {
        if (dgv.IsCurrentCellDirty && dgv.CurrentCell is DataGridViewCheckBoxCell)
            dgv.CommitEdit(DataGridViewDataErrorContexts.Commit);
    }

    private void Dgv_CellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0) return;

        if (dgv.Columns[e.ColumnIndex].Name == "Size" && e.Value is long size)
        {
            e.Value = CacheScanner.FormatSize(size);
            e.FormattingApplied = true;
        }

        if (dgv.Columns[e.ColumnIndex].Name == "Name")
        {
            var pathVal = dgv.Rows[e.RowIndex].Cells["Path"].Value?.ToString();
            if (string.IsNullOrEmpty(pathVal))
                e.CellStyle!.ForeColor = Theme.TextSub;
        }
    }

    private void Dgv_CellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
        if (dgv.Columns[e.ColumnIndex].Name != "Risk" || e.Value is not RiskLevel risk) return;
        var tag = risk switch { RiskLevel.Safe => "安全", RiskLevel.Warn => "注意", _ => "危险" };

        var (bg, fg) = tag switch
        {
            "安全" => (Color.FromArgb(0xE4, 0xF5, 0xEC), Color.FromArgb(0x17, 0x84, 0x5B)),
            "注意" => (Color.FromArgb(0xFD, 0xF0, 0xDC), Color.FromArgb(0xA9, 0x6A, 0x00)),
            "危险" => (Color.FromArgb(0xFB, 0xE4, 0xE4), Color.FromArgb(0xC0, 0x39, 0x2B)),
            _ => (Color.White, Theme.TextSub)
        };

        e.PaintBackground(e.ClipBounds, true);
        var r = new Rectangle(e.CellBounds.X + (e.CellBounds.Width - 50) / 2, e.CellBounds.Y + 8, 50, 20);
        using (var path = Theme.Rounded(r, 6))
        using (var b = new SolidBrush(bg))
        {
            e.Graphics!.FillPath(b, path);
        }
        TextRenderer.DrawText(e.Graphics!, tag, Theme.SmallFont, r, fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        e.Handled = true;
    }

    private void Dgv_CellMouseEnter(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= dgv.Rows.Count) return;
        _hoverRow = e.RowIndex;
        var row = dgv.Rows[e.RowIndex];
        if (row.Selected) return;
        row.DefaultCellStyle.BackColor = Color.FromArgb(0xF4, 0xF8, 0xFF);
    }

    private void Dgv_CellMouseLeave(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= dgv.Rows.Count) return;
        _hoverRow = -1;
        var row = dgv.Rows[e.RowIndex];
        if (row.Selected) return;
        row.DefaultCellStyle.BackColor = (e.RowIndex % 2 == 0) ? Color.White : Color.FromArgb(0xFA, 0xFC, 0xFF);
    }

    private async void BtnScan_Click(object? sender, EventArgs e)
    {
        if (_cts != null) return;
        SetControlsEnabled(false);
        SetState(UiState.Scanning, "扫描中", "");
        progress.Indeterminate = true;
        progress.Visible = true;
        lblCount.Text = "";
        dgv.Rows.Clear();
        lblFound.Text = "";
        lblEmpty.Visible = false;
        _suppressFilter = true;
        _cmbCategory.SelectedIndex = 0;
        _txtSearch.Text = "";
        _chkOnlyChecked.Checked = false;
        _suppressFilter = false;
        LayoutStatusArea(_statusArea);

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var sw = Stopwatch.StartNew();
        var knownProgress = new Progress<(int current, int total, string name)>(p =>
        {
            progress.Indeterminate = false;
            progress.Maximum = Math.Max(1, p.total);
            progress.Value = Math.Min(p.current, p.total);
            lblStateTitle.Text = "扫描中";
            lblStateDetail.Text = $"正在检查 {p.name}";
            lblCount.Text = $"{p.current} / {p.total}";
            LayoutStatusArea(_statusArea);
        });

        try
        {
            var knownItems = await Task.Run(() => CacheScanner.ScanAll(knownProgress, token));

            foreach (var item in knownItems)
            {
                if (!item.Exists) continue;
                AddCacheRow(item, isKnown: true);
            }

            UpdateSelected();
            lblStateTitle.Text = "扫描中";
            lblStateDetail.Text = "自动发现更多缓存目录";
            progress.Indeterminate = true;

            var autoProgress = new Progress<(int dirsScanned, string currentPath)>(p =>
            {
                progress.Indeterminate = true;
                lblStateDetail.Text = $"自动发现缓存目录（已检查 {p.dirsScanned} 个目录）";
            });

            var autoItems = await Task.Run(() =>
                CacheScanner.ScanAutoDiscovered(knownItems, autoProgress, token));

            foreach (var item in autoItems)
            {
                if (!item.Exists) continue;
                AddCacheRow(item, isKnown: false);
            }

            CleanLog.LogScan(knownItems.Concat(autoItems).ToList());
            dgv.Sort(dgv.Columns["Size"]!, ListSortDirection.Descending);

            long reclaimable = 0;
            for (int i = 0; i < dgv.Rows.Count; i++)
                if (dgv.Rows[i].Tag is CacheItem item && CacheScanner.CanClean(item))
                    reclaimable += dgv.Rows[i].Cells["Size"].Value as long? ?? 0;

            RefreshDriveSpace();
            SetState(UiState.ScanCompleted, "扫描完成", $"发现 {dgv.Rows.Count} 项（耗时 {sw.Elapsed.TotalSeconds:F1}s）");
            lblReclaim.Text = $"可处理占用 {CacheScanner.FormatSize(reclaimable)}";
            UpdateFoundCount();
            lblCount.Text = "";
            progress.Visible = false;
            progress.Indeterminate = false;
            lblEmpty.Visible = dgv.Rows.Count == 0;
            LayoutStatusArea(_statusArea);
            UpdateSelected();
        }
        catch (OperationCanceledException)
        {
            SetState(UiState.Cancelled, "已取消扫描", "");
            progress.Visible = false;
            progress.Indeterminate = false;
            lblCount.Text = "";
            lblEmpty.Visible = dgv.Rows.Count == 0;
        }
        catch (Exception ex)
        {
            SetState(UiState.Error, "扫描出错", ex.Message);
            progress.Visible = false;
            progress.Indeterminate = false;
            Debug.WriteLine($"扫描异常: {ex}");
        }
        finally
        {
            SetControlsEnabled(true);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void AddCacheRow(CacheItem item, bool isKnown)
    {
        string displayName = isKnown ? item.Name : $"[自动发现] {item.Name}";
        int rowIdx = dgv.Rows.Add(
            item.Checked,
            displayName,
            item.Category,
            item.SizeBytes,
            item.Desc,
            item.Risk,
            CacheScanner.CanClean(item) ? "待处理" : "只读报告",
            item.Path
        );
        dgv.Rows[rowIdx].Tag = item;
        if (item.SizeIncomplete)
        {
            dgv.Rows[rowIdx].Cells["Result"].Value = "统计不完整";
            dgv.Rows[rowIdx].Cells["Size"].ToolTipText = "部分子目录无法读取，当前大小为可读取部分。";
        }
        if (!CacheScanner.CanClean(item))
        {
            dgv.Rows[rowIdx].Cells["Checked"].ReadOnly = true;
            dgv.Rows[rowIdx].Cells["Checked"].ToolTipText = "只读报告项：工具仅统计占用，不代为清理";
        }
        if (!isKnown)
            dgv.Rows[rowIdx].Cells["Name"].Style.ForeColor = Theme.TextSub;

        if (isKnown)
        {
            bool check = !item.NeverAutoCheck && (AppSettings.HasCheckedSnapshot
                ? AppSettings.CheckedNames.Contains(item.Name)
                : item.Risk == RiskLevel.Safe);
            dgv.Rows[rowIdx].Cells["Checked"].Value = check && CacheScanner.CanClean(item);
        }
    }

    private async void BtnProjectScan_Click(object? sender, EventArgs e)
    {
        if (_cts != null) return;
        using var picker = new FolderBrowserDialog { Description = "选择项目或项目集合目录；仅识别已收录的构建产物" };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        _cts = new CancellationTokenSource();
        SetControlsEnabled(false);
        SetState(UiState.Scanning, "扫描项目", picker.SelectedPath);
        progress.Indeterminate = true;
        progress.Visible = true;
        try
        {
            var items = await Task.Run(() => CacheScanner.ScanProjects(picker.SelectedPath, _cts.Token));
            var existing = dgv.Rows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<CacheItem>()
                .Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int added = 0;
            foreach (var item in items)
                if (existing.Add(item.Path)) { AddCacheRow(item, false); added++; }
            dgv.Sort(dgv.Columns["Size"]!, ListSortDirection.Descending);
            CleanLog.LogScan(items);
            SetState(UiState.ScanCompleted, "项目扫描完成", $"新增 {added} 项，请逐项勾选");
            UpdateFoundCount();
            lblEmpty.Visible = dgv.Rows.Count == 0;
            UpdateSelected();
        }
        catch (OperationCanceledException) { SetState(UiState.Cancelled, "已取消项目扫描", ""); }
        catch (Exception ex) { SetState(UiState.Error, "项目扫描失败", ex.Message); }
        finally
        {
            progress.Visible = false;
            progress.Indeterminate = false;
            _cts.Dispose();
            _cts = null;
            SetControlsEnabled(true);
        }
    }

    private static bool RequiresSerialExecution(CacheItem item)
    {
        if (item.SqliteTarget != null || item.Winapp2 != null) return true;
        if (item.RuleCleanMode == "command") return true;
        var rule = CleaningRules.Find(item.Name);
        if (rule?.Clean == "command" || rule?.Kind == "special") return true;
        return item.Name is "Windows 更新下载缓存" or "Delivery Optimization 缓存"
            or "Windows 组件存储 (WinSxS)" or "回收站" or "DNS 解析缓存"
            or "系统还原点（卷影副本）" or "Windows 升级残留" or "遗留性能追踪会话"
            or "Docker 未使用数据" or "WSL/Docker 虚拟磁盘" or "散落临时文件"
            || item.Name.StartsWith("UWP ", StringComparison.Ordinal);
    }

    private async void BtnClean_Click(object? sender, EventArgs e)
    {
        if (_cts != null) return;
        dgv.EndEdit();

        var selectedItems = new List<(DataGridViewRow Row, CacheItem Item)>();
        for (int i = 0; i < dgv.Rows.Count; i++)
        {
            if (dgv.Rows[i].Cells["Checked"].Value is true && dgv.Rows[i].Tag is CacheItem source && CacheScanner.CanClean(source))
                selectedItems.Add((dgv.Rows[i], source));
        }

        if (selectedItems.Count == 0)
        {
            MessageBox.Show(this, "请先勾选要清理的项目。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        bool dryRun = chkPreview.Checked;

        // 先检测阻塞所选项目的运行中进程，提供交互式一键优雅关闭
        if (!dryRun)
        {
            var blockers = CacheScanner.DetectBlockingProcessesForItems(selectedItems.Select(x => x.Item));
            if (blockers.Count > 0)
            {
                using var unlockDlg = new ProcessUnlockDialog(blockers);
                if (unlockDlg.ShowDialog(this) != DialogResult.OK || unlockDlg.Action == ProcessUnlockAction.Cancel)
                    return;

                if (unlockDlg.Action == ProcessUnlockAction.CloseSelectedAndClean && unlockDlg.ProcessesToClose.Count > 0)
                {
                    SetControlsEnabled(false);
                    SetState(UiState.Cleaning, "正在关闭占用程序", string.Join("、", unlockDlg.ProcessesToClose));
                    await Task.Run(() => ProcessLockDetector.CloseProcesses(
                        unlockDlg.ProcessesToClose, unlockDlg.ForceKillAfterGraceful, 3500));
                    SetControlsEnabled(true);
                }
            }
        }

        var dangerItems = selectedItems.Where(x => x.Item.Risk == RiskLevel.Danger).ToList();
        var warnItems = selectedItems.Where(x => x.Item.Risk == RiskLevel.Warn).ToList();

        string warning = "";
        if (dangerItems.Count > 0)
            warning += $"\n\n危险项目:\n{string.Join("\n", dangerItems.Select(x => $"  - {x.Item.Name}"))}\n这些操作不可逆或可能清空系统还原点！";
        if (warnItems.Count > 0)
            warning += $"\n\n注意项目:\n{string.Join("\n", warnItems.Select(x => $"  - {x.Item.Name}"))}";

        if (dryRun)
            warning = "【预览模式】不会删除任何文件，仅统计将释放的空间。\n" + warning;

        var confirm = MessageBox.Show(
            this,
            $"确认清理 {selectedItems.Count} 个项目（预计 {CacheScanner.FormatSize(selectedItems.Sum(x => x.Item.SizeBytes))}）？{warning}",
            "确认清理",
            MessageBoxButtons.OKCancel,
            dangerItems.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Question);

        if (confirm != DialogResult.OK) return;

        var checkedNames = new List<string>();
        for (int i = 0; i < dgv.Rows.Count; i++)
            if (dgv.Rows[i].Cells["Checked"].Value is true && dgv.Rows[i].Tag is CacheItem item && !item.NeverAutoCheck)
                checkedNames.Add(item.Name);
        AppSettings.Save(chkPreview.Checked, checkedNames);

        long freeBefore = CacheScanner.GetCFreeBytes();
        CleanLog.LogCleanStart(selectedItems.Count, freeBefore, dryRun);
        CacheScanner.DryRun = dryRun;

        SetControlsEnabled(false);
        SetState(UiState.Cleaning, "清理中", "");
        progress.Indeterminate = false;
        progress.Maximum = selectedItems.Count;
        progress.Value = 0;
        progress.Visible = true;
        lblCount.Text = $"0 / {selectedItems.Count}";
        LayoutStatusArea(_statusArea);

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var sw = Stopwatch.StartNew();
        var total = new CleanResult();
        var totalGate = new object();
        int completedCount = 0;
        bool summaryLogged = false;

        var progressReporter = new Progress<string>(msg =>
        {
            if (_state == UiState.Cleaning && !IsDisposed)
            {
                lblStateDetail.Text = $"{msg}（已用 {sw.Elapsed.TotalSeconds:F0}s）";
                LayoutStatusArea(_statusArea);
            }
        });

        void ApplyRowStart(DataGridViewRow row, CacheItem item)
        {
            if (IsDisposed) return;
            row.Cells["Result"].Value = dryRun ? "预览中" : "处理中";
            row.DefaultCellStyle.BackColor = Color.FromArgb(0xFD, 0xF3, 0xDC);
            lblStateDetail.Text = $"正在处理 {item.Name}（已用 {sw.Elapsed.TotalSeconds:F0}s）";
            LayoutStatusArea(_statusArea);
        }

        void ApplyRowDone(DataGridViewRow row, CacheItem item, CleanResult itemResult, int doneNow, long freedSoFar)
        {
            if (IsDisposed) return;
            progress.Value = Math.Min(doneNow, selectedItems.Count);
            lblCount.Text = $"{doneNow} / {selectedItems.Count}";
            lblStateDetail.Text = $"已完成 {doneNow}/{selectedItems.Count} · 释放 {CacheScanner.FormatSize(freedSoFar)} · 用时 {sw.Elapsed.TotalSeconds:F1}s";

            row.Cells["Result"].Value = dryRun ? "预览完成"
                : itemResult.SkippedCount > 0 ? "已跳过"
                : itemResult.TotalFailures > 0 ? "部分失败"
                : itemResult.PendingRebootCount > 0 ? "等待重启"
                : item.SizeBytes > 0 ? "仍有保留项" : "已完成";
            row.Cells["Result"].ToolTipText = itemResult.Detail
                ?? $"占用 {itemResult.LockedCount}，权限 {itemResult.PermissionDeniedCount}，失败 {itemResult.OtherFailureCount}，待重启 {itemResult.PendingRebootCount}";
            if (!dryRun) row.Cells["Size"].Value = item.SizeBytes;

            if (dryRun)
                row.DefaultCellStyle.BackColor = Color.FromArgb(0xFB, 0xF0, 0xD4);
            else if (itemResult.FreedBytes > 0 || itemResult.DeletedCount > 0)
                row.DefaultCellStyle.BackColor = Color.FromArgb(0xE4, 0xF5, 0xEC);
            else
                row.DefaultCellStyle.BackColor = Color.White;

            UpdateSelected();
        }

        var parallelBatch = selectedItems.Where(x => !RequiresSerialExecution(x.Item)).ToList();
        var serialBatch = selectedItems.Where(x => RequiresSerialExecution(x.Item)).ToList();

        try
        {
            // 第一批：独立目录/文件缓存，限制 4 并发加速 I/O
            if (parallelBatch.Count > 0)
            {
                using var sem = new SemaphoreSlim(4);
                var tasks = parallelBatch.Select(async entry =>
                {
                    await sem.WaitAsync(token);
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        BeginInvoke(() => ApplyRowStart(entry.Row, entry.Item));
                        CleanLog.LogItemStart(entry.Item.Name, entry.Item.Path);
                        var itemResult = await Task.Run(() => CacheScanner.CleanItem(entry.Item, progressReporter, token), token);
                        CleanLog.LogCleanItem(entry.Item.Name, entry.Item.Path, itemResult);
                        long freedSoFar;
                        lock (totalGate)
                        {
                            total += itemResult;
                            freedSoFar = total.FreedBytes;
                        }
                        int doneNow = Interlocked.Increment(ref completedCount);
                        BeginInvoke(() => ApplyRowDone(entry.Row, entry.Item, itemResult, doneNow, freedSoFar));
                    }
                    finally { sem.Release(); }
                }).ToList();

                await Task.WhenAll(tasks);
            }

            // 第二批：命令式/服务控制/数据库压缩，串行执行防止系统服务竞争
            foreach (var entry in serialBatch)
            {
                token.ThrowIfCancellationRequested();
                ApplyRowStart(entry.Row, entry.Item);
                CleanLog.LogItemStart(entry.Item.Name, entry.Item.Path);
                var itemResult = await Task.Run(() => CacheScanner.CleanItem(entry.Item, progressReporter, token), token);
                CleanLog.LogCleanItem(entry.Item.Name, entry.Item.Path, itemResult);
                long freedSoFar;
                lock (totalGate)
                {
                    total += itemResult;
                    freedSoFar = total.FreedBytes;
                }
                int doneNow = Interlocked.Increment(ref completedCount);
                ApplyRowDone(entry.Row, entry.Item, itemResult, doneNow, freedSoFar);
            }

            string freedStr = CacheScanner.FormatSize(total.FreedBytes);
            long freeAfter = CacheScanner.GetCFreeBytes();
            CleanLog.LogCleanSummary(total, freeBefore, freeAfter);
            summaryLogged = true;

            RefreshDriveSpace();

            string statusDetail = total.TotalFailures > 0 ? $"（失败 {total.TotalFailures} 个）" : "";
            if (total.PendingRebootCount > 0) statusDetail += $"（待重启 {total.PendingRebootCount} 个）";
            SetState(dryRun ? UiState.ScanCompleted : UiState.CleanCompleted,
                dryRun ? "预览完成" : total.TotalFailures + total.PendingRebootCount + total.SkippedCount > 0 ? "清理结束（有未完成项）" : "清理完成",
                dryRun ? $"将释放 {freedStr}（未实际删除，用时 {sw.Elapsed.TotalSeconds:F1}s）"
                       : $"释放 {freedStr}{statusDetail} · 磁盘净增 {CacheScanner.FormatSize(Math.Max(0, freeAfter - freeBefore))} · 用时 {sw.Elapsed.TotalSeconds:F1}s");
            progress.Visible = false;
            lblCount.Text = "";
            LayoutStatusArea(_statusArea);

            MessageBox.Show(
                this,
                BuildCleanSummary(total, freedStr, freeBefore, freeAfter, dryRun, sw.Elapsed),
                dryRun ? "预览完成（未删除任何文件）" : "清理完成",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (OperationCanceledException ex)
        {
            if (ex is CleaningCancelledException partial)
            {
                lock (totalGate) total += partial.Partial;
                foreach (DataGridViewRow row in dgv.Rows)
                {
                    if (row.Cells["Result"].Value is "处理中" or "预览中" && row.Tag is CacheItem item)
                    {
                        if (!dryRun) row.Cells["Size"].Value = item.SizeBytes;
                        CleanLog.LogCleanItem(item.Name, item.Path, partial.Partial);
                    }
                }
            }
            SetState(UiState.Cancelled, "已取消清理", ex.Message.Contains("后台") ? ex.Message : "已停止后续项目");
            progress.Visible = false;
            lblCount.Text = "";
            RefreshDriveSpace();
        }
        catch (Exception ex)
        {
            SetState(UiState.Error, "清理出错", ex.Message);
            progress.Visible = false;
            Debug.WriteLine($"清理异常: {ex}");
        }
        finally
        {
            if (!summaryLogged)
                CleanLog.LogCleanSummary(total, freeBefore, CacheScanner.GetCFreeBytes());
            progress.Visible = false;
            progress.Indeterminate = false;
            foreach (DataGridViewRow row in dgv.Rows)
                if (row.Cells["Result"].Value is "处理中" or "预览中") row.Cells["Result"].Value = "已中断";
            CacheScanner.DryRun = false;
            SetControlsEnabled(true);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private static string BuildCleanSummary(CleanResult total, string freedStr, long freeBefore, long freeAfter, bool dryRun, TimeSpan elapsed)
    {
        var summary = dryRun
            ? $"预览完成（未删除任何文件，用时 {elapsed.TotalSeconds:F1} 秒）！\n\n将释放: {freedStr}\n涉及 {total.DeletedCount} 个文件/命令"
            : $"清理完成（用时 {elapsed.TotalSeconds:F1} 秒）！\n\n共释放: {freedStr}\n删除/处理 {total.DeletedCount} 个文件/命令";

        var detailParts = new List<string>();
        if (total.LockedCount > 0) detailParts.Add($"{total.LockedCount} 个被占用");
        if (total.PermissionDeniedCount > 0) detailParts.Add($"{total.PermissionDeniedCount} 个权限不足");
        if (total.OtherFailureCount > 0) detailParts.Add($"{total.OtherFailureCount} 个其它失败");
        if (total.PendingRebootCount > 0) detailParts.Add($"{total.PendingRebootCount} 个将于重启时删除");
        if (total.SkippedCount > 0) detailParts.Add($"{total.SkippedCount} 项已跳过");

        if (detailParts.Count > 0)
        {
            summary += $"\n\n跳过/待处理：{string.Join("，", detailParts)}";
            if (total.LockedCount > 0)
                summary += "\n提示：将鼠标悬停在「处理结果」列可查看具体占用进程，关闭后再次清理即可。";
        }

        if (dryRun)
        {
            summary += "\n\n关闭「预览模式」后重新执行即可实际清理。";
        }
        else
        {
            summary += $"\n\n磁盘可用空间: {CacheScanner.FormatSize(freeBefore)} → {CacheScanner.FormatSize(freeAfter)}" +
                       $"（净增 {CacheScanner.FormatSize(Math.Max(0, freeAfter - freeBefore))}）";

            long netGain = freeAfter - freeBefore;
            if (total.FreedBytes >= 500L * 1024 * 1024 && netGain < total.FreedBytes / 2)
                summary += "\n\n提示：文件统计回收较多但磁盘净增有限——试试工具栏「增长诊断」定位规则外的增长源。";
        }

        return summary;
    }

    private void UpdateSelected()
    {
        long total = 0;
        long remaining = 0;
        for (int i = 0; i < dgv.Rows.Count; i++)
        {
            if (dgv.Rows[i].Cells["Checked"].Value is true)
                total += dgv.Rows[i].Cells["Size"].Value as long? ?? 0;
            if (dgv.Rows[i].Tag is CacheItem item && CacheScanner.CanClean(item))
                remaining += dgv.Rows[i].Cells["Size"].Value as long? ?? 0;
        }
        lblSelected.Text = $"已选择 {CacheScanner.FormatSize(total)}";
        if (_state is UiState.Cleaning or UiState.CleanCompleted or UiState.Cancelled)
            lblReclaim.Text = $"剩余占用 {CacheScanner.FormatSize(remaining)}";
        LayoutStatusArea(_statusArea);
    }

    private void SetAllChecked(bool check)
    {
        dgv.SuspendLayout();
        try
        {
            for (int i = 0; i < dgv.Rows.Count; i++)
            {
                if (!dgv.Rows[i].Visible) continue;
                dgv.Rows[i].Cells["Checked"].Value = check && dgv.Rows[i].Tag is CacheItem item && CacheScanner.CanClean(item);
            }
        }
        finally
        {
            dgv.ResumeLayout();
        }
        dgv.EndEdit();
        UpdateSelected();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cts?.Cancel();
            _cts?.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("dwmapi.dll")]
    private static extern void DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private sealed class DriveSpaceBar : Control
    {
        private long _total;
        private long _free;

        public DriveSpaceBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                     | ControlStyles.SupportsTransparentBackColor, true);
        }

        public void UpdateSpace(long total, long free)
        {
            _total = total;
            _free = free;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Theme.DrawSliceUnder(this, e.Graphics);
            if (Parent is SoftPanel panel)
            {
                using var v = new SolidBrush(Color.FromArgb(panel.VeilAlpha, 255, 255, 255));
                e.Graphics.FillRectangle(v, ClientRectangle);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_total <= 0) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            double usedRatio = Math.Clamp((double)(_total - _free) / _total, 0, 1);
            Color fillColor = usedRatio >= 0.88 ? Theme.Risk : usedRatio >= 0.75 ? Theme.Warn : Theme.Primary;

            string text = $"{CacheScanner.SysDriveLetter}盘可用 {CacheScanner.FormatSize(_free)} / {CacheScanner.FormatSize(_total)} ({usedRatio * 100:F1}%)";
            int textH = TextRenderer.MeasureText(g, text, Theme.SmallFont).Height;
            TextRenderer.DrawText(g, text, Theme.SmallFont, new Rectangle(0, 0, Width, textH), Theme.TextMain,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            int trackY = textH + 5;
            int trackH = Math.Clamp(Height - trackY - 2, 6, 10);
            var trackRect = new Rectangle(0, trackY, Width - 1, trackH);
            using (var trackPath = Theme.Rounded(trackRect, 4))
            using (var trackBrush = new SolidBrush(Color.FromArgb(0xE2, 0xE8, 0xF2)))
            {
                g.FillPath(trackBrush, trackPath);
            }

            int fillW = Math.Max(8, (int)Math.Round(trackRect.Width * usedRatio));
            var fillRect = new Rectangle(trackRect.X, trackRect.Y, fillW, trackRect.Height);
            using (var fillPath = Theme.Rounded(fillRect, 4))
            using (var fillBrush = new SolidBrush(fillColor))
            {
                g.FillPath(fillBrush, fillPath);
            }
        }
    }

    private class AnimeDataGridView : DataGridView
    {
        private readonly MainForm _owner;

        public AnimeDataGridView(MainForm owner)
        {
            _owner = owner;
            DoubleBuffered = true;
        }

        protected override void PaintBackground(Graphics graphics, Rectangle clipBounds, Rectangle gridBounds)
        {
            try
            {
                var gridLoc = _owner.PointToClient(PointToScreen(Point.Empty));
                Theme.DrawSlice(graphics, new Rectangle(gridLoc, Size), _owner.ClientSize);
                using var veil = new SolidBrush(Color.FromArgb(_owner._state == UiState.Idle ? 115 : 205, 255, 255, 255));
                graphics.FillRectangle(veil, clipBounds);
            }
            catch
            {
                base.PaintBackground(graphics, clipBounds, gridBounds);
            }
        }
    }

    private enum CaptionKind { Minimize, Maximize, Close }

    private sealed class CaptionButton : Control
    {
        private char _glyph;
        private readonly CaptionKind _kind;
        private bool _hover;

        public CaptionButton(char glyph, CaptionKind kind)
        {
            _glyph = glyph;
            _kind = kind;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = new Font("Segoe MDL2 Assets", 10F);
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        public void SetGlyph(char glyph) { _glyph = glyph; Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Theme.DrawSliceUnder(this, e.Graphics);
            if (Parent is SoftPanel panel)
            {
                using var v = new SolidBrush(Color.FromArgb(panel.VeilAlpha, 255, 255, 255));
                e.Graphics.FillRectangle(v, ClientRectangle);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_hover)
            {
                using var b = new SolidBrush(_kind == CaptionKind.Close
                    ? Color.FromArgb(220, 232, 17, 35)
                    : Color.FromArgb(24, 0, 0, 0));
                e.Graphics.FillRectangle(b, ClientRectangle);
            }
            var fg = _hover && _kind == CaptionKind.Close ? Color.White : Theme.TextMain;
            TextRenderer.DrawText(e.Graphics, _glyph.ToString(), Font, ClientRectangle, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            var form = FindForm();
            if (form == null) return;
            if (_kind == CaptionKind.Minimize) form.WindowState = FormWindowState.Minimized;
            else if (_kind == CaptionKind.Close) form.Close();
        }
    }
}
