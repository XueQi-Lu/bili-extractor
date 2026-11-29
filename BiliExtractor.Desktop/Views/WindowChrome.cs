using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace BiliExtractor.Desktop.Views;

public static class WindowChrome
{
    public static void Attach(
        Window window,
        Control titleBar,
        Button? minimizeButton = null,
        Button? maximizeButton = null,
        Button? closeButton = null,
        Control? maximizeGlyph = null,
        Control? restoreGlyph = null)
    {
        titleBar.PointerPressed += (_, args) => OnTitleBarPointerPressed(window, titleBar, args);

        if (minimizeButton is not null)
        {
            minimizeButton.Click += (_, _) => window.WindowState = WindowState.Minimized;
        }

        if (maximizeButton is not null)
        {
            maximizeButton.Click += (_, _) => ToggleMaximize(window);
        }

        if (closeButton is not null)
        {
            closeButton.Click += (_, _) => window.Close();
        }

        if (maximizeButton is not null)
        {
            window.PropertyChanged += (_, args) =>
            {
                if (args.Property == Window.WindowStateProperty)
                {
                    UpdateWindowStateVisuals(window, maximizeButton, maximizeGlyph, restoreGlyph);
                }
            };
            UpdateWindowStateVisuals(window, maximizeButton, maximizeGlyph, restoreGlyph);
        }
    }

    private static void OnTitleBarPointerPressed(
        Window window,
        Control titleBar,
        PointerPressedEventArgs args)
    {
        var point = args.GetCurrentPoint(titleBar);
        if (!point.Properties.IsLeftButtonPressed || IsInteractiveSource(args.Source))
        {
            return;
        }

        if (args.ClickCount == 2)
        {
            ToggleMaximize(window);
            args.Handled = true;
            return;
        }

        if (window.WindowState == WindowState.Maximized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.BeginMoveDrag(args);
        args.Handled = true;
    }

    private static bool IsInteractiveSource(object? source)
    {
        if (source is not Visual visual)
        {
            return false;
        }

        return visual.FindAncestorOfType<Button>(includeSelf: true) is not null
            || visual.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null
            || visual.FindAncestorOfType<TextBox>(includeSelf: true) is not null
            || visual.FindAncestorOfType<ComboBox>(includeSelf: true) is not null;
    }

    private static void ToggleMaximize(Window window)
    {
        if (!window.CanMaximize)
        {
            return;
        }

        window.WindowState = window.WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private static void UpdateWindowStateVisuals(
        Window window,
        Button maximizeButton,
        Control? maximizeGlyph,
        Control? restoreGlyph)
    {
        var maximized = window.WindowState == WindowState.Maximized;
        if (maximizeGlyph is not null)
        {
            maximizeGlyph.IsVisible = !maximized;
        }

        if (restoreGlyph is not null)
        {
            restoreGlyph.IsVisible = maximized;
        }

        ToolTip.SetTip(maximizeButton, maximized ? "还原" : "最大化");
        AutomationProperties.SetName(maximizeButton, maximized ? "还原" : "最大化");
    }
}