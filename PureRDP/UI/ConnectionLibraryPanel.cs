using PureRDP.Configuration;
using PureRDP.Services;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PureRDP.UI;

/// <summary>
/// Connection home screen with search, three layouts, drag ordering and quick actions.
/// </summary>
internal sealed class ConnectionLibraryPanel : UserControl
{
    private const string SearchPlaceholder = "设备、地址或用户名";
    private const string RefreshFailureMessage = "状态刷新失败，请稍后重试。";
    private readonly Label _countLabel;
    private readonly Label _statusLabel;
    private readonly Panel _statusRow;
    private readonly RoundedSurfacePanel _statusBar;
    private readonly ToolTip _toolTips = new();
    private readonly Dictionary<string, DeviceAvailabilityState> _availabilityStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBox _searchBox;
    private readonly ConnectionSearchField _searchShell;
    private readonly Dictionary<ConnectionLibraryViewMode, ModernButton> _viewButtons = [];
    private readonly FlowLayoutPanel _itemsPanel;
    private readonly ConnectionListHeader _listHeader;
    private readonly Panel _emptyPanel;
    private readonly RoundedSurfacePanel _emptyCard;
    private readonly Label _emptyTitleLabel;
    private readonly Label _emptyHintLabel;
    private readonly ModernButton _emptyActionButton;
    private readonly List<ConnectionSettings> _connections = [];
    private readonly HashSet<string> _openPreviewKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _qualityRefreshTimer = new() { Interval = 1000 };
    private readonly ModernButton _refreshButton;
    private readonly ModernButton _openRdpButton;
    private ConnectionLibraryViewMode _viewMode = ConnectionLibraryViewMode.Cards;
    private ConnectionCardControl? _draggedCard;
    private bool _dpiRefreshQueued;
    private readonly List<string> _pinnedHosts = [];
    private readonly Func<ConnectionLibraryLayoutSettings> _readLayout;
    private readonly Func<ConnectionLibraryLayoutSettings, bool> _writeLayout;

    public ConnectionLibraryPanel() : this(ConnectionLibraryService.Load, ConnectionLibraryService.Write) { }

