// Basic 1.0 DateTimeInput factory. Reuses 0.8 DateTimeInputRenderer.CreatePickers and InputGuard.
// Compares the written calendar day and wall clock, not converted instants:
// naive values stay naive, offset values keep their parsed offset.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace A2UI.WinUI.Rendering.Renderers;

/// <summary>
/// Renders date and/or time selection with native CalendarDatePicker and TimePicker.
/// The model value is always an ISO 8601 string: date only, time only, or combined.
/// </summary>
internal static class DateTimeInputAdapter
{
    internal static readonly ComponentFactory Factory = new(Validate, _ => [], Create);

    private static bool Validate(JsonObject definition) =>
        definition["value"] is not null && Flag(definition, "enableDate") && Flag(definition, "enableTime");

    private static bool Flag(JsonObject definition, string key) =>
        !definition.ContainsKey(key) ||
        definition[key]!.GetValueKind() is JsonValueKind.True or JsonValueKind.False;

    private static FrameworkElement Create(JsonObject definition, MountedComponent mount)
    {
        var enableDate = definition["enableDate"]?.GetValue<bool>() ?? false;
        var enableTime = definition["enableTime"]?.GetValue<bool>() ?? false;
        var (row, datePicker, timePicker) = DateTimeInputRenderer.CreatePickers(enableDate, enableTime,
            enableDate ? RendererStrings.Get("A2UI_DateTimeSelectDate") : string.Empty);
        var column = ContainerHelpers.Stack(Orientation.Vertical);
        if (definition["label"] is not null)
        {
            var label = new TextBlock();
            mount.BindProperty("label", definition["label"], value => label.Text = MountedComponent.Display(value));
            column.Children.Add(label);
        }
        column.Children.Add(row);

        var guard = new InputGuard();
        var unsetTime = timePicker?.Time;
        var defaultMin = datePicker?.MinDate;
        var defaultMax = datePicker?.MaxDate;
        Selection min = default, max = default, model = default;
        TimeSpan? originalClock = null;
        bool loaded = false;

        bool Allowed(DateTimeOffset? day, TimeSpan? clock) =>
            !BeforeOrAfter(min, day, clock, lower: true) && !BeforeOrAfter(max, day, clock, lower: false);

        void Refresh()
        {
            if (!loaded) return;
            guard.Apply(() =>
            {
                var day = enableDate ? model.Day : null;
                if (datePicker != null)
                {
                    datePicker.MinDate = min.Day ?? defaultMin!.Value;
                    datePicker.MaxDate = max.Day ?? defaultMax!.Value;
                    datePicker.Date = Allowed(day, null) ? day : null;
                }
                // TimePicker has no MinTime/MaxTime. Never manufacture a valid
                // selection or rewrite the model when a bound excludes its value.
                if (timePicker != null)
                {
                    // During flyout commit WinUI suppresses synchronization in
                    // either direction. Restore both properties under the guard.
                    var clock = Allowed(day, model.Clock) ? model.Clock : null;
                    originalClock = clock;
                    if (timePicker.SelectedTime != clock) timePicker.SelectedTime = clock;
                    var time = clock ?? unsetTime!.Value;
                    if (timePicker.Time != time) timePicker.Time = time;
                }
            });
        }

        if (definition["min"] is { } lower)
            mount.BindProperty("min", lower, value => { min = Parse(value); Refresh(); });
        if (definition["max"] is { } upper)
            mount.BindProperty("max", upper, value => { max = Parse(value); Refresh(); });
        mount.BindProperty("value", definition["value"], value => { model = Parse(value); Refresh(); });

        // CalendarDatePicker drops Date assignments before the view is connected.
        void LoadedHandler(object sender, RoutedEventArgs args)
        {
            loaded = true;
            column.Loaded -= LoadedHandler;
            Refresh();
        }
        column.Loaded += LoadedHandler;

        void DateChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args) => Push(dateEdit: true);
        void TimeChanged(object? sender, TimePickerValueChangedEventArgs args) => Push(dateEdit: false);
        void Push(bool dateEdit)
        {
            if (!loaded || guard.Applying) return;
            var day = datePicker?.Date;
            var clock = timePicker?.SelectedTime;
            if (!dateEdit) originalClock = null;
            // Do not commit a partial replacement of a combined value.
            if (enableDate && enableTime && (day == null || clock == null)) return;
            // The picker displays whole minutes. A date edit must not round the
            // untouched model clock or accidentally cross a fractional bound.
            if (dateEdit && clock != null) clock = originalClock ?? clock;
            if (!Allowed(day, clock))
            {
                Refresh();
                return;
            }
            var iso = Format(day, clock, model.Offset);
            if (MountedComponent.Display(mount.ValueOf("value")) == iso) return;
            if (!mount.Writable("value")) model = new(day, clock, model.Offset);
            else if (!mount.WriteProperty("value", JsonValue.Create(iso))) Refresh();
        }

