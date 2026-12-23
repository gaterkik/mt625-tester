using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mt625Tester;

public sealed class MainForm : Form
{
    private const uint PW_RENDERFULLCONTENT = 0x00000002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    private readonly bool _startInMock;
    private readonly bool _mockLegacy;

    private Mt625Client? _client;
    private CancellationTokenSource? _pollCts;
    private CancellationTokenSource? _stressCts;
    private CancellationTokenSource? _scanCts;
    private bool _busy;

    private readonly System.Windows.Forms.Timer _statsTimer = new System.Windows.Forms.Timer { Interval = 250 };

    // Top connection bar
    private ComboBox _cmbPorts = null!;
    private Button _btnRefreshPorts = null!;
    private Button _btnScan = null!;
    private ComboBox _cmbBaud = null!;
    private NumericUpDown _nudTimeout = null!;
    private CheckBox _chkMock = null!;
    private Button _btnConnect = null!;
    private Button _btnReopen = null!;
    private Label _lblConnStatus = null!;

    // Layout
    private SplitContainer _split = null!;
    private TabControl _tabs = null!;

    // Tab 0: Diagnostics
    private Button _btnGetVersion = null!;
    private Button _btnGetCard = null!;
    private Button _btnGetId = null!;
    private Button _btnPollToggle = null!;
    private NumericUpDown _nudPollMs = null!;
    private CheckBox _chkAutoReopen = null!;
    private Panel _pnlCardBanner = null!;
    private Label _lblCardBanner = null!;
    private Label _lblCardSub = null!;
    private TextBox _txtUidHex = null!;
    private TextBox _txtUidDecBe = null!;
    private TextBox _txtUidDecLe = null!;
    private Label _lblStatTx = null!;
    private Label _lblStatOk = null!;
    private Label _lblStatRxTo = null!;
    private Label _lblStatTxTo = null!;
    private Label _lblStatBcc = null!;
    private Label _lblStatFrameReopen = null!;
    private Button _btnResetStats = null!;

    // Tab 1: Sector Read
    private NumericUpDown _nudReadSector = null!;
    private TextBox _txtReadKey = null!;
    private Button _btnReadKeyFf = null!;
    private ComboBox _cmbReadKeyType = null!;
    private ComboBox _cmbReadMode = null!;
    private Button _btnCheckKey = null!;
    private Button _btnReadSector = null!;
    private Button _btnCopyDump = null!;
    private Label _lblReadStatus = null!;
    private readonly TextBox[] _txtReadBlockHex = new TextBox[3];
    private readonly TextBox[] _txtReadBlockAscii = new TextBox[3];
    private byte[][]? _lastReadBlocks;

    // Tab 2: Write (Bench)
    private CheckBox _chkUnlockWrite = null!;
    private NumericUpDown _nudWriteSector = null!;
    private TextBox _txtWriteKey = null!;
    private ComboBox _cmbWriteKeyType = null!;
    private ComboBox _cmbWriteMode = null!;
    private NumericUpDown _nudWriteBlock = null!;
    private TextBox _txtWriteBlockData = null!;
    private Button _btnFillBlockFromRead = null!;
    private Button _btnWriteBlock = null!;
    private Label _lblWriteBlockStatus = null!;
    private readonly TextBox[] _txtWriteSectorHex = new TextBox[3];
    private Button _btnFillSectorFromRead = null!;
    private Button _btnWriteSector = null!;
    private Label _lblWriteSectorStatus = null!;
    private TextBox _txtNewKey1 = null!;
    private TextBox _txtNewKey2 = null!;
    private Button _btnWriteKey = null!;
    private Label _lblWriteKeyStatus = null!;

    // Tab 3: Stress test
    private ComboBox _cmbStressCmd = null!;
    private NumericUpDown _nudStressCount = null!;
    private NumericUpDown _nudStressDelay = null!;
    private CheckBox _chkStressAutoReopen = null!;
    private Button _btnStressToggle = null!;
    private ProgressBar _prgStress = null!;
    private Label _lblStressState = null!;
    private Label _lblStCompleted = null!;
    private Label _lblStPct = null!;
    private Label _lblStRxTo = null!;
    private Label _lblStTxTo = null!;
    private Label _lblStBcc = null!;
    private Label _lblStFrame = null!;
    private Label _lblStReopen = null!;
    private Label _lblStCard = null!;
    private Label _lblStMin = null!;
    private Label _lblStAvg = null!;
    private Label _lblStMax = null!;
    private Label _lblStP95 = null!;

    // Right panel: Log
    private RichTextBox _rtbLog = null!;
    private CheckBox _chkVerbose = null!;
    private CheckBox _chkAutoScroll = null!;
    private Button _btnClearLog = null!;
    private Button _btnSaveLog = null!;

    public MainForm(bool startInMock = false, bool mockLegacy = false)
    {
        _startInMock = startInMock;
        _mockLegacy = mockLegacy;

        Text = "Mt625Tester — Диагностика считывателя MT625 (RS-232)";
        MinimumSize = new Size(980, 640);
        Size = new Size(1160, 740);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 9F, FontStyle.Regular);
        BackColor = Color.FromArgb(245, 247, 250);

        BuildUi();
        RefreshPorts();

        _statsTimer.Tick += (s, e) => UpdateStatsUi();
        _statsTimer.Start();

