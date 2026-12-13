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

    /// <summary>Runs on the tailer thread.</summary>
    private void RememberRawLines(IReadOnlyList<string> lines)
    {
        lock (_rawGate)
        {
            int skip = Math.Max(0, lines.Count - RawBufferSize);
            for (int i = skip; i < lines.Count; i++)
            {
                _rawLines.Enqueue(lines[i]);
            }

            while (_rawLines.Count > RawBufferSize)
            {
                _rawLines.Dequeue();
            }

            _rawVersion++;
        }
    }



    private void RawFilter_Changed(object sender, RoutedEventArgs e)
    {
        _rawShownVersion = -1;
        if (SettingsRoot.IsLoaded)
        {
            RefreshRawLines(force: true);
        }
    }



    private void RefreshRawLines(bool force = false)
    {
        var scroll = FindScrollViewer(RawLinesList);
        bool atEnd = scroll is null || scroll.VerticalOffset >= scroll.ScrollableHeight - 1;
        bool hold = PauseLinesBox.IsChecked == true || !atEnd || RawLinesList.SelectedItem is not null;
        if (!force && hold && _rawShownVersion >= 0)
        {
            return;
        }

        string[] snapshot;
        lock (_rawGate)
        {
            if (_rawVersion == _rawShownVersion)
            {
                return;
            }

            _rawShownVersion = _rawVersion;
            snapshot = [.. _rawLines];
        }

        string filter = RawFilterBox.Text;
        bool regex = RegexFilterBox.IsChecked == true;
        string? character = _characterName;
        _rawFilterWork ??= new(Dispatcher, error => RawStatusText.Text = $"Log filtering failed: {error.Message}");
        long revision = _session.Revision;
        var key = (_rawShownVersion, filter, regex, character, hold, revision);
        _rawFilterWork.Request(key, token =>
        {
            token.ThrowIfCancellationRequested();
            return RawLogQueries.Filter(snapshot, filter, regex, character, RawDisplayMax);
        }, selection =>
        {
            if (character == _characterName && revision == _session.Revision)
            {
                ApplyRawLines(selection, snapshot.Length, filter, hold);
            }
        }, delayMilliseconds: force ? 180 : 0);
    }



    private AsyncTextFilter<RawLogSelection>? _rawFilterWork;

    private void ApplyRawLines(RawLogSelection selection, int total, string filter, bool hold)
    {
        string status = selection.Status switch
        {
            RawLogFilterStatus.Success => "",
            RawLogFilterStatus.InvalidRegex => $"Invalid regex: {selection.Diagnostic}  ",
            RawLogFilterStatus.TimedOut => "Regex filter timed out; some lines could not be checked.  ",
            _ => throw new ArgumentOutOfRangeException(nameof(selection)),
        };
        var shown = selection.Lines.ToArray();
        object? selected = RawLinesList.SelectedItem;
        RawLinesList.ItemsSource = shown;
        if (selected is not null && Array.IndexOf(shown, selected) >= 0)
        {
            RawLinesList.SelectedItem = selected;
            RawLinesList.ScrollIntoView(selected);
        }
        else if (shown.Length > 0)
        {
            RawLinesList.ScrollIntoView(shown[^1]);
        }

        RawStatusText.Text = status + $"Showing {shown.Length:N0} of the last {total:N0} lines" +
                             (filter.Length > 0 ? " matching the filter" : "") +
                             (hold ? " (paused: scroll to the bottom and clear the selection, or untick Pause, to follow)" : "") +
                             ". Double-click a line to make an alert trigger from it.";
    }





    private void RawLines_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            RawLinesList.SelectedItem = null;
            RawFilter_Changed(sender, e);
        }
    }



    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv)
            {
                return sv;
            }

            if (FindScrollViewer(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }



    private void RawLines_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        MakeTriggerFromSelection();
    }



    private void MakeTrigger_Click(object sender, RoutedEventArgs e)
    {
        MakeTriggerFromSelection();
    }



    private void CopyLogMessage_Click(object sender, RoutedEventArgs e)
    {
        RawStatusText.Text = CopyLogMessage(RawLinesList.SelectedItem, Clipboard.SetText);
    }



    internal static string CopyLogMessage(object? selectedItem, Action<string> copy)
    {
        if (selectedItem is not string raw)
        {
            return "Select a line first.";
        }

        string message = RawLogQueries.Message(raw);
        if (string.IsNullOrEmpty(message))
        {
            return "The selected line has no message to copy.";
        }

        try
        {
            copy(message);
            return "Message copied. Paste it into an existing trigger and edit it as needed.";
        }
        catch (System.Runtime.InteropServices.ExternalException error)
        {
            return $"Could not copy the message to the clipboard: {error.Message}";
        }
    }


}
