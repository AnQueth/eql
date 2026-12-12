using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace EqLog.Overlay;

/// <summary>
/// Borderless, transparent, always-on-top window hosting one <see cref="OverlayPanel"/>.
/// Unlocked: drag the header grip to move, drag edges to resize. Locked: clicks pass through to the game.
/// </summary>
public sealed class OverlayWindow : Window
{
    private bool _locked;
    private bool _hoverOnlyChrome;
    private bool _sliderInteraction;
    private bool _textInteraction;
    private bool _dragInteraction;
    private bool _menuInteraction;

    /// <summary>Hides the floating overlay window from accessibility tools; see <see cref="Views.HiddenAutomationPeer"/>.</summary>
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer()
    {
        return new Views.HiddenWindowAutomationPeer(this);
    }

    public OverlayWindow(OverlayPanel panel)
    {
        Panel = panel;
        Title = $"EQ Log Overlay - {panel.Caption}";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 120;
        MinHeight = 40;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });

        panel.DragHandle.DragStarted += (_, _) =>
        {
            if (!_locked && Content == Panel)
            {
                _dragInteraction = true;
                ApplyExStyle();
                Activate();
            }
        };
        panel.DragHandle.DragDelta += (_, e) =>
        {
            if (!_locked && Content == Panel)
            {
                // Thumb deltas use the scaled grip's coordinates, while window positions do not.
                var transform = panel.DragHandle.TransformToAncestor(this);
                var origin = transform.Transform(new Point());
                var end = transform.Transform(new Point(e.HorizontalChange, e.VerticalChange));
                Left += end.X - origin.X;
                Top += end.Y - origin.Y;
                e.Handled = true;
            }
        };
        panel.DragHandle.DragCompleted += (_, _) =>
        {
            _dragInteraction = false;
            ApplyExStyle();
        };
        panel.HeaderMenuButton.ContextMenuOpening += (_, e) =>
        {
            if (Content == Panel && !BeginHeaderMenuInteraction())
            {
                e.Handled = true;
            }
        };
        panel.HeaderMenu.Opened += (_, _) =>
        {
            if (Content != Panel)
            {
                return;
            }
            if (!BeginHeaderMenuInteraction())
            {
                panel.HeaderMenu.IsOpen = false;
            }
        };
        panel.HeaderMenu.Closed += (_, _) =>
        {
            if (!_menuInteraction)
            {
                return;
            }
            _menuInteraction = false;
            ApplyExStyle();
            UpdateChrome();
        };

        SourceInitialized += (_, _) => ApplyExStyle();
        PreviewMouseDown += (_, e) =>
        {
            if (_locked || e.ChangedButton != MouseButton.Left)
            {
                return;
            }

            var source = e.OriginalSource as DependencyObject;
            if (FindAncestor<Slider>(source) is not null)
            {
                _sliderInteraction = true;
                ApplyExStyle();
                Activate();
            }
            else if (FindAncestor<TextBoxBase>(source) is { } text && text.IsEnabled)
            {
                // Floating overlays never take focus from the game, except while typing in a text box.
                _textInteraction = true;
                ApplyExStyle();
                Activate();
                Keyboard.Focus(text);
            }
        };
        PreviewLostKeyboardFocus += (_, e) =>
        {
            if (FindAncestor<TextBoxBase>(e.NewFocus as DependencyObject) is null)
            {
                EndTextInteraction();
            }
        };
        AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler((_, _) => EndSliderInteraction()), true);
        AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler((_, _) =>
        {
            if (FindAncestor<Slider>(Mouse.Captured as DependencyObject) is null)
            {
                EndSliderInteraction();
            }
        }), true);
        Deactivated += (_, _) =>
        {
            CloseMenu();
            EndSliderInteraction();
            EndTextInteraction();
            if (Content == Panel)
            {
                Panel.DragHandle.CancelDrag();
            }
        };
        MouseEnter += (_, _) => UpdateChrome();
        MouseLeave += (_, _) => UpdateChrome();
        Closed += (_, _) => CloseMenu();
        SetLocked(false);
    }

    public OverlayPanel Panel
    {
        get;
    }

    /// <summary>Takes the panel back from the dock window.</summary>
    public void AttachPanel()
    {
        if (Content != Panel)
        {
            Panel.ViewModel.SetDocked(false);
            Content = Panel;
        }
    }

    public void DetachPanel()
    {
        CloseMenu();
        Content = null;
    }

    public void SetHoverOnlyChrome(bool enabled)
    {
        _hoverOnlyChrome = enabled;
        UpdateChrome();
    }

    private void UpdateChrome()
    {
        if (Content != Panel)
        {
            Panel.ViewModel.IsChromeHidden = false;
            return;
        }
        if (!IsVisible)
        {
            Panel.ViewModel.IsBackgroundHovered = false;
            Panel.ViewModel.IsChromeHidden = false;
            return;
        }

        // Locked windows do not receive mouse events; sample the screen cursor as well.
        if (!NativeMethods.GetCursorPos(out var cursor))
        {
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        }
        var position = PointFromScreen(new Point(cursor.X, cursor.Y));
        bool hovered = _menuInteraction || new Rect(0, 0, ActualWidth, ActualHeight).Contains(position);
        Panel.ViewModel.IsBackgroundHovered = hovered;
        Panel.ViewModel.IsChromeHidden = _hoverOnlyChrome && !hovered;
    }

    public void SetLocked(bool locked)
    {
        _locked = locked;
        if (locked)
        {
            CloseMenu();
            Panel.DragHandle.CancelDrag();
            _dragInteraction = false;
            EndSliderInteraction();
            EndTextInteraction();
        }
        Panel.ViewModel.IsLocked = locked;
        WindowChrome.GetWindowChrome(this).ResizeBorderThickness = new Thickness(locked ? 0 : 6);
        ApplyExStyle();
    }

    internal bool BeginHeaderMenuInteraction()
    {
        if (_locked || Content != Panel)
        {
            return false;
        }
        if (!_menuInteraction)
        {
            // Activate before opening the popup so WPF's subtree capture is not interrupted.
            _menuInteraction = true;
            ApplyExStyle();
            Activate();
            UpdateChrome();
        }
        return true;
    }

    private void CloseMenu()
    {
        if (_menuInteraction)
        {
            Panel.HeaderMenu.IsOpen = false;
        }
    }

    private void EndSliderInteraction()
    {
        if (!_sliderInteraction)
        {
            return;
        }
        _sliderInteraction = false;
        ApplyExStyle();
    }

    private void EndTextInteraction()
    {
        if (!_textInteraction)
        {
            return;
        }
        _textInteraction = false;
        ApplyExStyle();
    }

    private static T? FindAncestor<T>(DependencyObject? source)
        where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match)
            {
                return match;
            }
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return null;
    }

    private void ApplyExStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        int always = NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_LAYERED;
        bool typing = Panel.Key is "npcs" or "inventory" or "moteplan" or "leveling" or "spellhistory" ||
            _sliderInteraction || _textInteraction || _dragInteraction || _menuInteraction;
        if (_locked || !typing)
        {
            always |= NativeMethods.WS_EX_NOACTIVATE;
        }
        int remove = _locked ? 0 : NativeMethods.WS_EX_TRANSPARENT;
        if (!_locked && typing)
        {
            remove |= NativeMethods.WS_EX_NOACTIVATE;
        }
        NativeMethods.SetExStyle(hwnd, _locked ? always | NativeMethods.WS_EX_TRANSPARENT : always, remove);
    }

    /// <summary>Games that grab topmost (borderless fullscreen) can cover us; push ourselves back on top.</summary>
    public void ReassertTopmost()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }
    }
}