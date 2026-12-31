using System.ComponentModel;
using LiteMonitor.src.Core;

namespace LiteMonitor
{
    public class TrafficHistoryForm : Form
    {
        private readonly Settings _cfg;
        private readonly System.Windows.Forms.Timer _timer;

        private Label _lblSessionUp = null!, _lblSessionDown = null!;
        private Label _lblTodayUp = null!, _lblTodayDown = null!;
        private Label _lblListSummary = null!;
        private DataGridView _grid = null!;
        private Dictionary<HistoryViewMode, Button> _viewButtons = new Dictionary<HistoryViewMode, Button>();

        private HistoryViewMode _currentMode = HistoryViewMode.Daily;
        private readonly Dictionary<int, Button> _ranges = new();
        private int _days;
        private DateTime _displayDate;
        private long _displayVersion;
        private decimal _peak;
        private Button _export = null!;
        private Label _detail = null!;
        private int _ticks;

        private float _scale = 1.0f;

        // 参考 SettingsForm，使用 WS_EX_COMPOSITED 消除首次打开闪烁
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
                return cp;
            }
        }

        protected override void OnResizeBegin(EventArgs e)
        {
            this.SuspendLayout();
            base.OnResizeBegin(e);
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            this.ResumeLayout(true);
        }

        // === 配色 ===
        private readonly Color C_Back = Color.FromArgb(32, 32, 32);
        private readonly Color C_Panel = Color.FromArgb(45, 45, 45);
        private readonly Color C_GridBack = Color.FromArgb(38, 38, 38);
        private readonly Color C_GridLine = Color.FromArgb(60, 60, 60);
        private readonly Color C_TextMain = Color.FromArgb(230, 230, 230);
        private readonly Color C_TextDim = Color.FromArgb(160, 160, 160);
        private readonly Color C_Header = Color.FromArgb(50, 50, 50);
        private readonly Color C_Accent = Color.FromArgb(0, 122, 204);

        private readonly Color C_Up = Color.FromArgb(80, 160, 255);
        private readonly Color C_Down = Color.FromArgb(80, 220, 120);
        private readonly Color C_BarBg = Color.FromArgb(60, 60, 60);

        private readonly Color C_Highlight = Color.FromArgb(255, 215, 0);

        public TrafficHistoryForm(Settings cfg)
        {
            _cfg = cfg;
            // 【修改点 1】开启窗体自身的双缓冲（解决背景白屏）
            this.DoubleBuffered = true;

            using (Graphics g = this.CreateGraphics())
            {
                _scale = g.DpiX / 96.0f;
            }

            this.Text = "流量统计中心 (Traffic Statistics)";
            this.Size = new Size(S(840), S(650));
            this.MinimumSize = new Size(S(840), S(650));
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = C_Back;
            this.ForeColor = C_TextMain;
            this.Font = new Font("Microsoft YaHei UI", 9F);

            // 【修改点 2】在 InitializeUI 前后加上挂起和恢复布局
            // 这会让系统知道：“我还没摆好控件，先别画，等我摆完了再一次性画出来”
            this.SuspendLayout();
            InitializeUI();
            this.ResumeLayout(true); // 参数 true 也就是立即执行布局逻辑

            SwitchView(HistoryViewMode.Daily);
            UpdateRealtimeStats();

            _timer = new System.Windows.Forms.Timer { Interval = 1000 };
            _timer.Tick += (_, __) => UpdateRealtimeStats();
            _timer.Start();
        }

        private int S(int pixel) => (int)(pixel * _scale);

        private void InitializeUI()
        {
            // === 1. 顶部仪表盘 ===
            var pnlDash = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(120),
                BackColor = C_Panel,
            };

            CreateDirectDash(pnlDash, S(50), "本次运行 (Current Session)", out _lblSessionUp, out _lblSessionDown);

            var split = new Label
            {
                AutoSize = false,
                Size = new Size(1, S(80)),
                Location = new Point(S(400), S(25)),
                BackColor = Color.FromArgb(80, 80, 80),
                Anchor = AnchorStyles.Top | AnchorStyles.Left
            };
            pnlDash.Controls.Add(split);

            CreateDirectDash(pnlDash, S(450), "今日汇总 (Today Total)", out _lblTodayUp, out _lblTodayDown);

            this.Controls.Add(pnlDash);

            // === 2. 视图切换栏 ===
            var pnlTool = new Panel { Dock = DockStyle.Top, Height = S(103), BackColor = C_Back };
            pnlTool.Controls.Add(new Label
            {
                Text = "统计维度 (View):",
                ForeColor = C_TextDim,
                Location = new Point(S(20), S(18)),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 9)
            });

            int btnX = 140;
            _viewButtons.Add(HistoryViewMode.Daily, CreateBtn(pnlTool, "日报 (Day)", ref btnX));
            _viewButtons.Add(HistoryViewMode.Weekly, CreateBtn(pnlTool, "周报 (Week)", ref btnX));
            _viewButtons.Add(HistoryViewMode.Monthly, CreateBtn(pnlTool, "月报 (Month)", ref btnX));
            _viewButtons.Add(HistoryViewMode.Quarterly, CreateBtn(pnlTool, "季报 (Quarter)", ref btnX));
            _viewButtons.Add(HistoryViewMode.Yearly, CreateBtn(pnlTool, "年报 (Year)", ref btnX));
            _export = MakeButton(pnlTool, "导出 CSV", 671, 12, 125);
            _export.FlatAppearance.BorderSize = 1;
            _export.FlatAppearance.BorderColor = C_Up;
            _export.ForeColor = C_Up;
            _export.Click += (_, _) => ExportView();

            pnlTool.Controls.Add(new Label
            {
                Text = "范围 (Range)", ForeColor = C_TextDim, Location = new Point(S(20), S(62)), AutoSize = true
            });
            int left = 140;
            foreach (int days in new[] { 0, 7, 30, 90 })
            {
                var button = MakeButton(pnlTool, days == 0 ? "全部" : $"近 {days} 天", left, 56, 77);
                button.Click += (_, _) => { _days = days; SwitchView(_currentMode); };
                _ranges.Add(days, button);
                left += 82;
            }
            _detail = new Label
            {
                ForeColor = C_TextDim, Size = new Size(S(322), S(31)), Location = new Point(S(474), S(56)),
                AutoEllipsis = true, TextAlign = ContentAlignment.MiddleRight
            };
            pnlTool.Controls.Add(_detail);
            this.Controls.Add(pnlTool);

            // === 3. 底部汇总栏 ===
            var pnlBottom = new Panel { Dock = DockStyle.Bottom, Height = S(45), BackColor = C_Panel };
            _lblListSummary = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = C_TextMain,
                Font = new Font("Consolas", 11, FontStyle.Bold),
                Padding = new Padding(0, 0, S(25), 0),
                Text = "Loading..."
            };
            pnlBottom.Controls.Add(_lblListSummary);
            this.Controls.Add(pnlBottom);

            // === 4. 列表 ===
            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                BackgroundColor = C_GridBack,
                BorderStyle = BorderStyle.None,
                EnableHeadersVisualStyles = false,
                GridColor = C_GridLine,
                RowHeadersVisible = false,
                AllowUserToAddRows = false,
                AllowUserToResizeRows = false,
                ReadOnly = true,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                ColumnHeadersHeight = S(45),
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                AutoGenerateColumns = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };

            _grid.ColumnHeadersDefaultCellStyle.BackColor = C_Header;
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.Gainsboro;
            _grid.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 10, FontStyle.Regular);
            _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            _grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;

            _grid.DefaultCellStyle.BackColor = C_GridBack;
            _grid.DefaultCellStyle.ForeColor = C_TextMain;
            _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(70, 70, 70);
            _grid.DefaultCellStyle.SelectionForeColor = Color.White;
            _grid.DefaultCellStyle.Font = new Font("Consolas", 11);
            _grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            _grid.RowTemplate.Height = S(36);

            // 添加列，并显式指定 SortMode 为 Automatic
            var colDate = new DataGridViewTextBoxColumn { Name = "Date", HeaderText = "时间段 (Period)", FillWeight = 90, SortMode = DataGridViewColumnSortMode.Automatic };
            colDate.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
            _grid.Columns.Add(colDate);

            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Up", HeaderText = "上传 (Up)", FillWeight = 80, SortMode = DataGridViewColumnSortMode.Automatic });
            _grid.Columns["Up"].DefaultCellStyle.ForeColor = C_Up;

            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Down", HeaderText = "下载 (Down)", FillWeight = 80, SortMode = DataGridViewColumnSortMode.Automatic });
            _grid.Columns["Down"].DefaultCellStyle.ForeColor = C_Down;

            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Total", HeaderText = "总计 (Total)", FillWeight = 80, SortMode = DataGridViewColumnSortMode.Automatic });

            _grid.Columns.Add(new DataGridViewImageColumn { Name = "Chart", HeaderText = "流量占比 (Ratio)", FillWeight = 180, SortMode = DataGridViewColumnSortMode.Automatic });

            // 绘图事件
            _grid.CellPainting += Grid_CellPainting;

            // ★★★ 核心修复：自定义排序逻辑 ★★★
            _grid.SortCompare += Grid_SortCompare;

            this.Controls.Add(_grid);
            _grid.BringToFront();
        }

        private void Grid_SortCompare(object? sender, DataGridViewSortCompareEventArgs e)
        {
            if (_grid.Rows[e.RowIndex1].Tag is not TrafficPeriod a ||
                _grid.Rows[e.RowIndex2].Tag is not TrafficPeriod b) return;
            e.SortResult = e.Column.Name switch
            {
                "Up" => a.Upload.CompareTo(b.Upload),
                "Down" => a.Download.CompareTo(b.Download),
                "Date" => a.LastDay.CompareTo(b.LastDay),
                _ => a.Total.CompareTo(b.Total)
            };
            if (e.SortResult == 0) e.SortResult = a.LastDay.CompareTo(b.LastDay);
            e.Handled = true;
        }

        private void CreateDirectDash(Panel p, int startX, string title, out Label lblUp, out Label lblDown)
        {
            p.Controls.Add(new Label { Text = title, ForeColor = C_TextDim, Location = new Point(startX, S(15)), AutoSize = true, Font = new Font("Microsoft YaHei UI", 9) });
            lblUp = new Label { Text = "0 KB", ForeColor = C_Up, Location = new Point(startX, S(45)), AutoSize = true, Font = new Font("Consolas", 20, FontStyle.Bold) };
            p.Controls.Add(lblUp);
            p.Controls.Add(new Label { Text = "↑ 上传 (Upload)", ForeColor = C_Up, Location = new Point(startX + S(2), S(85)), AutoSize = true, Font = new Font("Microsoft YaHei UI", 8) });

            int downX = startX + S(165);
            lblDown = new Label { Text = "0 KB", ForeColor = C_Down, Location = new Point(downX, S(45)), AutoSize = true, Font = new Font("Consolas", 20, FontStyle.Bold) };
            p.Controls.Add(lblDown);
            p.Controls.Add(new Label { Text = "↓ 下载 (Download)", ForeColor = C_Down, Location = new Point(downX + S(2), S(85)), AutoSize = true, Font = new Font("Microsoft YaHei UI", 8) });
        }

        private Button MakeButton(Panel parent, string text, int left, int top, int width)
        {
            var button = new Button
            {
                Text = text, Location = new Point(S(left), S(top)),
                Size = new Size(S(width), S(32)), FlatStyle = FlatStyle.Flat,
                BackColor = C_Back, ForeColor = C_TextDim, Cursor = Cursors.Hand,
                Font = new Font("Microsoft YaHei UI", 9), UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderSize = 0;
            parent.Controls.Add(button);
            return button;
        }

        private Button CreateBtn(Panel p, string text, ref int left)
        {
            var button = MakeButton(p, text, left, 12, 100);
            button.Click += (_, _) => SwitchView(_viewButtons.First(kv => kv.Value == button).Key);
            left += 105;
            return button;
        }

        private void UpdateRealtimeStats()
        {
            _lblSessionUp.Text = MetricUtils.FormatDataSize(_cfg.SessionUploadBytes);
            _lblSessionDown.Text = MetricUtils.FormatDataSize(_cfg.SessionDownloadBytes);
            var today = TrafficLogger.GetTodayStats();
            _lblTodayUp.Text = MetricUtils.FormatDataSize(today.up);
            _lblTodayDown.Text = MetricUtils.FormatDataSize(today.down);
            if (_displayDate != DateTime.Today || ++_ticks >= 10)
            {
                _ticks = 0;
                if (_displayDate != DateTime.Today || _displayVersion != TrafficLogger.Version)
                    LoadGridData(_currentMode);
            }
            UpdateNotice();
        }

        private void UpdateNotice()
        {
            var notice = TrafficLogger.Notice;
            Text = "流量统计中心 (Traffic Statistics)" + (notice.Length > 0 ? " · " + notice : "");
        }

        private void Highlight(Button button, bool active, Color color)
        {
            button.BackColor = active ? color : C_Back;
            button.ForeColor = active ? Color.White : C_TextDim;
            button.AccessibleDescription = active ? "当前选择" : null;
        }

        private void SwitchView(HistoryViewMode mode)
        {
            _currentMode = mode;
            foreach (var kv in _viewButtons) Highlight(kv.Value, kv.Key == mode, C_Accent);
            foreach (var kv in _ranges) Highlight(kv.Value, kv.Key == _days, Color.FromArgb(34, 82, 117));
            LoadGridData(mode, preservePosition: false);
        }

        private IEnumerable<TrafficPeriod> DisplayedRows() =>
            _grid.Rows.Cast<DataGridViewRow>().Select(row => row.Tag).OfType<TrafficPeriod>();

        private void ExportView()
        {
            // Freeze both the current time window and the visible sort before the modal dialog.
            var rows = DisplayedRows().ToArray();
            if (rows.Length == 0) return;
            using var dialog = new SaveFileDialog
            {
                Title = "导出当前流量报表", FileName = FormattableString.Invariant($"Traffic-{_currentMode}-{_displayDate:yyyyMMdd}.csv"),
                Filter = "CSV 文件 (*.csv)|*.csv", DefaultExt = "csv", AddExtension = true,
                OverwritePrompt = true, RestoreDirectory = true
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                TrafficReport.Export(dialog.FileName, rows);
                _detail.Text = $"已导出 {rows.Length} 行 · {Path.GetFileName(dialog.FileName)}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static string SizeLabel(decimal value) => MetricUtils.FormatDataSize((double)value);

        private void LoadGridData(HistoryViewMode mode, bool preservePosition = true)
        {
            string? sort = _grid.SortedColumn?.Name;
            var direction = _grid.SortOrder == SortOrder.Descending
                ? ListSortDirection.Descending : ListSortDirection.Ascending;
            int top = preservePosition ? _grid.FirstDisplayedScrollingRowIndex : -1;
            var selected = preservePosition
                ? _grid.SelectedRows.Cast<DataGridViewRow>().Select(r => (r.Tag as TrafficPeriod)?.Label).ToHashSet()
                : null;
            _displayDate = DateTime.Today;
            _ticks = 0;
            var snapshot = TrafficLogger.Snapshot(out _displayVersion);
            var list = TrafficReport.Build(snapshot, mode, _displayDate, _days);
            _export.Enabled = list.Count != 0;
            _grid.SuspendLayout();
            try
            {
                _grid.Rows.Clear();
                if (list.Count == 0)
                {
                    _detail.Text = _days == 0 ? "等待第一条流量记录" : "可切换到更长的范围";
                    _lblListSummary.Text = "所选范围暂无记录 (No data)";
                    return;
                }
                _peak = list.Max(p => p.Total);
                decimal threshold = Math.Max(list.Average(p => p.Total) * 2, 1024m * 1024 * 1024);
                foreach (var item in list)
                {
                    var row = _grid.Rows[_grid.Rows.Add()];
                    row.Tag = item;
                    row.Cells["Date"].Value = item.Label;
                    row.Cells["Date"].ToolTipText = FormattableString.Invariant($"{item.FirstDay:yyyy-MM-dd} 至 {item.LastDay:yyyy-MM-dd} · {item.RecordedDays} 天有记录");
                    row.Cells["Up"].Value = SizeLabel(item.Upload);
                    row.Cells["Down"].Value = SizeLabel(item.Download);
                    row.Cells["Total"].Value = SizeLabel(item.Total);
                    if (item.Total > threshold) row.Cells["Total"].Style.ForeColor = C_Highlight;
                }
                if (sort != null) _grid.Sort(_grid.Columns[sort], direction);
                _grid.ClearSelection();
                if (selected?.Count > 0)
                    foreach (DataGridViewRow row in _grid.Rows)
                        if (row.Tag is TrafficPeriod p && selected.Contains(p.Label)) row.Selected = true;
                if (top >= 0) _grid.FirstDisplayedScrollingRowIndex = Math.Min(top, list.Count - 1);
                decimal sumUp = list.Sum(p => p.Upload), sumDown = list.Sum(p => p.Download);
                string unit = mode == HistoryViewMode.Weekly ? "ISO 周 · " : "";
                _detail.Text = $"{unit}{list.Sum(p => p.RecordedDays)} 天有记录  /  {list.Count} 行";
                _lblListSummary.Text = $"合计   ↑ {SizeLabel(sumUp)}     ↓ {SizeLabel(sumDown)}      Σ {SizeLabel(sumUp + sumDown)}";
            }
            finally { _grid.ResumeLayout(); }
        }

        private void Grid_CellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.ColumnIndex == 4 && e.RowIndex >= 0 && e.Graphics != null)
            {
                e.Paint(e.CellBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground);
                var row = _grid.Rows[e.RowIndex];
                if (row.Tag is TrafficPeriod stats)
                {
                    double total = (double)stats.Total, max = (double)_peak, up = (double)stats.Upload;
                    if (max > 0)
                    {
                        Rectangle r = e.CellBounds;
                        r.Inflate(-S(10), -S(10));
                        if (r.Width <= 0 || r.Height <= 0) { e.Handled = true; return; }
                        using (var brushBg = new SolidBrush(C_BarBg)) e.Graphics.FillRectangle(brushBg, r);

                        double sqrtTotal = Math.Sqrt(total);
                        double sqrtMax = Math.Sqrt(max);
                        float pctTotal = (float)(sqrtTotal / sqrtMax);

                        int wTotal = (int)(r.Width * pctTotal);
                        if (wTotal < 4 && pctTotal > 0) wTotal = 4;

                        if (wTotal > 0)
                        {
                            float pctUp = total > 0 ? (float)(up / total) : 0;
                            int wUp = (int)(wTotal * pctUp);
                            int wDown = wTotal - wUp;
                            using var upBrush = new SolidBrush(C_Up);
                            using var downBrush = new SolidBrush(C_Down);
                            if (wUp > 0) e.Graphics.FillRectangle(upBrush, new Rectangle(r.X, r.Y, wUp, r.Height));
                            if (wDown > 0) e.Graphics.FillRectangle(downBrush, new Rectangle(r.X + wUp, r.Y, wDown, r.Height));
                        }
                    }
                }
                e.Handled = true;
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            _timer.Dispose();
            base.OnFormClosed(e);
        }

        // 确保窗口在显示时居中
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // 强制窗口居中
            this.StartPosition = FormStartPosition.CenterScreen;
            this.CenterToScreen();
        }
    }
}
