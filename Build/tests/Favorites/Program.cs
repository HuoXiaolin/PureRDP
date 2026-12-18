using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using PureRDP.UI;

internal static class Program
{
    private static readonly Assembly App = typeof(FormSettings).Assembly;
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const int WmHScroll = 0x0114;
    private const int SbLineRight = 1;
    private const int SbLeft = 6;
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SendMessageW(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    private static Type Type(string name) => App.GetType("PureRDP." + name)!;
    private static object New(string name, params object?[] args) => Activator.CreateInstance(Type(name), Members, null, args, null)!;
    private static object Field(object target, string name) => target.GetType().GetField(name, Members)!.GetValue(target)!;
    private static object? Call(object target, string name, params object?[] args) => target.GetType().GetMethod(name, Members)!.Invoke(target, args);
    private static int _checks;
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); _checks++; }
    private static object Device(string title, string address)
    {
        var device = New("Configuration.ConnectionSettings");
        device.GetType().GetProperty("DisplayName")!.SetValue(device, title);
        device.GetType().GetProperty("Hostname")!.SetValue(device, address);
        return device;
    }
    private static Control[] Cards(Control panel) => ((Control)Field(panel, "_itemsPanel")).Controls.Cast<Control>().ToArray();
    private static void ClickView(Control panel, int index)
    {
        var mode = new[] { "Cards", "Horizontal", "List" }[index];
        ((Button)panel.Controls.Find(mode + "ViewButton", true).Single()).PerformClick();
    }
    private static string Host(object card) => (string)card.GetType().GetProperty("Settings")!.GetValue(card)!.GetType().GetProperty("Hostname")!.GetValue(card.GetType().GetProperty("Settings")!.GetValue(card))!;
    private static Button Star(object card) => (Button)Field(card, "_pinButton");
    private static bool Pinned(object card) => (bool)card.GetType().GetProperty("IsPinned", Members)!.GetValue(card)!;
    private static int GoldPixels(Control button)
    {
        using var image = new Bitmap(button.Width, button.Height);
        button.DrawToBitmap(image, button.ClientRectangle);
        var count = 0;
        for (var x = 0; x < image.Width; x++) for (var y = 0; y < image.Height; y++)
        { var pixel = image.GetPixel(x, y); if (pixel.R > 190 && pixel.G > 125 && pixel.G < 225 && pixel.B < 120) count++; }
        return count;
    }
    [STAThread]
    private static void Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var layoutType = Type("Services.ConnectionLibraryLayoutSettings");
        var json = "{\"viewMode\":\"Cards\",\"order\":[],\"autoTileSessions\":true}";
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        Func<object> read = () => JsonSerializer.Deserialize(json, layoutType, options)!;
        var reader = Expression.Lambda(typeof(Func<>).MakeGenericType(layoutType),
            Expression.Convert(Expression.Invoke(Expression.Constant(read)), layoutType)).Compile();
        Func<object, bool> write = value => { json = JsonSerializer.Serialize(value, layoutType, options); return true; };
        var devices = new[] { Device("示例一", "192.0.2.1"), Device("示例二", "192.0.2.2"), Device("示例三", "192.0.2.3") };
        using var host = new Form { ClientSize = new Size(1160, 800), StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false };
        using var panel = (Control)New("UI.ConnectionLibraryPanel", reader, write);
        host.Controls.Add(panel); host.Show(); Application.DoEvents();
        int Px(int logical) => (int)Math.Round(logical * panel.DeviceDpi / 96.0);
        var gridConnections = (IList)Field(panel, "_connections");
        gridConnections.Clear();
        foreach (var device in devices.Append(Device("示例四", "192.0.2.4"))) gridConnections.Add(device);
        host.ClientSize = new Size(Math.Max(1100, Px(990)), Math.Max(680, Px(544)));
        Call(panel, "RenderConnections");
        Application.DoEvents();
        var grid = (FlowLayoutPanel)Field(panel, "_itemsPanel");
        var tiles = Cards(panel);
        Check(tiles.Length == 4 && tiles.GroupBy(tile => tile.Top).Select(row => row.Count()).SequenceEqual(new[] { 2, 2 }),
            $"The four-device console must show two rows of two cards at {panel.DeviceDpi} DPI.");
        Check(!grid.VerticalScroll.Visible && !grid.HorizontalScroll.Visible &&
            tiles.All(tile => grid.ClientRectangle.Contains(tile.Bounds)),
            $"All four cards and their actions must fit the {host.ClientSize} console. Viewport={grid.ClientRectangle}, cards={string.Join(';', tiles.Select(tile => tile.Bounds))}");
        foreach (var row in tiles.GroupBy(tile => tile.Top))
        {
            var first = row.First();
            var last = row.Last();
            Check(first.Left - first.Margin.Left == grid.Padding.Left &&
                last.Right + last.Margin.Right == grid.ClientSize.Width - grid.Padding.Right,
                $"Both card rows must fill the viewport from edge to edge at {panel.DeviceDpi} DPI.");
        }
        Check(tiles.All(tile => tile.Height == Px(152)), "Default cards must be 20% shorter than the previous 190-unit cards.");
        Directory.CreateDirectory(Path.Combine("outputs", "ui-review"));
        using (var screenshot = new Bitmap(host.Width, host.Height))
        {
            host.DrawToBitmap(screenshot, new Rectangle(Point.Empty, host.Size));
            screenshot.Save(Path.Combine("outputs", "ui-review", "FourCompactCards.png"));
        }
        Console.WriteLine($"Four-card console: DPI={panel.DeviceDpi}; client={host.ClientSize}; card={tiles[0].Size}; all four visible.");
        host.ClientSize = new Size(Px(731), Px(544));
        Application.DoEvents();
        var toolbar = panel.Controls.Find("ConsoleToolbar", true).Single();
        Check(toolbar.Controls.Cast<Control>().Select(item => item.Top).Distinct().Count() == 1,
            "The 914px console at 125% must keep all toolbar actions on one row.");
        Check(tiles.GroupBy(tile => tile.Top).Select(row => row.Count()).SequenceEqual(new[] { 2, 2 }) &&
            tiles.All(tile => grid.ClientRectangle.Contains(tile.Bounds)),
            "The narrow four-device console must keep both rows visible after resizing.");
        using (var narrow = new Bitmap(panel.Width, panel.Height))
        {
            panel.DrawToBitmap(narrow, panel.ClientRectangle);
            narrow.Save(Path.Combine("outputs", "ui-review", "NarrowConsole.png"));
        }
        Check(!grid.VerticalScroll.Visible && !grid.HorizontalScroll.Visible,
            $"Resizing must not leave stale scrollbars. Client={grid.ClientSize}, display={grid.DisplayRectangle}");
        host.ClientSize = new Size(1160, 800);
        void Fill(Control target) { var connections = (IList)Field(target, "_connections"); connections.Clear(); foreach (var device in devices) connections.Add(device); Call(target, "RenderConnections"); }
        Fill(panel);
        var original = Cards(panel);
        foreach (var view in new[] { 0, 1, 2 })
        foreach (var viewport in new[] { 420, 900, 914, 1400 })
        {
            ClickView(panel, view);
            host.ClientSize = new Size(viewport, 800);
            Application.DoEvents();
            Call(panel, "UpdateCardSizes");
            Application.DoEvents();
            var flow = (Control)Field(panel, "_itemsPanel");
            var rows = Cards(panel);
            var availableWidth = flow.ClientSize.Width - flow.Padding.Horizontal;
            var columnCount = view == 0 ? (availableWidth >= 3 * Px(360) ? 3 : availableWidth >= 2 * Px(320) ? 2 : 1) : 1;
            var rowIndex = 0;
            foreach (var row in rows)
            {
                var cellWidth = availableWidth / columnCount + (rowIndex++ % columnCount < availableWidth % columnCount ? 1 : 0);
                var expectedWidth = Math.Max(Px(view == 2 ? 560 : 280), cellWidth - row.Margin.Horizontal);
                Check(row.Width == expectedWidth,
                    $"Device must fill the available column or row: view={view}, DPI={panel.DeviceDpi}, expected={expectedWidth}, actual={row.Width}.");
                if (view == 2)
                {
                    if (availableWidth - row.Margin.Horizontal >= Px(560))
                        Check(row.Width + row.Margin.Horizontal == availableWidth,
                            "List must fit the viewport without forcing a 1200px row.");
                    var fields = new[] { "_titleLabel", "_hostLabel", "_metaLabel", "_hintLabel", "_qualityLabel" }
                        .Select(name => (Control)Field(row, name)).ToArray();
                    Check(fields.Select(field => field.Top).Distinct().Count() == 1 && row.Height == Px(48),
                        "List view must retain a compact single-line field baseline.");
                    Check(fields.All(field => field.Height == Px(28)), "List fields must not wrap onto a second row.");
                }
            }
            Check(view == 0 ? rows.GroupBy(row => row.Top).All(group => group.Count() <= columnCount) :
                rows.Select(row => row.Left).Distinct().Count() == 1 &&
                rows.Zip(rows.Skip(1), (a, b) => b.Top >= a.Bottom).All(value => value),
                $"Each device must occupy its own complete row: view={view}, viewport={viewport}, bounds={string.Join(';', rows.Select(row => row.Bounds))}");
            if (view == 0)
            {
                Check(rows.Take(columnCount).Select(row => row.Top).Distinct().Count() == 1,
                    "First card row must contain the expected responsive column count.");
                var last = rows[columnCount - 1];
                Check(last.Right + last.Margin.Right == flow.ClientRectangle.Right - flow.Padding.Right,
                    "A full row of cards must reach the right inner margin.");
            }
            if (view == 2 && viewport == 420)
            {
                var listHeader = (Control)Field(panel, "_listHeader");
                var offset = listHeader.GetType().GetProperty("HorizontalOffset", Members)!;
                var initialLeft = rows[0].Left;
                SendMessageW(flow.Handle, WmHScroll, (IntPtr)SbLineRight, IntPtr.Zero);
                var scrollOffset = rows[0].Left - initialLeft;
                Check(scrollOffset < 0 && (int)offset.GetValue(listHeader)! == scrollOffset,
                    "The list column headings must follow the rows when the viewport scrolls horizontally.");
                SendMessageW(flow.Handle, WmHScroll, (IntPtr)SbLeft, IntPtr.Zero);
                Check(rows[0].Left == initialLeft && (int)offset.GetValue(listHeader)! == 0,
                    "Returning to the left edge must reset the list column headings.");
            }
            Directory.CreateDirectory(Path.Combine("outputs", "ui-review"));
            if (viewport == 1400)
            {
                using var screenshot = new Bitmap(host.Width, host.Height);
                host.DrawToBitmap(screenshot, new Rectangle(Point.Empty, host.Size));
                screenshot.Save(Path.Combine("outputs", "ui-review", $"FullRowView-{view}.png"));
            }
        }
        host.ClientSize = new Size(1160, 800);
        ClickView(panel, 0);
        Application.DoEvents();
        Call(panel, "OnDpiChangedAfterParent", EventArgs.Empty);
        Call(panel, "OnDpiChangedAfterParent", EventArgs.Empty);
        Check((bool)Field(panel, "_dpiRefreshQueued"), "DPI notifications must queue a coalesced final layout pass.");
        Application.DoEvents();
        Check(!(bool)Field(panel, "_dpiRefreshQueued"), "Final DPI layout must complete after child controls finish scaling.");
        Check(Cards(panel).SequenceEqual(original), "DPI recovery must preserve card instances, pin order and previews.");
        var connects = 0;
        panel.GetType().GetEvent("ConnectRequested")!.AddEventHandler(panel, (Action<object>)(_ => connects++));
        Check(original.All(card => !Pinned(card)), "Legacy config without pinned list must stay compatible.");
        Check(GoldPixels(Star(original[1])) == 0, "Unpinned star must be an outline, not yellow.");
        Star(original[1]).PerformClick();
        Check(Host(Cards(panel)[0]) == "192.0.2.2", "Star click must immediately pin device to the top.");
        var pinnedStar = Star(original[1]);
        Check(Pinned(original[1]) && GoldPixels(pinnedStar) > pinnedStar.Width * pinnedStar.Height / 24,
            "Pinned star must be visibly yellow at its current size.");
        Check(Star(original[1]).AccessibleName == "取消置顶", "Pinned state must be accessible.");
        Check(connects == 0, "Star click must not connect.");
        Check(Cards(panel).All(original.Contains), "Pinning must move existing controls instead of recreating previews.");
        using (var saved = JsonDocument.Parse(json)) {
            Check(saved.RootElement.GetProperty("pinned")[0].GetString() == "192.0.2.2", "Pin must be persisted.");
            Check(saved.RootElement.GetProperty("autoTileSessions").GetBoolean(), "Pin persistence must preserve other layout preferences.");
        }
        Star(original[2]).PerformClick();
        Check(Cards(panel).Select(Host).SequenceEqual(new[] { "192.0.2.3", "192.0.2.2", "192.0.2.1" }), "Most recently pinned device comes first.");
        Star(original[1]).PerformClick();
        Check(Cards(panel).Select(Host).SequenceEqual(new[] { "192.0.2.3", "192.0.2.1", "192.0.2.2" }), "Unpin returns device to normal manual order.");
        Check(!Pinned(original[1]) && GoldPixels(Star(original[1])) == 0, "Unpin clears the yellow state.");
        foreach (var index in new[] { 1, 2, 0 }) {
            ClickView(panel, index);
            Check(Cards(panel)[0] == original[2] && Pinned(original[2]), "Pin must persist across view modes.");
            foreach (var card in Cards(panel)) Check(!Star(card).Bounds.IntersectsWith(((Control)Field(card, "_avatarPanel")).Bounds), "Star must not overlap avatar.");
        }
        var search = (TextBox)Field(panel, "_searchBox"); search.Text = "示例二";
        Check(Cards(panel).Length == 1, "Search keeps normal filtering.");
        Star(Cards(panel)[0]).PerformClick(); search.Clear();
        Check(Cards(panel).Select(Host).SequenceEqual(new[] { "192.0.2.2", "192.0.2.3", "192.0.2.1" }), "Pinning a search result retains hidden devices and pin ordering.");
        using var reloaded = (Control)New("UI.ConnectionLibraryPanel", reader, write);
        host.Controls.Clear(); host.Controls.Add(reloaded); Application.DoEvents(); Fill(reloaded);
        Check(Cards(reloaded).Select(Host).SequenceEqual(new[] { "192.0.2.2", "192.0.2.3", "192.0.2.1" }), "Saved pins survive reopening.");
        var replacement = Device("示例二", "192.0.2.22");
        Check((bool)Call(reloaded, "UpdateConnection", replacement, "192.0.2.2")!, "Renamed device updates normally.");
        using (var saved = JsonDocument.Parse(json)) Check(saved.RootElement.GetProperty("pinned")[0].GetString() == "192.0.2.22", "Editing an address migrates its pin.");
        var keyboardCard = Cards(reloaded).Last();
        Check(Star(keyboardCard).Focus(), "Star must be keyboard focusable.");
        Check((bool)Call(keyboardCard, "ProcessCmdKey", new Message(), Keys.Enter)!, "Enter on star must be handled.");
        Check(Pinned(keyboardCard), "Enter on focused star pins the device.");
        Check((bool)Call(keyboardCard, "ProcessCmdKey", new Message(), Keys.Space)!, "Space on star must be handled.");
        Check(!Pinned(keyboardCard), "Space on focused star unpins the device.");
        var items = (Control)Field(reloaded, "_itemsPanel");
        var beforeDrag = Cards(reloaded);
        void DragTo(Control dragged, Control target, int offsetY)
        {
            reloaded.GetType().GetField("_draggedCard", Members)!.SetValue(reloaded, dragged);
            var point = items.PointToScreen(new Point(target.Left + target.Width / 2, target.Top + offsetY));
            Call(reloaded, "MoveDraggedCard", new DragEventArgs(new DataObject(), 0, point.X, point.Y, DragDropEffects.Move, DragDropEffects.Move));
        }
        DragTo(beforeDrag[0], beforeDrag[2], 10);
        Check(Cards(reloaded).SequenceEqual(beforeDrag), "Pinned device cannot be dragged into normal group.");
        DragTo(beforeDrag[2], beforeDrag[0], 10);
        Check(Cards(reloaded).SequenceEqual(beforeDrag), "Normal device cannot be dragged into pinned group.");
        DragTo(beforeDrag[0], beforeDrag[1], beforeDrag[1].Height - 10);
        Check(Cards(reloaded).Take(2).All(Pinned) && !Pinned(Cards(reloaded)[2]), "Dropping after last pinned device must not cross group boundary.");
        Check(Cards(reloaded)[0] == beforeDrag[1], "Pinned devices can still be reordered within their group.");
        Call(reloaded, "RebuildOrderFromCards"); Call(reloaded, "SaveOrder");
        using (var saved = JsonDocument.Parse(json)) Check(saved.RootElement.GetProperty("pinned")[0].GetString() == Host(beforeDrag[1]), "Manual pinned ordering must be persisted.");
        var closedPreviewCard = Cards(reloaded)[0];
        closedPreviewCard.GetType().GetProperty("PreviewEnabled", Members)!.SetValue(closedPreviewCard, true);
        closedPreviewCard.GetType().GetProperty("PreviewOpen", Members)!.SetValue(closedPreviewCard, false);
        Check(((Control)Field(closedPreviewCard, "_titleLabel")).Width >= closedPreviewCard.Width - 226, "Closed preview must leave room for the title beside the star.");
        var reloadedSearch = (TextBox)Field(reloaded, "_searchBox"); reloadedSearch.Text = "示例一";
        Call(reloaded, "UpdateConnection", Device("示例二", "192.0.2.222"), "192.0.2.22");
        using (var saved = JsonDocument.Parse(json)) Check(saved.RootElement.GetProperty("pinned").EnumerateArray().Any(item => item.GetString() == "192.0.2.222"), "Renaming a filtered-out device must also persist its pin.");
        reloadedSearch.Clear();
        foreach (var card in Cards(reloaded).Where(Pinned).ToArray()) Star(card).PerformClick();
        foreach (var index in new[] { 0, 1, 2 })
        {
            ClickView(reloaded, index);
            Application.DoEvents();
            void MoveThroughEvents(Control dragged, Control target, bool dropOnly = false)
            {
                var before = Cards(reloaded);
                var expected = before.ToList();
                var targetIndex = expected.IndexOf(target);
                expected.Remove(dragged); expected.Insert(targetIndex, dragged);
                reloaded.GetType().GetField("_draggedCard", Members)!.SetValue(reloaded, dragged);
                var point = items.PointToScreen(new Point(target.Left + target.Width / 2, target.Bottom - 12));
                var args = new DragEventArgs(new DataObject(dragged), 0, point.X, point.Y, DragDropEffects.Move, DragDropEffects.None);
                Call(reloaded, "ItemsPanel_DragEnter", items, args);
                Check(args.Effect == DragDropEffects.Move, "Drag must be accepted in view " + index);
                if (!dropOnly)
                {
                    Call(reloaded, "ItemsPanel_DragOver", items, args);
                    Check(Cards(reloaded).SequenceEqual(expected), "Dragging onto lower half must reorder in view " + index);
                    Call(reloaded, "ItemsPanel_DragOver", items, args);
                    Check(Cards(reloaded).SequenceEqual(expected), "Repeated hover must not undo a reorder in view " + index);
                }
                Call(reloaded, "ItemsPanel_DragDrop", items, args);
                Check(Cards(reloaded).SequenceEqual(expected), "Drop must use the final pointer position in view " + index);
                Check(Cards(reloaded).All(before.Contains), "Dragging must reuse cards and previews.");
                using var saved = JsonDocument.Parse(json);
                Check(saved.RootElement.GetProperty("order").EnumerateArray().Select(item => item.GetString()).SequenceEqual(Cards(reloaded).Select(Host)), "Drop must persist the displayed order.");
                Call(reloaded, "RenderConnections");
                Check(Cards(reloaded).Select(Host).SequenceEqual(expected.Select(Host)), "Render must retain the dragged order.");
            }
            var current = Cards(reloaded);
            MoveThroughEvents(current[1], current[0]);
            current = Cards(reloaded);
            MoveThroughEvents(current[0], current[^1]);
            current = Cards(reloaded);
            MoveThroughEvents(current[^1], current[0]);
            current = Cards(reloaded);
            MoveThroughEvents(current[^1], current[0], dropOnly: true);
        }
        Check(connects == 0, "Favorite and mode operations never request a connection.");
        Console.WriteLine($"PASS: {_checks} favorite checks; persistence uses in-memory JSON only, no user settings saved or RDP login.");
    }
}
