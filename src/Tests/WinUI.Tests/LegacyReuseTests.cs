// Characterize the native 0.8 behavior used by adapters. Run with A2UI_CARD=LegacyReuse.
using A2UI.WinUI.Hosting;
using A2UI.WinUI.Rendering;
using A2UI.WinUI.Rendering.Renderers;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System.Text.Json.Nodes;

internal static class LegacyReuseTests
{
    [CardTest("LegacyReuse")]
    internal static async Task RunAsync(StackPanel panel)
    {
        using var router = A2UIRouter.Create(panel.DispatcherQueue);
        router.SurfaceCreated += (_, surface) => panel.Children.Add(surface.RootElement);
        router.SurfaceDeleted += (_, _) => panel.Children.Clear();
        T Show<T>(string component) where T : FrameworkElement
        {
            router.ResetAll();
            router.Push($$$$$"""
                {"surfaceUpdate":{"surfaceId":"legacy","components":[{"id":"a","component":{{{{{component}}}}}},{"id":"b","component":{"Text":{"text":{"literalString":"B"}}}}]}}
                {"beginRendering":{"surfaceId":"legacy","root":"a"}}
                """);
            return (T)((Grid)panel.Children.Single()).Children.Single();
        }
        void Write(string path, JsonNode value) => router.DataModel.GetOrCreate("legacy").Write(path, value);

        var row = Show<StackPanel>("""{"Row":{"distribution":"end","alignment":"center","children":{"explicitList":["b"]}}}""");
        Check(row.Orientation == Orientation.Horizontal && row.HorizontalAlignment == HorizontalAlignment.Right &&
            row.VerticalAlignment == VerticalAlignment.Center && row.Children.Single() is TextBlock { Text: "B" }, "row");
        var list = Show<ScrollViewer>("""{"List":{"direction":"horizontal","children":{"explicitList":["b"]}}}""");
        Check(list.HorizontalScrollMode == ScrollMode.Auto && list.VerticalScrollMode == ScrollMode.Disabled &&
            list.Content is ItemsRepeater { Layout: StackLayout { Orientation: Orientation.Horizontal } }, "list");
        var card = Show<Border>("""{"Card":{"child":"b"}}""");
        Check(card.Child is TextBlock && card.Padding.Left == 16 && card.BorderThickness.Left == 1, "card");
        var tabs = Show<TabView>("""{"Tabs":{"tabItems":[{"title":{"path":"/title"},"child":"b"}]}}""");
        Write("/title", "New");
        Check(!tabs.CanDragTabs && !tabs.IsAddTabButtonVisible && tabs.TabItems.Single() is TabViewItem
            { Header: "New", IsClosable: false, Content: TextBlock }, "tabs");
        var modal = Show<Button>("""{"Modal":{"entryPointChild":"b"}}""");
        Check(modal.Content is TextBlock && modal.Padding.Left == 0 && modal.HorizontalContentAlignment == HorizontalAlignment.Stretch, "trigger");
        var body = new TextBlock();
        var close = RendererStrings.Get("A2UI_ModalClose");
        var dialog = ModalRenderer.CreateDialog(panel.XamlRoot, "Test title", body, close);
        Check(dialog.XamlRoot == panel.XamlRoot && (string)dialog.Title == "Test title" &&
            ReferenceEquals(dialog.Content, body) && close.Length > 0 && dialog.CloseButtonText == close, "dialog values");
        Check(Show<Rectangle>("""{"Divider":{"axis":"vertical"}}""") is { Width: 1, Fill: not null }, "vertical");
        Check(Show<Rectangle>("""{"Divider":{}}""") is { Height: 1, Fill: not null }, "horizontal");
        var icon = Show<FontIcon>("""{"Icon":{"name":{"path":"/icon"}}}""");
        Check(icon.Glyph == "\uE897", "unknown icon");
        Write("/icon", "add");
        Check(icon.Glyph == "\uE710", "bound icon");
        var avatar = Show<Border>("""{"Image":{"usageHint":"avatar","fit":"cover","url":{"literalString":"http://blocked.invalid"}}}""");
        Check(avatar.CornerRadius.TopLeft == 20 && avatar.Child is Image { Width: 40, Stretch: Stretch.UniformToFill, Source: null }, "avatar");
        void VerifyRelease(MediaPlayerElement player)
        {
            // Keep system media controls out of the empty-playlist test. Finalizing an
            // implicit player during later XAML layout can reenter the dispatcher.
            using var playback = new Windows.Media.Playback.MediaPlayer();
            playback.CommandManager.IsEnabled = false;
            player.SetMediaPlayer(playback);
            try
            {
                player.Source = new Windows.Media.Playback.MediaPlaybackList();
                Check(player.Source != null, "attached player source");
                router.ResetAll();
                Check(player.Source == null, "released player source");
            }
            finally { player.SetMediaPlayer(null); }
        }
        var video = Show<MediaPlayerElement>("""{"Video":{}}""");
        Check(video is { MinHeight: 180, AreTransportControlsEnabled: true, Source: null }, "video");
        VerifyRelease(video);
        var audio = Show<StackPanel>("""{"AudioPlayer":{"description":{"literalString":"Clip"}}}""");
        Check(audio.Children[0] is TextBlock { Text: "Clip" } && audio.Children[1] is MediaPlayerElement { MinHeight: 50, Source: null }, "audio");
        VerifyRelease((MediaPlayerElement)audio.Children[1]);
        Check(Show<TextBox>("""{"TextField":{"textFieldType":"longText"}}""") is { AcceptsReturn: true, TextWrapping: TextWrapping.Wrap }, "multiline");
        var dates = Show<StackPanel>("""{"DateTimeInput":{"enableTime":true,"value":{"path":"/date"}}}""");
        Write("/date", "2025-05-12T14:30:00");
        Check(dates.Children[0] is CalendarDatePicker { Date.Day: 12 } && dates.Children[1] is TimePicker { Time.Hours: 14 }, "date and time");
        var single = Show<ComboBox>("""{"MultipleChoice":{"maxAllowedSelections":1,"options":[{"label":{"literalString":"X"},"value":"x"}],"selections":{"path":"/choice"}}}""");
        Write("/choice", new JsonArray("x"));
        Check(single.SelectedItem is ComboBoxItem { Tag: "x" } && router.DataModel.Read("legacy", "/choice") is JsonArray, "legacy array read");
        single.SelectedIndex = -1;
        single.SelectedIndex = 0;
        Check((string?)router.DataModel.Read("legacy", "/choice") == "x", "scalar write");
        var multi = Show<ListView>("""{"MultipleChoice":{"options":[{"value":"x"},{"value":"y"}],"selections":{"path":"/choice"}}}""");
        Write("/choice", new JsonArray("x", "y"));
        Check(multi.SelectedItems.Count == 2, "multiple selection");
        multi.SelectedItems.Remove(multi.Items[0]);
        Check(JsonNode.DeepEquals(router.DataModel.Read("legacy", "/choice"), new JsonArray("y")), "array write");
        var toggle = Show<CheckBox>("""{"CheckBox":{"value":{"path":"/flag"}}}""");
        Write("/flag", true);
        Check(toggle.IsChecked == true, "toggle read");
        toggle.IsChecked = false;
        Check((bool?)router.DataModel.Read("legacy", "/flag") == false, "toggle write");
        var slider = Show<Slider>("""{"Slider":{"minValue":10,"maxValue":30,"stepSize":4,"value":{"path":"/n"}}}""");
        Write("/n", 42.0);
        Check(slider.Minimum == 10 && slider.Value == 30 && slider.StepFrequency == 4 &&
            (double?)router.DataModel.Read("legacy", "/n") == 42, "legacy frequency and no feedback on clamp");
        slider.Value = 14;
        Check((double?)router.DataModel.Read("legacy", "/n") == 14, "slider write");
        router.ResetAll();
        NativeEvidence.Emit(new Receipt.Check("legacy-layout"));
        await ImageLifetimeAsync();
    }

