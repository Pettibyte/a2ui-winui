// Standalone card input only. Example: await CardKeyboard.PressAsync(slider, VirtualKey.Right).
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

/// <summary>Route a key pair only to the focused HWND on this test's UI thread.</summary>
internal static class CardKeyboard
{
    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, uint key, nint data);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint key, uint map);

    internal static void ReplaceText(FrameworkElement target, string text)
    {
        if (!target.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Input is not focusable.");
        switch (target)
        {
            case Microsoft.UI.Xaml.Controls.TextBox field: field.SelectAll(); break;
            case Microsoft.UI.Xaml.Controls.PasswordBox secret: secret.SelectAll(); break;
            default: throw new ArgumentException(nameof(target));
        }
        foreach (var character in text)
            if (!PostMessageW(OwnedFocus(target), 0x102, character, 1))
                throw new InvalidOperationException("Could not send scoped text input.");
    }

    private static nint OwnedFocus(FrameworkElement target)
    {
        var window = GetFocus();
        if (window == 0 || GetWindowThreadProcessId(window, out var process) == 0 ||
            process != Environment.ProcessId || !ReferenceEquals(FocusManager.GetFocusedElement(target.XamlRoot), target))
            throw new InvalidOperationException("The standalone target does not own keyboard focus.");

        return window;
    }

    internal static async Task PressAsync(FrameworkElement target, VirtualKey key)
    {
        var window = OwnedFocus(target);
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        KeyEventHandler handler = (_, args) => { if (args.Key == key) received.TrySetResult(); };
        target.AddHandler(UIElement.PreviewKeyDownEvent, handler, true);
        try
        {
            // Repeat count, scan code and extended-key flag; release adds previous/down and transition bits.
            var data = 1u | MapVirtualKeyW((uint)key, 0) << 16;
            if (key is VirtualKey.Right or VirtualKey.Down) data |= 1u << 24;
            if (!PostMessageW(window, 0x100, (uint)key, (nint)data) ||
                !PostMessageW(window, 0x101, (uint)key, (nint)(data | 0xC0000000)))
                throw new InvalidOperationException("Could not post the key pair.");
            await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Console.WriteLine($"KEY: {key} received by focused {target.GetType().Name} via WM_KEYDOWN/UP");
        }
        finally { target.RemoveHandler(UIElement.PreviewKeyDownEvent, handler); }
    }
}
