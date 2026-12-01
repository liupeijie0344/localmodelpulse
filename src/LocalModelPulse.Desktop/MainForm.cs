using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using LocalModelPulse.Domain;
using LocalModelPulse.Infrastructure;

namespace LocalModelPulse.Desktop;

public sealed class MainForm : Form
{
    private readonly AppRuntime _runtime;
    private readonly NotifyIcon _tray;
    private readonly Icon _appIcon;
    private readonly DataGridView _articles = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false };
    private readonly Label _articleEmpty = new()
    {
        Dock = DockStyle.Fill,
        AutoSize = false,
        Height = 28,
        ForeColor = Color.Gray,
        Padding = new Padding(8),
        Text = "还没有文章。启动后会自动抓取一轮，也可以点工具栏「立即抓取」。",
        Visible = false
    };
    private readonly DataGridView _health = new() { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false };
    private readonly RichTextBox _log = new() { Dock = DockStyle.Fill, ReadOnly = true, BackColor = Color.FromArgb(30, 30, 30), ForeColor = Color.FromArgb(220, 220, 220), Font = new Font("Consolas", 9) };
    private readonly ToolStripButton _btnScheduler = new() { Text = "启动定时" };
    private readonly ToolStripButton _btnApi = new() { Text = "启动 API" };
    private readonly ToolStripButton _btnFetch = new() { Text = "立即抓取" };
    private readonly ToolStripButton _btnSummary = new() { Text = "补中文简述" };
    private readonly Label _status = new() { Dock = DockStyle.Left, AutoSize = true, Padding = new Padding(8, 0, 0, 0) };
    private readonly Label _count = new() { Dock = DockStyle.Right, AutoSize = true, Padding = new Padding(0, 0, 8, 0) };
    private readonly TextBox _txtProvider = new() { Dock = DockStyle.Fill };
    private readonly TextBox _txtBaseUrl = new() { Dock = DockStyle.Fill };
    private readonly TextBox _txtModel = new() { Dock = DockStyle.Fill };
    private readonly TextBox _txtApiKey = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
    private readonly TextBox _txtEnrichTimeout = new() { Dock = DockStyle.Fill };
    private readonly TextBox _txtFeedTimeout = new() { Dock = DockStyle.Fill };
    private readonly TextBox _txtInterval = new() { Dock = DockStyle.Fill };
    private readonly TextBox _txtPort = new() { Dock = DockStyle.Fill };
    private bool _reallyExit;

    public MainForm()
    {
        using (var stream = Assembly.GetExecutingAssembly()
                   .GetManifestResourceStream("LocalModelPulse.Desktop.app.ico"))
        {
            _appIcon = stream is null ? SystemIcons.Application : new Icon(stream);
        }

        _runtime = new AppRuntime();
        _runtime.Log += OnLog;
        _runtime.StateChanged += OnStateChanged;
        _runtime.DataChanged += OnDataChanged;

        Text = "LocalModelPulse · 本地模型脉搏";
        Icon = _appIcon;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(880, 560);
        Size = new Size(1100, 720);

        BuildUi();
        OnStateChanged();

        _tray = new NotifyIcon
        {
            Icon = _appIcon,
            Text = "LocalModelPulse · 本地模型脉搏",
            Visible = true,
            ContextMenuStrip = BuildTrayMenu()
        };
        _tray.DoubleClick += (_, _) => ToggleWindow();

        Load += async (_, _) =>
        {
            // 回放构造函数阶段缓存的诊断（配置路径、DB 路径、信源数量）
            foreach (var line in _runtime.StartupLog) OnLog(line);
            OnStateChanged();
            await RefreshDataAsync();

            // 启动即自动抓取一轮并开启定时，避免首次打开两个列表都是空的。
            if (!_runtime.SchedulerRunning) _runtime.StartScheduler();
        };
        FormClosing += OnFormClosing;
    }

    private void BuildUi()
    {
        var menu = new MenuStrip();
        var file = new ToolStripMenuItem("文件");
        file.DropDownItems.Add("显示主窗口", null, (_, _) => ShowWindow());
        file.DropDownItems.Add("退出", null, (_, _) => ExitApp());
        var actions = new ToolStripMenuItem("操作");
        actions.DropDownItems.Add("立即抓取", null, async (_, _) => await FetchAsync());
        actions.DropDownItems.Add("补中文简述", null, async (_, _) => await BackfillAsync());
        actions.DropDownItems.Add("刷新列表", null, async (_, _) => await RefreshDataAsync());
        menu.Items.AddRange(new ToolStripItem[] { file, actions });

        var toolbar = new ToolStrip();
        toolbar.Items.Add(_btnFetch);
        toolbar.Items.Add(_btnSummary);
        toolbar.Items.Add(new ToolStripSeparator());
        toolbar.Items.Add(_btnScheduler);
        toolbar.Items.Add(_btnApi);
        toolbar.Items.Add(new ToolStripSeparator());
        toolbar.Items.Add("打开配置", null, (_, _) => OpenPath(RepoPaths.Config("appsettings.json")));
        toolbar.Items.Add("打开数据目录", null, (_, _) => OpenPath(_runtime.DbPath));
        _btnFetch.Click += async (_, _) => await FetchAsync();
        _btnSummary.Click += async (_, _) => await BackfillAsync();
        _btnScheduler.Click += (_, _) =>
        {
            if (_runtime.SchedulerRunning) _runtime.StopScheduler(); else _runtime.StartScheduler();
        };
        _btnApi.Click += async (_, _) =>
        {
            try
            {
                if (_runtime.ApiRunning) await _runtime.StopApiAsync();
                else await _runtime.StartApiAsync();
            }
            catch (Exception ex) { OnLog($"API 切换失败：{ex.Message}"); }
        };

        SetupArticleGrid();
        SetupHealthGrid();

        var articleLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        articleLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        articleLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        articleLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        articleLayout.Controls.Add(_articleEmpty, 0, 0);
        articleLayout.Controls.Add(_articles, 0, 1);

        var articlePage = new TabPage("文章") { Controls = { articleLayout } };

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(articlePage);
        tabs.TabPages.Add(new TabPage("信源健康") { Controls = { _health } });
        tabs.TabPages.Add(new TabPage("运行日志") { Controls = { _log } });
        tabs.TabPages.Add(new TabPage("设置") { Controls = { BuildSettingsPanel() } });

        var statusBar = new StatusStrip();
        statusBar.Items.Add(new ToolStripStatusLabel("状态："));
        statusBar.Items.Add(new ToolStripStatusLabel
        {
            Text = $"{_runtime.Provider} / {_runtime.Model} · {_runtime.SourceCount} 个信源 · 每 {_runtime.IntervalHours} 小时 · API :{_runtime.ApiPort}",
            Spring = true, TextAlign = ContentAlignment.MiddleLeft
        });

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 26, BackColor = SystemColors.Control };
        bottom.Controls.Add(_status);
        bottom.Controls.Add(_count);

        Controls.Add(tabs);
        Controls.Add(bottom);
        Controls.Add(toolbar);
        Controls.Add(menu);
        MainMenuStrip = menu;
    }

    private Control BuildSettingsPanel()
    {
        var current = UserSettings.Load();
        var settingsV2 = current is { SettingsVersion: >= 2 };
        _txtProvider.Text = current?.Provider ?? _runtime.Provider;
        _txtBaseUrl.Text = current?.BaseUrl ?? "http://192.168.24.32:8080";
        _txtModel.Text = current?.Model ?? _runtime.Model;
        _txtApiKey.Text = current?.ApiKey ?? "";
        _txtEnrichTimeout.Text = (settingsV2 ? current!.TimeoutSeconds : _runtime.EnrichTimeoutSeconds).ToString();
        _txtFeedTimeout.Text = (settingsV2 ? current!.FeedTimeoutSeconds : _runtime.FeedTimeoutSeconds).ToString();
        _txtInterval.Text = (current?.IntervalHours ?? _runtime.IntervalHours).ToString();
        _txtPort.Text = (current?.ApiPort ?? _runtime.ApiPort).ToString();

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 10, Padding = new Padding(16),
            AutoScroll = true
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        void Row(int r, string label, Control input)
        {
            grid.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, r);
            grid.Controls.Add(input, 1, r);
        }

        Row(0, "接口类型", _txtProvider);
        Row(1, "接口地址", _txtBaseUrl);
        Row(2, "模型名称", _txtModel);
        Row(3, "API 密钥", _txtApiKey);
        Row(4, "LLM 超时(秒)", _txtEnrichTimeout);
        Row(5, "抓取超时(秒)", _txtFeedTimeout);
        Row(6, "抓取间隔(小时)", _txtInterval);
        Row(7, "API 端口", _txtPort);

        var save = new Button { Text = "保存设置（重启生效）", Dock = DockStyle.Fill, Height = 36 };
        save.Click += (_, _) =>
        {
            if (!int.TryParse(_txtInterval.Text, out var interval) || interval < 1) interval = 6;
            if (!int.TryParse(_txtPort.Text, out var port) || port < 1 || port > 65535) port = 5000;
            if (!int.TryParse(_txtEnrichTimeout.Text, out var enrichTimeout) || enrichTimeout < 5) enrichTimeout = 90;
            if (!int.TryParse(_txtFeedTimeout.Text, out var feedTimeout) || feedTimeout < 5) feedTimeout = 45;
            var settings = new UserSettings
            {
                SettingsVersion = 2,
                Provider = _txtProvider.Text.Trim(),
                BaseUrl = _txtBaseUrl.Text.Trim(),
                Model = _txtModel.Text.Trim(),
                ApiKey = _txtApiKey.Text.Trim(),
                TimeoutSeconds = enrichTimeout,
                FeedTimeoutSeconds = feedTimeout,
                IntervalHours = interval,
                ApiPort = port
            };
            settings.Save();
            OnLog($"设置已保存到 {UserSettings.SettingsPath}，重启程序后生效");
            MessageBox.Show($"设置已保存。\n{UserSettings.SettingsPath}\n\n重启程序后生效。", "LocalModelPulse");
        };
        grid.Controls.Add(save, 1, 8);
        grid.Controls.Add(new Label
        {
            Text = "接口类型：openai（llama.cpp / vLLM 等 OpenAI 兼容端点）或 ollama。\n超时按本机模型速度调整：默认 LLM 90 秒、抓取 45 秒。\n密钥只保存在本机用户目录，不进仓库、不进发布包。",
            Dock = DockStyle.Fill, ForeColor = Color.Gray
        }, 1, 9);

        return grid;
    }

    private void SetupArticleGrid()
    {
        _articles.Columns.Add(new DataGridViewTextBoxColumn { Name = "PublishedAt", HeaderText = "发布时间", Width = 150 });
        _articles.Columns.Add(new DataGridViewTextBoxColumn { Name = "SourceId", HeaderText = "来源", Width = 130 });
        _articles.Columns.Add(new DataGridViewTextBoxColumn { Name = "Kind", HeaderText = "类型", Width = 100 });
        _articles.Columns.Add(new DataGridViewTextBoxColumn { Name = "Score", HeaderText = "评分", Width = 55 });
        _articles.Columns.Add(new DataGridViewTextBoxColumn { Name = "Title", HeaderText = "标题", Width = 420 });
        _articles.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Summary", HeaderText = "中文简述", Width = 320,
            DefaultCellStyle = new DataGridViewCellStyle { WrapMode = DataGridViewTriState.False }
        });
        _articles.Columns.Add(new DataGridViewLinkColumn { Name = "Url", HeaderText = "链接", Width = 220 });
        _articles.CellContentClick += (_, e) =>
        {
            if (_articles.Columns[e.ColumnIndex].Name != "Url" || e.RowIndex < 0) return;
            var value = _articles.Rows[e.RowIndex].Cells[e.ColumnIndex].Value?.ToString();
            if (!string.IsNullOrWhiteSpace(value)) OpenUrl(value);
        };
    }

    private void SetupHealthGrid()
    {
        _health.Columns.Add(new DataGridViewTextBoxColumn { Name = "SourceId", HeaderText = "来源", Width = 200 });
        _health.Columns.Add(new DataGridViewTextBoxColumn { Name = "Health", HeaderText = "健康", Width = 100 });
        _health.Columns.Add(new DataGridViewTextBoxColumn { Name = "Failures", HeaderText = "连续失败", Width = 90 });
        _health.Columns.Add(new DataGridViewTextBoxColumn { Name = "LastFetched", HeaderText = "最后抓取", Width = 160 });
        _health.Columns.Add(new DataGridViewTextBoxColumn { Name = "LastSeen", HeaderText = "最后文章时间", Width = 160 });
    }

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("显示主窗口", null, (_, _) => ShowWindow());
        menu.Items.Add("立即抓取", null, async (_, _) => await FetchAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitApp());
        return menu;
    }

    private async Task FetchAsync()
    {
        _btnFetch.Enabled = false;
        try { await _runtime.RunOnceAsync(); await RefreshDataAsync(); }
        finally { _btnFetch.Enabled = true; }
    }

    private async Task BackfillAsync()
    {
        _btnSummary.Enabled = false;
        try { await _runtime.BackfillChineseSummariesAsync(200); await RefreshDataAsync(); }
        finally { _btnSummary.Enabled = true; }
    }

    private async Task RefreshDataAsync()
    {
        try
        {
            var articles = await _runtime.RecentArticlesAsync(200);
            var health = await _runtime.HealthAsync();
            var total = await _runtime.ArticleCountAsync();
            if (IsDisposed) return;

            _articles.BeginInvoke(() =>
            {
                _articles.Rows.Clear();
                foreach (var a in articles)
                    _articles.Rows.Add(a.PublishedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                        a.SourceId, a.Kind, a.Score, a.Title, ChineseText.Clip(a.Summary, 120), a.Url);
                _articleEmpty.Visible = articles.Count == 0;
            });
            _health.BeginInvoke(() =>
            {
                _health.Rows.Clear();
                foreach (var c in health)
                {
                    var lastFetched = c.LastFetchedAt == DateTimeOffset.MinValue
                        ? "-"
                        : c.LastFetchedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
                    var lastSeen = c.LastSeenPublishedAt is { } seen && seen != DateTimeOffset.MinValue
                        ? seen.LocalDateTime.ToString("yyyy-MM-dd HH:mm")
                        : "-";
                    _health.Rows.Add(c.SourceId, c.Health, c.ConsecutiveFailures, lastFetched, lastSeen);
                }
            });
            _count.BeginInvoke(() => _count.Text = total == 0
                ? "共 0 篇文章 · 等待首次抓取"
                : $"共 {total} 篇文章");
        }
        catch (Exception ex)
        {
            OnLog($"刷新失败：{ex.Message}");
        }
    }

    private void OnLog(string message)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            _log.BeginInvoke(() =>
            {
                _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
                if (_log.TextLength > 200_000) _log.Clear();
                _log.SelectionStart = _log.TextLength;
                _log.ScrollToCaret();
            });
        }
        catch (ObjectDisposedException) { }
    }

    private void OnDataChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(async () =>
            {
                try { await RefreshDataAsync(); }
                catch (Exception ex) { OnLog($"自动刷新失败：{ex.Message}"); }
            });
        }
        catch (ObjectDisposedException) { }
    }

    private void OnStateChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            _status.BeginInvoke(() =>
            {
                _status.Text = $"状态：定时{(_runtime.SchedulerRunning ? "运行中" : "已停止")} · API{(_runtime.ApiRunning ? "运行中" : "已停止")}";
                _btnScheduler.Text = _runtime.SchedulerRunning ? "停止定时" : "启动定时";
                _btnApi.Text = _runtime.ApiRunning ? "停止 API" : "启动 API";
            });
        }
        catch (ObjectDisposedException) { }
    }

    private void ToggleWindow()
    {
        if (Visible) Hide(); else ShowWindow();
    }

    private void ShowWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        BringToFront();
        Activate();
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_reallyExit) return;
        e.Cancel = true;
        Hide();
        _tray.ShowBalloonTip(2000, "LocalModelPulse", "已最小化到托盘，右键图标可退出", ToolTipIcon.Info);
    }

    private void ExitApp()
    {
        _reallyExit = true;
        _tray.Visible = false;
        Close();
    }

    private static void OpenPath(string filePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "打开目录失败");
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "打开链接失败");
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _runtime.Log -= OnLog;
            _runtime.StateChanged -= OnStateChanged;
            _runtime.DataChanged -= OnDataChanged;
            _runtime.Dispose();
            _tray.Dispose();
            _appIcon.Dispose();
        }
        base.Dispose(disposing);
    }
}