    private static async Task ImageLifetimeAsync()
    {
        var image = new Image();
        var pending = new Queue<TaskCompletionSource<ImageSource?>>();
        var tokens = new List<CancellationToken>();
        Task<ImageSource?> Load(string _, CancellationToken token)
        {
            tokens.Add(token);
            var next = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending.Enqueue(next);
            return next.Task;
        }

        var update = ImageRenderer.BindSource(image, Load, new MediaLoadBudget(), null, out var lease);
        using (lease)
        {
            var old = update("old");
            var current = update("current");
            var first = pending.Dequeue();
            var expected = new BitmapImage();
            pending.Dequeue().SetResult(expected);
            await current;
            first.SetResult(new BitmapImage());
            await old;
            Check(tokens[0].IsCancellationRequested && ReferenceEquals(image.Source, expected), "late replacement");
            await update(null);
            Check(image.Source == null && tokens[1].IsCancellationRequested, "cleared image");
            var last = update("last");
            lease.Dispose();
            pending.Dequeue().SetResult(new BitmapImage());
            await last;
            await update("detached");
            Check(tokens.Count == 3 && tokens[2].IsCancellationRequested && image.Source == null, "late after disposal");
        }
        var budget = new MediaLoadBudget();
        for (int i = 1; i < MediaLoadBudget.MaxImageLoadsPerRender; i++) Check(budget.TryReserveImageLoad(), "reserve");
        var limited = ImageRenderer.BindSource(image, Load, budget, null, out var capped);
        using (capped)
        {
            var last = limited("last allowed");
            await limited("denied replacement");
            pending.Dequeue().SetResult(new BitmapImage());
            await last;
            Check(tokens.Count == 4 && tokens.Last().IsCancellationRequested && image.Source == null, "late after exhaustion");
        }
        NativeEvidence.Emit(new Receipt.Check("legacy-image"));
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }
}