        Load += MainForm_Load;
        Shown += MainForm_Shown;
        FormClosing += MainForm_FormClosing;
        UpdateControlStates();
    }

    private void MainForm_Load(object? sender, EventArgs e)
    {
        ApplySplitterRatio();
        Resize += (s, ev) => ApplySplitterRatio();
    }

    private void MainForm_Shown(object? sender, EventArgs e)
    {
        if (_startInMock)
        {
            _chkMock.Checked = true;
            ConnectMockImmediate(_mockLegacy);
        }
    }

    private bool _splitterInitialized;
    private void ApplySplitterRatio()
    {
        if (_split == null || _splitterInitialized) return;
        if (_split.Width > 820)
        {
            _split.Panel1MinSize = 520;
            _split.Panel2MinSize = 260;
            int target = (int)(_split.Width * 0.63);
            int max = _split.Width - _split.Panel2MinSize - _split.SplitterWidth;
            _split.SplitterDistance = Math.Max(_split.Panel1MinSize, Math.Min(target, max));
            _splitterInitialized = true;
        }
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        _statsTimer.Stop();
        CancelBackgroundLoops();
        DisconnectClient();
    }

    private void CancelBackgroundLoops()
    {
        try { _pollCts?.Cancel(); } catch { }
        try { _stressCts?.Cancel(); } catch { }
        try { _scanCts?.Cancel(); } catch { }
    }

    private void BuildUi()
    {
        Panel topPanel = BuildConnectionPanel();
        Controls.Add(topPanel);

        _split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterWidth = 6,
            Padding = new Padding(8, 0, 8, 8),
            BackColor = BackColor
        };
        Controls.Add(_split);
        // Порядок Dock: topPanel должен быть выше, поэтому отправляем _split на передний план в Z-порядке.
        _split.BringToFront();

        _tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Padding = new Point(10, 5)
        };
        _tabs.TabPages.Add(BuildDiagTab());
        _tabs.TabPages.Add(BuildReadSectorTab());
        _tabs.TabPages.Add(BuildWriteTab());
        _tabs.TabPages.Add(BuildStressTab());
        _split.Panel1.Controls.Add(_tabs);

        _split.Panel2.Controls.Add(BuildLogPanel());
    }

    private Panel BuildConnectionPanel()
    {
        Panel outer = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8, 8, 8, 6),
            BackColor = Color.White
        };

        Panel border = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 1,
            BackColor = Color.FromArgb(215, 220, 228)
        };

        TableLayoutPanel grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0)
        };

        FlowLayoutPanel row1 = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0, 0, 0, 4)
        };

        _cmbPorts = new ComboBox { Width = 250, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 2, 6, 2) };
        _btnRefreshPorts = MakeButton("Обновить", 88);
        _btnRefreshPorts.Click += (s, e) => RefreshPorts();
        _btnScan = MakeButton("Автопоиск", 92);
        _btnScan.Click += async (s, e) => await RunScanAsync();

        _cmbBaud = new ComboBox { Width = 84, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 2, 10, 2) };
        _cmbBaud.Items.AddRange(new object[] { "115200", "9600", "38400", "57600" });
        _cmbBaud.SelectedIndex = 0;

        _nudTimeout = new NumericUpDown { Minimum = 50, Maximum = 5000, Value = 300, Increment = 50, Width = 68, Margin = new Padding(0, 2, 10, 2) };
        _chkMock = new CheckBox { Text = "Mock", AutoSize = true, Margin = new Padding(4, 5, 6, 2) };
        _chkMock.CheckedChanged += (s, e) =>
        {
            _cmbPorts.Enabled = !_chkMock.Checked && !IsConnected;
            _btnScan.Enabled = !_chkMock.Checked && !IsConnected && !_busy;
        };

        row1.Controls.Add(MakeInlineLabel("Порт:"));
        row1.Controls.Add(_cmbPorts);
        row1.Controls.Add(_btnRefreshPorts);
        row1.Controls.Add(_btnScan);
        row1.Controls.Add(MakeInlineLabel("Скорость:"));
        row1.Controls.Add(_cmbBaud);
        row1.Controls.Add(MakeInlineLabel("Таймаут (мс):"));
        row1.Controls.Add(_nudTimeout);
        row1.Controls.Add(_chkMock);

        FlowLayoutPanel row2 = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0)
        };

        _btnConnect = MakePrimaryButton("Подключить", 120);
        _btnConnect.Click += async (s, e) => await ToggleConnectAsync();

        _btnReopen = MakeButton("Reopen (100мс)", 120);
        _btnReopen.Click += async (s, e) => await ReopenAsync();

        _lblConnStatus = new Label
        {
            Text = "Отключено",
            AutoSize = true,
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
            ForeColor = Color.FromArgb(95, 105, 120),
            Margin = new Padding(12, 6, 4, 2)
        };

        row2.Controls.Add(_btnConnect);
        row2.Controls.Add(_btnReopen);
        row2.Controls.Add(_lblConnStatus);

        grid.Controls.Add(row1, 0, 0);
        grid.Controls.Add(row2, 0, 1);

        outer.Controls.Add(grid);
        outer.Controls.Add(border);
        return outer;
    }

    private TabPage BuildDiagTab()
    {
        TabPage page = new TabPage("Диагностика") { BackColor = Color.FromArgb(248, 249, 252), Padding = new Padding(10) };

        TableLayoutPanel layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Buttons row
        FlowLayoutPanel cmds = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 8) };
        _btnGetVersion = MakeButton("GetVersion", 96);
        _btnGetVersion.Click += async (s, e) => await RunGetVersionAsync();
        _btnGetCard = MakeButton("GetCard", 84);
        _btnGetCard.Click += async (s, e) => await RunGetCardAsync();
        _btnGetId = MakeButton("GetIdCard", 88);
        _btnGetId.Click += async (s, e) => await RunGetIdAsync();
        _btnPollToggle = MakePrimaryButton("Старт опроса", 118);
        _btnPollToggle.Click += (s, e) => TogglePolling();
        _nudPollMs = new NumericUpDown { Minimum = 50, Maximum = 5000, Value = 200, Increment = 50, Width = 68, Margin = new Padding(0, 3, 8, 2) };
        _chkAutoReopen = new CheckBox { Text = "Авто-Reopen (3 сбоя)", Checked = true, AutoSize = true, Margin = new Padding(6, 6, 4, 2) };
        _chkAutoReopen.CheckedChanged += (s, e) => { if (_client != null) _client.AutoReopenEnabled = _chkAutoReopen.Checked; };

        cmds.Controls.Add(_btnGetVersion);
        cmds.Controls.Add(_btnGetCard);
        cmds.Controls.Add(_btnGetId);
        cmds.Controls.Add(_btnPollToggle);
        cmds.Controls.Add(MakeInlineLabel("Интервал мс:"));
        cmds.Controls.Add(_nudPollMs);
        cmds.Controls.Add(_chkAutoReopen);

        // Card status banner
        _pnlCardBanner = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(232, 236, 242),
            Margin = new Padding(0, 0, 0, 10),
            Padding = new Padding(14)
        };
        _lblCardBanner = new Label
        {
            Dock = DockStyle.Top,
            Height = 44,
            Text = "НЕТ ПОДКЛЮЧЕНИЯ",
            Font = new Font("Segoe UI", 18F, FontStyle.Bold),
            ForeColor = Color.FromArgb(75, 85, 100),
            TextAlign = ContentAlignment.MiddleLeft
        };
        _lblCardSub = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Выберите COM-порт (или Mock) и нажмите «Подключить».",
            Font = new Font("Segoe UI", 9.5F),
            ForeColor = Color.FromArgb(85, 95, 110),
            TextAlign = ContentAlignment.MiddleLeft
        };
        _pnlCardBanner.Controls.Add(_lblCardSub);
        _pnlCardBanner.Controls.Add(_lblCardBanner);

        // UID GroupBox
        GroupBox grpUid = new GroupBox
        {
            Text = "Идентификатор карты (UID)",
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(10),
            Margin = new Padding(0, 0, 0, 10)
        };
        TableLayoutPanel uidGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 3 };
        uidGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        uidGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        uidGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 98));

        _txtUidHex = MakeMonoReadOnlyBox();
        _txtUidDecBe = MakeMonoReadOnlyBox();
        _txtUidDecLe = MakeMonoReadOnlyBox();

        AddUidRow(uidGrid, 0, "UID (HEX):", _txtUidHex);
        AddUidRow(uidGrid, 1, "Dec (BE):", _txtUidDecBe);
        AddUidRow(uidGrid, 2, "RevDec (LE):", _txtUidDecLe);
        grpUid.Controls.Add(uidGrid);

        // Counters GroupBox
        GroupBox grpStats = new GroupBox
        {
            Text = "Счётчики сессии RS-232",
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(10)
        };
        TableLayoutPanel stGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 3 };
        stGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        stGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        stGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.4f));

        _lblStatTx = MakeStatLabel("TX: 0");
        _lblStatOk = MakeStatLabel("OK: 0", Color.FromArgb(20, 120, 60));
        _lblStatRxTo = MakeStatLabel("Таймаут RX: 0", Color.FromArgb(180, 70, 20));
        _lblStatTxTo = MakeStatLabel("Таймаут TX: 0", Color.FromArgb(180, 30, 30));
        _lblStatBcc = MakeStatLabel("Ошибки BCC: 0", Color.FromArgb(160, 40, 40));
        _lblStatFrameReopen = MakeStatLabel("Фрейм: 0 | Reopen: 0");

        stGrid.Controls.Add(_lblStatTx, 0, 0);
        stGrid.Controls.Add(_lblStatOk, 1, 0);
        stGrid.Controls.Add(_lblStatRxTo, 2, 0);
        stGrid.Controls.Add(_lblStatTxTo, 0, 1);
        stGrid.Controls.Add(_lblStatBcc, 1, 1);
        stGrid.Controls.Add(_lblStatFrameReopen, 2, 1);

        _btnResetStats = MakeButton("Сбросить счётчики", 142);
        _btnResetStats.Margin = new Padding(0, 8, 0, 0);
        _btnResetStats.Click += (s, e) => { _client?.ResetStats(); UpdateStatsUi(); };
        stGrid.Controls.Add(_btnResetStats, 0, 2);
        stGrid.SetColumnSpan(_btnResetStats, 3);
        grpStats.Controls.Add(stGrid);

        layout.Controls.Add(cmds, 0, 0);
        layout.Controls.Add(_pnlCardBanner, 0, 1);
        layout.Controls.Add(grpUid, 0, 2);
        layout.Controls.Add(grpStats, 0, 3);
        page.Controls.Add(layout);
        return page;
    }

    private void AddUidRow(TableLayoutPanel grid, int row, string caption, TextBox box)
    {
        Label lbl = new Label { Text = caption, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 3, 6, 3) };
        box.Dock = DockStyle.Fill;
        box.Margin = new Padding(0, 3, 6, 3);
        Button btnCopy = MakeButton("Копировать", 88);
        btnCopy.Dock = DockStyle.Fill;
        btnCopy.Margin = new Padding(0, 2, 0, 2);
        btnCopy.Click += (s, e) => CopyText(box.Text);
        grid.Controls.Add(lbl, 0, row);
        grid.Controls.Add(box, 1, row);
        grid.Controls.Add(btnCopy, 2, row);
    }

    private TabPage BuildReadSectorTab()
    {
        TabPage page = new TabPage("Сектор (Чтение)") { BackColor = Color.FromArgb(248, 249, 252), Padding = new Padding(10) };

        TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        FlowLayoutPanel cfg = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 6) };
        _nudReadSector = new NumericUpDown { Minimum = 0, Maximum = 15, Value = 1, Width = 52, Margin = new Padding(0, 2, 10, 2) };
        _txtReadKey = new TextBox { Text = "FFFFFFFFFFFF", Width = 122, Font = new Font("Consolas", 9.5F), Margin = new Padding(0, 2, 4, 2) };
        _btnReadKeyFf = MakeButton("FF..FF", 62);
        _btnReadKeyFf.Click += (s, e) => _txtReadKey.Text = "FFFFFFFFFFFF";
        _cmbReadKeyType = new ComboBox { Width = 66, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 2, 10, 2) };
        _cmbReadKeyType.Items.AddRange(new object[] { "KeyA", "KeyB" });
        _cmbReadKeyType.SelectedIndex = 0;
        _cmbReadMode = new ComboBox { Width = 195, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 2, 4, 2) };
        _cmbReadMode.Items.AddRange(new object[] { "Auto (ReadNew → Read1)", "Только ReadNew", "Классический Read1" });
        _cmbReadMode.SelectedIndex = 0;

        cfg.Controls.Add(MakeInlineLabel("Сектор:"));
        cfg.Controls.Add(_nudReadSector);
        cfg.Controls.Add(MakeInlineLabel("Ключ:"));
        cfg.Controls.Add(_txtReadKey);
        cfg.Controls.Add(_btnReadKeyFf);
        cfg.Controls.Add(_cmbReadKeyType);
        cfg.Controls.Add(MakeInlineLabel("Режим:"));
        cfg.Controls.Add(_cmbReadMode);

        FlowLayoutPanel btns = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 8) };
        _btnCheckKey = MakeButton("CheckKey", 96);
        _btnCheckKey.Click += async (s, e) => await RunCheckKeyAsync();
        _btnReadSector = MakePrimaryButton("Прочитать сектор", 142);
        _btnReadSector.Click += async (s, e) => await RunReadSectorAsync();
        _btnCopyDump = MakeButton("Копировать дамп", 132);
        _btnCopyDump.Click += (s, e) => CopySectorDump();

        btns.Controls.Add(_btnCheckKey);
        btns.Controls.Add(_btnReadSector);
        btns.Controls.Add(_btnCopyDump);

        _lblReadStatus = new Label
        {
            Text = "Метод: —",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            ForeColor = Color.FromArgb(65, 75, 90),
            Margin = new Padding(2, 0, 0, 8)
        };

        GroupBox grpDump = new GroupBox
        {
            Text = "Дамп 3 блоков данных (read-only, блок 3 — трейлер с ключами)",
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(10)
        };
        TableLayoutPanel dumpGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 4 };
        dumpGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62));
        dumpGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 72));
        dumpGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));

        dumpGrid.Controls.Add(new Label { Text = "Блок", Font = new Font("Segoe UI", 8.5F, FontStyle.Bold), AutoSize = true }, 0, 0);
        dumpGrid.Controls.Add(new Label { Text = "HEX (16 байт)", Font = new Font("Segoe UI", 8.5F, FontStyle.Bold), AutoSize = true }, 1, 0);
        dumpGrid.Controls.Add(new Label { Text = "ASCII", Font = new Font("Segoe UI", 8.5F, FontStyle.Bold), AutoSize = true }, 2, 0);

        for (int b = 0; b < 3; b++)
        {
            dumpGrid.Controls.Add(new Label { Text = "Блок " + b, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 4, 4, 4) }, 0, b + 1);
            _txtReadBlockHex[b] = MakeMonoReadOnlyBox();
            _txtReadBlockHex[b].Dock = DockStyle.Fill;
            _txtReadBlockHex[b].Margin = new Padding(0, 4, 8, 4);
            _txtReadBlockAscii[b] = MakeMonoReadOnlyBox();
            _txtReadBlockAscii[b].Dock = DockStyle.Fill;
            _txtReadBlockAscii[b].Margin = new Padding(0, 4, 0, 4);
            dumpGrid.Controls.Add(_txtReadBlockHex[b], 1, b + 1);
            dumpGrid.Controls.Add(_txtReadBlockAscii[b], 2, b + 1);
        }
        grpDump.Controls.Add(dumpGrid);

        layout.Controls.Add(cfg, 0, 0);
        layout.Controls.Add(btns, 0, 1);
        layout.Controls.Add(_lblReadStatus, 0, 2);
        layout.Controls.Add(grpDump, 0, 3);
        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildWriteTab()
    {
        TabPage page = new TabPage("Запись (Стенд)") { BackColor = Color.FromArgb(248, 249, 252), Padding = new Padding(8) };

        TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Safety warning strip
        Panel warn = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            BackColor = Color.FromArgb(255, 244, 214),
            Padding = new Padding(8, 6, 8, 6),
            Margin = new Padding(0, 0, 0, 6)
        };
        FlowLayoutPanel warnFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        _chkUnlockWrite = new CheckBox
        {
            Text = "Разблокировать запись (только стенд)",
            AutoSize = true,
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            ForeColor = Color.FromArgb(140, 65, 0),
            Margin = new Padding(0, 0, 12, 0)
        };
        _chkUnlockWrite.CheckedChanged += (s, e) => UpdateControlStates();
        Label lblWarn = new Label
        {
            Text = "Сектор 0 Блок 0 (UID/Manufacturer) защищён от записи.",
            AutoSize = true,
            ForeColor = Color.FromArgb(120, 70, 10),
            Margin = new Padding(0, 2, 0, 0)
        };
        warnFlow.Controls.Add(_chkUnlockWrite);
        warnFlow.Controls.Add(lblWarn);
        warn.Controls.Add(warnFlow);

        // Common write params
        FlowLayoutPanel common = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 6) };
        _nudWriteSector = new NumericUpDown { Minimum = 0, Maximum = 15, Value = 1, Width = 52, Margin = new Padding(0, 2, 10, 2) };
        _nudWriteSector.ValueChanged += (s, e) => UpdateControlStates();
        _txtWriteKey = new TextBox { Text = "FFFFFFFFFFFF", Width = 118, Font = new Font("Consolas", 9.5F), Margin = new Padding(0, 2, 6, 2) };
        _cmbWriteKeyType = new ComboBox { Width = 64, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 2, 10, 2) };
        _cmbWriteKeyType.Items.AddRange(new object[] { "KeyA", "KeyB" });
        _cmbWriteKeyType.SelectedIndex = 0;
        _cmbWriteMode = new ComboBox { Width = 175, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 2, 4, 2) };
        _cmbWriteMode.Items.AddRange(new object[] { "Auto (WriteNew → Write1)", "Только WriteNew", "Классический Write1" });
        _cmbWriteMode.SelectedIndex = 0;

        common.Controls.Add(MakeInlineLabel("Сектор:"));
        common.Controls.Add(_nudWriteSector);
        common.Controls.Add(MakeInlineLabel("Текущий ключ:"));
        common.Controls.Add(_txtWriteKey);
        common.Controls.Add(_cmbWriteKeyType);
        common.Controls.Add(MakeInlineLabel("Режим:"));
        common.Controls.Add(_cmbWriteMode);

        // Group 1: Write 1 block
        GroupBox g1 = new GroupBox { Text = "1. Запись одного блока (Write1 + read-after-write)", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8), Margin = new Padding(0, 0, 0, 6) };
        TableLayoutPanel g1Grid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 2 };
        g1Grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        g1Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 58));
        g1Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        g1Grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _nudWriteBlock = new NumericUpDown { Minimum = 0, Maximum = 2, Value = 0, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 8, 2) };
        _nudWriteBlock.ValueChanged += (s, e) => UpdateControlStates();
        _txtWriteBlockData = new TextBox { Text = "00000000000000000000000000000000", Font = new Font("Consolas", 9F), Dock = DockStyle.Fill, Margin = new Padding(0, 2, 8, 2) };
        FlowLayoutPanel g1Btns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        _btnFillBlockFromRead = MakeButton("Из Чтения", 86);
        _btnFillBlockFromRead.Click += (s, e) => FillBlockFromRead();
        _btnWriteBlock = MakeDangerButton("Записать блок", 112);
        _btnWriteBlock.Click += async (s, e) => await RunWriteBlockAsync();
        g1Btns.Controls.Add(_btnFillBlockFromRead);
        g1Btns.Controls.Add(_btnWriteBlock);

        _lblWriteBlockStatus = new Label { Text = "Заблокировано чекбоксом сверху.", AutoSize = true, ForeColor = Color.FromArgb(95, 105, 120), Margin = new Padding(0, 3, 0, 0) };
        g1Grid.Controls.Add(MakeInlineLabel("Блок:"), 0, 0);
        g1Grid.Controls.Add(_nudWriteBlock, 1, 0);
        g1Grid.Controls.Add(_txtWriteBlockData, 2, 0);
        g1Grid.Controls.Add(g1Btns, 3, 0);
        g1Grid.Controls.Add(_lblWriteBlockStatus, 0, 1);
        g1Grid.SetColumnSpan(_lblWriteBlockStatus, 4);
        g1.Controls.Add(g1Grid);

        // Group 2: Write 3 blocks (sector)
        GroupBox g2 = new GroupBox { Text = "2. Запись 3 блоков сектора (WriteNew / fallback + read-after-write)", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8), Margin = new Padding(0, 0, 0, 6) };
        TableLayoutPanel g2Grid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 5 };
        g2Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62));
        g2Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int b = 0; b < 3; b++)
        {
            g2Grid.Controls.Add(new Label { Text = "Блок " + b + ":", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, b);
            _txtWriteSectorHex[b] = new TextBox { Text = "00000000000000000000000000000000", Font = new Font("Consolas", 9F), Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 2) };
            g2Grid.Controls.Add(_txtWriteSectorHex[b], 1, b);
        }
        FlowLayoutPanel g2Btns = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
        _btnFillSectorFromRead = MakeButton("Заполнить из Чтения", 145);
        _btnFillSectorFromRead.Click += (s, e) => FillSectorFromRead();
        _btnWriteSector = MakeDangerButton("Записать сектор (3 блока)", 175);
        _btnWriteSector.Click += async (s, e) => await RunWriteSectorAsync();
        g2Btns.Controls.Add(_btnFillSectorFromRead);
        g2Btns.Controls.Add(_btnWriteSector);
        _lblWriteSectorStatus = new Label { Text = "Требуется сектор 1..15 (только KeyA для WriteNew).", AutoSize = true, ForeColor = Color.FromArgb(95, 105, 120), Margin = new Padding(0, 3, 0, 0) };
        g2Grid.Controls.Add(g2Btns, 0, 3);
        g2Grid.SetColumnSpan(g2Btns, 2);
        g2Grid.Controls.Add(_lblWriteSectorStatus, 0, 4);
        g2Grid.SetColumnSpan(_lblWriteSectorStatus, 2);
        g2.Controls.Add(g2Grid);

        // Group 3: WriteKey
        GroupBox g3 = new GroupBox { Text = "3. Смена ключа KeyA (WriteKey + повтор + проверка новым ключом)", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8) };
        TableLayoutPanel g3Grid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 5, RowCount = 2 };
        g3Grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        g3Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
        g3Grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        g3Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
        g3Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _txtNewKey1 = new TextBox { Font = new Font("Consolas", 9.5F), Dock = DockStyle.Fill, Margin = new Padding(0, 2, 8, 2) };
        _txtNewKey2 = new TextBox { Font = new Font("Consolas", 9.5F), Dock = DockStyle.Fill, Margin = new Padding(0, 2, 8, 2) };
        _btnWriteKey = MakeDangerButton("Сменить KeyA", 118);
        _btnWriteKey.Click += async (s, e) => await RunWriteKeyAsync();
        _lblWriteKeyStatus = new Label { Text = "Перед записью появится окно подтверждения.", AutoSize = true, ForeColor = Color.FromArgb(95, 105, 120), Margin = new Padding(0, 3, 0, 0) };

        g3Grid.Controls.Add(MakeInlineLabel("Новый KeyA:"), 0, 0);
        g3Grid.Controls.Add(_txtNewKey1, 1, 0);
        g3Grid.Controls.Add(MakeInlineLabel("Повтор:"), 2, 0);
        g3Grid.Controls.Add(_txtNewKey2, 3, 0);
        g3Grid.Controls.Add(_btnWriteKey, 4, 0);
        g3Grid.Controls.Add(_lblWriteKeyStatus, 0, 1);
        g3Grid.SetColumnSpan(_lblWriteKeyStatus, 5);
        g3.Controls.Add(g3Grid);

        layout.Controls.Add(warn, 0, 0);
        layout.Controls.Add(common, 0, 1);
        layout.Controls.Add(g1, 0, 2);
        layout.Controls.Add(g2, 0, 3);
        layout.Controls.Add(g3, 0, 4);
        page.Controls.Add(layout);
        return page;
    }

    private TabPage BuildStressTab()
    {
        TabPage page = new TabPage("Стресс-тест RS-232") { BackColor = Color.FromArgb(248, 249, 252), Padding = new Padding(10) };

        TableLayoutPanel layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        FlowLayoutPanel cfg = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 8) };
        _cmbStressCmd = new ComboBox { Width = 128, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, 2, 10, 2) };
        _cmbStressCmd.Items.AddRange(new object[] { "GetCard", "GetVersion", "GetCard + UID" });
        _cmbStressCmd.SelectedIndex = 0;

        _nudStressCount = new NumericUpDown { Minimum = 0, Maximum = 100000, Value = 100, Increment = 50, Width = 78, Margin = new Padding(0, 2, 10, 2) };
        _nudStressDelay = new NumericUpDown { Minimum = 0, Maximum = 5000, Value = 20, Increment = 10, Width = 68, Margin = new Padding(0, 2, 10, 2) };
        _chkStressAutoReopen = new CheckBox { Text = "Авто-Reopen", Checked = true, AutoSize = true, Margin = new Padding(2, 6, 10, 2) };
        _btnStressToggle = MakePrimaryButton("Запустить", 112);
        _btnStressToggle.Click += async (s, e) => await ToggleStressAsync();

        cfg.Controls.Add(MakeInlineLabel("Команда:"));
        cfg.Controls.Add(_cmbStressCmd);
        cfg.Controls.Add(MakeInlineLabel("Запросов (0=∞):"));
        cfg.Controls.Add(_nudStressCount);
        cfg.Controls.Add(MakeInlineLabel("Пауза мс:"));
        cfg.Controls.Add(_nudStressDelay);
        cfg.Controls.Add(_chkStressAutoReopen);
        cfg.Controls.Add(_btnStressToggle);

        _prgStress = new ProgressBar { Dock = DockStyle.Fill, Height = 20, Margin = new Padding(0, 0, 0, 6) };
        _lblStressState = new Label { Text = "Готово к запуску.", Dock = DockStyle.Fill, AutoSize = true, Font = new Font("Segoe UI", 9F, FontStyle.Bold), ForeColor = Color.FromArgb(65, 75, 90), Margin = new Padding(0, 0, 0, 10) };

        GroupBox grpMetrics = new GroupBox
        {
            Text = "Сводка метрик линии RS-232",
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(12)
        };
        TableLayoutPanel mGrid = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 6 };
        mGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        mGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

        _lblStCompleted = MakeStatLabel("Выполнено: 0");
        _lblStPct = MakeStatLabel("Успех: 0.0%", Color.FromArgb(20, 120, 60));
        _lblStRxTo = MakeStatLabel("Таймаут RX: 0", Color.FromArgb(180, 70, 20));
        _lblStTxTo = MakeStatLabel("Таймаут TX (UART): 0", Color.FromArgb(180, 30, 30));
        _lblStBcc = MakeStatLabel("Ошибки BCC: 0", Color.FromArgb(160, 40, 40));
        _lblStFrame = MakeStatLabel("Ошибки фрейма: 0", Color.FromArgb(160, 40, 40));
        _lblStReopen = MakeStatLabel("Reopen: 0");
        _lblStCard = MakeStatLabel("Карта обнаружена: 0");
        _lblStMin = MakeStatLabel("RTT min: —");
        _lblStAvg = MakeStatLabel("RTT avg: —");
        _lblStMax = MakeStatLabel("RTT max: —");
        _lblStP95 = MakeStatLabel("RTT p95: —");

        mGrid.Controls.Add(_lblStCompleted, 0, 0);
        mGrid.Controls.Add(_lblStPct, 1, 0);
        mGrid.Controls.Add(_lblStRxTo, 0, 1);
        mGrid.Controls.Add(_lblStTxTo, 1, 1);
        mGrid.Controls.Add(_lblStBcc, 0, 2);
        mGrid.Controls.Add(_lblStFrame, 1, 2);
        mGrid.Controls.Add(_lblStReopen, 0, 3);
        mGrid.Controls.Add(_lblStCard, 1, 3);
        mGrid.Controls.Add(_lblStMin, 0, 4);
        mGrid.Controls.Add(_lblStAvg, 1, 4);
        mGrid.Controls.Add(_lblStMax, 0, 5);
        mGrid.Controls.Add(_lblStP95, 1, 5);
        grpMetrics.Controls.Add(mGrid);

        layout.Controls.Add(cfg, 0, 0);
        layout.Controls.Add(_prgStress, 0, 1);
        layout.Controls.Add(_lblStressState, 0, 2);
        layout.Controls.Add(grpMetrics, 0, 3);
        page.Controls.Add(layout);
        return page;
    }

    private GroupBox BuildLogPanel()
    {
        GroupBox grp = new GroupBox
        {
            Text = "TX/RX Hex-лог",
            Dock = DockStyle.Fill,
            Padding = new Padding(6)
        };

        FlowLayoutPanel bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4)
        };

        _chkVerbose = new CheckBox { Text = "Подробный TX/RX", Checked = true, AutoSize = true, Margin = new Padding(0, 5, 8, 2) };
        _chkVerbose.CheckedChanged += (s, e) => { if (_client != null) _client.LogRawFrames = _chkVerbose.Checked; };
        _chkAutoScroll = new CheckBox { Text = "Автопрокрутка", Checked = true, AutoSize = true, Margin = new Padding(0, 5, 8, 2) };
        _btnClearLog = MakeButton("Очистить", 78);
        _btnClearLog.Click += (s, e) => _rtbLog.Clear();
        _btnSaveLog = MakeButton("Сохранить...", 94);
        _btnSaveLog.Click += (s, e) => SaveLog();

        bar.Controls.Add(_chkVerbose);
        bar.Controls.Add(_chkAutoScroll);
        bar.Controls.Add(_btnClearLog);
        bar.Controls.Add(_btnSaveLog);

        _rtbLog = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            WordWrap = false,
            Font = new Font("Consolas", 8.5F),
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };

        grp.Controls.Add(_rtbLog);
        grp.Controls.Add(bar);
        return grp;
    }

    private bool IsConnected => _client != null && _client.IsOpen;
    private bool IsPolling => _pollCts != null;
    private bool IsStressRunning => _stressCts != null;

    private void RefreshPorts()
    {
        string? prev = (_cmbPorts.SelectedItem as PortInfo)?.PortName;
        List<PortInfo> ports = PortDiscovery.GetPorts();
        _cmbPorts.Items.Clear();
        int idx = 0;
        for (int i = 0; i < ports.Count; i++)
        {
            _cmbPorts.Items.Add(ports[i]);
            if (prev != null && ports[i].PortName.Equals(prev, StringComparison.OrdinalIgnoreCase))
                idx = i;
        }
        if (_cmbPorts.Items.Count > 0)
            _cmbPorts.SelectedIndex = idx;
    }

    private void ConnectMockImmediate(bool legacy)
    {
        try
        {
            DisconnectClient();
            MockMt625Transport mock = new MockMt625Transport { LegacyFirmware = legacy, SimulatedLatencyMs = 2 };
            Mt625Client client = new Mt625Client(mock)
            {
                AutoReopenEnabled = _chkAutoReopen.Checked,
                LogRawFrames = _chkVerbose.Checked
            };
            client.OnLog += AppendLogSafe;
            client.Open("MOCK", int.Parse(_cmbBaud.SelectedItem?.ToString() ?? "115200"), (int)_nudTimeout.Value);
            _client = client;

            VersionResult vr = client.GetVersion();
            CardPresenceResult cp = client.GetCard();
            if (cp.Success && cp.CardPresent)
            {
                UidResult ur = client.GetIdCard();
                ApplyCardBanner(cp, ur);
            }
            else
            {
                ApplyCardBanner(cp, null);
            }

            _lblConnStatus.Text = "MOCK подключён" + (vr.Success ? " | FW: " + vr.VersionText : "");
            _lblConnStatus.ForeColor = Color.FromArgb(20, 120, 60);
            _btnConnect.Text = "Отключить";
            UpdateStatsUi();
        }
        catch (Exception ex)
        {
            AppLogger.Error("GUI", "ConnectMockImmediate: " + ex);
            AppendLogSafe(new CommLogEntry { Timestamp = DateTime.Now, Level = LogLevel.Error, Text = "Ошибка Mock: " + ex.Message });
        }
        UpdateControlStates();
    }

    private async Task ToggleConnectAsync()
    {
        if (IsConnected)
        {
            CancelBackgroundLoops();
            Mt625Client? old = _client;
            _client = null;
            _busy = false;
            _lblConnStatus.Text = "Отключено";
            _lblConnStatus.ForeColor = Color.FromArgb(95, 105, 120);
            _btnConnect.Text = "Подключить";
            SetBanner("НЕТ ПОДКЛЮЧЕНИЯ", "Выберите COM-порт (или Mock) и нажмите «Подключить».", Color.FromArgb(232, 236, 242), Color.FromArgb(75, 85, 100));
            UpdateControlStates();
            if (old != null)
            {
                Task.Run(() =>
                {
                    try { old.OnLog -= AppendLogSafe; } catch { }
                    try { old.Dispose(); } catch (Exception ex) { AppLogger.Warn("GUI", "Async dispose client: " + ex.Message); }
                });
            }
            return;
        }

        bool useMock = _chkMock.Checked;
        string? port = useMock ? "MOCK" : (_cmbPorts.SelectedItem as PortInfo)?.PortName;
        if (string.IsNullOrWhiteSpace(port))
        {
            MessageBox.Show("Не выбран COM-порт.", "Mt625Tester", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        int baud = int.Parse(_cmbBaud.SelectedItem?.ToString() ?? "115200");
        int timeout = (int)_nudTimeout.Value;
        bool autoReopen = _chkAutoReopen.Checked;
        bool verbose = _chkVerbose.Checked;

        _busy = true;
        UpdateControlStates();
        try
        {
            Mt625Client? newClient = await Task.Run(() =>
            {
                ISerialTransport tr = useMock
                    ? (ISerialTransport)new MockMt625Transport { SimulatedLatencyMs = 2 }
                    : new Win32SerialTransport();
                Mt625Client c = new Mt625Client(tr)
                {
                    AutoReopenEnabled = autoReopen,
                    LogRawFrames = verbose
                };
                c.OnLog += AppendLogSafe;
                c.Open(port!, baud, timeout);
                return c;
            });

            _client = newClient;
            _btnConnect.Text = "Отключить";
            _lblConnStatus.Text = port + " @ " + baud + " — подключено";
            _lblConnStatus.ForeColor = Color.FromArgb(20, 120, 60);
            SetBanner("ПОДКЛЮЧЕНО", "Запрос версии и карты...", Color.FromArgb(225, 240, 255), Color.FromArgb(20, 70, 130));
            UpdateControlStates();

            await RunGetVersionAsync(silentBusy: true);
        }
        catch (Exception ex)
        {
            AppLogger.Error("GUI", "Connect failed: " + ex);
            _lblConnStatus.Text = "Ошибка: " + ex.Message;
            _lblConnStatus.ForeColor = Color.FromArgb(180, 30, 30);
            AppendLogSafe(new CommLogEntry { Timestamp = DateTime.Now, Level = LogLevel.Error, Text = "Ошибка подключения: " + ex.Message });
        }
        finally
        {
            _busy = false;
            UpdateControlStates();
        }
    }

    private void DisconnectClient()
    {
        Mt625Client? c = _client;
        _client = null;
        if (c != null)
        {
            try { c.OnLog -= AppendLogSafe; } catch { }
            try { c.Dispose(); } catch (Exception ex) { AppLogger.Warn("GUI", "Dispose client: " + ex.Message); }
        }
    }

    private async Task ReopenAsync()
    {
        Mt625Client? c = _client;
        if (c == null || !c.IsOpen) return;
        _busy = true;
        UpdateControlStates();
        try
        {
            await Task.Run(() => c.Reopen());
            _lblConnStatus.Text = c.PortName + " @ " + c.BaudRate + " — переоткрыт";
            _lblConnStatus.ForeColor = Color.FromArgb(20, 120, 60);
        }
        catch (Exception ex)
        {
            AppendLogSafe(new CommLogEntry { Timestamp = DateTime.Now, Level = LogLevel.Error, Text = "Reopen ошибка: " + ex.Message });
        }
        finally
        {
            _busy = false;
            UpdateControlStates();
        }
    }

    private async Task RunScanAsync()
    {
        if (_busy || IsConnected) return;
        int baud = int.Parse(_cmbBaud.SelectedItem?.ToString() ?? "115200");
        _scanCts = new CancellationTokenSource();
        CancellationToken ct = _scanCts.Token;
        _busy = true;
        _lblConnStatus.Text = "Поиск MT625...";
        _lblConnStatus.ForeColor = Color.FromArgb(20, 70, 130);
        UpdateControlStates();
        try
        {
            List<PortScanHit> hits = await Task.Run(() =>
                PortDiscovery.ScanForMt625(baud, 250, msg => BeginUi(() => _lblConnStatus.Text = msg), ct));

            PortScanHit? found = null;
            foreach (PortScanHit h in hits)
            {
                AppendLogSafe(new CommLogEntry
                {
                    Timestamp = DateTime.Now,
                    Level = h.FoundMt625 ? LogLevel.Info : LogLevel.Warn,
                    Text = "Скан " + h.PortName + ": " + h.Note + (h.FoundMt625 ? " | FW=" + h.VersionText : "")
                });
                if (found == null && h.FoundMt625)
                    found = h;
            }

            RefreshPorts();
            if (found != null)
            {
                for (int i = 0; i < _cmbPorts.Items.Count; i++)
                {
                    if (_cmbPorts.Items[i] is PortInfo pi && pi.PortName.Equals(found.PortName, StringComparison.OrdinalIgnoreCase))
                    {
                        _cmbPorts.SelectedIndex = i;
                        break;
                    }
                }
                _lblConnStatus.Text = "Найден на " + found.PortName + " (" + found.VersionText + ")";
                _lblConnStatus.ForeColor = Color.FromArgb(20, 120, 60);
            }
            else
            {
                _lblConnStatus.Text = "MT625 не найден (проверено портов: " + hits.Count + ")";
                _lblConnStatus.ForeColor = Color.FromArgb(180, 70, 20);
            }
        }
        finally
        {
            _scanCts?.Dispose();
            _scanCts = null;
            _busy = false;
            UpdateControlStates();
        }
    }

    private async Task RunGetVersionAsync(bool silentBusy = false)
    {
        Mt625Client? c = _client;
        if (c == null || !c.IsOpen) return;
        if (!silentBusy) { _busy = true; UpdateControlStates(); }
        try
        {
            VersionResult vr = await Task.Run(() => c.GetVersion());
            if (vr.Success)
            {
                _lblConnStatus.Text = c.PortName + " @ " + c.BaudRate + " | FW: " + vr.VersionText;
                _lblConnStatus.ForeColor = Color.FromArgb(20, 120, 60);
                AppendLogSafe(new CommLogEntry { Timestamp = DateTime.Now, Level = LogLevel.Info, Text = "GetVersion: " + vr.VersionText + " (" + vr.ElapsedMs.ToString("F1") + " мс)" });
            }
            else
            {
                _lblConnStatus.Text = c.PortName + " | GetVersion: " + vr.Status + (string.IsNullOrEmpty(vr.ErrorMessage) ? "" : ": " + vr.ErrorMessage);
                _lblConnStatus.ForeColor = Color.FromArgb(180, 70, 20);
            }
        }
        finally
        {
            if (!silentBusy) { _busy = false; UpdateControlStates(); }
        }
    }

    private async Task RunGetCardAsync()
    {
        Mt625Client? c = _client;
        if (c == null || !c.IsOpen) return;
        _busy = true;
        UpdateControlStates();
        try
        {
            CardPresenceResult cp = await Task.Run(() => c.GetCard());
            ApplyCardBanner(cp, null);
        }
        finally
        {
            _busy = false;
            UpdateControlStates();
        }
    }

    private async Task RunGetIdAsync()
    {
        Mt625Client? c = _client;
        if (c == null || !c.IsOpen) return;
        _busy = true;
        UpdateControlStates();
        try
        {
            UidResult ur = await Task.Run(() => c.GetIdCard());
            if (ur.Success && ur.HasUid && ur.Numbers != null)
            {
                FillUid(ur.Numbers);
                SetBanner("КАРТА В ПОЛЕ", "UID считан за " + ur.ElapsedMs.ToString("F1") + " мс", Color.FromArgb(220, 245, 228), Color.FromArgb(15, 110, 50));
            }
            else if (ur.Success)
            {
                ClearUid();
                SetBanner("ПОЛЕ ПУСТО", "Нет UID (" + ur.ElapsedMs.ToString("F1") + " мс)", Color.FromArgb(238, 241, 246), Color.FromArgb(75, 85, 100));
            }
            else
            {
                SetBanner("ОШИБКА: " + ur.Status, ur.ErrorMessage, Color.FromArgb(255, 228, 225), Color.FromArgb(165, 25, 25));
            }
        }
        finally
        {
            _busy = false;
            UpdateControlStates();
        }
    }

    private void TogglePolling()
    {
        if (IsPolling)
        {
            _pollCts?.Cancel();
            return;
        }
        Mt625Client? c = _client;
        if (c == null || !c.IsOpen) return;

        int interval = (int)_nudPollMs.Value;
        _pollCts = new CancellationTokenSource();
        CancellationToken ct = _pollCts.Token;
        _btnPollToggle.Text = "Стоп опроса";
        UpdateControlStates();

        Task.Run(() =>
        {
            try
            {
                while (!ct.IsCancellationRequested && c.IsOpen)
                {
                    CardPresenceResult cp = c.GetCard();
                    UidResult? ur = (cp.Success && cp.CardPresent) ? c.GetIdCard() : null;
                    BeginUi(() => ApplyCardBanner(cp, ur));
                    if (ct.WaitHandle.WaitOne(interval))
                        break;
                }
            }
            finally
            {
                BeginUi(() =>
                {
                    _pollCts?.Dispose();
                    _pollCts = null;
                    _btnPollToggle.Text = "Старт опроса";
                    UpdateControlStates();
                });
            }
        });
    }

    private void ApplyCardBanner(CardPresenceResult cp, UidResult? ur)
    {
        if (!cp.Success)
        {
            SetBanner("ОШИБКА: " + cp.Status, cp.ErrorMessage, Color.FromArgb(255, 228, 225), Color.FromArgb(165, 25, 25));
            return;
        }
        if (cp.CardPresent)
        {
            if (ur != null && ur.Success && ur.HasUid && ur.Numbers != null)
            {
                FillUid(ur.Numbers);
                SetBanner("КАРТА В ПОЛЕ", "UID: " + ur.Numbers.HexSpaced + " (" + (cp.ElapsedMs + ur.ElapsedMs).ToString("F1") + " мс)",
                    Color.FromArgb(220, 245, 228), Color.FromArgb(15, 110, 50));
            }
            else
            {
                SetBanner("КАРТА В ПОЛЕ", "GetCard OK (" + cp.ElapsedMs.ToString("F1") + " мс)",
                    Color.FromArgb(220, 245, 228), Color.FromArgb(15, 110, 50));
            }
        }
        else
        {
            ClearUid();
            SetBanner("ПОЛЕ ПУСТО", "GetCard OK (" + cp.ElapsedMs.ToString("F1") + " мс)",
                Color.FromArgb(238, 241, 246), Color.FromArgb(75, 85, 100));
        }
    }

    private void SetBanner(string title, string sub, Color bg, Color fg)
    {
        _pnlCardBanner.BackColor = bg;
        _lblCardBanner.Text = title;
        _lblCardBanner.ForeColor = fg;
        _lblCardSub.Text = sub;
    }

    private void FillUid(UidNumbers n)
    {
        _txtUidHex.Text = n.HexSpaced;
        _txtUidDecBe.Text = n.DecBigEndian.ToString();
        _txtUidDecLe.Text = n.DecLittleEndian.ToString();
    }

    private void ClearUid()
    {
        _txtUidHex.Text = string.Empty;
        _txtUidDecBe.Text = string.Empty;
        _txtUidDecLe.Text = string.Empty;
    }

    private async Task RunCheckKeyAsync()
    {
        Mt625Client? c = _client;
        if (c == null || !c.IsOpen) return;
        if (!TryParseKey(_txtReadKey.Text, out byte[] key)) return;
        int sector = (int)_nudReadSector.Value;
        KeyType kt = _cmbReadKeyType.SelectedIndex == 1 ? KeyType.KeyB : KeyType.KeyA;

        _busy = true;
        UpdateControlStates();
        try
        {
            KeyCheckResult r = await Task.Run(() => c.CheckKey(sector, key, kt));
            if (r.Success && r.KeyValid)
            {
                _lblReadStatus.Text = "CheckKey (" + kt + ", сектор " + sector + "): ОК (" + r.ElapsedMs.ToString("F1") + " мс)";
                _lblReadStatus.ForeColor = Color.FromArgb(20, 120, 60);
            }
            else
            {
                _lblReadStatus.Text = "CheckKey (" + kt + ", сектор " + sector + "): ОТКАЗ — " + r.Status + " " + r.ErrorMessage;
                _lblReadStatus.ForeColor = Color.FromArgb(180, 30, 30);
            }
        }
        finally
        {
            _busy = false;
            UpdateControlStates();
        }
    }

    private async Task RunReadSectorAsync()
    {
        Mt625Client? c = _client;
        if (c == null || !c.IsOpen) return;
        if (!TryParseKey(_txtReadKey.Text, out byte[] key)) return;
        int sector = (int)_nudReadSector.Value;
        KeyType kt = _cmbReadKeyType.SelectedIndex == 1 ? KeyType.KeyB : KeyType.KeyA;
        SectorIoMode mode = (SectorIoMode)_cmbReadMode.SelectedIndex;

        _busy = true;
        UpdateControlStates();
        try
        {
            SectorReadResult r = await Task.Run(() => c.ReadSector(sector, key, kt, mode));
            if (r.Success)
            {
                _lastReadBlocks = r.Blocks;
                for (int b = 0; b < 3; b++)
                {
                    _txtReadBlockHex[b].Text = Mt625Protocol.FormatHex(r.Blocks[b]);
                    _txtReadBlockAscii[b].Text = Mt625Protocol.FormatAscii(r.Blocks[b]);
                }
                _lblReadStatus.Text = "Сектор " + sector + " прочитан | Метод: " + r.UsedMethod + " | " + r.ElapsedMs.ToString("F1") + " мс";
                _lblReadStatus.ForeColor = r.UsedFallback ? Color.FromArgb(180, 95, 10) : Color.FromArgb(20, 120, 60);
            }
            else
            {
                _lblReadStatus.Text = "Ошибка чтения сектора " + sector + ": " + r.Status + " — " + r.ErrorMessage;
                _lblReadStatus.ForeColor = Color.FromArgb(180, 30, 30);
            }
        }
        finally
        {
            _busy = false;
            UpdateControlStates();
        }
    }

    private void CopySectorDump()
    {
        if (_lastReadBlocks == null) return;
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("Сектор " + _nudReadSector.Value + " (" + _lblReadStatus.Text + ")");
        for (int b = 0; b < 3; b++)
            sb.AppendLine("Блок " + b + ": " + Mt625Protocol.FormatHex(_lastReadBlocks[b]) + "  |" + Mt625Protocol.FormatAscii(_lastReadBlocks[b]) + "|");
        CopyText(sb.ToString());
    }

    private void FillBlockFromRead()
    {
        if (_lastReadBlocks == null)
        {
            _lblWriteBlockStatus.Text = "Сначала прочитайте сектор на вкладке «Сектор (Чтение)».";
            return;
        }
        int b = (int)_nudWriteBlock.Value;
        _txtWriteBlockData.Text = Mt625Protocol.FormatHex(_lastReadBlocks[b], false);
        _nudWriteSector.Value = _nudReadSector.Value;
        _txtWriteKey.Text = _txtReadKey.Text;
        _lblWriteBlockStatus.Text = "Скопирован блок " + b + " из последнего чтения.";
    }

    private void FillSectorFromRead()
    {
        if (_lastReadBlocks == null)
        {
            _lblWriteSectorStatus.Text = "Сначала прочитайте сектор на вкладке «Сектор (Чтение)».";
            return;
        }
        for (int b = 0; b < 3; b++)
            _txtWriteSectorHex[b].Text = Mt625Protocol.FormatHex(_lastReadBlocks[b], false);
        _nudWriteSector.Value = _nudReadSector.Value;
        _txtWriteKey.Text = _txtReadKey.Text;
        _lblWriteSectorStatus.Text = "Скопированы все 3 блока из последнего чтения.";
    }

    private async Task RunWriteBlockAsync()
    {
        Mt625Client? c = _client;
        if (c == null || !c.IsOpen || !_chkUnlockWrite.Checked) return;
        if (!TryParseKey(_txtWriteKey.Text, out byte[] key)) return;
        byte[] data;
        try
        {
            data = Mt625Protocol.ParseHex(_txtWriteBlockData.Text, 16);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Данные блока: " + ex.Message, "Ошибка ввода", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        int sector = (int)_nudWriteSector.Value;
        int block = (int)_nudWriteBlock.Value;
        KeyType kt = _cmbWriteKeyType.SelectedIndex == 1 ? KeyType.KeyB : KeyType.KeyA;

        _busy = true;
        UpdateControlStates();
        try
        {
            WriteResult wr = await Task.Run(() => c.WriteBlockVerified(sector, block, key, kt, data));
            _lblWriteBlockStatus.Text = "[" + wr.UsedMethod + "] " + wr.Message + " (" + wr.ElapsedMs.ToString("F1") + " мс)";
            _lblWriteBlockStatus.ForeColor = wr.Success ? Color.FromArgb(20, 120, 60) : Color.FromArgb(180, 30, 30);
        }
        finally
        {
            _busy = false;
            UpdateControlStates();
        }
    }

    private async Task RunWriteSectorAsync()
    {
        Mt625Client? c = _client;
        if (c == null || !c.IsOpen || !_chkUnlockWrite.Checked) return;
        if (!TryParseKey(_txtWriteKey.Text, out byte[] key)) return;
        byte[][] blocks = new byte[3][];
        try
        {
            for (int b = 0; b < 3; b++)
                blocks[b] = Mt625Protocol.ParseHex(_txtWriteSectorHex[b].Text, 16);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Данные сектора: " + ex.Message, "Ошибка ввода", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        int sector = (int)_nudWriteSector.Value;
        SectorIoMode mode = (SectorIoMode)_cmbWriteMode.SelectedIndex;

        _busy = true;
        UpdateControlStates();
        try
        {
            WriteResult wr = await Task.Run(() => c.WriteSectorVerified(sector, key, blocks[0], blocks[1], blocks[2], mode));
            _lblWriteSectorStatus.Text = "[" + wr.UsedMethod + "] " + wr.Message + " (" + wr.ElapsedMs.ToString("F1") + " мс)";
            _lblWriteSectorStatus.ForeColor = wr.Success ? Color.FromArgb(20, 120, 60) : Color.FromArgb(180, 30, 30);
        }
        finally
        {
            _busy = false;
            UpdateControlStates();
        }
    }

    private async Task RunWriteKeyAsync()
    {
        Mt625Client? c = _client;
        if (c == null || !c.IsOpen || !_chkUnlockWrite.Checked) return;
        if (!TryParseKey(_txtWriteKey.Text, out byte[] curKey)) return;
        if (!TryParseKey(_txtNewKey1.Text, out byte[] newKey)) return;
        if (!TryParseKey(_txtNewKey2.Text, out byte[] newKey2)) return;
        if (!Mt625Protocol.BytesEqual(newKey, newKey2))
        {
            MessageBox.Show("Новый KeyA и его повтор не совпадают!", "Проверка ключа", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        int sector = (int)_nudWriteSector.Value;
        KeyType kt = _cmbWriteKeyType.SelectedIndex == 1 ? KeyType.KeyB : KeyType.KeyA;
        DialogResult confirm = MessageBox.Show(
            "Сменить KeyA в секторе " + sector + "?\n\nТекущий ключ (" + kt + "): " + Mt625Protocol.FormatHex(curKey) +
            "\nНовый KeyA: " + Mt625Protocol.FormatHex(newKey) + "\n\nПотеря ключа сделает сектор недоступным!",
            "Подтверждение смены ключа",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (confirm != DialogResult.Yes) return;

        _busy = true;
        UpdateControlStates();
        try
        {
            WriteResult wr = await Task.Run(() => c.WriteKeyVerified(sector, curKey, kt, newKey));
            _lblWriteKeyStatus.Text = "[" + wr.UsedMethod + "] " + wr.Message + " (" + wr.ElapsedMs.ToString("F1") + " мс)";
            _lblWriteKeyStatus.ForeColor = wr.Success ? Color.FromArgb(20, 120, 60) : Color.FromArgb(180, 30, 30);
        }
        finally
        {
            _busy = false;
            UpdateControlStates();
        }
    }

    private async Task ToggleStressAsync()
    {
        if (IsStressRunning)
        {
            _stressCts?.Cancel();
            return;
        }
        Mt625Client? c = _client;
        if (c == null || !c.IsOpen) return;
        if (IsPolling) _pollCts?.Cancel();

        StressOptions so = new StressOptions
        {
            Command = (StressCommand)_cmbStressCmd.SelectedIndex,
            Count = (int)_nudStressCount.Value,
            DelayMs = (int)_nudStressDelay.Value,
            AutoReopen = _chkStressAutoReopen.Checked
        };

        _prgStress.Style = so.Count == 0 ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
        _prgStress.Minimum = 0;
        _prgStress.Maximum = Math.Max(1, so.Count);
        _prgStress.Value = 0;
        _lblStressState.Text = "Выполняется...";

        _stressCts = new CancellationTokenSource();
        CancellationToken ct = _stressCts.Token;
        _btnStressToggle.Text = "Стоп";
        UpdateControlStates();

        try
        {
            StressResult res = await Task.Run(() => c.RunStressTest(so, sr => BeginUi(() => UpdateStressUi(sr, so.Count)), ct));
            UpdateStressUi(res, so.Count);
            _lblStressState.Text = res.Cancelled ? "Остановлено пользователем." : "Тест завершён.";
        }
        finally
        {
            _prgStress.Style = ProgressBarStyle.Continuous;
            _stressCts?.Dispose();
            _stressCts = null;
            _btnStressToggle.Text = "Запустить";
            UpdateControlStates();
        }
    }

    private void UpdateStressUi(StressResult sr, int total)
    {
        if (total > 0)
            _prgStress.Value = Math.Min(_prgStress.Maximum, sr.Completed);
        _lblStCompleted.Text = "Выполнено: " + sr.Completed + (total > 0 ? " / " + total : "");
        _lblStPct.Text = "Успех: " + sr.SuccessPercent.ToString("F1") + "% (" + sr.Ok + ")";
        _lblStRxTo.Text = "Таймаут RX: " + sr.ReadTimeouts;
        _lblStTxTo.Text = "Таймаут TX (UART): " + sr.WriteTimeouts;
        _lblStBcc.Text = "Ошибки BCC: " + sr.BccErrors;
        _lblStFrame.Text = "Ошибки фрейма: " + sr.FramingErrors;
        _lblStReopen.Text = "Reopen: " + sr.Reopens;
        _lblStCard.Text = "Карта обнаружена: " + sr.CardPresentCount;
        _lblStMin.Text = "RTT min: " + sr.MinMs.ToString("F1") + " мс";
        _lblStAvg.Text = "RTT avg: " + sr.AvgMs.ToString("F1") + " мс";
        _lblStMax.Text = "RTT max: " + sr.MaxMs.ToString("F1") + " мс";
        _lblStP95.Text = "RTT p95: " + sr.P95Ms.ToString("F1") + " мс";
    }

    private void UpdateStatsUi()
    {
        if (_client == null) return;
        SessionStats s = _client.GetStatsSnapshot();
        _lblStatTx.Text = "TX: " + s.TxCount;
        _lblStatOk.Text = "OK: " + s.OkCount;
        _lblStatRxTo.Text = "Таймаут RX: " + s.ReadTimeouts;
        _lblStatTxTo.Text = "Таймаут TX: " + s.WriteTimeouts;
        _lblStatBcc.Text = "Ошибки BCC: " + s.BccErrors;
        _lblStatFrameReopen.Text = "Фрейм: " + s.FramingErrors + " | Reopen: " + s.ReopenCount;
    }

    private void UpdateControlStates()
    {
        bool conn = IsConnected;
        bool idle = !_busy && !IsStressRunning;
        bool canIo = conn && idle && !IsPolling;

        _cmbPorts.Enabled = !conn && !_chkMock.Checked && !_busy;
        _btnRefreshPorts.Enabled = !conn && !_busy;
        _btnScan.Enabled = !conn && !_chkMock.Checked && !_busy;
        _cmbBaud.Enabled = !conn && !_busy;
        _nudTimeout.Enabled = !conn && !_busy;
        _chkMock.Enabled = !conn && !_busy;
        _btnConnect.Enabled = IsConnected || (!_busy && !IsStressRunning);
        _btnReopen.Enabled = conn && !_busy && !IsStressRunning;

        _btnGetVersion.Enabled = canIo;
        _btnGetCard.Enabled = canIo;
        _btnGetId.Enabled = canIo;
        _btnPollToggle.Enabled = conn && !_busy && !IsStressRunning;

        _btnCheckKey.Enabled = canIo;
        _btnReadSector.Enabled = canIo;
        _btnCopyDump.Enabled = _lastReadBlocks != null;

        bool unlocked = _chkUnlockWrite.Checked;
        int ws = (int)_nudWriteSector.Value;
        int wb = (int)_nudWriteBlock.Value;
        bool block0Guard = (ws == 0 && wb == 0);
        bool sector0Guard = (ws == 0);

        _btnWriteBlock.Enabled = canIo && unlocked && !block0Guard;
        _btnWriteSector.Enabled = canIo && unlocked && !sector0Guard;
        _btnWriteKey.Enabled = canIo && unlocked;
        StyleDangerState(_btnWriteBlock);
        StyleDangerState(_btnWriteSector);
        StyleDangerState(_btnWriteKey);
        _btnFillBlockFromRead.Enabled = _lastReadBlocks != null;
        _btnFillSectorFromRead.Enabled = _lastReadBlocks != null;

        if (!unlocked)
        {
            _lblWriteBlockStatus.Text = "Заблокировано предохранителем сверху.";
            _lblWriteSectorStatus.Text = "Заблокировано предохранителем сверху.";
        }
        else if (block0Guard)
        {
            _lblWriteBlockStatus.Text = "Запрещено: Сектор 0 Блок 0 (Manufacturer Block).";
        }
        else if (sector0Guard)
        {
            _lblWriteSectorStatus.Text = "Запрещено: Сектор 0 содержит Manufacturer Block 0.";
        }

        _btnStressToggle.Enabled = conn && (!_busy || IsStressRunning);
    }

    private void AppendLogSafe(CommLogEntry entry)
    {
        BeginUi(() =>
        {
            Color color = Color.FromArgb(40, 45, 55);
            string tag = "INF";
            switch (entry.Level)
            {
                case LogLevel.Tx: color = Color.FromArgb(20, 90, 175); tag = "TX "; break;
                case LogLevel.Rx: color = Color.FromArgb(20, 125, 65); tag = "RX "; break;
                case LogLevel.Warn: color = Color.FromArgb(180, 100, 10); tag = "WRN"; break;
                case LogLevel.Error: color = Color.FromArgb(185, 30, 30); tag = "ERR"; break;
            }

            if (_rtbLog.TextLength > 120000)
                _rtbLog.Clear();

            string line = entry.Timestamp.ToString("HH:mm:ss.fff") + " [" + tag + "] " + entry.Text + Environment.NewLine;
            _rtbLog.SelectionStart = _rtbLog.TextLength;
            _rtbLog.SelectionLength = 0;
            _rtbLog.SelectionColor = color;
            _rtbLog.AppendText(line);
            _rtbLog.SelectionColor = _rtbLog.ForeColor;

            if (_chkAutoScroll.Checked)
            {
                _rtbLog.SelectionStart = _rtbLog.TextLength;
                _rtbLog.ScrollToCaret();
            }
        });
    }

    private void SaveLog()
    {
        using (SaveFileDialog dlg = new SaveFileDialog
        {
            Filter = "Text log (*.txt)|*.txt|All files (*.*)|*.*",
            FileName = "mt625_log_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt"
        })
        {
            if (dlg.ShowDialog(this) == DialogResult.OK)
                File.WriteAllText(dlg.FileName, _rtbLog.Text, Encoding.UTF8);
        }
    }

    private bool TryParseKey(string text, out byte[] key)
    {
        try
        {
            key = Mt625Protocol.ParseHex(text, 6);
            return true;
        }
        catch (Exception ex)
        {
            key = new byte[0];
            MessageBox.Show("Ключ должен содержать 6 байт (12 HEX): " + ex.Message, "Ошибка ключа", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    private void CopyText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); }
        catch (Exception ex) { AppLogger.Warn("GUI", "Clipboard: " + ex.Message); }
    }

    private void BeginUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired)
                BeginInvoke(action);
            else
                action();
        }
        catch (ObjectDisposedException) { }
    }

    public void CaptureScreenshot(string path, int tabIndex)
    {
        if (tabIndex >= 0 && tabIndex < _tabs.TabPages.Count)
            _tabs.SelectedIndex = tabIndex;

        ApplySplitterRatio();
        PerformLayout();
        Update();
        Application.DoEvents();

        // Для Mock-скриншота вкладки чтения сразу покажем заполненный дамп сектора 1.
        if (_startInMock && tabIndex == 1 && _client != null && _client.IsOpen)
        {
            SectorReadResult sr = _client.ReadSector(1, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, KeyType.KeyA, _mockLegacy ? SectorIoMode.Auto : SectorIoMode.Auto);
            if (sr.Success)
            {
                _lastReadBlocks = sr.Blocks;
                for (int b = 0; b < 3; b++)
                {
                    _txtReadBlockHex[b].Text = Mt625Protocol.FormatHex(sr.Blocks[b]);
                    _txtReadBlockAscii[b].Text = Mt625Protocol.FormatAscii(sr.Blocks[b]);
                }
                _lblReadStatus.Text = "Сектор 1 прочитан | Метод: " + sr.UsedMethod + " | " + sr.ElapsedMs.ToString("F1") + " мс";
                _lblReadStatus.ForeColor = sr.UsedFallback ? Color.FromArgb(180, 95, 10) : Color.FromArgb(20, 120, 60);
                UpdateControlStates();
            }
            Application.DoEvents();
        }

        using (Bitmap bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb))
        {
            bool ok = false;
            using (Graphics g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                try
                {
                    ok = PrintWindow(Handle, hdc, PW_RENDERFULLCONTENT);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }
            if (!ok)
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));

            bmp.Save(path, ImageFormat.Png);
        }
    }

    private static Label MakeInlineLabel(string text) => new Label
    {
        Text = text,
        AutoSize = true,
        Margin = new Padding(2, 6, 4, 2)
    };

    private static Label MakeStatLabel(string text, Color? fg = null) => new Label
    {
        Text = text,
        AutoSize = true,
        Font = new Font("Consolas", 9.5F, FontStyle.Bold),
        ForeColor = fg ?? Color.FromArgb(45, 55, 70),
        Margin = new Padding(2, 4, 12, 4)
    };

    private static TextBox MakeMonoReadOnlyBox() => new TextBox
    {
        ReadOnly = true,
        Font = new Font("Consolas", 9.5F),
        BackColor = Color.White
    };

    private static Button MakeButton(string text, int width) => new Button
    {
        Text = text,
        Width = width,
        Height = 28,
        Margin = new Padding(0, 1, 6, 2),
        UseVisualStyleBackColor = true
    };

    private static Button MakePrimaryButton(string text, int width)
    {
        Button b = MakeButton(text, width);
        b.UseVisualStyleBackColor = false;
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderColor = Color.FromArgb(24, 98, 178);
        b.BackColor = Color.FromArgb(32, 114, 204);
        b.ForeColor = Color.White;
        b.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
        return b;
    }

    private static Button MakeDangerButton(string text, int width)
    {
        Button b = MakeButton(text, width);
        b.UseVisualStyleBackColor = false;
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderColor = Color.FromArgb(170, 50, 45);
        b.BackColor = Color.FromArgb(196, 62, 56);
        b.ForeColor = Color.White;
        b.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
        return b;
    }

    private static void StyleDangerState(Button b)
    {
        if (b.Enabled)
        {
            b.BackColor = Color.FromArgb(196, 62, 56);
            b.FlatAppearance.BorderColor = Color.FromArgb(170, 50, 45);
            b.ForeColor = Color.White;
        }
        else
        {
            b.BackColor = Color.FromArgb(205, 210, 218);
            b.FlatAppearance.BorderColor = Color.FromArgb(180, 186, 196);
            b.ForeColor = Color.FromArgb(115, 122, 132);
        }
    }
}
