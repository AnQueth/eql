using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using EqLog.Application.Sessions;

namespace EqLog.Overlay.Views;

public sealed class SpellDamageEffectGrid : DataGrid
{
    private readonly List<DataGridColumn> _effectColumns = [];

    public static readonly DependencyProperty SelectedEffectsProperty = DependencyProperty.Register(
        nameof(SelectedEffects), typeof(IReadOnlyList<string>), typeof(SpellDamageEffectGrid),
        new PropertyMetadata(null, OnEffectsChanged));

    public static readonly DependencyProperty EffectColumnIndexProperty = DependencyProperty.Register(
        nameof(EffectColumnIndex), typeof(int), typeof(SpellDamageEffectGrid), new PropertyMetadata(2));

    public IReadOnlyList<string>? SelectedEffects
    {
        get
        {
            return (IReadOnlyList<string>?)GetValue(SelectedEffectsProperty);
        }
        set
        {
            SetValue(SelectedEffectsProperty, value);
        }
    }

    public int EffectColumnIndex
    {
        get
        {
            return (int)GetValue(EffectColumnIndexProperty);
        }
        set
        {
            SetValue(EffectColumnIndexProperty, value);
        }
    }

    private static void OnEffectsChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var grid = (SpellDamageEffectGrid)sender;
        foreach (var column in grid._effectColumns)
        {
            grid.Columns.Remove(column);
        }
        grid._effectColumns.Clear();
        int index = Math.Min(grid.EffectColumnIndex, grid.Columns.Count);
        foreach (string name in grid.SelectedEffects ?? [])
        {
            var cellStyle = new Style(typeof(DataGridCell), grid.TryFindResource(typeof(DataGridCell)) as Style);
            cellStyle.Setters.Add(new Setter(ToolTipProperty, new Binding
            {
                Converter = EffectEvidenceConverter.Instance,
                ConverterParameter = name,
            }));
            var column = new DataGridTextColumn
            {
                Header = name,
                Width = new DataGridLength(150),
                Binding = new Binding("Effects")
                {
                    Converter = EffectStateConverter.Instance,
                    ConverterParameter = name,
                },
                CanUserSort = false,
                CellStyle = cellStyle,
            };
            grid.Columns.Insert(index++, column);
            grid._effectColumns.Add(column);
        }
    }

    private sealed class EffectEvidenceConverter : IValueConverter
    {
        internal static readonly EffectEvidenceConverter Instance = new();

        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not SpellDamageHistoryHit hit || parameter is not string name ||
                hit.EffectEvidence is not { } details || !details.TryGetValue(name, out var evidence))
            {
                return null;
            }
            string reason = evidence.Reason switch
            {
                SpellEffectEvidenceReason.WithinWindow => "Activation is within the configured window.",
                SpellEffectEvidenceReason.ExpiredWindow => "The configured active window has expired.",
                SpellEffectEvidenceReason.Fade => "A uniquely identifiable fade ended the effect.",
                SpellEffectEvidenceReason.Reset => "Zoning, login, death, or a logging restart cleared prior evidence.",
                SpellEffectEvidenceReason.Ambiguous => "The message cannot uniquely identify the effect.",
                SpellEffectEvidenceReason.UnsetWindow => "No active-window seconds have been configured.",
                SpellEffectEvidenceReason.NoActivation => "No prior activation has been logged.",
                _ => "Effect annotations are unavailable.",
            };
            string observed = evidence.ObservedAt is { } time ? $"\nObserved: {time:yyyy-MM-dd HH:mm:ss}" : "";
            string age = evidence.AgeSeconds is { } seconds ? $"\nAge at hit: {seconds:N1} seconds" : "";
            string window = evidence.WindowSeconds is { } duration ? $"\nActive window: {duration:N1} seconds" : "";
            return $"{name}: {evidence.State}\n{reason}{observed}{age}{window}" +
                (evidence.Message is { } message ? "\nMessage: " + message : "");
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException("Effect evidence is read-only.");
        }
    }

    private sealed class EffectStateConverter : IValueConverter
    {
        internal static readonly EffectStateConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is IReadOnlyDictionary<string, SpellEffectState> states && parameter is string name &&
                states.TryGetValue(name, out var state) ? state.ToString() : SpellEffectState.Unknown.ToString();
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException("Effect-state columns are read-only.");
        }
    }
}
