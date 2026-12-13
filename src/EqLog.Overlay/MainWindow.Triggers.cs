using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using EqLog.Core.Triggers;
using EqLog.Overlay.Messaging;
using EqLog.Overlay.ViewModels;

namespace EqLog.Overlay;

public partial class MainWindow
{

    private void TriggerColorPick_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AlertTrigger trigger } button)
        {
            return;
        }

        CommitTriggerEdits();
        if (!AlertColors.TryParse(trigger.Color, out var initial))
        {
            AlertColors.TryParse(AlertColors.Default, out initial);
        }

        var result = ColorPickerDialog.Pick(button, initial);
        if (result.Color is { } selected)
        {
            trigger.Color = ColorPickerDialog.ToHex(selected);
            RefreshColorBindings(button);
            RebuildTriggers();
        }
        if (result.Message is not null)
        {
            TriggerStatusText.Text = string.IsNullOrEmpty(TriggerStatusText.Text)
                ? result.Message
                : TriggerStatusText.Text + " " + result.Message;
        }
    }



    /// <summary>
    /// Updates the color swatch and text beside the pick button. Refreshing the whole grid throws while a row is being edited.
    /// </summary>
    private static void RefreshColorBindings(FrameworkElement button)
    {
        if (button.Parent is not Panel panel)
        {
            return;
        }

        foreach (UIElement child in panel.Children)
        {
            System.Windows.Data.BindingOperations.GetBindingExpression(child, Border.BackgroundProperty)?.UpdateTarget();
            System.Windows.Data.BindingOperations.GetBindingExpression(child, TextBox.TextProperty)?.UpdateTarget();
        }
    }



    private void RebuildTriggers()
    {
        var errors = _session.ConfigureTriggers(_triggers, _characterName);
        if (_overlayViewModels.TryGetValue("alerts", out var viewModel) && viewModel is AlertsOverlayViewModel alerts)
        {
            alerts.RetainStartStopAlerts(_triggers);
        }

        TriggerStatusText.Text = errors.Count == 0 ? "" : "Invalid regex (trigger skipped): " +
            string.Join("; ", errors.Select(TriggerPresentation.CompileError));
        _settings.Triggers = [.. _triggers];
        SaveSettingsInBackground(error => TriggerStatusText.Text += $" Could not save alert triggers: {error}");
    }



    private void TriggerField_SourceUpdated(object? sender, System.Windows.Data.DataTransferEventArgs e)
    {
        Dispatcher.BeginInvoke(RebuildTriggers, DispatcherPriority.Background);
    }



    /// <summary>Saves the trigger field that still has keyboard focus (text boxes save when focus leaves).</summary>
    private void CommitTriggerEdits()
    {
        if (Keyboard.FocusedElement is TextBox box && TriggersGrid.IsAncestorOf(box))
        {
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }
    }



    private void Triggers_PreviewGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Editors swallow the click that would normally select the row, so select the trigger being edited.
        if (e.NewFocus is not DependencyObject focused || Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        var row = FindAncestor<DataGridRow>(focused);
        if (row is not null && !row.IsSelected)
        {
            TriggersGrid.SelectedItem = row.Item;
        }
    }



    private void AddTrigger_Click(object sender, RoutedEventArgs e)
    {
        CommitTriggerEdits();
        var trigger = new AlertTrigger();
        _triggers.Add(trigger);
        FocusTriggerField(trigger, "Name");
    }



    private void AddStunPreset_Click(object sender, RoutedEventArgs e)
    {
        AddPreset(AlertTriggerPresets.Stun());
    }



    private void AddFeignDeathFailedPreset_Click(object sender, RoutedEventArgs e)
    {
        AddPreset(AlertTriggerPresets.FeignDeathFailed());
    }



    private void AddFeignDeathBrokenPreset_Click(object sender, RoutedEventArgs e)
    {
        AddPreset(AlertTriggerPresets.FeignDeathBroken());
    }



    private void AddDirgePreset_Click(object sender, RoutedEventArgs e)
    {
        AddPreset(AlertTriggerPresets.Dirge());
    }



    private void AddPreset(AlertTrigger preset)
    {
        CommitTriggerEdits();
        var trigger = AddOrFindPreset(_triggers, preset);
        FocusTriggerField(trigger, "Name");
    }



    internal static AlertTrigger AddOrFindPreset(ICollection<AlertTrigger> triggers, AlertTrigger preset)
    {
        var trigger = triggers.FirstOrDefault(item => item.Simple == preset.Simple && item.Pattern == preset.Pattern &&
            item.EndSimple == preset.EndSimple && item.EndPattern == preset.EndPattern);
        if (trigger is null)
        {
            trigger = preset;
            triggers.Add(trigger);
        }

        return trigger;
    }



    private void FocusTriggerField(AlertTrigger trigger, string field)
    {
        Dispatcher.BeginInvoke(() =>
        {
            TriggersGrid.SelectedItem = trigger;
            TriggersGrid.ScrollIntoView(trigger);
            TriggersGrid.UpdateLayout();
            if (TriggersGrid.ItemContainerGenerator.ContainerFromItem(trigger) is DataGridRow row &&
                FindDescendant<TextBox>(row, box => (box.Tag as string) == field) is { } target)
            {
                target.Focus();
                target.SelectAll();
            }
        }, DispatcherPriority.Background);
    }



    private static T? FindAncestor<T>(DependencyObject? element)
        where T : DependencyObject
    {
        while (element is not null and not T)
        {
            element = element is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }

        return element as T;
    }



    private static T? FindDescendant<T>(DependencyObject parent, Func<T, bool> match)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found && match(found))
            {
                return found;
            }

            if (FindDescendant(child, match) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }



    private void DeleteTriggers_CanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = TriggersGrid.SelectedItems.OfType<AlertTrigger>().Any();
        e.Handled = true;
    }



    private void Triggers_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DeleteTriggersButton.IsEnabled = TriggersGrid.SelectedItems.OfType<AlertTrigger>().Any();
        CommandManager.InvalidateRequerySuggested();
    }



    private void DeleteTriggers_Click(object sender, RoutedEventArgs e)
    {
        DeleteSelectedTriggers();
    }



    private void DeleteTriggers_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        DeleteSelectedTriggers();
    }



    private void DeleteSelectedTriggers()
    {
        CommitTriggerEdits();
        var selected = TriggersGrid.SelectedItems.OfType<AlertTrigger>().ToArray();
        if (selected.Length == 0)
        {
            return;
        }

        string names = string.Join("\n", selected.Take(10).Select(t =>
            $"- {(string.IsNullOrWhiteSpace(t.Name) ? "(unnamed trigger)" : t.Name)}"));
        if (selected.Length > 10)
        {
            names += $"\n... and {selected.Length - 10} more";
        }

        string message = selected.Length == 1
            ? $"Delete this alert trigger?\n\n{names}\n\nThis cannot be undone."
            : $"Delete these {selected.Length} alert triggers?\n\n{names}\n\nThis cannot be undone.";
        if (MessageBox.Show(_dock, message, "Delete alert triggers",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        foreach (var trigger in selected)
        {
            _triggers.Remove(trigger);
        }

        RebuildTriggers();
    }



    private void TestTrigger_Click(object sender, RoutedEventArgs e)
    {
        CommitTriggerEdits();
        RebuildTriggers();
        var alerts = _session.MatchTriggers([TestLineBox.Text]);
        double previewSeconds = AlertsOverlayViewModel.DisplaySeconds(alerts);
        _alertTestVisibleUntil = DateTime.Now.AddSeconds(previewSeconds + 1);
        SetOverlayVisible("alerts", true);
        if (_settings.Overlays["alerts"].Docked)
        {
            _dock.RevealPanel("alerts");
        }
        else
        {
            EnsureOnScreen(_overlays["alerts"]);
            _overlays["alerts"].ReassertTopmost();
        }
        if (alerts.Count > 0)
        {
            _pump.Publish(new TriggerAlertsMessage(alerts));
        }

        if (alerts.Count == 0)
        {
            TriggerStatusText.Text = "No enabled trigger matched that line." + (TriggerStatusText.Text.Length > 0 ? " " + TriggerStatusText.Text : "");
        }
        else
        {
            TriggerStatusText.Text = $"Matched: {string.Join(", ", alerts.Select(a => a.Trigger.Name + (a.IsEnd ? " (end)" : " (start)")))}. Applied in the Alerts overlay."
                + (TriggerStatusText.Text.Length > 0 ? " " + TriggerStatusText.Text : "");
        }
    }



    private void MakeTriggerFromSelection()
    {
        if (RawLinesList.SelectedItem is not string raw)
        {
            RawStatusText.Text = "Select a line first.";
            return;
        }

        string message = RawLogQueries.Message(raw);
        var trigger = new AlertTrigger
        {
            Name = message.Length > 30 ? message[..30] : message,
            Pattern = RawLogQueries.TriggerPattern(message, _characterName),
            Text = "",
        };
        _triggers.Add(trigger);
        TestLineBox.Text = message;
        TriggersTab.IsSelected = true;

        // Start editing the new trigger's alert text.
        FocusTriggerField(trigger, "AlertText");
    }


}