    internal ConnectionLibraryPanel(Func<ConnectionLibraryLayoutSettings> readLayout,
        Func<ConnectionLibraryLayoutSettings, bool> writeLayout)
    {
        _readLayout = readLayout;
        _writeLayout = writeLayout;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = true;
        BackColor = UiDesignTokens.PageBackground;
        Dock = DockStyle.Fill;
        Padding = Padding.Empty;
        Font = new Font(UiDesignTokens.FontFamily, 9F);
        SuspendLayout();
        _countLabel = new HeaderTextLabel
        {
            Name = "ConnectionCountLabel",
            AutoEllipsis = true,
            ForeColor = UiDesignTokens.TextSecondary,
            BackColor = Color.Transparent,
            Text = "0 台设备",
        };
        var header = CreateHeader();

        _searchBox = new TextBox
        {
            Name = "DeviceSearchBox",
            AccessibleName = "搜索设备",
            AccessibleDescription = "按设备名、地址、用户名或域筛选，Ctrl+F 聚焦搜索，Esc 清空搜索。",
            BorderStyle = BorderStyle.None,
            Font = new Font(UiDesignTokens.FontFamily, 9.5F),
            ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : UiDesignTokens.TextPrimary,
            BackColor = SystemInformation.HighContrast ? SystemColors.Window : UiDesignTokens.Surface,
            PlaceholderText = SearchPlaceholder,
            TabIndex = 0,
            AutoSize = false,
        };
        _searchShell = new ConnectionSearchField(_searchBox) { TabIndex = 0 };
        _toolTips.SetToolTip(_searchShell, "搜索设备 (Ctrl+F)");
        var viewSwitcher = new RoundedSurfacePanel
        {
            Name = "ConnectionViewSwitcher",
            AccessibleName = "设备视图",
            AccessibleRole = AccessibleRole.Grouping,
            BackColor = UiDesignTokens.Surface,
            TabIndex = 1,
        };
        foreach (var (mode, caption) in new[]
        {
            (ConnectionLibraryViewMode.Cards, "卡片"),
            (ConnectionLibraryViewMode.Horizontal, "横排"),
            (ConnectionLibraryViewMode.List, "列表"),
        })
        {
            var button = new ModernButton
            {
                Name = $"{mode}ViewButton",
                Text = caption,
                AccessibleName = $"{caption}视图",
                Bordered = false,
                SelectionMark = ModernSelectionMark.Underline,
                TabIndex = _viewButtons.Count,
            };
            button.Click += (_, _) => ChangeViewMode(mode);
            _viewButtons.Add(mode, button);
            viewSwitcher.Controls.Add(button);
        }
        _openRdpButton = new ModernButton
        {
            Name = "OpenRdpFileButton",
            Text = "打开 .rdp",
            AccessibleName = "打开 RDP 连接文件",
            Glyph = ModernGlyph.File,
            TabIndex = 2,
        };
        _openRdpButton.Click += (_, _) => OpenRdpFileRequested?.Invoke();
        _refreshButton = new ModernButton
        {
            Name = "RefreshStatusButton",
            Text = "刷新状态",
            AccessibleName = "刷新网络和设备状态",
            AccessibleDescription = "立即检查设备地址和端口，重新采样已连接和预览会话的网络状态",
            Glyph = ModernGlyph.Refresh,
            TabIndex = 3,
        };
        _refreshButton.Click += RefreshButton_Click;
        var globalButton = new ModernButton
        {
            Name = "GlobalSettingsButton",
            Text = "全局设置",
            Glyph = ModernGlyph.Settings,
            TabIndex = 4,
        };
        globalButton.Click += (_, _) => GlobalSettingsRequested?.Invoke();
        var addButton = new ModernButton
        {
            Name = "AddDeviceButton",
            Text = "新建设备",
            Glyph = ModernGlyph.Add,
            Kind = ModernButtonKind.Primary,
            TabIndex = 5,
        };
        addButton.Click += (_, _) => NewConnectionRequested?.Invoke();
        var toolbar = CreateToolbar(viewSwitcher, [_openRdpButton, _refreshButton, globalButton, addButton]);
        _searchBox.TextChanged += (_, _) => RenderConnections();

        _statusRow = new BufferedPanel { Dock = DockStyle.Top, Visible = false, TabIndex = 1 };
        _statusBar = new RoundedSurfacePanel { Name = "ConsoleNotice" };
        _statusLabel = new Label
        {
            AutoEllipsis = true,
            AccessibleRole = AccessibleRole.Alert,
            BackColor = Color.Transparent,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        var closeNotice = new ModernButton { Name = "DismissConsoleNotice", AccessibleName = "关闭通知",
            Glyph = ModernGlyph.Clear, Bordered = false };
        closeNotice.Click += (_, _) =>
        {
            _searchBox.Focus();
            ShowStatus(null);
        };
        _statusBar.Controls.AddRange([_statusLabel, closeNotice]);
        _statusRow.Controls.Add(_statusBar);
        void LayoutNotice()
        {
            var inset = HorizontalInset(_statusRow.Width);
            _statusRow.Height = Px(52);
            _statusBar.SetBounds(inset, Px(6), Math.Max(1, _statusRow.Width - inset * 2), Px(42));
            _statusLabel.SetBounds(Px(12), 0, Math.Max(1, _statusBar.Width - Px(50)), _statusBar.Height);
            closeNotice.SetBounds(_statusBar.Width - Px(33), Px(7), Px(28), Px(28));
        }
        _statusRow.SizeChanged += (_, _) => LayoutNotice();
        _statusRow.DpiChangedAfterParent += (_, _) => LayoutNotice();
        LayoutNotice();

        _itemsPanel = new BufferedFlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = UiDesignTokens.PageBackground,
            AccessibleName = "设备列表",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Padding = new Padding(UiDesignTokens.PagePadding, UiDesignTokens.PagePadding, UiDesignTokens.PagePadding, 22),
            AllowDrop = true,
        };
        _itemsPanel.DragEnter += ItemsPanel_DragEnter;
        _itemsPanel.DragOver += ItemsPanel_DragOver;
        _itemsPanel.DragDrop += ItemsPanel_DragDrop;
        var scrollLayoutQueued = false;
        _itemsPanel.ClientSizeChanged += (_, _) =>
        {
            _itemsPanel.SuspendLayout();
            try { UpdateCardSizes(); }
            finally { _itemsPanel.ResumeLayout(true); }
            // AutoScroll measures the old rows before FlowLayout wraps the resized cards.
            // Recheck once after docking and scrollbar changes have settled.
            if (scrollLayoutQueued || !_itemsPanel.IsHandleCreated ||
                _viewMode != ConnectionLibraryViewMode.Cards) return;
            scrollLayoutQueued = true;
            _itemsPanel.BeginInvoke((Action)(() =>
            {
                try
                {
                    if (!_itemsPanel.IsDisposed && _viewMode == ConnectionLibraryViewMode.Cards)
                        _itemsPanel.PerformLayout();
                }
                finally { scrollLayoutQueued = false; }
            }));
        };
        _itemsPanel.Scroll += (_, e) =>
        {
            if (e.ScrollOrientation == ScrollOrientation.HorizontalScroll && _listHeader != null)
                _listHeader.HorizontalOffset = -e.NewValue;
        };
        _qualityRefreshTimer.Tick += (_, _) => RefreshConnectionQuality();

        _emptyPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiDesignTokens.PageBackground,
            Visible = false,
        };
        _emptyCard = new RoundedSurfacePanel();
        _emptyTitleLabel = new Label
        {
            AutoSize = false,
            Font = new Font(UiDesignTokens.FontFamily, 13F, FontStyle.Bold),
            ForeColor = UiDesignTokens.TextPrimary,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        _emptyHintLabel = new Label
        {
            AutoSize = false,
            ForeColor = UiDesignTokens.TextMuted,
            TextAlign = ContentAlignment.TopCenter,
        };
        _emptyActionButton = new ModernButton { Name = "EmptyDevicesAction" };
        _emptyActionButton.Click += (_, _) =>
        {
            if (_searchBox.TextLength > 0) _searchShell.Clear();
            else NewConnectionRequested?.Invoke();
        };
        _emptyCard.Controls.AddRange([_emptyTitleLabel, _emptyHintLabel, _emptyActionButton]);
        _emptyPanel.Controls.Add(_emptyCard);
        _emptyPanel.SizeChanged += (_, _) => CenterEmptyPanel();

        var contentPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiDesignTokens.PageBackground,
            TabIndex = 2,
        };
        contentPanel.Controls.Add(_itemsPanel);
        _listHeader = new ConnectionListHeader { Visible = false, Font = new Font(UiDesignTokens.FontFamily, 9F) };
        contentPanel.Controls.Add(_listHeader);
        _itemsPanel.BringToFront();
        contentPanel.Controls.Add(_emptyPanel);
        // Docking runs in reverse z-order. Reserve the header, commands and
        // optional notice before filling the rest with devices.
        Controls.AddRange([contentPanel, _statusRow, toolbar, header]);
        _emptyPanel.BringToFront();
        ResumeLayout(true);
        Load += (_, _) =>
        {
            Reload();
            UpdateQualityRefreshTimer();
        };
        VisibleChanged += (_, _) => UpdateQualityRefreshTimer();
    }

    private int Px(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

    private int HorizontalInset(int width) => Px(width < Px(640) ? UiDesignTokens.PagePadding :
        UiDesignTokens.PagePadding + UiDesignTokens.CardGap);

    private Control CreateHeader()
    {
        var header = new SkyHeroPanel { Dock = DockStyle.Top, BackColor = UiDesignTokens.HeroSky, TabStop = false };
        var brand = new HeaderTextLabel
        {
            AutoSize = true,
            Text = "PureRDP",
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
            ForeColor = UiDesignTokens.Accent,
            BackColor = Color.Transparent,
        };
        var title = new HeaderTextLabel
        {
            AutoSize = true,
            Text = "远程桌面中枢",
            Font = new Font(UiDesignTokens.FontFamily, 18F, FontStyle.Bold),
            ForeColor = UiDesignTokens.TextPrimary,
            BackColor = Color.Transparent,
        };
        var logo = new PictureBox
        {
            Image = Properties.Resources.AppIcon.ToBitmap(),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Transparent,
            TabStop = false,
        };
        logo.Disposed += (_, _) => logo.Image?.Dispose();
        header.Controls.AddRange([brand, title, _countLabel, logo]);
        void LayoutHeader()
        {
            var inset = HorizontalInset(header.Width);
            brand.Location = new Point(inset, Px(13));
            title.Location = new Point(inset, brand.Bottom + Px(2));
            var logoLeft = header.Width - inset - Px(header.Width >= Px(820) ? 182 : 62);
            logo.Visible = logoLeft > title.Right + Px(12);
            logo.SetBounds(logoLeft, Px(22), Px(48), Px(48));
            var countRight = logoLeft > title.Right + Px(12) ? logoLeft : header.Width - inset;
            _countLabel.SetBounds(inset, title.Bottom + Px(5), Math.Max(1, countRight - inset), _countLabel.PreferredHeight);
            header.Height = Math.Max(Px(104), _countLabel.Bottom + Px(12));
        }
        header.SizeChanged += (_, _) => LayoutHeader();
        header.DpiChangedAfterParent += (_, _) => LayoutHeader();
        LayoutHeader();
        return header;
    }

    private Control CreateToolbar(Panel viewSwitcher, ModernButton[] commands)
    {
        var toolbar = new BufferedPanel
        {
            Name = "ConsoleToolbar",
            AccessibleName = "设备操作",
            AccessibleRole = AccessibleRole.ToolBar,
            BackColor = UiDesignTokens.SurfaceSubtle,
            Dock = DockStyle.Top,
            TabIndex = 0,
        };
        toolbar.Controls.AddRange([_searchShell, viewSwitcher, .. commands]);
        void LayoutToolbar()
        {
            var left = HorizontalInset(toolbar.Width);
            var right = toolbar.ClientSize.Width - left;
            var available = Math.Max(1, right - left);
            var gutter = Px(12);
            var gap = Px(6);
            var top = Px(10);
            var height = Px(UiDesignTokens.ControlHeight);
            var switcherWidth = Math.Min(Px(180), available);
            var minSearchWidth = Px(190);
            var preferredSearchWidth = Px(328);
            int[] preferredCommandWidths = [Px(104), Px(100), Px(100), Px(112)];
            var commandWidth = preferredCommandWidths.Sum() + gap * (commands.Length - 1);
            var singleRow = available >= minSearchWidth + switcherWidth + commandWidth + gutter * 2;
            // Keep the commands together at laptop widths before wrapping.
            if (!singleRow)
            {
                int[] compactWidths = [Px(96), Px(94), Px(94), Px(96)];
                var compactWidth = compactWidths.Sum() + Px(4) * (commands.Length - 1);
                if (available >= Px(140) + Px(132) + compactWidth + 2 * Px(6))
                {
                    preferredCommandWidths = compactWidths;
                    commandWidth = compactWidth;
                    gap = Px(4);
                    gutter = Px(6);
                    switcherWidth = Px(132);
                    minSearchWidth = Px(140);
                    singleRow = true;
                }
            }
            var stackViews = available < minSearchWidth + switcherWidth + gutter;
            var searchBudget = available - (stackViews ? 0 : switcherWidth + gutter) - (singleRow ? commandWidth + gutter : 0);
            var searchWidth = singleRow ? Math.Min(preferredSearchWidth, searchBudget) : searchBudget;
            _searchShell.SetBounds(left, top, searchWidth, height);
            var viewX = singleRow ? _searchShell.Right + gutter : stackViews ? left : right - switcherWidth;
            var viewY = stackViews ? top + height + gap : top;
            viewSwitcher.SetBounds(viewX, viewY, switcherWidth, height);
            var viewInset = Px(3);
            for (var index = 0; index < viewSwitcher.Controls.Count; index++)
            {
                var start = viewInset + (switcherWidth - viewInset * 2) * index / viewSwitcher.Controls.Count;
                var end = viewInset + (switcherWidth - viewInset * 2) * (index + 1) / viewSwitcher.Controls.Count;
                viewSwitcher.Controls[index].SetBounds(start, viewInset, end - start, height - viewInset * 2);
            }
            var columns = available >= Px(90) * commands.Length + gap * (commands.Length - 1) ? commands.Length : 2;
            var commandY = singleRow ? top : viewSwitcher.Bottom + gap;
            var usePreferredWidths = available >= commandWidth;
            var fittedWidth = Math.Max(1, (available - gap * (columns - 1)) / columns);
            var commandX = right - (usePreferredWidths ? commandWidth : fittedWidth * columns + gap * (columns - 1));
            var x = commandX;
            for (var index = 0; index < commands.Length; index++)
            {
                if (index % columns == 0) x = commandX;
                var width = usePreferredWidths ? preferredCommandWidths[index] : fittedWidth;
                commands[index].SetBounds(x, commandY + index / columns * (height + gap), width, height);
                x += width + gap;
            }
            toolbar.Height = commands[^1].Bottom + top;
        }
        toolbar.SizeChanged += (_, _) => LayoutToolbar();
        toolbar.DpiChangedAfterParent += (_, _) => LayoutToolbar();
        LayoutToolbar();
        return toolbar;
    }

    public event Action<ConnectionSettings>? ConnectRequested;
    public event Action<ConnectionSettings, bool>? PreviewToggledRequested;
    public event Action<ConnectionSettings>? EditRequested;
    public event Action<ConnectionSettings>? DeleteRequested;
    public event Action? NewConnectionRequested;
    public event Action? OpenRdpFileRequested;
    public event Action? GlobalSettingsRequested;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<ConnectionSettings, Form?>? PreviewSourceProvider { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<ConnectionSettings, PreviewSessionHost?>? PreviewHostProvider { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<ConnectionSettings, ConnectionQualitySnapshot?>? ConnectionQualityProvider { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<Task>? StatusRefreshRequested { get; set; }
    private bool _previewsEnabled = true;

    private async void RefreshButton_Click(object? sender, EventArgs e)
    {
        if (!_refreshButton.Enabled || StatusRefreshRequested == null) return;
        _refreshButton.Enabled = false;
        _refreshButton.Text = "刷新中…";
        try
        {
            await StatusRefreshRequested();
            RefreshConnectionQuality();
            if (!IsDisposed && !Disposing && _statusLabel.Text == RefreshFailureMessage)
                ShowStatus(null);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (!IsDisposed && !Disposing)
                ShowStatus(RefreshFailureMessage);
        }
        finally
        {
            if (!IsDisposed && !Disposing)
            {
                _refreshButton.Text = "刷新状态";
                _refreshButton.Enabled = true;
            }
        }
    }

    private void UpdateQualityRefreshTimer()
    {
        if (IsDisposed || !IsHandleCreated || !Visible || ConnectionQualityProvider == null)
            _qualityRefreshTimer.Stop();
        else if (!_qualityRefreshTimer.Enabled)
            _qualityRefreshTimer.Start();
    }

    public void Reload()
    {
        _previewsEnabled = GlobalSettingsService.Load().Previews.Enabled;
        if (!_previewsEnabled)
            _openPreviewKeys.Clear();
        var layout = _readLayout();
        _pinnedHosts.Clear();
        _pinnedHosts.AddRange((layout.Pinned ?? []).Where(host => !string.IsNullOrWhiteSpace(host)).Distinct(StringComparer.OrdinalIgnoreCase));
        _viewMode = ParseViewMode(layout.ViewMode);
        _connections.Clear();
        _connections.AddRange(ApplySavedOrder(RecentConnectionsService.LoadAll(), layout.Order));
        UpdateViewButtons();
        RenderConnections();
    }

    internal IReadOnlyList<ConnectionSettings> Connections => _connections;

    internal void ApplyPreviewEnabled(bool enabled)
    {
        _previewsEnabled = enabled;
        if (!enabled)
            _openPreviewKeys.Clear();

        foreach (var card in _itemsPanel.Controls.OfType<ConnectionCardControl>())
            card.PreviewEnabled = enabled;
        UpdateCardSizes();
        RefreshConnectionQuality();
    }

    internal void UpdateAvailability(string hostname, DeviceAvailabilityState state)
    {
        if (string.IsNullOrWhiteSpace(hostname)) return;
        _availabilityStates[hostname] = state;
        foreach (var card in _itemsPanel.Controls.OfType<ConnectionCardControl>())
            if (string.Equals(card.Settings.Hostname, hostname, StringComparison.OrdinalIgnoreCase))
                card.SetAvailability(state);
    }

    internal bool UpdateConnection(ConnectionSettings settings, string? previousHostname = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var previousKey = previousHostname ?? settings.Hostname ?? string.Empty;
        var index = _connections.FindIndex(connection =>
            string.Equals(connection.Hostname, previousKey, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;

        var updated = settings.Clone();
        _connections[index] = updated;
        var pinIndex = _pinnedHosts.FindIndex(host => string.Equals(host, previousKey, StringComparison.OrdinalIgnoreCase));
        if (pinIndex >= 0 && !string.IsNullOrWhiteSpace(updated.Hostname))
            _pinnedHosts[pinIndex] = updated.Hostname;
        if (pinIndex >= 0 && !string.Equals(previousKey, updated.Hostname, StringComparison.OrdinalIgnoreCase))
            SaveOrder();
        if (!string.Equals(previousKey, updated.Hostname, StringComparison.OrdinalIgnoreCase))
            _availabilityStates.Remove(previousKey);

        var card = _itemsPanel.Controls.OfType<ConnectionCardControl>()
            .FirstOrDefault(item => string.Equals(item.Settings.Hostname, previousKey, StringComparison.OrdinalIgnoreCase));
        if (card == null) return false;

        card.UpdateSettings(updated);
        card.SetPinned(_pinnedHosts.Contains(updated.Hostname ?? string.Empty, StringComparer.OrdinalIgnoreCase));
        card.PreviewSource = () => PreviewSourceProvider?.Invoke(card.Settings);
        card.PreviewHost = () => PreviewHostProvider?.Invoke(card.Settings);
        if (_availabilityStates.TryGetValue(updated.Hostname ?? string.Empty, out var availability))
            card.SetAvailability(availability);
        else
            card.SetAvailability(DeviceAvailabilityState.Unknown);
        UpdateCardSizes();
        RefreshConnectionQuality();
        return true;
    }

    public void ShowStatus(string? message) => ShowNotice(message, UiDesignTokens.Danger, UiDesignTokens.DangerSoft);

    internal void ShowInformation(string message) => ShowNotice(message, UiDesignTokens.TextPrimary, UiDesignTokens.AccentSoft);

    internal void ShowWarning(string message) => ShowNotice(message, UiDesignTokens.Warning, UiDesignTokens.WarningSoft);

    private void ShowNotice(string? message, Color ink, Color background)
    {
        _statusLabel.Text = message ?? string.Empty;
        _statusLabel.ForeColor = ink;
        _statusBar.BackColor = background;
        _toolTips.SetToolTip(_statusLabel, message);
        _statusRow.Visible = !string.IsNullOrWhiteSpace(message);
    }

    private void RenderConnections()
    {
        _itemsPanel.SuspendLayout();
        try
        {
            for (var index = _itemsPanel.Controls.Count - 1; index >= 0; index--)
                _itemsPanel.Controls[index].Dispose();
            _itemsPanel.Controls.Clear();

            var query = _searchBox.Text.Trim();
            var visibleConnections = ConnectionLibraryService.ApplyPinnedOrder(_connections, _pinnedHosts)
                .Where(connection => string.IsNullOrWhiteSpace(query) ||
                                     connection.DisplayName?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
                                     connection.Hostname?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
                                     connection.Username?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
                                     connection.Domain?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                .ToList();

            var cardTabIndex = 10;
            foreach (var connection in visibleConnections)
            {
                var card = new ConnectionCardControl(connection)
                {
                    TabIndex = cardTabIndex++,
                    PreviewEnabled = _previewsEnabled,
                    PreviewOpen = _openPreviewKeys.Contains(PreviewKey(connection)),
                    PreviewSource = () => PreviewSourceProvider?.Invoke(connection),
                    PreviewHost = () => PreviewHostProvider?.Invoke(connection),
                };
                card.SetViewMode(_viewMode);
                card.SetPinned(_pinnedHosts.Contains(connection.Hostname ?? string.Empty, StringComparer.OrdinalIgnoreCase));
                if (_availabilityStates.TryGetValue(connection.Hostname ?? string.Empty, out var availability))
                    card.SetAvailability(availability);
                card.ConnectClicked += Card_ConnectClicked;
                card.PreviewToggled += Card_PreviewToggled;
                card.EditClicked += Card_EditClicked;
                card.DeleteClicked += Card_DeleteClicked;
                card.DragRequested += Card_DragRequested;
                card.PinToggled += Card_PinToggled;
                _itemsPanel.Controls.Add(card);
            }

            _countLabel.Text = string.IsNullOrWhiteSpace(query)
                ? $"{_connections.Count} 台设备"
                : $"找到 {visibleConnections.Count} 台设备，共 {_connections.Count} 台";

            var empty = visibleConnections.Count == 0;
            _emptyPanel.Visible = empty;
            _itemsPanel.Visible = !empty;
            ConfigureItemsPanel();
            UpdateCardSizes();
            RefreshConnectionQuality();
            if (empty)
            {
                var filtering = _searchBox.TextLength > 0;
                _emptyTitleLabel.Text = filtering ? "没有匹配的设备" : "还没有保存的远程设备";
                _emptyHintLabel.Text = filtering
                    ? "试试设备名称、地址或用户名。"
                    : "添加常用设备，保存后可从控制台直接连接。";
                _emptyActionButton.Text = filtering ? "清空搜索" : "新建设备";
                _emptyActionButton.Glyph = filtering ? ModernGlyph.Clear : ModernGlyph.Add;
                _emptyActionButton.Invalidate();
            }
        }
        finally
        {
            _itemsPanel.ResumeLayout(true);
            CenterEmptyPanel();
        }
    }

    private void ConfigureItemsPanel()
    {
        _listHeader.Visible = _viewMode == ConnectionLibraryViewMode.List && _itemsPanel.Controls.Count > 0;
        _itemsPanel.FlowDirection = _viewMode == ConnectionLibraryViewMode.Cards
            ? FlowDirection.LeftToRight : FlowDirection.TopDown;
        _itemsPanel.WrapContents = _viewMode == ConnectionLibraryViewMode.Cards;
    }

    private void CenterEmptyPanel()
    {
        if (!_emptyPanel.Visible)
            return;

        var width = Math.Max(1, Math.Min(Px(510), _emptyPanel.ClientSize.Width - Px(32)));
        var height = Px(144);
        var top = Math.Clamp((_emptyPanel.Height - height) / 3, Px(12), Px(54));
        _emptyCard.SetBounds((_emptyPanel.Width - width) / 2, top, width, height);
        _emptyTitleLabel.SetBounds(Px(14), Px(15), Math.Max(1, width - Px(28)), Px(34));
        _emptyHintLabel.SetBounds(Px(14), Px(53), Math.Max(1, width - Px(28)), Px(34));
        _emptyActionButton.SetBounds((width - Px(116)) / 2, Px(89), Px(116), Px(UiDesignTokens.ControlHeight));
    }

    internal bool TryHandleSearchShortcut(Keys keyData)
    {
        if (!Visible || !Enabled) return false;
        if (keyData == (Keys.Control | Keys.F))
        {
            _searchBox.Focus();
            _searchBox.SelectAll();
            return true;
        }
        if (keyData != Keys.Escape || _searchBox.TextLength == 0) return false;
        _searchShell.Clear();
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        => TryHandleSearchShortcut(keyData) || base.ProcessCmdKey(ref msg, keyData);

    private void ChangeViewMode(ConnectionLibraryViewMode mode)
    {
        if (_viewMode == mode) return;

        _viewMode = mode;
        UpdateViewButtons();
        PersistLayout();
        _itemsPanel.SuspendLayout();
        try
        {
            ConfigureItemsPanel();
            foreach (var card in _itemsPanel.Controls.OfType<ConnectionCardControl>())
                card.SetViewMode(_viewMode);
            UpdateCardSizes();
        }
        finally
        {
            _itemsPanel.ResumeLayout(true);
        }
    }

    private void UpdateViewButtons()
    {
        foreach (var (mode, button) in _viewButtons)
        {
            button.Selected = mode == _viewMode;
            button.AccessibleDescription = button.Selected ? "当前视图" : null;
        }
    }

    private void UpdateCardSizes()
    {
        // Divide the full viewport among the responsive columns.
        var available = _itemsPanel.ClientSize.Width - _itemsPanel.Padding.Horizontal;
        var columns = _viewMode == ConnectionLibraryViewMode.Cards
            ? (available >= Px(360) * 3 ? 3 : available >= Px(320) * 2 ? 2 : 1) : 1;
        var minimumWidth = Px(_viewMode == ConnectionLibraryViewMode.List ? UiDesignTokens.ListCardMinimumWidth : 280);
        var index = 0;
        foreach (var card in _itemsPanel.Controls.OfType<ConnectionCardControl>())
        {
            var cellWidth = available / columns + (index++ % columns < available % columns ? 1 : 0);
            card.Width = Math.Max(minimumWidth, cellWidth - card.Margin.Horizontal);
            if (_viewMode == ConnectionLibraryViewMode.List && _listHeader != null)
                _listHeader.ItemWidth = card.Width;
        }
        UpdateListHeaderScroll();
        _listHeader?.Invalidate();
    }

    private void UpdateListHeaderScroll()
    {
        if (_listHeader != null)
            _listHeader.HorizontalOffset = _itemsPanel.AutoScrollPosition.X;
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        if (_dpiRefreshQueued || !IsHandleCreated || IsDisposed) return;
        _dpiRefreshQueued = true;
        // Descendant controls finish their DPI processing after this notification.
        // Reapply manual bounds once after the complete window transition, not in
        // the middle of WinForms scaling. Keep the existing cards and previews.
        BeginInvoke((Action)(() =>
        {
            _dpiRefreshQueued = false;
            if (IsDisposed || Disposing) return;
            _itemsPanel.SuspendLayout();
            try
            {
                UpdateCardSizes();
                foreach (var card in _itemsPanel.Controls.OfType<ConnectionCardControl>())
                    card.RefreshDpiLayout();
            }
            finally { _itemsPanel.ResumeLayout(true); }
            Invalidate(true);
        }));
    }

    private void RefreshConnectionQuality()
    {
        if (IsDisposed || !IsHandleCreated || !Visible || ConnectionQualityProvider == null)
            return;

        foreach (var card in _itemsPanel.Controls.OfType<ConnectionCardControl>())
        {
            ConnectionQualitySnapshot? snapshot = null;
            try { snapshot = ConnectionQualityProvider(card.Settings); }
            catch (Exception) { }
            card.SetConnectionQuality(snapshot);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _qualityRefreshTimer.Stop();
            _qualityRefreshTimer.Dispose();
            _toolTips.Dispose();
        }
        base.Dispose(disposing);
    }

    private void ItemsPanel_DragEnter(object? sender, DragEventArgs e)
    {
        if (_draggedCard != null && e.Data?.GetDataPresent(typeof(ConnectionCardControl)) == true)
            e.Effect = DragDropEffects.Move;
    }

    private void ItemsPanel_DragOver(object? sender, DragEventArgs e)
    {
        if (_draggedCard == null || e.Data?.GetDataPresent(typeof(ConnectionCardControl)) != true)
            return;

        e.Effect = DragDropEffects.Move;
        MoveDraggedCard(e);
    }

    private void ItemsPanel_DragDrop(object? sender, DragEventArgs e)
    {
        if (_draggedCard == null)
            return;

        MoveDraggedCard(e);
        RebuildOrderFromCards();
        SaveOrder();
        _draggedCard = null;
    }

    private void MoveDraggedCard(DragEventArgs e)
    {
        var draggedCard = _draggedCard;
        if (draggedCard == null)
            return;

        var point = _itemsPanel.PointToClient(new Point(e.X, e.Y));
        var target = _itemsPanel.GetChildAtPoint(point);
        if (target is not ConnectionCardControl targetCard || targetCard == draggedCard)
            return;
        if (targetCard.IsPinned != draggedCard.IsPinned)
            return;

        // SetChildIndex expects the final index, not an insertion boundary.
        // Adding one for the lower half made an adjacent backward move a no-op.
        // Occupy the hovered card's slot so repeated DragOver events stay stable.
        var targetIndex = _itemsPanel.Controls.GetChildIndex(targetCard);
        var currentIndex = _itemsPanel.Controls.GetChildIndex(draggedCard);
        if (currentIndex != targetIndex)
            _itemsPanel.Controls.SetChildIndex(draggedCard, targetIndex);
    }

    private void Card_DragRequested(ConnectionCardControl card)
    {
        if (!string.IsNullOrWhiteSpace(_searchBox.Text))
            return;

        _draggedCard = card;
        try
        {
            card.DoDragDrop(card, DragDropEffects.Move);
        }
        finally
        {
            if (_draggedCard != null)
            {
                RebuildOrderFromCards();
                SaveOrder();
            }
            _draggedCard = null;
        }
    }

    private void RebuildOrderFromCards()
    {
        _connections.Clear();
        _connections.AddRange(_itemsPanel.Controls
            .OfType<ConnectionCardControl>()
            .Select(card => card.Settings));
        _pinnedHosts.Clear();
        _pinnedHosts.AddRange(_itemsPanel.Controls.OfType<ConnectionCardControl>()
            .Where(card => card.IsPinned).Select(card => card.Settings.Hostname!)
            .Where(host => !string.IsNullOrWhiteSpace(host)));
    }

    private void SaveOrder() => PersistLayout();

    private void PersistLayout()
    {
        var layout = _readLayout();
        layout.ViewMode = _viewMode.ToString();
        layout.Order = _connections.Select(connection => connection.Hostname ?? string.Empty)
            .Where(host => !string.IsNullOrWhiteSpace(host)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        layout.Pinned = _pinnedHosts.ToList();
        if (!_writeLayout(layout)) ShowWarning("设备视图或排序已更新，但未能保存。请检查数据目录的写入权限。");
    }

    private void Card_PinToggled(ConnectionCardControl card)
    {
        var hostname = card.Settings.Hostname;
        if (string.IsNullOrWhiteSpace(hostname)) return;
        var wasPinned = _pinnedHosts.RemoveAll(host => string.Equals(host, hostname, StringComparison.OrdinalIgnoreCase)) > 0;
        if (!wasPinned) _pinnedHosts.Insert(0, hostname);
        card.SetPinned(!wasPinned);
        // Move existing controls, preserving active preview surfaces and focus.
        var ranks = ConnectionLibraryService.ApplyPinnedOrder(_connections, _pinnedHosts)
            .Select((connection, rank) => (Host: connection.Hostname ?? string.Empty, Rank: rank))
            .GroupBy(item => item.Host, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Rank, StringComparer.OrdinalIgnoreCase);
        var cards = _itemsPanel.Controls.OfType<ConnectionCardControl>()
            .OrderBy(item => ranks.GetValueOrDefault(item.Settings.Hostname ?? string.Empty, int.MaxValue)).ToArray();
        _itemsPanel.SuspendLayout();
        try { for (var index = 0; index < cards.Length; index++) _itemsPanel.Controls.SetChildIndex(cards[index], index); }
        finally { _itemsPanel.ResumeLayout(true); }
        SaveOrder();
    }

    private void Card_ConnectClicked(ConnectionCardControl card)
        => ConnectRequested?.Invoke(card.Settings.Clone());

    private void Card_PreviewToggled(ConnectionCardControl card, bool isOpen)
    {
        var key = PreviewKey(card.Settings);
        if (isOpen)
            _openPreviewKeys.Add(key);
        else
            _openPreviewKeys.Remove(key);
        PreviewToggledRequested?.Invoke(card.Settings.Clone(), isOpen);
    }

    private static string PreviewKey(ConnectionSettings settings)
        => $"{settings.Hostname}\n{settings.Domain}\n{settings.Username}";

    private void Card_EditClicked(ConnectionCardControl card)
        => EditRequested?.Invoke(card.Settings.Clone());

    private void Card_DeleteClicked(ConnectionCardControl card)
        => DeleteRequested?.Invoke(card.Settings.Clone());

    private static IEnumerable<ConnectionSettings> ApplySavedOrder(
        IEnumerable<ConnectionSettings> connections,
        IReadOnlyList<string> savedOrder)
    {
        var source = connections.ToList();
        var rank = savedOrder
            .Select((hostname, index) => new { hostname, index })
            .ToDictionary(item => item.hostname, item => item.index, StringComparer.OrdinalIgnoreCase);

        return source
            .OrderBy(connection => rank.TryGetValue(connection.Hostname ?? string.Empty, out var index)
                ? index
                : int.MaxValue)
            .ThenByDescending(connection => connection.LastConnected);
    }

    private static ConnectionLibraryViewMode ParseViewMode(string? value)
        => Enum.TryParse<ConnectionLibraryViewMode>(value, true, out var mode) && Enum.IsDefined(mode)
            ? mode
            : ConnectionLibraryViewMode.Cards;

    private sealed class HeaderTextLabel : Label
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            // Default Label adds font-dependent side bearings; larger titles
            // otherwise appear indented relative to the smaller headings.
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPadding |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

}






