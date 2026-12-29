using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using PureRDP.UI;

internal static class Program
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static int _checks;
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetCapture();
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr window, out uint color, out byte alpha, out uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    private static IntPtr Packed(Point point) => (IntPtr)unchecked((int)((uint)(ushort)point.X | ((uint)(ushort)point.Y << 16)));

    private static object Field(object target, string name) => target.GetType().GetField(name, Members)!.GetValue(target)!;
    private static object Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, Members)!.Invoke(target, args)!;
    private static void Check(bool value, string message)
    {
        if (!value)
        {
            Directory.CreateDirectory(Path.Combine("outputs", "ci-tests"));
            File.WriteAllText(Path.Combine("outputs", "ci-tests", "window-assertion-failure.txt"), message);
            throw new InvalidOperationException(message);
        }
        _checks++;
    }
    private static void Pump()
    {
        for (var index = 0; index < 12; index++) { Application.DoEvents(); Thread.Sleep(10); }
    }
    private static FormRdpClient Window(FormRdpClient? manager)
    {
        var type = typeof(FormRdpClient);
        var window = (FormRdpClient)Activator.CreateInstance(type, Members, null,
            new object?[] { Array.Empty<string>(), true, manager }, null)!;
        var profile = Field(window, "_appSettings").GetType().GetProperty("Connection")!.GetValue(Field(window, "_appSettings"))!;
        // These scenarios exercise freely sized windows; maximize startup is
        // covered separately and must not depend on the product default.
        profile.GetType().GetProperty("AutoMaximizeWindow")!.SetValue(profile, false);
        // Exercise real HWND transitions without login, user settings writes,
        // tray startup, shortcut registration or any remote network session.
        var shown = type.GetMethod("FormRdpClient_Shown", Members)!;
        window.Shown -= (EventHandler)shown.CreateDelegate(typeof(EventHandler), window);
        var closing = type.GetMethod("FormRdpClient_FormClosing", Members)!;
        window.FormClosing -= (FormClosingEventHandler)closing.CreateDelegate(typeof(FormClosingEventHandler), window);
        window.StartPosition = FormStartPosition.Manual;
        window.Location = new Point(SystemInformation.VirtualScreen.Right + 4096, 100);
        window.Size = new Size(800, 600);
        window.ShowInTaskbar = false;
        return window;
    }

    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        if (args.Contains("--display-sizing"))
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            TestDynamicViewportTransitions();
            TestPreLoginViewport();
            TestConnectionViewportStability();
            TestSessionFrameTransition();
            Console.WriteLine($"PASS: {_checks} per-monitor display checks; disconnected native controls, no RDP login.");
            return;
        }
        var failureFile = Path.Combine("outputs", "ci-tests", "window-assertion-failure.txt");
        if (File.Exists(failureFile)) File.Delete(failureFile);
        TestSilentStartupVisibility();
        TestProxyConsoleTitle();
        TestExternalWindowIsolation();
        TestDynamicViewportTransitions();
        TestPreLoginViewport();
        TestConnectionViewportStability();
        TestSessionFrameTransition();
        TestHiddenControlBar();
        TestFullscreenRestoreCanvas();
        TestRoutingPacket();
        using var manager = Window(null);
        _ = manager.Handle;
        using var first = Window(manager);
        using var second = Window(manager);
        ((IList)Field(manager, "_sessionWindows")).Add(first);
        ((IList)Field(manager, "_sessionWindows")).Add(second);
        first.Show(); second.Show(); Pump();
        Call(first, "SetRemoteConnectionChrome", true);
        Call(second, "SetRemoteConnectionChrome", true);
        // Exercise the corner overlay's native mouse-down entry, not only
        // the innermost proportional-size calculation.
        var grips = (Array)Field(first, "_cornerGrips");
        Check(grips.Length == 2, "Only bottom-left and bottom-right resize controls may exist.");
        var bottomRight = grips.GetValue(1)!;
        // Unlike sending WM_LBUTTONDOWN directly, native point discovery
        // proves that Windows can actually route a physical corner click.
        var hitTestBounds = first.Bounds;
        second.Hide();
        first.Bounds = new Rectangle(Screen.PrimaryScreen!.WorkingArea.Location + new Size(40, 40), new Size(640, 480));
        first.Activate();
        Call(first, "PositionWindowChrome");
        Pump();
        var visibleGrip = (Control)bottomRight;
        Check(first.Region != null && !first.Region.IsVisible(0, 0) && first.Region.IsVisible(16, 1),
            "Connected windows must have a default 16-pixel rounded clipping region.");
        var originalRoundedRegion = first.Region;
        Call(first, "PositionWindowChrome");
        Check(ReferenceEquals(first.Region, originalRoundedRegion), "Unchanged geometry must reuse its region without repeated GDI allocations.");
        typeof(FormRdpClient).GetField("_roundedConnectionCorners", Members)!.SetValue(first, false);
        Call(first, "PositionWindowChrome");
        Check(first.Region == null, "Turning rounded corners off must restore rectangular geometry.");
        typeof(FormRdpClient).GetField("_roundedConnectionCorners", Members)!.SetValue(first, true);
        Call(first, "PositionWindowChrome");
        Check(visibleGrip.Size == new Size(5, 5), "Resize corner must be approximately one third of its previous dimensions.");
        TestHoverTransitions(first, manager);
        using (var cornerSurface = (Bitmap)Call(visibleGrip, "CreateSurfaceBitmap"))
            Check(cornerSurface.GetPixel(0, 0).A is > 0 and <= 32, "Resize corner must be nearly transparent but retain native input.");
        var nativePoint = visibleGrip.PointToScreen(new Point(2, 2));
        var nativeTarget = WindowFromPoint(nativePoint);
        Console.WriteLine($"Corner routing: grip={visibleGrip.Handle} target={nativeTarget} targetControl={Control.FromHandle(nativeTarget)?.GetType().Name} visible={visibleGrip.Visible} enabled={visibleGrip.Enabled} composition={visibleGrip.GetType().GetProperty("LastCompositionError", Members)!.GetValue(visibleGrip)} bounds={visibleGrip.Bounds}");
        Check(nativeTarget == visibleGrip.Handle, "A real bottom-right click must hit the resize grip, not the RDP surface or another window.");
        Check(first.Region != null && !first.Region.IsVisible(first.Width - 2, first.Height - 2),
            "The corner overlay must remain hittable even outside the clipped host region.");
        foreach (Control corner in grips)
            Check(WindowFromPoint(corner.PointToScreen(new Point(2, 2))) == corner.Handle,
                "Both bottom corner overlays must remain real native hit targets with rounded host corners.");
        foreach (var localPoint in new[] { new Point(1, 1), new Point(3, 3) })
            Check(WindowFromPoint(visibleGrip.PointToScreen(localPoint)) == visibleGrip.Handle,
                "Resize target must remain hittable away from its center.");
        var routedBefore = first.Bounds;
        SendMessage(nativeTarget, 0x0201, (IntPtr)1, Packed(new Point(2, 2)));
        var routedMove = first.PointToClient(new Point(nativePoint.X + 80, nativePoint.Y + 60));
        SendMessage(first.Handle, 0x0200, (IntPtr)1, Packed(routedMove));
        SendMessage(first.Handle, 0x0202, IntPtr.Zero, Packed(routedMove));
        Check(first.Width > routedBefore.Width && GetCapture() != first.Handle,
            "Point-discovered corner must drive a complete resize and release capture.");
        TestFreeResizeAndMemory(first, (Control)grips.GetValue(0)!, visibleGrip);
        first.Bounds = hitTestBounds;
        second.Show();
        Pump();
        TestCollapsedRail();
        var resizeBefore = first.Bounds;
        var gripDownPoint = ((Control)bottomRight).PointToScreen(new Point(2, 2));
        Call(bottomRight, "WndProc", Message.Create(((Control)bottomRight).Handle, 0x0201,
            (IntPtr)1, Packed(new Point(2, 2))));
        Check((int)Field(first, "_pendingResizeHitTest") == 17,
            "Bottom-right overlay mouse-down must arm resizing.");
        var origin = (Point)Field(first, "_manualResizeStartCursor");
        Check(origin == gripDownPoint,
            "Resize origin must use the grip mouse message, not a stale global pointer.");
        var resizePoint = first.PointToClient(new Point(origin.X + 100, origin.Y + 75));
        SendMessage(first.Handle, 0x0200, (IntPtr)1, Packed(resizePoint));
        Check(first.Width > resizeBefore.Width && first.Height > resizeBefore.Height,
            "Captured native mouse-move must grow the host without sampling the global pointer.");
        Check(GetCapture() == first.Handle, "Host must retain capture during the resize.");
        SendMessage(first.Handle, 0x0202, IntPtr.Zero, Packed(resizePoint));
        Check((int)Field(first, "_pendingResizeHitTest") == 1 && (int)Field(first, "_manualResizeHitTest") == 1 &&
            GetCapture() != first.Handle && !(bool)Field(Field(first, "_rdpService"), "_interactiveResize"),
            "Native mouse-up must end pending/active resize, release capture and resume display updates.");
        var gripControl = (Control)bottomRight;
        Check(SendMessage(gripControl.Handle, 0x0084, IntPtr.Zero, Packed(gripControl.PointToScreen(new Point(2, 2)))) == (IntPtr)1,
            "Corner must remain client input, not enter a competing system sizing loop.");
        Check(SendMessage(first.Handle, 0x0084, IntPtr.Zero,
            Packed(first.PointToScreen(new Point(first.ClientSize.Width - 2, first.ClientSize.Height - 2)))) == (IntPtr)1,
            "Borderless host must leave resizing to the custom message path.");
        // A release dispatched to a nested ActiveX HWND must finish the same
        // gesture before the edge hit-test/padding early returns can swallow it.
        var filterType = typeof(FormRdpClient).Assembly.GetType("PureRDP.UI.Services.RemoteResizeInputFilter")!;
        using (var filter = (IDisposable)Activator.CreateInstance(filterType, Members, null, new object[] { first }, null)!)
        {
            var resizeCanvas = (Control)Field(first, "panelRdp");
            SendMessage(gripControl.Handle, 0x0201, (IntPtr)1, Packed(new Point(2, 2)));
            var downOrigin = (Point)Field(first, "_manualResizeStartCursor");
            var queuedMove = Message.Create(resizeCanvas.Handle, 0x0200, (IntPtr)1,
                Packed(resizeCanvas.PointToClient(new Point(downOrigin.X + 130, downOrigin.Y + 90))));
            Check((bool)Call(filter, "PreFilterMessage", queuedMove), "Child mouse-move must use the active gesture before edge filtering.");
            var queuedUp = Message.Create(resizeCanvas.Handle, 0x0202, IntPtr.Zero, queuedMove.LParam);
            Check((bool)Call(filter, "PreFilterMessage", queuedUp) && GetCapture() != first.Handle,
                "Child mouse-up must be consumed and release host capture.");
        }
        first.Bounds = resizeBefore;
        var moveOrigin = first.PointToScreen(new Point(120, 100));
        Check((bool)Call(first, "BeginRemoteWindowMove", moveOrigin), "Windowed host must allow movement.");
        Call(first, "UpdateRemoteWindowMove", new Point(moveOrigin.X + 80, moveOrigin.Y + 45));
        Check(first.Location == new Point(resizeBefore.X + 80, resizeBefore.Y + 45) && first.Size == resizeBefore.Size,
            "Moving must preserve the normal window size.");
        Call(first, "EndRemoteWindowMove");
        Check(!(bool)Field(first, "_windowMoveActive") && !(bool)Field(first, "_windowMovePending"),
            "Move completion must clear all capture state.");
        first.Bounds = resizeBefore;
        var strip = (Control)Field(first, "_glassChromeStrip");
        Call(strip, "Expand");
        var padding = new Point(1, strip.ClientSize.Height / 2);
        Check(strip.Region!.IsVisible(padding), "Padding must not expose a nested native edge.");
        Check(SendMessage(strip.Handle, 0x0084, IntPtr.Zero, Packed(strip.PointToScreen(padding))) == (IntPtr)1,
            "Padding must be inert client input, not HTTRANSPARENT or caption input.");
        foreach (var mouseMessage in new[] { 0x0201, 0x0202, 0x0203, 0x0202, 0x0204, 0x0205 })
            SendMessage(strip.Handle, mouseMessage, IntPtr.Zero, Packed(padding));
        Check(!strip.Capture && GetCapture() == IntPtr.Zero &&
            !(bool)Field(first, "_windowMovePending") && (int)Field(first, "_pendingResizeHitTest") == 1,
            "Blank clicks/double clicks must not capture or arm a gesture.");
        SendMessage(gripControl.Handle, 0x0201, (IntPtr)1, Packed(new Point(2, 2)));
        SendMessage(first.Handle, 0x001F, IntPtr.Zero, IntPtr.Zero);
        Check(GetCapture() != first.Handle && (int)Field(first, "_pendingResizeHitTest") == 1,
            "Cancel mode must safely end a corner click without movement.");
        var dragArea = (Rectangle)strip.GetType().GetProperty("DragBounds", Members)!.GetValue(strip)!;
        var dragPoint = new Point(dragArea.Left + 2, dragArea.Top + 2);
        Check((bool)Call(strip, "IsInteractivePoint", strip.PointToScreen(dragPoint)), "Drag handle must be hit-testable.");
        Check((int)Call(strip, "ButtonAt", dragPoint) == -1, "Drag handle must not overlap a control button.");
        Call(strip, "WndProc", Message.Create(strip.Handle, 0x0201, (IntPtr)1,
            (IntPtr)((dragPoint.Y << 16) | dragPoint.X)));
        Check((bool)Field(first, "_windowMovePending"), "Control-bar drag handle must arm only movement.");
        Call(first, "EndRemoteWindowMove");
        Call(strip, "WndProc", Message.Create(strip.Handle, 0x0203, (IntPtr)1,
            (IntPtr)((dragPoint.Y << 16) | dragPoint.X)));
        Check(!(bool)Field(first, "_windowMovePending") && first.Bounds == resizeBefore,
            "Double-clicking the drag handle must not maximize, restore or enter fullscreen.");
        var moveCanvas = (Control)Field(first, "panelRdp");
        var input = Message.Create(moveCanvas.Handle, 0x0201, (IntPtr)1, (IntPtr)((100 << 16) | 120));
        Check(!(bool)Call(first, "TryHandleWindowMoveInput", input), "Remote clicks must not initiate movement with any modifiers.");
        Check(!(bool)Field(first, "_windowMovePending"), "Only the nine-dot overlay may initiate movement.");
        Call(first, "EndRemoteWindowMove");
        first.WindowState = FormWindowState.Maximized; Pump();
        moveOrigin = first.PointToScreen(new Point(200, 40));
        Call(first, "BeginRemoteWindowMove", moveOrigin);
        Call(first, "UpdateRemoteWindowMove", new Point(moveOrigin.X + 70, moveOrigin.Y + 50));
        Check(first.WindowState == FormWindowState.Normal, "Dragging a maximized window must restore it.");
        var restoredMoveBounds = first.Bounds;
        Call(first, "UpdateRemoteWindowMove", new Point(moveOrigin.X + 90, moveOrigin.Y + 65));
        Check(first.Location == new Point(restoredMoveBounds.X + 20, restoredMoveBounds.Y + 15),
            "Movement must continue smoothly after restoring a maximized window.");
        Call(first, "EndRemoteWindowMove");
        first.Bounds = resizeBefore;
        Call(first, "BeginRemoteWindowMove", first.PointToScreen(new Point(100, 60)));
        Check((bool)Call(first, "ProcessCmdKey", new Message(), Keys.Escape), "Escape must cancel an active move.");
        Check(!(bool)Field(first, "_windowMovePending"), "Escape must leave no pending move.");
        for (var buttonIndex = 0; buttonIndex < 4; buttonIndex++)
        {
            var buttonArea = (Rectangle)Call(strip, "ButtonBounds", buttonIndex);
            Check(!buttonArea.IntersectsWith(dragArea), "Move handle must not overlap any existing toolbar button.");
        }
        typeof(FormRdpClient).GetField("_autoTileSessions", Members)!.SetValue(manager, true);
        Call(manager, "ArrangeSessions"); Pump();
        var gridFirst = first.Bounds;
        var gridSecond = second.Bounds;
        moveOrigin = first.PointToScreen(new Point(100, 60));
        Call(first, "BeginRemoteWindowMove", moveOrigin);
        Call(first, "UpdateRemoteWindowMove", new Point(moveOrigin.X + 30, moveOrigin.Y + 25));
        Call(first, "EndRemoteWindowMove"); Pump();
        Check(first.Location == new Point(gridFirst.X + 30, gridFirst.Y + 25) && second.Bounds == gridSecond,
            "Grid dragging must move only the selected session, never its siblings.");
        typeof(FormRdpClient).GetField("_autoTileSessions", Members)!.SetValue(manager, false);
        Call(manager, "ArrangeSessions");
        var moveService = Field(first, "_rdpService");
        Call(moveService, "SetFullScreen", true, true); Pump();
        var fullscreenBoundsForMove = first.Bounds;
        Check(!(bool)Call(first, "BeginRemoteWindowMove", first.Location), "True fullscreen must reject movement.");
        Check(!(bool)Call(first, "TryHandleWindowMoveInput", input),
            "True fullscreen mouse input must not be consumed.");
        Call(first, "UpdateRemoteWindowMove", new Point(first.Left + 120, first.Top + 60));
        Check(first.Bounds == fullscreenBoundsForMove && (bool)moveService.GetType().GetProperty("FullScreen")!.GetValue(moveService)!,
            "Move attempts must not alter fullscreen size or state.");
        Call(moveService, "SetFullScreen", false, true);
        first.Bounds = resizeBefore;
        // A completion callback must not unhide a hidden connection window or
        // canvas if there was no matching redraw suspension in this transition.
        second.Hide();
        Call(manager, "EndBulkWindowStateTransition"); Pump();
        Check(!IsWindowVisible(second.Handle), "Unpaired redraw resume unexpectedly makes a hidden connection window visible.");
        second.Show(); Pump();
        // The shell can restore a connection without going through our toggle.
        // The remembered "all minimized" flag then disagrees with the HWNDs.
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        first.WindowState = FormWindowState.Normal;
        second.WindowState = FormWindowState.Normal; Pump();
        Check(!(bool)Field(Field(first, "_rdpService"), "_displayUpdatesSuspended") &&
            !(bool)Field(Field(second, "_rdpService"), "_displayUpdatesSuspended"),
            "Taskbar-restored hosts must release the group display suspension before fullscreen changes.");
        Check((bool)Field(manager, "_allSessionsMinimized"), "Repro requires the stale group flag after external restore.");
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Check(IsIconic(first.Handle) && IsIconic(second.Handle), "First command after taskbar restore must minimize, not redundantly restore.");
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Check(!IsIconic(first.Handle) && !IsIconic(second.Handle), "Next command restores the externally restored pair.");

        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        first.WindowState = FormWindowState.Maximized; Pump();
        Check(IsIconic(second.Handle), "Partial external restore must leave the other connection minimized before the command.");
        Check(!(bool)Field(Field(first, "_rdpService"), "_displayUpdatesSuspended"), "Externally restored host must resume display updates.");
        Check((bool)Field(Field(second, "_rdpService"), "_displayUpdatesSuspended"), "Sibling still minimized must retain display suspension.");
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Check(IsIconic(first.Handle) && IsIconic(second.Handle), "Partial taskbar restore must also minimize all on the first command.");
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Check(first.WindowState == FormWindowState.Maximized && second.WindowState == FormWindowState.Normal,
            "Restoring after partial external restore must preserve both visible window states.");
        first.WindowState = FormWindowState.Normal; Pump();
        Call(manager, "ToggleAllSessionMinimize", false);
        first.WindowState = FormWindowState.Normal;
        Check((bool)Field(Field(first, "_rdpService"), "_displayUpdatesSuspended"), "Bulk transition must not resume display prematurely.");
        Pump();
        Check(!(bool)Field(Field(first, "_rdpService"), "_displayUpdatesSuspended"), "A restore before the bulk callback drains must resume after the transaction completes.");
        Check((bool)Field(Field(second, "_rdpService"), "_displayUpdatesSuspended"), "Bulk completion must leave the minimized sibling paused.");
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        var service = Field(first, "_rdpService");
        var normalBounds = first.Bounds;
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        first.WindowState = FormWindowState.Normal; Pump();
        Call(service, "SetFullScreen", true, true); Pump();
        Check(!(bool)Field(service, "_displayUpdatesSuspended"), "True fullscreen after taskbar restore must not inherit minimize suspension.");
        Check(first.Bounds == Screen.FromControl(first).Bounds, "True fullscreen host must cover its entire monitor.");
        Check(!(bool)Field(first, "_fullScreenTransitionInProgress"), "Fullscreen transaction must finish.");
        Call(service, "SetFullScreen", false, true); Pump();
        Check(first.Bounds == normalBounds, "Leaving true fullscreen must retain the original normal bounds.");
        Check(!(bool)Field(service, "_displayUpdatesSuspended"), "Leaving true fullscreen must not leave display updates paused.");
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        // Exercise the exact working-area maximize -> monitor-bounds fullscreen
        // transition, not just entering fullscreen from an ordinary window.
        for (var transition = 0; transition < 10; transition++)
        {
            first.WindowState = FormWindowState.Maximized; Pump();
            var maximizedSize = first.ClientSize;
            var presented = new List<Size>();
            EventHandler record = (_, _) => presented.Add(first.ClientSize);
            first.ClientSizeChanged += record;
            Call(service, "SetFullScreen", true, true); Pump();
            Check(first.WindowState == FormWindowState.Normal && first.Bounds == Screen.FromControl(first).Bounds,
                "Maximized-to-fullscreen must use monitor bounds rather than the taskbar working area.");
            Check(((Panel)Field(first, "panelRdp")).ClientSize == first.ClientSize && !(bool)Field(service, "_displayUpdatesSuspended"),
                "Fullscreen canvas must cover the host with layout updates enabled.");
            var fullscreenSize = first.ClientSize;
            Call(service, "SetFullScreen", false, true); Pump();
            first.ClientSizeChanged -= record;
            Check(first.WindowState == FormWindowState.Maximized && IsZoomed(first.Handle),
                "Fullscreen exit must restore the previous working-area maximized state.");
            Check(presented.All(size => size == maximizedSize || size == fullscreenSize),
                $"Maximize/fullscreen must not present an intermediate normal rectangle: {string.Join(", ", presented)}.");
        }
        first.WindowState = FormWindowState.Normal; Pump();
        for (var iteration = 0; iteration < 5; iteration++)
        {
            Call(manager, "ToggleAllSessionMinimize", false); Pump();
            Check(first.WindowState == FormWindowState.Minimized && IsIconic(first.Handle), "First connection did not minimize.");
            Check(second.WindowState == FormWindowState.Minimized && IsIconic(second.Handle), "Second connection did not minimize.");
            Call(manager, "ToggleAllSessionMinimize", false); Pump();
            Check(first.WindowState == FormWindowState.Normal && !IsIconic(first.Handle), "First connection did not restore its normal window state.");
            Check(second.WindowState == FormWindowState.Normal && !IsIconic(second.Handle), "Second connection did not restore its normal window state.");
        }
        first.WindowState = FormWindowState.Maximized; Pump();
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Check(IsIconic(first.Handle) && IsIconic(second.Handle), "Mixed maximized/normal windows did not minimize together.");
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Check(first.WindowState == FormWindowState.Maximized && IsZoomed(first.Handle), "Maximized window did not retain its state.");
        Check(second.WindowState == FormWindowState.Normal && !IsZoomed(second.Handle), "Normal window was incorrectly maximized.");
        first.WindowState = FormWindowState.Minimized;
        second.WindowState = FormWindowState.Minimized; Pump();
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Check(first.WindowState == FormWindowState.Maximized && IsZoomed(first.Handle), "Taskbar-minimized window did not restore maximized.");
        Check(second.WindowState == FormWindowState.Normal && !IsIconic(second.Handle), "Taskbar-minimized window did not restore normal.");
        first.WindowState = FormWindowState.Normal;
        var fullscreenService = Field(first, "_rdpService");
        typeof(FormRdpClient).GetField("_nonFullScreenBounds", Members)!.SetValue(first, first.Bounds);
        typeof(FormRdpClient).GetField("_nonFullScreenState", Members)!.SetValue(first, FormWindowState.Normal);
        fullscreenService.GetType().GetField("_fullScreen", Members)!.SetValue(fullscreenService, true);
        first.Bounds = Screen.PrimaryScreen!.Bounds;
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        first.WindowState = FormWindowState.Normal; Pump();
        Call(manager, "ToggleAllSessionMinimize", true); Pump();
        Check(IsIconic(first.Handle) && IsIconic(second.Handle), "Queued first command must minimize an externally restored fullscreen host.");
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Check(first.Bounds == Screen.PrimaryScreen.Bounds &&
            (bool)fullscreenService.GetType().GetProperty("FullScreen")!.GetValue(fullscreenService)!,
            "Fullscreen snapshot must remain fullscreen after resynchronized group minimize/restore.");
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Check(IsIconic(first.Handle), "Borderless fullscreen window did not minimize.");
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Check(!IsIconic(first.Handle) && first.Bounds == Screen.PrimaryScreen.Bounds &&
            (bool)fullscreenService.GetType().GetProperty("FullScreen")!.GetValue(fullscreenService)!,
            "Fullscreen window did not restore its original state.");
        for (var iteration = 0; iteration < 3; iteration++)
        {
            Call(manager, "ToggleAllSessionMinimize", false);
            Call(manager, "ToggleAllSessionMinimize", false); Pump();
            Check(!IsIconic(first.Handle) && !IsIconic(second.Handle), "Rapid minimize/restore left a window minimized.");
        }
        var canvas = (Panel)Field(second, "panelRdp");
        canvas.Hide();
        var canvasHandle = canvas.Handle;
        Call(manager, "ToggleAllSessionMinimize", false);
        Call(manager, "ToggleAllSessionMinimize", false); Pump();
        Check(!IsWindowVisible(canvasHandle), "Restoring other windows must leave a previously hidden canvas hidden.");
        Check(IsWindowVisible(first.Handle) && IsWindowVisible(second.Handle), "Both restored hosts must be visible.");
        Console.WriteLine($"PASS: {_checks} minimize/restore checks; real host HWNDs, no RDP login.");
    }

    private static void TestFullscreenRestoreCanvas()
    {
        using var manager = Window(null);
        _ = manager.Handle;
        using var session = Window(manager);
        ((IList)Field(manager, "_sessionWindows")).Add(session);
        session.Show();
        Call(session, "SetRemoteConnectionChrome", true);
        var service = Field(session, "_rdpService");
        Call(service, "CreateRdpControlAndClient");
        try
        {
            var canvas = (Control)Field(session, "panelRdp");
            var activeX = (Control)Field(service, "_rdpControl");
            Call(service, "SetFullScreen", true, true);
            Pump();
            var fullScreenBounds = session.Bounds;
            Check(IsWindowVisible(canvas.Handle) && IsWindowVisible(activeX.Handle),
                "The fullscreen fixture must have a visible native RDP surface.");

            foreach (var groupMinimize in new[] { true, false })
            {
                if (groupMinimize)
                    Call(manager, "ToggleAllSessionMinimize", false);
                else
                    session.WindowState = FormWindowState.Minimized;
                Pump();
                Check(IsIconic(session.Handle), "The fullscreen connection must be minimized before restoring it.");

                Call(manager, "ToggleAllSessionMinimize", false);
                // Check the first visible state before the queued redraw-resume callbacks.
                Check(!IsIconic(session.Handle) && session.Bounds == fullScreenBounds,
                    "The shortcut must restore directly to the fullscreen bounds.");
                Check(IsWindowVisible(canvas.Handle) && IsWindowVisible(activeX.Handle),
                    "The native RDP surface must already be visible when the fullscreen host is restored.");
                Pump();
            }

            Call(service, "SetFullScreen", false, true);
            var windowedBounds = session.Bounds;
            session.WindowState = FormWindowState.Minimized;
            Pump();
            Call(service, "SetFullScreen", true, true);
            Check(!IsIconic(session.Handle) && session.Bounds == fullScreenBounds &&
                IsWindowVisible(canvas.Handle) && IsWindowVisible(activeX.Handle),
                "Entering fullscreen from a minimized window must finish with the native RDP surface visible.");
            Call(service, "SetFullScreen", false, true);
            Check(session.Bounds == windowedBounds, "Exiting fullscreen must restore the original windowed bounds.");
            foreach (var mode in new[] { FormWindowState.Normal, FormWindowState.Maximized })
            {
                session.WindowState = mode;
                Pump();
                var before = session.Bounds;
                Call(manager, "ToggleAllSessionMinimize", false);
                Call(manager, "ToggleAllSessionMinimize", false);
                Check(session.WindowState == mode && session.Bounds == before &&
                    IsWindowVisible(canvas.Handle) && IsWindowVisible(activeX.Handle),
                    $"The first restored {mode} frame must already have its final bounds and a visible native surface.");
                Pump();
            }
        }
        finally
        {
            Call(service, "RemoveRdpControlAndClient");
        }
    }

    private static void TestRoutingPacket()
    {
        // Capture only the first X.224 request on loopback. No server handshake,
        // credentials, remote login or user-provided ticket is involved.
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = $"127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}";
        var historyBefore = LoopbackRdpHistory(endpoint);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var captured = System.Threading.Tasks.Task.Run(async () =>
        {
            using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
            var stream = peer.GetStream();
            var header = new byte[4];
            await stream.ReadExactlyAsync(header, timeout.Token);
            var length = (header[2] << 8) | header[3];
            if (length < 4 || length > 4096) throw new Exception("Invalid loopback TPKT length.");
            var packet = new byte[length];
            header.CopyTo(packet, 0);
            await stream.ReadExactlyAsync(packet.AsMemory(4), timeout.Token);
            // End this transport-only fixture without a server negotiation.
            return packet;
        });
        using var window = Window(null);
        window.Show();
        var service = Field(window, "_rdpService");
        var profile = Field(window, "_appSettings").GetType().GetProperty("Connection")!.GetValue(Field(window, "_appSettings"))!;
        profile.GetType().GetProperty("Hostname")!.SetValue(profile, endpoint);
        profile.GetType().GetProperty("IsTemporaryConnection", Members)!.SetValue(profile, true);
        profile.GetType().GetProperty("EnableBitmapPersistence")!.SetValue(profile, true);
        profile.GetType().GetProperty("LoadBalanceInfo")!.SetValue(profile, "Cookie: msts=purerdp-wire-fixture");
        service.GetType().GetField("_connectionSettings", Members)!.SetValue(service, profile);
        Call(service, "CreateRdpControlAndClient");
        try
        {
            var native = (MSTSCLib.MsRdpClient10NotSafeForScripting)Field(service, "_rdpClient");
            Call(service, "ApplySettingsToRdpClient");
            Check(native.AdvancedSettings9.PublicMode && native.AdvancedSettings9.BitmapPersistence == 0 &&
                !((MSTSCLib.IMsRdpClientNonScriptable4)native).AllowCredentialSaving,
                "Temporary native sessions must disable persistent credential and bitmap caching before Connect.");
            native.Connect();
            while (!captured.IsCompleted && !timeout.IsCancellationRequested) { Application.DoEvents(); Thread.Sleep(10); }
            var bytes = captured.GetAwaiter().GetResult();
            var expected = System.Text.Encoding.ASCII.GetBytes("Cookie: msts=purerdp-wire-fixture \r\n");
            Check(bytes.AsSpan(11).StartsWith(expected), "X.224 must contain exact ASCII routing cookie bytes and CRLF, without UTF-16 nulls.");
            Console.WriteLine("PASS: synthetic routing cookie verified in loopback X.224 packet.");
            if (native.Connected != 0) native.Disconnect();
        }
        finally { Call(service, "RemoveRdpControlAndClient"); }
        Pump();
        Check(historyBefore.SequenceEqual(LoopbackRdpHistory(endpoint)),
            "A temporary transport-only connection must not add or change its Windows client history or username hint.");
        Console.WriteLine("PASS: temporary RDP public mode and unchanged Windows client history after loopback transport.");
    }

    private static string[] LoopbackRdpHistory(string endpoint)
    {
        const string root = @"Software\Microsoft\Terminal Server Client";
        const string host = "127.0.0.1";
        using var history = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(root + @"\Default", writable: false);
        using var servers = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(root + @"\Servers", writable: false);
        var snapshot = new List<string>();
        if (history != null)
        {
            foreach (var name in history.GetValueNames().Where(name => name.StartsWith("MRU", StringComparison.OrdinalIgnoreCase)).Order())
                if (history.GetValue(name) is string value && (value == host || value == endpoint))
                    snapshot.Add($"{name}={value}");
        }
        foreach (var target in new[] { host, endpoint })
        {
            using var server = servers?.OpenSubKey(target, writable: false);
            snapshot.Add($"{server != null}:{server?.GetValue("UsernameHint")}");
        }
        return snapshot.ToArray();
    }

    private static void TestConnectionViewportStability()
    {
        using var window = Window(null);
        window.Show(); Pump();
        var settings = Field(window, "_appSettings");
        var profile = settings.GetType().GetProperty("Connection")!.GetValue(settings)!;
        profile.GetType().GetProperty("AutoResize")!.SetValue(profile, true);
        profile.GetType().GetProperty("PreserveImportedDesktop")!.SetValue(profile, true);
        var service = Field(window, "_rdpService");
        foreach (var maximized in new[] { false, true })
        {
            Call(window, "SetRemoteConnectionChrome", false);
            window.WindowState = maximized ? FormWindowState.Maximized : FormWindowState.Normal;
            if (!maximized) window.ClientSize = new Size(1000, 700);
            Call(window, "PrepareConnectionViewport"); Pump();
            var canvas = (Control)Field(window, "panelRdp");
            var before = canvas.ClientSize;
            var requested = (Size)Call(service, "GetInitialDesktopSize", profile);
            Check(window.FormBorderStyle == FormBorderStyle.None,
                "The first handshake must use the final borderless host, including maximized windows.");
            var visibleSizes = new List<Size>();
            EventHandler recordSize = (_, _) => visibleSizes.Add(canvas.ClientSize);
            canvas.SizeChanged += recordSize;
            Call(window, "RdpService_Connected", window, EventArgs.Empty); Pump();
            canvas.SizeChanged -= recordSize;
            Check(visibleSizes.All(size => size == before),
                $"Connection completion exposed intermediate canvas sizes: {string.Join(", ", visibleSizes)} (expected {before}).");
            Check(canvas.ClientSize == before,
                "Connection completion must not enlarge the viewport by removing a late title bar.");
            Check(Math.Abs(requested.Width - canvas.ClientSize.Width) <= 1 &&
                  Math.Abs(requested.Height - canvas.ClientSize.Height) <= 1,
                "A broker desktop must match the final canvas within even-pixel rounding, without a title-bar-height bottom gap.");
        }
    }

    private static void TestSessionFrameTransition()
    {
        using (var tiled = Window(null))
        {
            var tiledSettings = Field(tiled, "_appSettings");
            var tiledProfile = tiledSettings.GetType().GetProperty("Connection")!.GetValue(tiledSettings)!;
            tiledProfile.GetType().GetProperty("Width")!.SetValue(tiledProfile, 1200);
            tiledProfile.GetType().GetProperty("Height")!.SetValue(tiledProfile, 800);
            Call(tiled, "PrepareSessionWindow", new object[] { null! });
            tiled.ClientSize = new Size(640, 400); // manager assigns the grid slot before Show
            tiled.Show();
            Call(tiled, "PrepareConnectionViewport");
            Call(tiled, "RdpService_Connected", tiled, EventArgs.Empty);
            Check(tiled.ClientSize == new Size(640, 400),
                "Neither negotiation nor connection completion may replay the saved profile size over the visible grid slot.");
        }
        using var session = Window(null);
        var settings = Field(session, "_appSettings");
        var profile = settings.GetType().GetProperty("Connection")!.GetValue(settings)!;
        profile.GetType().GetProperty("AutoMaximizeWindow")!.SetValue(profile, true);
        Call(session, "PrepareSessionWindow", new object[] { null! });
        Check(!session.Visible && session.WindowState == FormWindowState.Maximized &&
            session.FormBorderStyle == FormBorderStyle.None, "Prepare the final window mode before first show.");
        var source = (Panel)Field(session, "panelConnect");
        var transition = (Control)Field(session, "_frameTransition");
        using var marker = new Panel { Dock = DockStyle.Fill, BackColor = Color.SeaGreen };
        source.Controls.Add(marker);
        marker.BringToFront();
        Size firstVisible = Size.Empty;
        session.Shown += (_, _) => firstVisible = session.ClientSize;
        session.Show();
        Pump();
        Check(source.Visible && firstVisible == session.ClientSize && firstVisible == source.ClientSize,
            "The connecting surface must occupy the final maximized client area on its first show.");
        var testPoint = marker.PointToScreen(new Point(marker.Width / 2, marker.Height / 2));
        var inputTarget = WindowFromPoint(testPoint);
        Check(inputTarget == marker.Handle, "The synthetic session surface must receive input before the fade.");
        Call(transition, "Begin", source, true);
        Check(transition.Visible && transition.Bounds == source.Bounds && !transition.CanSelect,
            "A captured client frame must cover exactly the canvas without taking keyboard focus.");
        var frame = (Bitmap)Field(transition, "_frame");
        Check(frame.GetPixel(frame.Width / 2, frame.Height / 2).ToArgb() == marker.BackColor.ToArgb(),
            "The snapshot must contain the synthetic child pixels, not a blank parent surface.");
        Check(GetLayeredWindowAttributes(transition.Handle, out _, out var alpha, out _) && alpha == 255,
            "The first snapshot frame must be opaque.");
        Check(WindowFromPoint(testPoint) == inputTarget, "Pointer input must pass through the visible transition.");
        Call(transition, "Begin", source, true);
        Check(ReferenceEquals(frame, Field(transition, "_frame")), "Overlapping size events must share one frame.");

        var size = source.ClientSize;
        Call(transition, "Reveal");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var sawFade = false;
        while (transition.Visible && watch.ElapsedMilliseconds < 1500)
        {
            Application.DoEvents();
            if (transition.Visible && GetLayeredWindowAttributes(transition.Handle, out _, out alpha, out _))
                sawFade |= alpha is > 0 and < 255;
            Thread.Sleep(5);
        }
        Check(sawFade && !transition.Visible && Field(transition, "_frame") == null && source.ClientSize == size,
            "The mask must fade through intermediate alpha values, release its frame, and preserve the live viewport.");
        marker.BackColor = Color.Black;
        using var edge = new Panel { Location = new Point(2, 0), Size = new Size(12, 64), BackColor = Color.SteelBlue };
        marker.Controls.Add(edge);
        Call(transition, "Begin", source, true);
        Check(transition.Visible && ((Bitmap)Field(transition, "_frame")).GetPixel(5, 5).ToArgb() == edge.BackColor.ToArgb(),
            "An otherwise dark desktop with content at the edge must still yield a usable frame.");
        watch.Restart();
        while (transition.Visible && watch.ElapsedMilliseconds < 1500) { Application.DoEvents(); Thread.Sleep(5); }
        Check(!transition.Visible && Field(transition, "_frame") == null,
            "A server that never acknowledges the new resolution must not leave a frozen overlay.");
        edge.Hide();
        Call(transition, "Begin", source, true);
        Check(!transition.Visible && Field(transition, "_frame") == null,
            "An unprintable black surface must leave the live canvas visible.");
        marker.BackColor = Color.SeaGreen;

        var animate = (bool)transition.GetType().GetProperty("AnimationsEnabled",
            BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        Call(session, "RdpService_Connected", session, EventArgs.Empty);
        Check(transition.Visible == animate && !source.Visible && ((Panel)Field(session, "panelRdp")).Visible,
            "Connecting must reveal the live canvas and honor the Windows animation preference.");
        session.WindowState = FormWindowState.Minimized;
        Check(!transition.Visible && Field(transition, "_frame") == null, "Minimize must release any in-flight snapshot.");
    }

    private static void TestDynamicViewportTransitions()
    {
        // Reproduce the reported 1920x1020 -> 1634x918 -> 1920x1020
        // sequence with native ActiveX geometry, without a network connection.
        using var host = new Form { AutoScaleMode = AutoScaleMode.None, ShowInTaskbar = false };
        using var container = new Panel { Size = new Size(1920, 1020) };
        host.Controls.Add(container);
        host.Show();
        var serviceType = typeof(FormRdpClient).Assembly.GetType("PureRDP.Services.RdpClientService")!;
        var service = Activator.CreateInstance(serviceType, Members, null, new object[] { container }, null)!;
        using var lifetime = (IDisposable)service;
        var settingsType = typeof(FormRdpClient).Assembly.GetType("PureRDP.Configuration.ConnectionSettings")!;
        var settings = Activator.CreateInstance(settingsType)!;
        settingsType.GetProperty("AutoResize")!.SetValue(settings, true);
        settingsType.GetProperty("AutoMaximizeWindow")!.SetValue(settings, false);
        settingsType.GetProperty("ViewScaleFactor")!.SetValue(settings, (uint?)0);
        settingsType.GetProperty("Width")!.SetValue(settings, 1600);
        settingsType.GetProperty("Height")!.SetValue(settings, 900);
        settingsType.GetProperty("Password")!.SetValue(settings, null);
        serviceType.GetField("_connectionSettings", Members)!.SetValue(service, settings);
        Call(service, "CreateRdpControlAndClient");
        try
        {
            var client = (MSTSCLib.MsRdpClient10NotSafeForScripting)Field(service, "_rdpClient");
            var viewport = (Control)Field(service, "_rdpControl");
            var starts = 0;
            var applied = 0;
            EventHandler starting = (_, _) => starts++;
            EventHandler finished = (_, _) => applied++;
            serviceType.GetEvent("DisplayChangeStarting", Members)!.GetAddMethod(true)!.Invoke(service, new object[] { starting });
            serviceType.GetEvent("DisplayChangeApplied", Members)!.GetAddMethod(true)!.Invoke(service, new object[] { finished });
            Console.WriteLine($"Display transition regression: host DPI={host.DeviceDpi}; container DPI={container.DeviceDpi}.");
            void ReportSize(Size desktop)
                => Call(service, "OnRemoteDesktopSizeChange", null!,
                    new AxMSTSCLib.IMsTscAxEvents_OnRemoteDesktopSizeChangeEvent(desktop.Width, desktop.Height));
            void CommitSize(Size desktop)
            {
                client.DesktopWidth = desktop.Width;
                client.DesktopHeight = desktop.Height;
            }
            CommitSize(container.Size);
            serviceType.GetField("_viewDesktop", Members)!.SetValue(service, container.Size);
            Call(service, "RefreshPictureLayout");
            Check(client.AdvancedSettings9.SmartSizing,
                "Fit-to-window must remain enabled at 1:1 so a subsequent native display update cannot restore scrolling/old zoom.");
            foreach (var size in new[]
            {
                new Size(1634, 918), new Size(1920, 1020), new Size(1634, 918),
                new Size(1920, 1080), new Size(1634, 918), new Size(1280, 720),
            })
            {
                container.Size = size;
                var beforeEvent = viewport.Bounds;
                var beforeStart = starts;
                ReportSize(size);
                Check(viewport.Bounds == beforeEvent && starts == beforeStart,
                    "A native size callback must not change the ActiveX bounds before the native event has unwound.");
                CommitSize(size); // native properties settle after event delivery
                Pump();
                Check(starts == beforeStart + 1 && applied == starts,
                    "Each confirmed desktop change must bracket one native refit outside its COM callback.");
                Check(viewport.Bounds == new Rectangle(Point.Empty, size),
                    $"Settled desktop must fill the viewport without retaining the previous rectangle: {size} / {viewport.Bounds}.");
                Check(client.AdvancedSettings9.SmartSizing,
                    "Restore/maximize/fullscreen transitions must never switch back to native scrolling mode.");
                Check((Size)Field(service, "_fittedNativeDesktop") == size,
                    "A confirmed new desktop must apply a native transform for the latest geometry.");
                Check(client.HorizontalScrollBarVisible == 0 && client.VerticalScrollBarVisible == 0,
                    "Fitted native control must not expose scrollbars.");
            }

            foreach (var mode in new[] { "SetTileMode", "SetPreviewMode" })
            {
                Call(service, mode, true);
                Call(service, mode, false);
                Check(client.AdvancedSettings9.SmartSizing && viewport.Size == container.ClientSize,
                    $"Leaving {mode} must retain fitted one-to-one display without restoring native scrolling.");
            }

            // Repeated notifications retain the full, stable viewport.
            var beforeDuplicate = viewport.Bounds;
            var previousFades = starts;
            ReportSize(container.Size);
            Pump();
            Check(viewport.Bounds == beforeDuplicate && client.AdvancedSettings9.SmartSizing && starts == previousFades,
                "Duplicate remote-size events must not disturb the fitted viewport.");

            // Several server notifications in one dispatch must use the last
            // dimensions, even if the window changes again before layout runs.
            ReportSize(new Size(1600, 900));
            ReportSize(new Size(1024, 768));
            CommitSize(new Size(1024, 768));
            container.Size = new Size(800, 600);
            Pump();
            Check(viewport.Bounds == new Rectangle(0, 0, 800, 600) &&
                (Size)Field(service, "_viewDesktop") == new Size(1024, 768),
                "Coalesced native notifications must apply the latest desktop and current container together.");
            var beforePause = viewport.Bounds;
            Call(service, "SetDisplayUpdatesSuspended", true, false);
            ReportSize(new Size(1600, 900));
            CommitSize(new Size(1600, 900));
            Pump();
            Check(viewport.Bounds == beforePause, "A deferred layout must honor minimized/suspended state.");
            Call(service, "SetDisplayUpdatesSuspended", false, true);
            Check(viewport.Size == new Size(800, 450), "Resume must fit the latest full remote desktop, including its bottom edge.");

            container.Size = new Size(1635, 919);
            ReportSize(new Size(1634, 918));
            CommitSize(new Size(1634, 918));
            Pump();
            Check(viewport.Width <= container.ClientSize.Width && viewport.Height <= container.ClientSize.Height &&
                client.AdvancedSettings9.SmartSizing,
                "Odd host dimensions must fit the even desktop without introducing scrollbars or clipping.");
            Check(client.Connected == 0 && !(bool)Field(service, "_loginComplete"),
                "Native geometry regressions must not connect, authenticate or resize a real remote desktop.");

            // A posted callback must not touch a disposed or replacement COM object.
            ReportSize(new Size(640, 480));
            Call(service, "RemoveRdpControlAndClient");
            Call(service, "CreateRdpControlAndClient");
            var replacement = (Control)Field(service, "_rdpControl");
            var replacementBounds = replacement.Bounds;
            Pump();
            Check(replacement.Bounds == replacementBounds, "An old queued layout must not alter a replacement ActiveX instance.");
            ReportSize(new Size(800, 600));
            Pump();
            Check(!(bool)Field(service, "_pictureLayoutQueued") && replacement.Width <= container.Width,
                "Replacing a control must also allow subsequent layout notifications to complete.");
            ReportSize(new Size(640, 480));
        }
        finally { Call(service, "RemoveRdpControlAndClient"); }
        Pump();
        Check(!(bool)Field(service, "_pictureLayoutQueued"), "Removing a control must cancel its pending local display work.");
    }

    private static void TestPreLoginViewport()
    {
        Console.WriteLine("Pre-login regression: creating isolated host.");
        using var window = Window(null);
        window.Show();
        Call(window, "SetRemoteConnectionChrome", true);
        window.ClientSize = new Size(800, 600);
        var service = Field(window, "_rdpService");
        var profile = Field(window, "_appSettings").GetType().GetProperty("Connection")!.GetValue(Field(window, "_appSettings"))!;
        profile.GetType().GetProperty("AutoResize")!.SetValue(profile, true);
        profile.GetType().GetProperty("ViewScaleFactor")!.SetValue(profile, (uint?)0);
        profile.GetType().GetProperty("Password")!.SetValue(profile, null);
        profile.GetType().GetProperty("Width")!.SetValue(profile, 1600);
        profile.GetType().GetProperty("Height")!.SetValue(profile, 900);
        profile.GetType().GetProperty("PreserveImportedDesktop")!.SetValue(profile, true);
        Check((Size)Call(service, "GetInitialDesktopSize", profile) == new Size(800, 600),
            "Dynamic broker connections must initially negotiate the real client pixels instead of stretching an imported resolution.");
        profile.GetType().GetProperty("AutoResize")!.SetValue(profile, false);
        Check((Size)Call(service, "GetInitialDesktopSize", profile) == new Size(1600, 900),
            "Explicit fixed-size broker connections must continue to honor their imported resolution.");
        profile.GetType().GetProperty("AutoResize")!.SetValue(profile, true);
        profile.GetType().GetProperty("PreserveImportedDesktop")!.SetValue(profile, null);
        service.GetType().GetField("_connectionSettings", Members)!.SetValue(service, profile);
        Check((Size)Call(service, "GetInitialDesktopSize", profile) == new Size(800, 600),
            "Dynamic pre-login sizing must use the window even when the profile contains an older desktop resolution.");
        profile.GetType().GetProperty("AutoResize")!.SetValue(profile, false);
        Check((Size)Call(service, "GetInitialDesktopSize", profile) == new Size(1600, 900), "Fixed-resolution profiles must retain their initial desktop size.");
        profile.GetType().GetProperty("AutoResize")!.SetValue(profile, true);
        profile.GetType().GetProperty("ViewScaleFactor")!.SetValue(profile, (uint?)150);
        Check((Size)Call(service, "GetInitialDesktopSize", profile) == new Size(1600, 900), "Fixed picture zoom must retain its remote desktop baseline.");
        profile.GetType().GetProperty("ViewScaleFactor")!.SetValue(profile, (uint?)0);
        foreach (var mode in new[] { "_tileMode", "_previewMode" })
        {
            service.GetType().GetField(mode, Members)!.SetValue(service, true);
            Check((Size)Call(service, "GetInitialDesktopSize", profile) == new Size(1600, 900), "Tiles and previews must retain their configured remote dimensions.");
            service.GetType().GetField(mode, Members)!.SetValue(service, false);
        }
        // Instantiate the real ActiveX without ever calling Connect: this
        // tests the pre-login HWND and scaling properties without credentials,
        // a remote session, native authentication popups or network traffic.
        Console.WriteLine("Pre-login regression: creating disconnected ActiveX.");
        Call(service, "CreateRdpControlAndClient");
        try
        {
        Console.WriteLine("Pre-login regression: configuring local desktop.");
        var client = (MSTSCLib.MsRdpClient10NotSafeForScripting)Field(service, "_rdpClient");
        Call(service, "LayoutPicture", 800u, 600u);
        Check(client.AdvancedSettings9.SmartSizing,
            "A one-to-one viewport must retain native fitting so later size notifications cannot expose scrollbars.");
        Call(service, "LayoutPicture", 1600u, 900u);
        Check(client.AdvancedSettings9.SmartSizing,
            "A mismatched desktop must still fit completely without cropping while resolution is pending or unavailable.");
        Call(service, "LayoutPicture", 800u, 600u);
        Check(client.AdvancedSettings9.SmartSizing,
            "Once the actual desktop reaches the viewport, fitting must remain enabled at a one-to-one ratio.");
        profile.GetType().GetProperty("AlternateShell")!.SetValue(profile, "fixture-remote-startup --ticket=example:token");
        profile.GetType().GetProperty("ShellWorkingDirectory")!.SetValue(profile, "C:\\fixture remote");
        Call(service, "ApplyRemoteStartupSettings");
        Check(client.Connected == 0 && client.SecuredSettings3.StartProgram == "fixture-remote-startup --ticket=example:token" &&
            client.SecuredSettings3.WorkDir == "C:\\fixture remote",
            "Disconnected native ActiveX must receive the remote startup command and working directory without local execution or login.");
        profile.GetType().GetProperty("AlternateShell")!.SetValue(profile, null);
        profile.GetType().GetProperty("ShellWorkingDirectory")!.SetValue(profile, null);
        Call(service, "ApplyRemoteStartupSettings");
        Check(string.IsNullOrEmpty(client.SecuredSettings3.StartProgram) && string.IsNullOrEmpty(client.SecuredSettings3.WorkDir),
            "Reusing a native control for an ordinary session must clear the previous startup payload.");
        var syntheticClear = System.Text.Encoding.Unicode.GetBytes("fixture-native-import-password");
        var syntheticEncrypted = System.Security.Cryptography.ProtectedData.Protect(syntheticClear, null,
            System.Security.Cryptography.DataProtectionScope.CurrentUser);
        try
        {
            profile.GetType().GetProperty("EncryptedPassword51")!.SetValue(profile, Convert.ToHexString(syntheticEncrypted));
            Call(service, "ApplyConnectionPassword");
            Check(client.Connected == 0 && profile.GetType().GetProperty("Password")!.GetValue(profile) == null,
                "Disconnected ActiveX must accept the imported password without a login or plaintext profile mutation.");
            ((MSTSCLib.IMsTscNonScriptable)client).ResetPassword();
        }
        finally
        {
            profile.GetType().GetProperty("EncryptedPassword51")!.SetValue(profile, null);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(syntheticClear);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(syntheticEncrypted);
        }
        var routingProperty = profile.GetType().GetProperty("LoadBalanceInfo")!;
        Check((bool)Call(service, "TryBeginDisplayRequest", 1200u, 800u, 100u), "A new desktop request must be permitted.");
        for (var repeat = 0; repeat < 12; repeat++)
            Check(!(bool)Call(service, "TryBeginDisplayRequest", 1200u, 800u, 100u), "An unacknowledged broker size must not be repeatedly requested.");
        Check((bool)Call(service, "TryBeginDisplayRequest", 1280u, 800u, 100u), "A real user resize must permit a new request.");
        Check((bool)Call(service, "TryBeginDisplayRequest", 1280u, 800u, 125u), "A genuine DPI change must permit a new request.");
        var fixtureCookie = "Cookie: msts=purerdp-fixture-only";
        routingProperty.SetValue(profile, fixtureCookie);
        Call(service, "ApplyRoutingSettings");
        Check(System.Text.Encoding.Unicode.GetBytes(client.AdvancedSettings9.LoadBalanceInfo).SequenceEqual(
            System.Text.Encoding.UTF8.GetBytes(fixtureCookie + " \r\n")),
            "Disconnected ActiveX must receive the imported routing cookie before Connect.");
        routingProperty.SetValue(profile, fixtureCookie + "\r\n");
        Call(service, "ApplyRoutingSettings");
        Check(System.Text.Encoding.Unicode.GetBytes(client.AdvancedSettings9.LoadBalanceInfo).SequenceEqual(
            System.Text.Encoding.UTF8.GetBytes(fixtureCookie + " \r\n")),
            "Routing must not duplicate an existing CRLF terminator.");
        routingProperty.SetValue(profile, null);
        Call(service, "ApplyRoutingSettings");
        Check(string.IsNullOrEmpty(client.AdvancedSettings9.LoadBalanceInfo),
            "Ordinary connections must not inherit an earlier session ticket.");
        client.DesktopWidth = 800;
        client.DesktopHeight = 600;
        service.GetType().GetField("_viewDesktop", Members)!.SetValue(service, new Size(800, 600));
        var viewport = (Control)Field(service, "_rdpControl");
        var container = (Control)Field(service, "_container");
        var canUpscale = (bool)Field(service, "_smartSizingCanUpscale");
        Size Fitted(Size desktop)
        {
            var ratio = Math.Min((double)container.ClientSize.Width / desktop.Width, (double)container.ClientSize.Height / desktop.Height);
            if (!canUpscale) ratio = Math.Min(1, ratio);
            return new Size((int)Math.Floor(desktop.Width * ratio), (int)Math.Floor(desktop.Height * ratio));
        }
        Call(service, "RefreshPictureLayout");
        Console.WriteLine("Pre-login regression: resizing local viewport.");
        Check(client.Connected == 0 && !(bool)Field(service, "_loginComplete"), "Pre-login regression must not connect or authenticate.");
        window.ClientSize = new Size(400, 300);
        Pump();
        Check(viewport.Bounds == new Rectangle(Point.Empty, Fitted(new Size(800, 600))), "Container resizing must update the native viewport before login completes.");
        window.ClientSize = new Size(1200, 900);
        Pump();
        var expectedSize = Fitted(new Size(800, 600));
        Console.WriteLine($"Pre-login upscale: supported={canUpscale}; container={window.ClientSize}; viewport={viewport.Size}; expected={expectedSize}");
        Check(viewport.Size == expectedSize, $"A larger logon viewport must enable native enlargement or use the safe native-size fallback: supported={canUpscale}, host={window.ClientSize}, container={((Control)Field(service, "_container")).ClientSize}, containerBounds={((Control)Field(service, "_container")).Bounds}, desktop={Field(service, "_viewDesktop")}, viewport={viewport.Size}, expected={expectedSize}.");
        Check(client.AdvancedSettings9.SmartSizing, "Pre-login viewport fitting must keep SmartSizing enabled.");
        var timer = (System.Windows.Forms.Timer)Field(service, "_displayTimer");
        Check(!timer.Enabled, "Typing credentials must not start remote resolution/reconnect retries.");
        Call(service, "SetInteractiveResize", true);
        window.ClientSize = new Size(600, 450);
        Pump();
        Check(viewport.Size == Fitted(new Size(800, 600)) && !timer.Enabled, "Interactive pre-login resizing must update locally without negotiation.");
        var pausedSize = viewport.Size;
        Call(service, "SetInteractiveResize", false);
        Call(service, "SetDisplayUpdatesSuspended", true, false);
        window.ClientSize = new Size(400, 300);
        Pump();
        Check(viewport.Size == pausedSize, "Suspended display updates must not repaint an intermediate viewport.");
        Call(service, "SetDisplayUpdatesSuspended", false, true);
        Check(viewport.Size == Fitted(new Size(800, 600)), "Restoring a pre-login host must catch up its local viewport.");
        Call(service, "OnRemoteDesktopSizeChange", null!, new AxMSTSCLib.IMsTscAxEvents_OnRemoteDesktopSizeChangeEvent(1024, 512));
        Pump();
        Check((Size)Field(service, "_viewDesktop") == new Size(1024, 512) && viewport.Size == Fitted(new Size(1024, 512)),
            "Server-reported logon dimensions must replace stale profile aspect ratios after native event dispatch.");
        service.GetType().GetField("_loginComplete", Members)!.SetValue(service, true);
        Call(service, "ContainerSizeChanged", null!, EventArgs.Empty);
        Check(timer.Enabled, "After login, the latest client size must enter normal dynamic-resolution negotiation.");
        timer.Stop();
        service.GetType().GetField("_loginComplete", Members)!.SetValue(service, false);
        Check(client.Connected == 0, "Viewport regressions must never establish or reconnect a real RDP session.");
        Console.WriteLine($"Pre-login native viewport: EnableZoom={canUpscale}; Connected={client.Connected}; password unset.");
        }
        finally
        {
            // No Connect was issued. Do not call Disconnect in teardown for
            // an ActiveX which was only initialized for a local sizing test.
            Call(service, "RemoveRdpControlAndClient");
        }
    }

    private static void TestProxyConsoleTitle()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.rdp");
        try
        {
            File.WriteAllText(path, "full address:s:192.0.2.18:53389\r\n");
            var args = new[] { "--proxy-connection", "--no-auto-connect", path };
            using var console = new FormRdpClient(args);
            // Exercise the normal console Shown and command-relay paths offline.
            ((IDisposable)Field(console, "_availabilityScanner")).Dispose();
            ((NotifyIcon)Field(console, "_trayIcon")).Visible = false;
            console.Show();
            Pump();
            var settings = Field(console, "_appSettings");
            Check((bool)settings.GetType().GetProperty("IsExternalConnection")!.GetValue(settings)! &&
                (string?)settings.GetType().GetProperty("RdpFilePath")!.GetValue(settings) == path,
                "The title check must load the supplied proxy RDP file.");
            Check(console.Text == "PureRDP", $"Unexpected console caption on proxy startup: {console.Text}");

            console.Hide();
            File.WriteAllText(path, "full address:s:192.0.2.19:53389\r\n");
            Call(console, "HandleSingleInstanceCommand", new object[] { args });
            Pump();
            var forwarded = Field(console, "_appSettings");
            var profile = forwarded.GetType().GetProperty("Connection")!.GetValue(forwarded)!;
            Check((string?)profile.GetType().GetProperty("Hostname")!.GetValue(profile) == "192.0.2.19:53389" &&
                console.Visible && console.Text == "PureRDP", "A forwarded proxy file must reopen the console with its application caption.");
        }
        finally { File.Delete(path); }
    }

    private static void TestExternalWindowIsolation()
    {
        using var manager = Window(null);
        using var first = Window(manager);
        using var second = Window(manager);
        var windows = (IList)Field(manager, "_sessionWindows");
        windows.Add(first); windows.Add(second);
        object Profile(FormRdpClient window) => Field(window, "_appSettings").GetType().GetProperty("Connection")!.GetValue(Field(window, "_appSettings"))!;
        void External(FormRdpClient window, bool value) => Field(window, "_appSettings").GetType().GetProperty("IsExternalConnection")!.SetValue(Field(window, "_appSettings"), value);
        foreach (var window in new[] { manager, first, second })
        {
            var profile = Profile(window);
            profile.GetType().GetProperty("Hostname")!.SetValue(profile, "broker.example.invalid:3391");
            profile.GetType().GetProperty("Username")!.SetValue(profile, null);
            External(window, true);
        }
        var firstProfile = Profile(first);
        var secondProfile = Profile(second);
        firstProfile.GetType().GetProperty("LoadBalanceInfo")!.SetValue(firstProfile, "fixture-ticket-a");
        secondProfile.GetType().GetProperty("LoadBalanceInfo")!.SetValue(secondProfile, "fixture-ticket-b");
        var selector = typeof(FormRdpClient).GetMethod("FindReusableSessionWindow", Members)!;
        Check(selector.Invoke(manager, null) == null,
            "A new external request must not reuse an existing broker window even when endpoint and account match.");
        External(manager, false);
        Check(selector.Invoke(manager, null) == null,
            "A saved device must never overwrite an external session sharing the same gateway endpoint.");
        External(first, false);
        Check(ReferenceEquals(selector.Invoke(manager, null), first),
            "Saved-device connections must retain their existing window reuse behavior.");
        var temporary = firstProfile.GetType().GetProperty("IsTemporaryConnection", Members)!;
        temporary.SetValue(Profile(manager), true);
        Check(selector.Invoke(manager, null) == null, "A temporary request must not reuse a persistent session.");
        temporary.SetValue(firstProfile, true);
        Check(ReferenceEquals(selector.Invoke(manager, null), first), "The same temporary session can be activated again.");
        temporary.SetValue(firstProfile, false);
        temporary.SetValue(Profile(manager), false);
        External(first, true); External(manager, true);
        first.Show(); second.Show(); Pump();
        secondProfile.GetType().GetProperty("DisplayName")!.SetValue(secondProfile, "Session B");
        Call(first, "UpdateWindowTitle");
        Call(second, "UpdateWindowTitle");
        Check(first.Text == "broker.example.invalid:3391 - PureRDP" && second.Text == "Session B - PureRDP",
            "Each connection window must display its own device name or endpoint in its caption.");
        Check(first.Handle != second.Handle && IsWindowVisible(first.Handle) && IsWindowVisible(second.Handle),
            "Two external handoffs must own distinct, simultaneously visible native windows.");
        Check((string?)firstProfile.GetType().GetProperty("LoadBalanceInfo")!.GetValue(firstProfile) == "fixture-ticket-a" &&
            (string?)secondProfile.GetType().GetProperty("LoadBalanceInfo")!.GetValue(secondProfile) == "fixture-ticket-b",
            "Selecting a new handoff must leave both session tickets unchanged.");
        first.Close(); Pump();
        Check(!second.IsDisposed && IsWindowVisible(second.Handle) &&
            (string?)secondProfile.GetType().GetProperty("LoadBalanceInfo")!.GetValue(secondProfile) == "fixture-ticket-b",
            "Closing one external window must not close or reconfigure the other.");
        windows.Clear();
    }

    private static void TestSilentStartupVisibility()
    {
        // Use a session test host to avoid constructing the real console's
        // tray/scanner or accessing saved connections. Exercise the exact
        // production SetVisibleCore gate with a real native HWND.
        using var silent = Window(null);
        typeof(FormRdpClient).GetField("_suppressInitialConsoleVisibility", Members)!.SetValue(silent, true);
        var settings = Field(silent, "_appSettings");
        settings.GetType().GetProperty("SilentStartup")!.SetValue(settings, true);
        var visibleFrames = 0;
        var shownEvents = 0;
        silent.VisibleChanged += (_, _) => { if (silent.Visible) visibleFrames++; };
        silent.Shown += (_, _) => shownEvents++;
        _ = silent.Handle;
        Check(!IsWindowVisible(silent.Handle), "Creating the silent instance's HWND must not show it.");
        Call(silent, "SetVisibleCore", true); // Application.Run's initial show
        Pump();
        Check(!silent.Visible && !IsWindowVisible(silent.Handle) && visibleFrames == 0 && shownEvents == 0,
            "Silent startup must never become visible, even for one frame before a queued Hide.");
        Check(!(bool)Field(silent, "_suppressInitialConsoleVisibility"), "Only the initial automatic show may be suppressed.");
        for (var repeat = 0; repeat < 3; repeat++)
            Call(silent, "HandleSingleInstanceCommand", new object[] { new[] { "--silent" } });
        Pump();
        Check(!silent.Visible && visibleFrames == 0, "Repeated silent launches must not wake the existing console.");
        Check(ReferenceEquals(settings, Field(silent, "_appSettings")), "Silent relays must not replace interactive settings.");
        Call(silent, "HandleSingleInstanceCommand", new object[] { Array.Empty<string>() });
        Pump();
        Check(silent.Visible && IsWindowVisible(silent.Handle) && shownEvents == 1,
            "A normal second launch must still explicitly open the hidden console.");
        Pump();
        Check(silent.Visible, "An explicitly opened console must not be hidden by a delayed startup callback.");
        silent.Hide();
        Call(silent, "HandleSingleInstanceCommand", new object[] { new[] { "--silent-startup" } });
        Check(!silent.Visible, "The silent-startup alias must also remain hidden.");
        Call(silent, "ShowManagementWindow");
        Pump();
        Check(silent.Visible, "The tray's open-console path must still work after silent startup.");

        // Also exercise the real framework startup path, not just a direct
        // invocation of the visibility override.
        Exception? failure = null;
        var loopThread = new Thread(() =>
        {
            try
            {
                using var loopHost = Window(null);
                typeof(FormRdpClient).GetField("_suppressInitialConsoleVisibility", Members)!.SetValue(loopHost, true);
                var loopFrames = 0;
                loopHost.VisibleChanged += (_, _) => { if (loopHost.Visible) loopFrames++; };
                using var context = new ApplicationContext(loopHost);
                using var timer = new System.Windows.Forms.Timer { Interval = 30 };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    try
                    {
                        Check(!loopHost.Visible && !IsWindowVisible(loopHost.Handle) && loopFrames == 0,
                            "Actual Application.Run startup must keep the main HWND hidden with zero visible transitions.");
                        Call(loopHost, "ShowManagementWindow");
                        Check(loopHost.Visible && IsWindowVisible(loopHost.Handle) && loopFrames == 1,
                            "Explicit opening must remain available while the hidden application's message loop runs.");
                    }
                    catch (Exception error) { failure = error; }
                    finally { context.ExitThread(); }
                };
                timer.Start();
                Application.Run(context);
            }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        // ExitThread cleans up all windows on its STA. Keep that lifecycle
        // separate from the STA used by the remaining window regressions.
        loopThread.SetApartmentState(ApartmentState.STA);
        loopThread.Start();
        if (!loopThread.Join(TimeSpan.FromSeconds(15))) throw new TimeoutException("Silent startup UI loop did not finish.");
        if (failure != null) throw new InvalidOperationException("Silent Application.Run regression failed.", failure);
    }

    private static void TestFreeResizeAndMemory(FormRdpClient window, Control bottomLeft, Control bottomRight)
    {
        var work = Screen.PrimaryScreen!.WorkingArea;
        var original = new Rectangle(work.Left + 100, work.Top + 40, 640, 480);
        foreach (var delta in new[] { new Point(80, 0), new Point(0, 60), new Point(80, -40) })
        {
            window.Bounds = original;
            var origin = bottomRight.PointToScreen(new Point(2, 2));
            SendMessage(bottomRight.Handle, 0x0201, (IntPtr)1, Packed(new Point(2, 2)));
            var move = Packed(window.PointToClient(origin + new Size(delta)));
            SendMessage(window.Handle, 0x0200, (IntPtr)1, move);
            SendMessage(window.Handle, 0x0202, IntPtr.Zero, move);
            Check(window.Size == original.Size + new Size(delta), "Each resize axis must follow its own mouse delta without aspect locking.");
        }
        window.Bounds = original;
        var leftOrigin = bottomLeft.PointToScreen(new Point(2, 2));
        SendMessage(bottomLeft.Handle, 0x0201, (IntPtr)1, Packed(new Point(2, 2)));
        var leftMove = Packed(window.PointToClient(leftOrigin + new Size(-60, 20)));
        SendMessage(window.Handle, 0x0200, (IntPtr)1, leftMove);
        SendMessage(window.Handle, 0x0202, IntPtr.Zero, Packed(window.PointToClient(leftOrigin + new Size(-60, 20))));
        Check(window.Right == original.Right && window.Size == new Size(700, 500), "Bottom-left free resize must anchor the opposite edge.");
        var rememberedBounds = window.Bounds;
        var saved = Call(window, "CaptureWindowSettings");
        var json = System.Text.Json.JsonSerializer.Serialize(saved, saved.GetType());
        var restoredSettings = System.Text.Json.JsonSerializer.Deserialize(json, saved.GetType())!;
        using var reopened = Window(null);
        var connection = Field(reopened, "_appSettings").GetType().GetProperty("Connection")!.GetValue(Field(reopened, "_appSettings"))!;
        connection.GetType().GetProperty("Width")!.SetValue(connection, 1200);
        connection.GetType().GetProperty("Height")!.SetValue(connection, 800);
        Call(reopened, "ApplyPersistedWindowSettings", restoredSettings);
        Check(reopened.Bounds == rememberedBounds, "JSON-restored manual geometry must take priority over profile dimensions.");
        Call(reopened, "SetRemoteConnectionChrome", true);
        Check(reopened.Bounds == rememberedBounds, "Removing startup window chrome must not shrink the saved geometry.");
        Call(reopened, "ApplyConnectionWindowSize");
        Check(reopened.Bounds == rememberedBounds, "Later profile-size application must preserve the last manual bounds.");
        connection.GetType().GetProperty("AutoMaximizeWindow")!.SetValue(connection, true);
        restoredSettings.GetType().GetProperty("FullScreen")!.SetValue(restoredSettings, true);
        reopened.Show();
        Call(reopened, "ApplyPersistedWindowSettings", restoredSettings);
        Pump();
        Check(reopened.WindowState == FormWindowState.Maximized && IsZoomed(reopened.Handle),
            "Explicit automatic window fill must override remembered manual geometry on startup.");
        Check(!(bool)Field(reopened, "_restoreFullScreenOnConnect") &&
            !(bool)Field(reopened, "_reconnectFullScreen"),
            "Window fill must not restore an old true-fullscreen preference.");
        var maximizedCanvas = reopened.ClientSize;
        Call(reopened, "RdpService_Connected", reopened, EventArgs.Empty);
        Pump();
        Check(reopened.WindowState == FormWindowState.Maximized && IsZoomed(reopened.Handle),
            "Connected chrome must preserve automatic window fill rather than restoring manual bounds.");
        Check(reopened.ClientSize == maximizedCanvas,
            "Connection completion must not apply fixed profile dimensions over automatic window fill.");
        Call(reopened, "GlassChromeStrip_MaximizeRequested", reopened, EventArgs.Empty);
        Pump();
        Check(reopened.WindowState == FormWindowState.Normal && reopened.Size == rememberedBounds.Size,
            "Explicit unmaximize must still recover the remembered manual window size.");
        connection.GetType().GetProperty("AutoMaximizeWindow")!.SetValue(connection, false);
        restoredSettings.GetType().GetProperty("FullScreen")!.SetValue(restoredSettings, false);
        Call(reopened, "ApplyPersistedWindowSettings", restoredSettings);
        Check(reopened.WindowState == FormWindowState.Normal && reopened.Bounds == rememberedBounds,
            "Disabling automatic fill must restore manual geometry on the next startup.");
        var service = Field(window, "_rdpService");
        Call(service, "SetFullScreen", true, true);
        Call(service, "SetFullScreen", false, true);
        Check(window.Bounds == rememberedBounds, "Returning from true fullscreen must preserve the freely adjusted geometry.");
        var options = Field(window, "_appSettings");
        var settings = options.GetType().GetProperty("Window")!.GetValue(options)!;
        foreach (var name in new[] { "ManualWindowX", "ManualWindowY", "ManualWindowWidth", "ManualWindowHeight" })
            settings.GetType().GetProperty(name)!.SetValue(settings, null);
    }

    private static void TestHiddenControlBar()
    {
        using var manager = Window(null);
        using var session = Window(manager);
        var preference = typeof(FormRdpClient).GetField("_globalControlBarPosition", Members)!;
        void ApplyPosition(string value)
        {
            preference.SetValue(manager, Enum.Parse(preference.FieldType, value));
            Call(session, "PositionWindowChrome");
        }

        ApplyPosition("Hidden");
        session.Show();
        Call(session, "SetRemoteConnectionChrome", true);
        var strip = (Form)Field(session, "_glassChromeStrip");
        var grips = (IEnumerable)Field(session, "_cornerGrips");
        Check(!strip.Visible && grips.Cast<Form>().All(grip => grip.Visible),
            "A session started hidden must show no bar while keeping ordinary resize grips.");

        ApplyPosition("Right");
        Check(strip.Visible && IsWindowVisible(strip.Handle) &&
            strip.Right == session.PointToScreen(new Point(session.ClientSize.Width, 0)).X,
            "Changing Hidden to Right must show the existing session's bar at the right edge.");
        var lastHandlePoint = strip.PointToScreen(new Point(strip.Width / 2, strip.Height / 2));
        ApplyPosition("Hidden");
        Check(!IsWindowVisible(strip.Handle) && !(bool)Call(session, "IsToolbarArea", lastHandlePoint),
            "Applying Hidden must immediately remove the live rail and its hit area.");

        var service = Field(session, "_rdpService");
        Call(service, "SetFullScreen", true, true);
        Check(!strip.Visible && grips.Cast<Form>().All(grip => !grip.Visible),
            "True fullscreen must keep the hidden bar off and suppress window resize grips.");
        var settings = Field(session, "_appSettings");
        var profile = settings.GetType().GetProperty("Connection")!.GetValue(settings)!;
        profile.GetType().GetProperty("ControlBarHiddenFullscreen")!.SetValue(profile, true);
        ApplyPosition("Top");
        Check(!strip.Visible, "A device's fullscreen hide preference must still apply with a global edge selected.");
        Call(service, "SetFullScreen", false, true);
        Check(strip.Visible && grips.Cast<Form>().All(grip => grip.Visible),
            "Leaving fullscreen must restore the configured bar and resize grips in the normal window.");
    }

    private static void TestHoverTransitions(FormRdpClient session, FormRdpClient manager)
    {
        var rail = (Form)Field(session, "_glassChromeStrip");
        var preference = typeof(FormRdpClient).GetField("_globalControlBarPosition", Members)!;
        var saved = preference.GetValue(manager);
        var frames = new List<Rectangle>();
        void Track(object? sender, EventArgs e) => frames.Add(rail.Bounds);
        var transient = 0;
        var lostHits = 0;
        var ownerBounds = session.Bounds;
        rail.SizeChanged += Track;
        try
        {
            foreach (var edge in new[] { "Top", "Right", "Bottom", "Left" })
            {
                preference.SetValue(manager, Enum.Parse(preference.FieldType, edge));
                Call(session, "PositionWindowChrome");
                Call(rail, "SetExpanded", false);
                var collapsed = rail.Bounds;
                foreach (var x in new[] { collapsed.Left, collapsed.Right - 1 })
                foreach (var y in new[] { collapsed.Top, collapsed.Bottom - 1 })
                    Check(WindowFromPoint(new Point(x, y)) == rail.Handle,
                        $"A {edge} rail corner must not pass hover to the remote desktop.");
                var focus = GetFocus();
                var active = GetActiveWindow();
                var capture = GetCapture();
                for (var i = 0; i < 12; i++)
                {
                    var local = new Point(rail.Width / 2, rail.Height / 2);
                    var point = rail.PointToScreen(local);
                    frames.Clear();
                    Check(SendMessage(rail.Handle, 0x0020, rail.Handle, Packed(new Point(-2, 0x0200))) == (IntPtr)1,
                        "The rail must handle stale cursor hit codes locally.");
                    SendMessage(rail.Handle, 0x0200, IntPtr.Zero, Packed(local));
                    Check(rail.Bounds.Contains(collapsed) && rail.Bounds != collapsed,
                        $"A pointer move alone must expand the {edge} rail around its original target.");
                    transient += frames.Count(frame => frame != rail.Bounds);
                    if (WindowFromPoint(point) != rail.Handle) lostHits++;
                    SendMessage(rail.Handle, 0x02A3, IntPtr.Zero, IntPtr.Zero); // WM_MOUSELEAVE
                    frames.Clear();
                    Call(rail, "SetExpanded", false);
                    transient += frames.Count(frame => frame != collapsed);
                    if (WindowFromPoint(point) != rail.Handle) lostHits++;
                    Check(rail.Bounds == collapsed && session.Bounds == ownerBounds &&
                        GetFocus() == focus && GetActiveWindow() == active && GetCapture() == capture,
                        "Hover must preserve owner bounds, activation, keyboard focus and pointer capture.");
                }
            }
            Console.WriteLine($"Hover: 48 cycles, misplaced size events={transient}, lost hits={lostHits}");
            Check(transient == 0 && lostHits == 0, "Hover must resize directly at the final anchored location.");
        }
        finally
        {
            rail.SizeChanged -= Track;
            preference.SetValue(manager, saved);
            Call(session, "PositionWindowChrome");
        }
    }

    private static void TestCollapsedRail()
    {
        var stripType = typeof(FormRdpClient).Assembly.GetType("PureRDP.UI.GlassWindowControlStrip")!;
        var positionType = typeof(FormRdpClient).Assembly.GetType("PureRDP.Configuration.Enums.ControlBarPosition")!;
        using var rail = (Form)Activator.CreateInstance(stripType, true)!;
        Check(rail.Size == new Size(44, 12), "Initial top rail must use the chosen medium capsule dimensions.");
        rail.Location = Screen.PrimaryScreen!.WorkingArea.Location + new Size(200, 200);
        rail.Show();
        Check(rail.Size == new Size(44, 12), "First Show must not impose a different top capsule size.");
        var evidence = Path.Combine("outputs", "ui-review");
        Directory.CreateDirectory(evidence);
        using var review = new Bitmap(400, 220);
        using (var graphics = Graphics.FromImage(review))
        {
            graphics.Clear(Color.FromArgb(245, 248, 249));
            using var dark = new SolidBrush(Color.FromArgb(29, 42, 52));
            graphics.FillRectangle(dark, 200, 0, 200, 220);
            for (var position = 0; position < 4; position++)
            {
                Call(rail, "SetPosition", Enum.ToObject(positionType, position));
                var collapsedSize = position < 2 ? new Size(44, 12) : new Size(12, 44);
                Check(rail.Size == collapsedSize, "All orientations must use the same medium capsule dimensions.");
                for (var cycle = 0; cycle < 3; cycle++)
                {
                    Call(rail, "Expand");
                    Call(rail, "SetExpanded", false);
                    Check(rail.Size == collapsedSize, "Triggered collapse must match the initial capsule size without cumulative changes.");
                }
                rail.Hide(); rail.Show();
                Check(rail.Size == collapsedSize, "Showing a hidden rail must not change the collapsed size.");
                using var surface = (Bitmap)Call(rail, "CreateSurfaceBitmap");
                Check(surface.GetPixel(0, 0).A < surface.GetPixel(surface.Width / 2, surface.Height / 2).A,
                    "Capsule corners must be rounded/transparent, not a rectangular backing.");
                Check(surface.GetPixel(surface.Width / 2, surface.Height / 2).A > 96,
                    "Capsule center must be visibly luminous and natively hittable.");
                var point = rail.PointToScreen(new Point(rail.Width / 2, rail.Height / 2));
                Check(WindowFromPoint(point) == rail.Handle, "Collapsed hover target must remain natively hittable on all four orientations.");
                surface.Save(Path.Combine(evidence, $"ControlRail-{position}.png"), System.Drawing.Imaging.ImageFormat.Png);
                graphics.DrawImage(surface, 30 + (position % 2) * 85, 20 + (position / 2) * 95);
                graphics.DrawImage(surface, 230 + (position % 2) * 85, 20 + (position / 2) * 95);
            }
        }
        review.Save(Path.Combine(evidence, "ControlRail-Review.png"), System.Drawing.Imaging.ImageFormat.Png);
        Call(rail, "OnMouseEnter", EventArgs.Empty);
        Check((bool)stripType.GetProperty("IsExpanded")!.GetValue(rail)!, "Hover must still expand the compact capsule.");
        var expandedSize = rail.Size;
        rail.Hide(); rail.Show();
        Check(rail.Size == expandedSize, "Re-showing an expanded toolbar must preserve its buttons and dimensions.");
    }
}
