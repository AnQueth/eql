using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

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
    private bool _pointerInteractive;
    private readonly DispatcherTimer _pointerTimer = new(DispatcherPriority.Input)
    {
        Interval = TimeSpan.FromMilliseconds(20)
    };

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

        _pointerTimer.Tick += (_, _) => UpdateChrome();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                // Click-through windows receive no mouse moves, so poll to discover interactive controls.
                _pointerTimer.Start();
            }
            else
            {
                _pointerTimer.Stop();
            }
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
        AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler((_, _) =>
        {
            EndSliderInteraction();
            UpdateChrome();
        }), true);
        AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler((_, _) =>
        {
            if (FindAncestor<Slider>(Mouse.Captured as DependencyObject) is null)
            {
                EndSliderInteraction();
            }
            UpdateChrome();
            ApplyExStyle();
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
        MouseMove += (_, _) => UpdateChrome();
        Closed += (_, _) =>
        {
            _pointerTimer.Stop();
            CloseMenu();
        };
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
            UpdateChrome();
        }
    }

    public void DetachPanel()
    {
        CloseMenu();
        Content = null;
        UpdateChrome();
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
            SetPointerInteractive(false);
            return;
        }
        if (!IsVisible)
        {
            Panel.ViewModel.IsBackgroundHovered = false;
            Panel.ViewModel.IsChromeHidden = false;
            SetPointerInteractive(false);
            return;
        }

        // Locked windows do not receive mouse events; sample the screen cursor as well.
        if (!NativeMethods.GetCursorPos(out var cursor))
        {
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        }
        UpdatePointer(PointFromScreen(new Point(cursor.X, cursor.Y)));
    }

    internal void UpdatePointer(Point position)
    {
        bool inside = Content == Panel && IsVisible && new Rect(0, 0, ActualWidth, ActualHeight).Contains(position);
        bool hovered = _menuInteraction || inside;
        Panel.ViewModel.IsBackgroundHovered = hovered;
        Panel.ViewModel.IsChromeHidden = _hoverOnlyChrome && !hovered;
        var resize = WindowChrome.GetWindowChrome(this).ResizeBorderThickness;
        bool onResizeEdge = position.X < resize.Left || position.Y < resize.Top ||
            position.X >= ActualWidth - resize.Right || position.Y >= ActualHeight - resize.Bottom;
        SetPointerInteractive(!_locked && inside &&
            (onResizeEdge || OverlayPanel.IsInteractive(InputHitTest(position) as DependencyObject)));
    }

    private void SetPointerInteractive(bool interactive)
    {
        if (_pointerInteractive == interactive)
        {
            return;
        }
        _pointerInteractive = interactive;
        ApplyExStyle();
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
        UpdateChrome();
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
        bool activating = !_locked && (_sliderInteraction || _textInteraction || _dragInteraction || _menuInteraction);
        bool interactive = !_locked &&
            (_pointerInteractive || _sliderInteraction || _dragInteraction || _menuInteraction || IsMouseCaptureWithin);
        if (!activating)
        {
            always |= NativeMethods.WS_EX_NOACTIVATE;
        }
        if (!interactive)
        {
            always |= NativeMethods.WS_EX_TRANSPARENT;
        }
        int remove = (interactive ? NativeMethods.WS_EX_TRANSPARENT : 0) |
            (activating ? NativeMethods.WS_EX_NOACTIVATE : 0);
        NativeMethods.SetExStyle(hwnd, always, remove);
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