        if (datePicker != null) datePicker.DateChanged += DateChanged;
        if (timePicker != null) timePicker.TimeChanged += TimeChanged;
        mount.Own(new RendererCleanup(() =>
        {
            column.Loaded -= LoadedHandler;
            if (datePicker != null) datePicker.DateChanged -= DateChanged;
            if (timePicker != null) timePicker.TimeChanged -= TimeChanged;
        }));
        return column;
    }

    private readonly record struct Selection(DateTimeOffset? Day, TimeSpan? Clock, TimeSpan? Offset);

    // A date-time constrains its own boundary day only. A bare time applies every day.
    private static bool BeforeOrAfter(Selection bound, DateTimeOffset? day, TimeSpan? clock, bool lower)
    {
        if (day is { } date && bound.Day is { } limit && date.Date != limit.Date)
            return lower ? date.Date < limit.Date : date.Date > limit.Date;
        return lower ? clock < bound.Clock : clock > bound.Clock;
    }

    private static Selection Parse(JsonNode? value)
    {
        var text = MountedComponent.Display(value);
        if (DateTimeOffset.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal, out var date)) return new(CalendarDay(date), null, null);

        bool timeOnly = text.Length > 2 && text[2] == ':';
        // Supply a fixed day only for parsing a clock with an optional signed offset.
        var iso = timeOnly ? "2000-01-01T" + text : text;
        if (!DateTimeOffset.TryParseExact(iso, ["yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out date)) return default;
        return new(timeOnly ? null : CalendarDay(date), date.TimeOfDay, HasExplicitOffset(iso) ? date.Offset : null);
    }

    // WinRT projects DateTimeOffset into local time. Preserve the written day across midnight;
    // the separate TimePicker and offset carry the original clock and zone for writeback.
    private static DateTimeOffset CalendarDay(DateTimeOffset date) =>
        date.LocalDateTime.Date == date.Date ? date : new DateTimeOffset(date.Date);

    private static bool HasExplicitOffset(string text)
    {
        var separator = text.IndexOf('T');
        return separator >= 0 &&
            (text.EndsWith("Z", StringComparison.OrdinalIgnoreCase) || text[(separator + 1)..].IndexOfAny(['+', '-']) >= 0);
    }

    private static string Format(DateTimeOffset? day, TimeSpan? clock, TimeSpan? zone)
    {
        if (clock is not { } time) return day is { } value ? LocalDate(value) : string.Empty;
        var iso = (day is { } date ? LocalDate(date) + "T" : "") + LocalTime(time);
        if (zone is not { } offset) return iso;
        if (offset == TimeSpan.Zero) return iso + "Z";
        return iso + (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);
    }

    private static string LocalDate(DateTimeOffset value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string LocalTime(TimeSpan value) => value.ToString(@"hh\:mm\:ss\.FFFFFFF", CultureInfo.InvariantCulture).TrimEnd('.');
}