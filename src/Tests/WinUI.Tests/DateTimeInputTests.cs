// Isolated native checks for the DateTimeInput card. Run with A2UI_CARD=DateTimeInput.
// The subject is the real factory; Column is a named test substitute. Production Text is a sibling.
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

internal static class DateTimeInputTests
{
    private static readonly ComponentFactory Column = new(
        def => def["children"] is JsonArray,
        def => def["children"]!.AsArray().Select(node => node!.GetValue<string>()),
        (_, mount) =>
        {
            var stack = new StackPanel { Orientation = Orientation.Vertical };
            foreach (var child in mount.Children) stack.Children.Add(child.View);
            return stack;
        });

    [CardTest("DateTimeInput")]
    internal static async Task RunAsync(StackPanel panel)
    {
        var fixture = JsonNode.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "DateTimeInput", "card.json")))!;
        Check(fixture["version"]?.GetValue<string>() == "1.0" &&
            fixture["createSurface"]!["surfaceId"]?.GetValue<string>() == "card", "fixture identity");

        using var router = CardHarness.Create(panel, "DateTimeInput", DateTimeInputAdapter.Factory,
            new Dictionary<string, ComponentFactory> { ["Column"] = Column });
        var errors = new List<string>();
        router.VersionedError += errors.Add;
        VersionedSurface? current = null;
        router.VersionedCreated += surface => { current = surface; panel.Children.Add(surface.Root); };
        router.SurfaceDeleted += (_, id) =>
        {
            if (current?.Id == id) { panel.Children.Remove(current.Root); current = null; }
        };
        router.PushFixture(fixture.ToJsonString());
        panel.UpdateLayout();
        await Task.Delay(200);
        panel.UpdateLayout();
        var mounted = current ?? throw new InvalidOperationException("No surface");
        Check(errors.Count == 0, "no mount errors");

        var when = FindWhen(mounted);
        var summary = Descend<TextBlock>(FindText(mounted).View)!;
        var picker = Descend<CalendarDatePicker>(when.View);
        var clock = Descend<TimePicker>(when.View);
        Check(picker != null && clock != null, "both native pickers mounted");
        Check(picker!.Date is { } initial && initial.Year == 2025 && initial.Month == 1 && initial.Day == 1 &&
            clock!.Time == new TimeSpan(8, 0, 0), "initial ISO value parsed");
        Check(ReadWhen(mounted) == "2025-01-01T08:00:00" && summary.Text == "2025-01-01T08:00:00",
            "bound value and dependent Text");
        Check(AutomationProperties.GetName(when.View) == "Reservation date", "explicit automation name");
        Console.WriteLine($"SUBJECT: theme={when.View.ActualTheme} scale={when.View.XamlRoot?.RasterizationScale} " +
            $"view={when.View.GetType().Name} date={picker!.GetType().Name} time={clock!.GetType().Name} " +
            $"automation={AutomationProperties.GetName(when.View)} label={Descend<TextBlock>(when.View)?.Text}");

        var writes = new List<string?>();
        var watch = mounted.Data.Watch("/form/when", () => writes.Add(ReadWhen(mounted)));
        Check(writes.Count == 0, "mount does not write");

        // Fixed viewport for the before/after pair. The surface root includes the subject
        // pickers and the dependent summary Text, so the write-back change is visible.
        mounted.Root.Width = 420;
        mounted.Root.Height = 150;
        mounted.Root.UpdateLayout();
        await CaptureAsync(mounted.Root, "before.png");

        // Deterministic user selection: 2025-01-31 at 09:30, matching the pinned user_input.
        var offset = picker.Date?.Offset ?? TimeSpan.Zero;
        picker.Date = new DateTimeOffset(2025, 1, 31, 0, 0, 0, offset);
        clock.Time = new TimeSpan(9, 30, 0);
        Check(writes.Count == 2 && ReadWhen(mounted) == "2025-01-31T09:30:00" && summary.Text == "2025-01-31T09:30:00",
            "user edit writes ISO once per picker");
        Console.WriteLine($"EVENT: expected model 2025-01-31T09:30:00 observed {ReadWhen(mounted)} writes={writes.Count}");
        mounted.Root.UpdateLayout();
        await CaptureAsync(mounted.Root, "after.png");

        // Offset values keep their offset. Model application never writes back.
        router.Push("""{"version":"1.0","updateDataModel":{"surfaceId":"card","path":"/form/when","value":"2026-05-15T19:30:00Z"}}""");
        Check(ReadWhen(mounted) == "2026-05-15T19:30:00Z" && writes.Count == 3, "offset value kept without feedback");
        var reloaded = FindWhen(mounted);
        Check(Descend<CalendarDatePicker>(reloaded.View)!.Date is { } utc &&
            utc.ToUniversalTime() == new DateTimeOffset(2026, 5, 15, 19, 30, 0, TimeSpan.Zero) &&
            Descend<TimePicker>(reloaded.View)!.Time == new TimeSpan(19, 30, 0), "no time zone drift");
        Console.WriteLine("EVENT: model update to 2026-05-15T19:30:00Z produced no picker write");

        foreach (var zone in new[] { "+05:30", "-03:30" })
        {
            var previous = writes.Count;
            Check(mounted.Data.Write("/form/when", "2026-05-15T12:00:00" + zone), "offset model update");
            var activeClock = Descend<TimePicker>(FindWhen(mounted).View)!;
            activeClock.Time = new TimeSpan(12, 30, 0);
            Console.WriteLine($"OFFSET {zone}: picker={picker.Date:o} model={ReadWhen(mounted)} writes={writes.Count - previous}");
            Check(ReadWhen(mounted) == "2026-05-15T12:30:00" + zone && writes.Count == previous + 2,
                "editing the time retains the signed offset without feedback");
        }

        // Date-only variant, mirroring divider_and_slider_datetime_render with dynamic bounds.
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"card","components":[{"id":"when_input","component":"DateTimeInput","label":"Schedule","enableDate":true,"enableTime":false,"min":"2025-01-01","max":{"@path":"/form/latest"},"value":{"@path":"/form/when"}}]}}""");
        await SettleAsync(panel);
        var dateOnly = FindWhen(mounted);
        Check(Descend<TimePicker>(dateOnly.View) == null, "time picker removed");
        var dateControl = Descend<CalendarDatePicker>(dateOnly.View)!;
        Check(dateControl.Date is { } schedule && schedule.Year == 2026 && schedule.Month == 5 && schedule.Day == 15,
            "date-only value parsed");
        Check(dateControl.MinDate.Year == 2025 && dateControl.MinDate.Month == 1 && dateControl.MinDate.Day == 1,
            "literal min bound applied");
        Check(mounted.Data.Write("/form/latest", "2027-12-31") &&
            dateControl.MaxDate.Year == 2027 && dateControl.MaxDate.Month == 12 && dateControl.MaxDate.Day == 31,
            "dynamic max bound rebinds");
        dateControl.Date = new DateTimeOffset(2025, 7, 4, 0, 0, 0,
            TimeZoneInfo.Local.GetUtcOffset(new DateOnly(2025, 7, 4).ToDateTime(TimeOnly.MinValue)));
        Check(ReadWhen(mounted) == "2025-07-04", "date-only ISO output");
        Console.WriteLine("EVENT: date-only edit wrote 2025-07-04");

        // Time-only literal value: parsed into the picker, never written back.
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"card","components":[{"id":"when_input","component":"DateTimeInput","label":"Alarm","enableDate":false,"enableTime":true,"value":"14:30:00"}]}}""");
        await SettleAsync(panel);
        var alarm = FindWhen(mounted);
        Check(Descend<CalendarDatePicker>(alarm.View) == null, "date picker removed");
        Check(Descend<TimePicker>(alarm.View)!.Time == new TimeSpan(14, 30, 0), "time-only value parsed");
        Check(ReadWhen(mounted) == "2025-07-04", "literal value does not overwrite the model");
        var beforeAlarm = writes.Count;
        Descend<TimePicker>(alarm.View)!.Time = new TimeSpan(15, 45, 0);
        Check(writes.Count == beforeAlarm && ReadWhen(mounted) == "2025-07-04", "literal occurrence writes nowhere");

        await CheckBoundsAsync(panel, router, mounted, writes);

        // Both disabled mounts no picker at all.
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"card","components":[{"id":"when_input","component":"DateTimeInput","label":"None","enableDate":false,"enableTime":false,"value":""}]}}""");
        await SettleAsync(panel);
        var none = FindWhen(mounted);
        Check(Descend<CalendarDatePicker>(none.View) == null && Descend<TimePicker>(none.View) == null,
            "both disabled mounts no picker");

        // A definition missing the required value is rejected without changing the tree.
        var stable = current!.Tree;
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"card","components":[{"id":"when_input","component":"DateTimeInput","enableDate":true}]}}""");
        Check(errors.Last() == "VALIDATION_FAILED" && ReferenceEquals(current.Tree, stable), "missing value rejected atomically");
        errors.Clear();

        // Rebind a live value, delete, then prove detached controls stay inert.
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"card","components":[{"id":"when_input","component":"DateTimeInput","label":"When","enableDate":true,"enableTime":true,"value":{"@path":"/form/when"}}]}}""");
        await SettleAsync(panel);
        var last = FindWhen(mounted);
        var lastPicker = Descend<CalendarDatePicker>(last.View)!;
        var lastClock = Descend<TimePicker>(last.View)!;
        var beforeDelete = writes.Count;
        watch.Dispose();
        router.Push("""{"version":"1.0","deleteSurface":{"surfaceId":"card"}}""");
        Check(current == null && panel.Children.Count == 0, "delete detaches the view");
        Check(mounted.Data.SubscriptionCount == 0, "subscriptions released");
        lastPicker.Date = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        lastClock.Time = new TimeSpan(6, 0, 0);
        Check(writes.Count == beforeDelete, "detached controls stay inert");
        router.ResetAll();
        Check(panel.Children.Count == 0, "teardown");
        Console.WriteLine("TEARDOWN: delete removed the view, released subscriptions and detached controls");
    }

    private static async Task CheckBoundsAsync(StackPanel panel, A2UIRouter router,
        VersionedSurface mounted, List<string?> writes)
    {
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"card","components":[{"id":"when_input","component":"DateTimeInput","enableTime":true,"min":{"@path":"/form/min"},"max":{"@path":"/form/max"},"value":{"@path":"/form/when"}}]}}""");
        await SettleAsync(panel);
        var bounded = Descend<TimePicker>(FindWhen(mounted).View)!;
        void Set(string field, string text) => Check(mounted.Data.Write("/form/" + field, text), "set " + field);
        Set("when", "12:00:00");
        Set("min", "09:30:00");
        Set("max", "17:15:00");
        var count = writes.Count;
        bounded.Time = new TimeSpan(9, 29, 0);
        Check(writes.Count == count && ReadWhen(mounted) == "12:00:00" && bounded.Time == TimeSpan.FromHours(12),
            "reject early time and restore the selection");

        bounded.Time = new TimeSpan(9, 30, 0);
        Check(writes.Count == ++count && ReadWhen(mounted) == "09:30:00", "inclusive minimum");
        bounded.Time = new TimeSpan(17, 15, 0);
        Check(writes.Count == ++count && ReadWhen(mounted) == "17:15:00", "inclusive maximum");
        await TryNextHourAsync(bounded);
        Console.WriteLine($"TIME: after flyout time={bounded.Time} selected={bounded.SelectedTime} model={ReadWhen(mounted)} count={writes.Count}/{count}");
        Check(writes.Count == count && bounded.Time == new TimeSpan(17, 15, 0) && bounded.SelectedTime == bounded.Time, "flyout rejects 18:15 without write");
        bounded.Time = new TimeSpan(17, 16, 0);
        Check(writes.Count == count && bounded.Time == new TimeSpan(17, 15, 0), "reject late time");
        Set("when", "19:00:00");
        mounted.Root.UpdateLayout();
        await CaptureAsync(mounted.Root, "excluded.png");
        Check(writes.Count == ++count && ReadWhen(mounted) == "19:00:00" && bounded.SelectedTime == null,
            "invalid model preserved but not selected");
        Set("max", "19:00:00");
        mounted.Root.UpdateLayout();
        await CaptureAsync(mounted.Root, "recovered.png");
        Check(writes.Count == count && bounded.Time == TimeSpan.FromHours(19), "reactive recovery");
        Set("min", "not a time");
        Set("max", "");
        bounded.Time = TimeSpan.FromHours(8);
        Check(writes.Count == ++count && ReadWhen(mounted) == "08:00:00", "malformed min clears the old bound");
        bounded.Time = TimeSpan.FromHours(22);
        Check(writes.Count == ++count && ReadWhen(mounted) == "22:00:00", "empty max clears the old bound");
        Set("when", "");
        Check(writes.Count == ++count && bounded.SelectedTime == null, "empty stays unset");
        Set("when", "23:00:00-03:30");
        bounded.Time = new TimeSpan(23, 45, 0);
        count += 2;
        Check(writes.Count == count && ReadWhen(mounted) == "23:45:00-03:30", "signed time-only offset");
        Console.WriteLine($"TIME: inclusive 09:30..17:15; rejected 09:29,17:16; recovered 19:00; expected={count} observed={writes.Count}");

        Set("min", "2026-05-15T09:30:00+05:45");
        Set("max", "2026-05-17T17:15:00-03:30");
        Set("when", "2026-05-15T09:30:00+05:45");
        router.Push("""{"version":"1.0","updateComponents":{"surfaceId":"card","components":[{"id":"when_input","component":"DateTimeInput","enableDate":true,"enableTime":true,"min":{"@path":"/form/min"},"max":{"@path":"/form/max"},"value":{"@path":"/form/when"}}]}}""");
        await SettleAsync(panel);
        var combined = FindWhen(mounted);
        var day = Descend<CalendarDatePicker>(combined.View)!;
        var time = Descend<TimePicker>(combined.View)!;
        bounded.Time = TimeSpan.FromHours(1);
        Check(writes.Count == ++count && day.Date?.Day == 15 && time.Time == new TimeSpan(9, 30, 0),
            "replacement detaches old handler; positive offset keeps written day");
        time.Time = new TimeSpan(9, 29, 0);
        Check(writes.Count == count && time.Time == new TimeSpan(9, 30, 0), "minimum day rejects early time");
        time.Time = TimeSpan.FromHours(21);
        Check(writes.Count == ++count && ReadWhen(mounted) == "2026-05-15T21:00:00+05:45", "later day max does not apply");
        Set("when", "2026-05-16T00:30:00-03:30");
        time.Time = new TimeSpan(23, 45, 0);
        count += 2;
        Check(writes.Count == count && ReadWhen(mounted) == "2026-05-16T23:45:00-03:30", "intermediate day unrestricted");
        day.Date = new DateTimeOffset(new DateTime(2026, 5, 17));
        Check(writes.Count == count && day.Date?.Day == 16 && time.Time == new TimeSpan(23, 45, 0),
            "date edit cannot carry a late clock onto max day");
        Set("when", "2026-05-17T18:00:00-03:30");
        Check(writes.Count == ++count && time.SelectedTime == null && day.Date?.Day == 17 &&
            ReadWhen(mounted) == "2026-05-17T18:00:00-03:30", "combined out-of-range model untouched");
        time.Time = new TimeSpan(17, 15, 0);
        Check(writes.Count == ++count && ReadWhen(mounted) == "2026-05-17T17:15:00-03:30", "inclusive max with negative offset");
        Set("max", "2026-05-17T17:14:00-03:30");
        Check(writes.Count == count && time.SelectedTime == null, "tightening max has no feedback");
        Set("max", "2026-05-17");
        Check(writes.Count == count && time.Time == new TimeSpan(17, 15, 0), "date-only max permits whole day");
        Console.WriteLine($"COMBINED: first/intermediate/last day, signed offsets and bound changes expected={count} observed={writes.Count} model={ReadWhen(mounted)}");

        Set("when", "2026-05-16T09:30:12.125+05:45");
        day.Date = new DateTimeOffset(new DateTime(2026, 5, 15));
        count += 2;
        Check(writes.Count == count && ReadWhen(mounted) == "2026-05-15T09:30:12.125+05:45",
            "date-only edit preserves sub-minute precision");
        Set("min", "");
        Set("max", "2026-05-16T09:30:12.124+05:45");
        day.Date = new DateTimeOffset(new DateTime(2026, 5, 16));
        Check(writes.Count == count && day.Date?.Day == 15, "fractional boundary is not rounded down");
        Set("when", "");
        day.Date = new DateTimeOffset(new DateTime(2026, 5, 14));
        Check(writes.Count == ++count && ReadWhen(mounted) == "", "incomplete combined selection cannot overwrite model");
        time.Time = TimeSpan.FromHours(8);
        Check(writes.Count == ++count && ReadWhen(mounted) == "2026-05-14T08:00:00", "empty bound removed; no stale zone");
        Console.WriteLine($"TIME: fractional limit and empty recovery expected={count} observed={writes.Count} model={ReadWhen(mounted)}");
    }

    private static async Task TryNextHourAsync(TimePicker picker)
    {
        static void Invoke(Button button) =>
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(button)
                .GetPattern(PatternInterface.Invoke)).Invoke();

        var changes = new List<TimeSpan>();
        void Changed(object? sender, TimePickerValueChangedEventArgs args) => changes.Add(args.NewTime);
        picker.TimeChanged += Changed;
        try
        {
            var button = Descend<Button>(picker)!;
            Console.WriteLine($"TIME: invoke {button.Name}");
            button.Focus(FocusState.Keyboard);
            Invoke(button);
            var deadline = Environment.TickCount64 + (long)TimeSpan.FromSeconds(5).TotalMilliseconds;
            TimePickerFlyoutPresenter? popup;
            do
            {
                await Task.Delay(20);
                popup = VisualTreeHelper.GetOpenPopupsForXamlRoot(picker.XamlRoot)
                    .Select(p => Descend<TimePickerFlyoutPresenter>(p.Child)).FirstOrDefault(p => p?.IsLoaded == true);
            } while (popup == null && Environment.TickCount64 < deadline);
            Check(popup != null, "time flyout opened");
            var hour = (Microsoft.UI.Xaml.Controls.Primitives.LoopingSelector)
                Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(picker.XamlRoot);
            var initial = hour.SelectedIndex;
            await CardKeyboard.PressAsync(hour, Windows.System.VirtualKey.Down);
            while (hour.SelectedIndex == initial && Environment.TickCount64 < deadline) await Task.Delay(20);
            Check(hour.SelectedIndex != initial, "hour changed");
            await CardKeyboard.PressAsync(hour, Windows.System.VirtualKey.Enter);
            while (popup!.IsLoaded && Environment.TickCount64 < deadline) await Task.Delay(20);
            Console.WriteLine($"TIME: flyout accepted, notifications={string.Join(",", changes)}");
            Check(!popup.IsLoaded && changes.Contains(new TimeSpan(18, 15, 0)), "native flyout attempted 18:15");
        }
        finally { picker.TimeChanged -= Changed; }
    }

    // A remounted view commits deferred Date values only after a layout and dispatcher pass.
    private static async Task SettleAsync(StackPanel panel)
    {
        panel.UpdateLayout();
        await Task.Delay(150);
        panel.UpdateLayout();
    }

    private static MountedComponent FindWhen(VersionedSurface surface) =>
        surface.Tree!.Children.Single(child => child.DefinitionId == "when_input");

    private static MountedComponent FindText(VersionedSurface surface) =>
        surface.Tree!.Children.Single(child => child.DefinitionId == "when_text");

    private static string? ReadWhen(VersionedSurface surface) => surface.Data.Read("/form/when")?.GetValue<string>();

    private static T? Descend<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Descend<T>(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    private static async Task CaptureAsync(FrameworkElement element, string name)
    {
        if (Environment.GetEnvironmentVariable("A2UI_TEST_IMAGES") is not { Length: > 0 } directory) return;
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, "rendered " + name);
        using var stream = File.Create(Path.Combine(directory, name)).AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, (await bitmap.GetPixelsAsync()).ToArray());
        await encoder.FlushAsync();
        Console.WriteLine("IMAGE: " + Path.Combine(directory, name));
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}