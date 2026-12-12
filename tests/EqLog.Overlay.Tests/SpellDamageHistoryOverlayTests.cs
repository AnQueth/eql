using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EqLog.Application.Sessions;
using EqLog.Application.Settings;
using EqLog.Core;
using EqLog.Overlay.Messaging;
using EqLog.Overlay.ViewModels;
using EqLog.Overlay.Views;
using Xunit;

namespace EqLog.Overlay.Tests;

public sealed class SpellDamageHistoryOverlayTests
{
    [Fact]
    public Task SelectedEffectColumnsRenderRealStatesEnforceFiveAndPreserveWindowsOnRefresh()
    {
        return Run(async dispatcher =>
        {
            var source = new Source
            {
                Lines =
                [
                    "[Wed Oct 21 17:07:04 2026] Your voice booms.",
                    "[Wed Oct 21 17:07:04 2026] Effect 2.",
                    "[Wed Oct 21 17:07:04 2026] Effect 3.",
                    "[Wed Oct 21 17:07:04 2026] Effect 4.",
                    "[Wed Oct 21 17:07:04 2026] Effect 5.",
                    "[Wed Oct 21 17:07:04 2026] Rizlona's embers pulse through your body.",
                    "[Wed Oct 21 17:07:04 2026] You hit a goblin for 900 points of fire damage by Fire.",
                    "[Wed Oct 21 17:07:04 2026] You hit a goblin for 9000 points of fire damage by Fire. (Critical)",
                    "[Wed Oct 21 17:07:35 2026] You hit a goblin for 1200 points of fire damage by Fire.",
                ]
            };
            Dictionary<string, SpellDamageEffectPreference> saved = [];
            using var vm = new SpellDamageHistoryOverlayViewModel(
                OverlayPresenters.All.Single(def => def.Key == "spellhistory"), NullOverlayActions.Instance,
                new SpellDamageHistory(source, new EffectSource()), () => ("selected.log", "Que"), dispatcher,
                saveEffects: preferences => saved = new(preferences, StringComparer.OrdinalIgnoreCase));
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            vm.SelectedAbility = "Fire";
            await vm.FilterCompletion;
            var initialMatch = Assert.Single(vm.MatchedEffectRows);
            Assert.Equal(900, initialMatch.WithMean);
            Assert.Equal(1200, initialMatch.WithoutMean);
            Assert.Equal(-300, initialMatch.MeanDifference);
            Assert.Equal(-25, initialMatch.MeanPercent);
            Assert.Equal(1, initialMatch.WithCrits);
            Assert.Contains("Small sample", initialMatch.SampleWarning);
            var amplification = vm.EffectChoices.Single(choice => choice.Name == "Amplification");
            amplification.SecondsText = "30";
            amplification.IsSelected = true;
            foreach (var choice in vm.EffectChoices.Where(choice => choice.Name is "Buff 2" or "Buff 3" or "Buff 4"))
            {
                choice.SecondsText = "12";
                choice.IsSelected = true;
            }
            var sixth = vm.EffectChoices.Single(choice => choice.Name == "Buff 5");
            Assert.False(sixth.CanSelect);
            sixth.IsSelected = true;
            Assert.False(sixth.IsSelected);
            Assert.Contains("Five effects", vm.EffectStatus);
            await vm.FilterCompletion;
            Assert.Equal(5, vm.SelectedEffects.Count);
            vm.EffectSearch = "amplification";
            Assert.Equal("Amplification", Assert.Single(vm.FilteredEffectChoices).Name);
            Assert.Equal(5, vm.SelectedEffects.Count);
            vm.EffectSearch = "";
            Assert.Equal(2, vm.EffectRows.Count);
            Assert.Equal(3, vm.EffectHits.Count);
            Assert.Equal(1, vm.EffectRows.Sum(row => row.ExcludedCriticalHits));
            Assert.All(vm.EffectRows, row => Assert.Contains("Small sample", row.SampleWarning));
            using (var reopened = new SpellDamageHistoryOverlayViewModel(
                OverlayPresenters.All.Single(def => def.Key == "spellhistory"), NullOverlayActions.Instance,
                new SpellDamageHistory(source, new EffectSource()), () => ("selected.log", "Que"), dispatcher, saved))
            {
                reopened.RefreshCommand.Execute(null);
                await reopened.RefreshCommand.Completion;
                Assert.Equal(vm.SelectedEffects, reopened.SelectedEffects);
                Assert.Equal("30", reopened.EffectChoices.Single(choice => choice.Name == "Amplification").SecondsText);
                Assert.Equal("12", reopened.EffectChoices.Single(choice => choice.Name == "Buff 2").SecondsText);
            }
            Assert.Equal(SpellEffectState.Active, vm.EffectHits[0].Effects!["Amplification"]);
            Assert.Equal(SpellEffectState.Inactive, vm.EffectHits[2].Effects!["Amplification"]);
            var resources = (ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/EqLogOverlay;component/Views/Overlays/SpellDamageHistoryOverlay.xaml", UriKind.Relative));
            var body = (DockPanel)((DataTemplate)resources["SpellDamageHistoryOverlayViewModel.Body"]).LoadContent();
            body.Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/EqLogOverlay;component/AppResources.xaml", UriKind.Relative)));
            body.DataContext = vm;
            var tabs = body.Children.OfType<TabControl>().Single();
            vm.SelectedTabIndex = tabs.Items.Count - 1;
            tabs.SelectedIndex = tabs.Items.Count - 1;
            Layout(body, 1600, 900);
            var panel = (StackPanel)((ScrollViewer)((TabItem)tabs.Items[tabs.Items.Count - 1]).Content).Content;
            var grids = panel.Children.OfType<SpellDamageEffectGrid>().ToArray();
            Assert.Equal(2, grids.Length);
            var matchedGrid = Assert.Single(panel.Children.OfType<DataGrid>(), grid => grid is not SpellDamageEffectGrid);
            Assert.Same(vm.MatchedEffectRows, matchedGrid.ItemsSource);
            Assert.NotEmpty(vm.MatchedEffectRows);
            Assert.All(vm.MatchedEffectRows, row => Assert.Null(row.MeanDifference));
            Assert.Equal(vm.SelectedEffects, grids[0].Columns.Skip(1).Take(5).Select(column => (string)column.Header));
            Assert.Equal(vm.SelectedEffects, grids[1].Columns.Skip(2).Take(5).Select(column => (string)column.Header));
            var numericView = System.Windows.Data.CollectionViewSource.GetDefaultView(grids[0].ItemsSource);
            numericView.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(SpellDamageEffectRow.Mean),
                System.ComponentModel.ListSortDirection.Ascending));
            Assert.Equal([900d, 1200d], numericView.Cast<SpellDamageEffectRow>().Select(row => row.Mean!.Value));
            var column = grids[1].Columns.Single(column => Equals(column.Header, "Amplification"));
            var window = new Window
            {
                Content = body, Width = 1600, Height = 1400,
                Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false,
            };
            try
            {
                window.Show();
                grids[1].ScrollIntoView(vm.EffectHits[0], column);
                window.UpdateLayout();
                await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                var cell = Assert.IsType<TextBlock>(column.GetCellContent(vm.EffectHits[0]));
                Assert.Equal("Active", cell.Text);
                DependencyObject? parent = VisualTreeHelper.GetParent(cell);
                while (parent is not null && parent is not DataGridCell)
                {
                    parent = VisualTreeHelper.GetParent(parent);
                }
                var dataCell = Assert.IsType<DataGridCell>(parent);
                string tooltip = Assert.IsType<string>(dataCell.ToolTip);
                Assert.Contains("Your voice booms.", tooltip);
                Assert.Contains("30", tooltip);
                Assert.Contains("Age at hit", tooltip);
            }
            finally
            {
                window.Content = null;
                window.Close();
            }
            Assert.Same(vm.EffectHits, grids[1].ItemsSource);

            amplification.SecondsText = "0";
            await vm.FilterCompletion;
            Assert.Empty(vm.EffectRows);
            Assert.Contains("positive finite seconds", vm.EffectStatus);
            amplification.SecondsText = "";
            await vm.FilterCompletion;
            Assert.All(vm.EffectHits, hit => Assert.Equal(SpellEffectState.Unknown, hit.Effects!["Amplification"]));
            Assert.Empty(vm.MatchedEffectRows);
            amplification.SecondsText = "30";
            await vm.FilterCompletion;
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            await vm.FilterCompletion;
            Assert.Equal(5, vm.SelectedEffects.Count);
            Assert.Equal("30", vm.EffectChoices.Single(choice => choice.Name == "Amplification").SecondsText);
            Assert.Equal(2, vm.EffectRows.Count);
            amplification = vm.EffectChoices.Single(choice => choice.Name == "Amplification");
            amplification.IsSelected = false;
            await vm.FilterCompletion;
            Layout(body, 1600, 900);
            Assert.DoesNotContain(grids[1].Columns, column => Equals(column.Header, "Amplification"));
            Assert.True(vm.EffectChoices.Single(choice => choice.Name == "Buff 5").CanSelect);
            source.Failure = new IOException("Cannot read selected log");
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            Assert.Empty(vm.EffectChoices);
            Assert.Empty(vm.EffectRows);
            Assert.Empty(vm.EffectHits);
        });
    }

    private sealed class EffectSource : ISpellEffectSource
    {
        public Task<SpellEffectCatalog> ReadAsync(string logPath, CancellationToken cancellationToken)
        {
            SpellEffectDefinition[] effects =
            [
                new("Amplification", "Your voice booms.", null),
                .. Enumerable.Range(2, 4).Select(index => new SpellEffectDefinition("Buff " + index, "Effect " + index + ".", null)),
            ];
            return Task.FromResult(new SpellEffectCatalog(effects));
        }
    }

    [Fact]
    public Task SavingAAutomaticallyPromptsForBAndComparesPerHitStatistics()
    {
        return Run(async dispatcher =>
        {
            using var vm = Create(new Source(), dispatcher);
            Assert.False(vm.SelectACommand.CanExecute(null));
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            vm.SelectedAbility = "Fire";
            await vm.FilterCompletion;
            var start = new DateTime(2026, 10, 21, 17, 7, 4);
            vm.SelectRangeCommand.Execute(new SpellDamageHistoryRange(start, start));
            await vm.FilterCompletion;
            Assert.True(vm.ClearBaselineCommand.CanExecute(null));
            Assert.Contains("17:07:04", vm.BaselineSummary);
            Assert.True(vm.IsSelectingB);
            Assert.Contains("A saved", vm.SelectionPrompt);
            Assert.Contains("Selecting B", vm.SelectionPrompt);
            Assert.Contains("FROM", vm.SelectionPrompt);
            Assert.Contains("Not selected", vm.CurrentRangeSummary);
            Assert.All(vm.ComparisonRows, row => Assert.Equal("n/a", row.Current));

            vm.AllTimeCommand.Execute(null);
            await vm.FilterCompletion;
            Assert.Equal(15d.ToString("N1"), vm.ComparisonRows[0].Baseline);
            vm.SelectRangeCommand.Execute(new SpellDamageHistoryRange(start.AddSeconds(1), start.AddSeconds(1)));
            await vm.FilterCompletion;

            Assert.Equal(15d.ToString("N1"), vm.ComparisonRows[0].Baseline);
            Assert.Equal(30d.ToString("N1"), vm.ComparisonRows[0].Current);
            Assert.Equal(100d.ToString("+0.0;-0.0;0.0") + "%", vm.ComparisonRows[0].Change);
            Assert.Equal(50d.ToString("+0.0;-0.0;0.0") + "%", vm.ComparisonRows[2].Change);
            Assert.Equal((-50d).ToString("+0.0;-0.0;0.0") + "%", vm.ComparisonRows[3].Change);
            Assert.Contains("Mean vs A", vm.Status);
            Assert.Contains("Small sample", vm.ComparisonNote);

            var resources = (ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/EqLogOverlay;component/Views/Overlays/SpellDamageHistoryOverlay.xaml", UriKind.Relative));
            var body = (DockPanel)((DataTemplate)resources["SpellDamageHistoryOverlayViewModel.Body"]).LoadContent();
            body.DataContext = vm;
            var tabs = body.Children.OfType<TabControl>().Single();
            tabs.SelectedIndex = 2;
            Layout(body);
            var scroll = (ScrollViewer)((TabItem)tabs.Items[2]).Content;
            var panel = (StackPanel)scroll.Content;
            var grid = panel.Children.OfType<DataGrid>().Single();
            Assert.Same(vm.ComparisonRows, grid.ItemsSource);
            Assert.Equal(5, grid.Items.Count);
            Assert.Equal(["Metric", "A (saved)", "B (saved)", "B vs A"], grid.Columns.Select(column => column.Header));

            var savedA = vm.RangeA;
            vm.SelectACommand.Execute(null);
            vm.SelectRangeCommand.Execute(new SpellDamageHistoryRange(start.AddDays(1), start.AddDays(1)));
            await vm.FilterCompletion;
            Assert.Equal(savedA, vm.RangeA);
            Assert.Contains("A was not changed", vm.SelectionPrompt);
            vm.SelectBCommand.Execute(null);
            vm.SelectRangeCommand.Execute(new SpellDamageHistoryRange(start.AddDays(1), start.AddDays(1)));
            await vm.FilterCompletion;
            Assert.Equal("n/a", vm.ComparisonRows[0].Current);
            Assert.Equal("n/a", vm.ComparisonRows[0].Change);
            Assert.True(vm.ClearBaselineCommand.CanExecute(null));
            vm.ClearBaselineCommand.Execute(null);
            Assert.All(vm.ComparisonRows, row => Assert.Equal("n/a", row.Baseline));

            vm.AllTimeCommand.Execute(null);
            await vm.FilterCompletion;
            vm.ApplyRangeCommand.Execute(null);
            await vm.FilterCompletion;
            vm.SelectedAbility = "Fire II";
            await vm.FilterCompletion;
            Assert.False(vm.ClearBaselineCommand.CanExecute(null));
            Assert.All(vm.ComparisonRows, row => Assert.Equal("n/a", row.Baseline));
            vm.ApplyRangeCommand.Execute(null);
            await vm.FilterCompletion;
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            await vm.FilterCompletion;
            Assert.False(vm.ClearBaselineCommand.CanExecute(null));
            Assert.All(vm.ComparisonRows, row => Assert.Equal("n/a", row.Baseline));
        });
    }

    [Theory]
    [InlineData(680, 260)]
    [InlineData(1600, 300)]
    [InlineData(680, 900)]
    public Task LayoutKeepsOneFilterRowVisibleTimestampTicksAndCapsChartHeight(double width, double height)
    {
        return Run(async dispatcher =>
        {
            using var vm = Create(new Source(), dispatcher);
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            vm.SelectedAbility = "Fire";
            await vm.FilterCompletion;
            var resources = (ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/EqLogOverlay;component/Views/Overlays/SpellDamageHistoryOverlay.xaml", UriKind.Relative));
            var toolbar = (ScrollViewer)((DataTemplate)resources["SpellDamageHistoryOverlayViewModel.Toolbar"]).LoadContent();
            var body = (DockPanel)((DataTemplate)resources["SpellDamageHistoryOverlayViewModel.Body"]).LoadContent();
            var host = new DockPanel { DataContext = vm };
            host.Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/EqLogOverlay;component/AppResources.xaml", UriKind.Relative)));
            var header = new Border { Height = 36 };
            DockPanel.SetDock(header, Dock.Top);
            host.Children.Add(header);
            DockPanel.SetDock(toolbar, Dock.Top);
            host.Children.Add(toolbar);
            host.Children.Add(body);

            Layout(host, width, height);

            var row = Assert.IsType<StackPanel>(toolbar.Content);
            Assert.Equal(Orientation.Horizontal, row.Orientation);
            double[] centers = row.Children.OfType<Control>()
                .Select(control => control.TranslatePoint(new Point(0, control.ActualHeight / 2), row).Y).ToArray();
            Assert.All(centers, center => Assert.Equal(centers[0], center, 1));
            Assert.Equal(width < 1000 ? Visibility.Visible : Visibility.Collapsed, toolbar.ComputedHorizontalScrollBarVisibility);
            var tabs = body.Children.OfType<TabControl>().Single();
            var chart = Assert.IsType<SpellDamageHistoryChart>(((TabItem)tabs.Items[0]).Content);
            Assert.InRange(chart.ActualHeight, 1, 400);
            if (height == 900)
            {
                Assert.Equal(400, chart.ActualHeight);
            }
            Assert.True(chart.TimeLabels.Count >= 2, $"Timestamp ticks missing from {chart.ActualWidth} x {chart.ActualHeight} chart.");
            Assert.All(chart.TimeLabels, label =>
            {
                Assert.Contains(label.Time.ToString("HH:mm:ss"), label.Text);
                Assert.InRange(label.Bounds.Left, 0, chart.ActualWidth);
                Assert.InRange(label.Bounds.Right, 0, chart.ActualWidth);
                Assert.InRange(label.Bounds.Bottom, 0, chart.ActualHeight);
                Assert.True(chart.TranslatePoint(new Point(0, label.Bounds.Bottom), host).Y <= host.ActualHeight);
            });
        });
    }

    [Fact]
    public Task GraphClicksGuideFromToSaveAThenBWithoutNarrowingTheGraph()
    {
        return Run(async dispatcher =>
        {
            var source = new Source
            {
                Lines =
                [
                    "[Wed Oct 21 17:07:04 2026] You hit a goblin for 10 points of fire damage by Fire.",
                    "[Wed Oct 21 17:07:14 2026] You hit a goblin for 20 points of fire damage by Fire.",
                    "[Wed Oct 21 17:07:14 2026] You hit a goblin for 25 points of fire damage by Fire.",
                    "[Wed Oct 21 17:07:24 2026] You hit a goblin for 30 points of fire damage by Fire.",
                    "[Wed Oct 21 17:07:34 2026] You hit a goblin for 40 points of fire damage by Fire.",
                    "[Wed Oct 21 17:07:44 2026] You hit a goblin for 50 points of fire damage by Fire.",
                    "[Wed Oct 21 17:07:54 2026] You hit a goblin for 60 points of fire damage by Fire."
                ]
            };
            using var vm = Create(source, dispatcher);
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            vm.SelectedAbility = "Fire";
            await vm.FilterCompletion;
            var resources = (ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/EqLogOverlay;component/Views/Overlays/SpellDamageHistoryOverlay.xaml", UriKind.Relative));
            var body = (DockPanel)((DataTemplate)resources["SpellDamageHistoryOverlayViewModel.Body"]).LoadContent();
            body.DataContext = vm;
            Layout(body);
            var tabs = body.Children.OfType<TabControl>().Single();
            var chart = (SpellDamageHistoryChart)((TabItem)tabs.Items[0]).Content;
            var guidance = body.Children.OfType<DockPanel>().Single();
            var toggles = guidance.Children.OfType<StackPanel>().Single().Children.OfType<ToggleButton>().ToArray();
            Assert.True(toggles[0].IsChecked);
            Assert.False(toggles[1].IsChecked);
            Assert.True(OverlayPanel.IsInteractive(chart));
            var original = vm.Report;
            var plot = chart.PlotBounds;
            double y = plot.Top + plot.Height / 2;
            Assert.False(chart.SelectRangeAt(new Point(0, 0)));
            Assert.True(chart.SelectRangeAt(new Point(plot.Left + plot.Width * 0.8, y)));
            Assert.Same(original, vm.Report);
            Assert.Equal("2026-10-21 17:07:44", vm.FromText);
            Assert.Equal("", vm.ToText);
            Assert.Contains("Selecting A", vm.SelectionPrompt);
            Assert.Contains("Click TO", vm.SelectionPrompt);
            Assert.Equal(vm.SelectionPrompt, guidance.Children.OfType<TextBlock>().Single().Text);
            Assert.True(vm.CancelSelectionCommand.CanExecute(null));
            Assert.True(chart.SelectRangeAt(new Point(plot.Left + plot.Width * 0.2, y)));
            await vm.FilterCompletion;

            Assert.Equal(new SpellDamageHistoryRange(new(2026, 10, 21, 17, 7, 14), new(2026, 10, 21, 17, 7, 44)), vm.RangeA);
            Assert.True(vm.IsSelectingB);
            Assert.Equal("", vm.FromText);
            Assert.Equal("", vm.ToText);
            Assert.Contains("A saved", vm.SelectionPrompt);
            Assert.Same(original, vm.GraphReport);
            Layout(body);
            Assert.False(toggles[0].IsChecked);
            Assert.True(toggles[1].IsChecked);
            Assert.Equal("B", chart.SelectionTarget);
            Assert.Equal([20L, 25L, 30L, 40L, 50L], vm.Report!.Events.Select(e => e.Amount));
            tabs.SelectedIndex = 1;
            Layout(body);
            var grid = (DataGrid)((TabItem)tabs.Items[1]).Content;
            Assert.Same(vm.Report.Hits, grid.ItemsSource);
            Assert.Equal(5, grid.Items.Count);

            vm.AllTimeCommand.Execute(null);
            await vm.FilterCompletion;
            Assert.Equal("", vm.FromText);
            Assert.Equal("", vm.ToText);
            Assert.Equal(5, vm.Report!.Events.Count);
            Assert.Equal(7, vm.GraphReport!.Events.Count);
            tabs.SelectedIndex = 0;
            Layout(body);
            plot = chart.PlotBounds;
            y = plot.Top + plot.Height / 2;
            Assert.True(chart.SelectRangeAt(new Point(plot.Right, y)));
            vm.AllTimeCommand.Execute(null);
            await vm.FilterCompletion;
            Layout(body);
            plot = chart.PlotBounds;
            y = plot.Top + plot.Height / 2;
            Assert.True(chart.SelectRangeAt(new Point(plot.Left, y)));
            Assert.Equal(5, vm.Report!.Events.Count);
            Assert.Contains("Click TO", vm.SelectionPrompt);
            Assert.True(chart.SelectRangeAt(new Point(plot.Left, y)));
            await vm.FilterCompletion;
            Assert.Equal(vm.FromText, vm.ToText);
            Assert.Single(vm.Report!.Events);
            Assert.Equal(vm.RangeB!.Start, vm.RangeB.End);
            Assert.Equal(7, vm.GraphReport!.Events.Count);
            Assert.Contains("Range B saved", vm.SelectionPrompt);
            Layout(body);
            Assert.Equal(vm.RangeA, chart.RangeA);
            Assert.Equal(vm.RangeB, chart.RangeB);
        });
    }

    [Fact]
    public Task ChartSeparatesCriticalHitsAndShowsVisibleNonCriticalStatistics()
    {
        return Run(async dispatcher =>
        {
            var source = new Source
            {
                Lines =
                [
                    "[Wed Oct 21 17:07:01 2026] You hit a goblin for 10 points of fire damage by Fire.",
                    "[Wed Oct 21 17:07:02 2026] You hit a goblin for 100 points of fire damage by Fire. (Critical)",
                    "[Wed Oct 21 17:07:03 2026] You hit a goblin for 30 points of fire damage by Fire.",
                    "[Wed Oct 21 17:07:04 2026] You hit a goblin for 200 points of fire damage by Fire. (Critical)"
                ]
            };
            using var vm = Create(source, dispatcher);
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            vm.SelectedAbility = "Fire";
            await vm.FilterCompletion;
            var chart = new SpellDamageHistoryChart
            {
                Report = vm.GraphReport,
                Foreground = Brushes.DodgerBlue,
                BorderBrush = Brushes.Gold
            };
            chart.Resources["OverlayGood"] = Brushes.LimeGreen;
            chart.Resources["OverlayBad"] = Brushes.Red;
            Layout(chart, 680, 240);

            var drawings = VisualTreeHelper.GetDrawing(chart).Children.OfType<GeometryDrawing>().ToArray();
            var normal = Assert.Single(drawings, item => item.Geometry is StreamGeometry &&
                item.Pen?.Brush == Brushes.Gold);
            var critical = Assert.Single(drawings, item => item.Geometry is StreamGeometry &&
                item.Pen?.Brush == Brushes.Red);
            Assert.Equal(chart.PlotPoints[0].X, normal.Geometry.Bounds.Left, 3);
            Assert.Equal(chart.PlotPoints[2].X, normal.Geometry.Bounds.Right, 3);
            Assert.Equal(chart.PlotPoints[1].X, critical.Geometry.Bounds.Left, 3);
            Assert.Equal(chart.PlotPoints[3].X, critical.Geometry.Bounds.Right, 3);

            var plot = chart.PlotBounds;
            var references = drawings.Where(item => item.Pen?.Thickness == 1.5 && item.Geometry is LineGeometry line &&
                line.StartPoint.X == plot.Left && line.EndPoint.X == plot.Right).ToArray();
            var mean = Assert.Single(references, item => item.Pen?.Brush == Brushes.LimeGreen);
            var p95 = Assert.Single(references, item => item.Pen?.Brush == Brushes.DodgerBlue);
            Assert.Equal(plot.Bottom - 20d / 200 * plot.Height, ((LineGeometry)mean.Geometry).StartPoint.Y, 5);
            Assert.Equal(plot.Bottom - 30d / 200 * plot.Height, ((LineGeometry)p95.Geometry).StartPoint.Y, 5);

            source.Lines = [source.Lines[1]];
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            await vm.FilterCompletion;
            chart.Report = vm.GraphReport;
            Layout(chart, 680, 240);
            drawings = VisualTreeHelper.GetDrawing(chart).Children.OfType<GeometryDrawing>().ToArray();
            Assert.DoesNotContain(drawings, item => item.Pen?.Thickness == 1.5 && item.Geometry is LineGeometry line &&
                line.StartPoint.X == chart.PlotBounds.Left && line.EndPoint.X == chart.PlotBounds.Right &&
                (item.Pen?.Brush == Brushes.LimeGreen || item.Pen?.Brush == Brushes.DodgerBlue));
            Assert.Single(chart.PlotPoints);
        });
    }

    [Fact]
    public Task ManualTimesRequireApplyAndGraphKeepsIndividualHitsIndependentOfSelection()
    {
        return Run(async dispatcher =>
        {
            var source = new Source();
            using var vm = Create(source, dispatcher);
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            Assert.Equal(["Fire", "Fire II"], vm.Abilities);
            vm.SelectedAbility = "Fire";
            await vm.FilterCompletion;
            vm.FromText = "2026-10-21 17:07:04";
            vm.ToText = "2026-10-21 17:07:05";
            Assert.Null(vm.RangeA);
            vm.ApplyRangeCommand.Execute(null);
            await vm.FilterCompletion;
            Assert.Equal([10L, 20L, 30L], vm.Report!.Events.Select(e => e.Amount));

            var resources = (ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/EqLogOverlay;component/Views/Overlays/SpellDamageHistoryOverlay.xaml", UriKind.Relative));
            var body = Assert.IsType<DockPanel>(((DataTemplate)resources["SpellDamageHistoryOverlayViewModel.Body"]).LoadContent());
            body.Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/EqLogOverlay;component/AppResources.xaml", UriKind.Relative)));
            body.DataContext = vm;
            Layout(body);
            var tabs = Assert.Single(body.Children.OfType<TabControl>());
            var chart = Assert.IsType<SpellDamageHistoryChart>(((TabItem)tabs.Items[0]).Content);
            Assert.Same(vm.GraphReport, chart.Report);
            Assert.Equal(3, chart.PlotPoints.Count);
            Assert.Equal(chart.PlotPoints[0].X, chart.PlotPoints[1].X);
            Assert.NotEqual(chart.PlotPoints[0].Y, chart.PlotPoints[1].Y);
            Assert.True(chart.PlotPoints[2].X > chart.PlotPoints[1].X);
            tabs.SelectedIndex = 1;
            Layout(body);
            var grid = Assert.IsType<DataGrid>(((TabItem)tabs.Items[1]).Content);
            Assert.Same(vm.Report.Hits, grid.ItemsSource);
            Assert.Equal(3, grid.Items.Count);
            Assert.Equal("Time", grid.Columns[0].Header);
            Assert.Equal("Damage", grid.Columns[1].Header);

            var toolbar = Assert.IsType<ScrollViewer>(((DataTemplate)resources["SpellDamageHistoryOverlayViewModel.Toolbar"]).LoadContent());
            toolbar.DataContext = vm;
            Layout(toolbar);
            var row = Assert.IsType<StackPanel>(toolbar.Content);
            var end = row.Children.OfType<TextBox>().Single(text => text.Name == "HistoryEnd");
            end.Text = "2026-10-21 17:07:04";
            end.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Assert.Null(vm.RangeB);
            vm.ApplyRangeCommand.Execute(null);
            await vm.FilterCompletion;
            Assert.Equal(2, vm.Report!.Events.Count);
            tabs.SelectedIndex = 0;
            Layout(body);
            Assert.Equal(3, chart.PlotPoints.Count);
            Assert.All(chart.PlotPoints, point => Assert.True(double.IsFinite(point.X) && double.IsFinite(point.Y)));
            Assert.Equal(chart.PlotPoints[0].X, chart.PlotPoints[1].X);
            vm.Search = "ii";
            Assert.Equal(["Fire II"], vm.Abilities);
            Assert.Null(vm.SelectedAbility);
            Assert.Null(vm.Report);
            vm.SelectedAbility = "Fire II";
            await vm.FilterCompletion;
            Assert.Single(vm.Report!.Events);
            Layout(body);
            Assert.Single(chart.PlotPoints);

            vm.FromText = "2026-10-22 00:00:00";
            vm.ApplyRangeCommand.Execute(null);
            Assert.NotNull(vm.Report);
            Assert.Contains("From must", vm.Status);
            vm.FromText = "bad";
            vm.ApplyRangeCommand.Execute(null);
            Assert.Contains("yyyy-MM-dd HH:mm:ss", vm.Status);
            vm.FromText = "";
            vm.ToText = "";
            vm.ApplyRangeCommand.Execute(null);
            await vm.FilterCompletion;
            Assert.Single(vm.Report!.Events);

            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            await vm.FilterCompletion;
            Assert.Equal("Fire II", vm.SelectedAbility);
            Assert.Single(vm.Report!.Events);
        });
    }

    [Fact]
    public Task PastHoursUsesLatestLogTimePreservesSavedRangesAndResetsPendingClicks()
    {
        return Run(async dispatcher =>
        {
            var source = new Source
            {
                Lines =
                [
                    "[Wed Oct 21 17:00:00 2026] You hit a goblin for 10 points of fire damage by Fire.",
                    "[Wed Oct 21 18:00:00 2026] You hit a goblin for 20 points of fire damage by Fire.",
                    "[Wed Oct 21 18:30:00 2026] You hit a goblin for 30 points of fire damage by Fire.",
                    "[Wed Oct 21 19:00:00 2026] You say, 'Done.'"
                ]
            };
            using var vm = Create(source, dispatcher);
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            vm.SelectedAbility = "Fire";
            await vm.FilterCompletion;
            var start = new DateTime(2026, 10, 21, 17, 0, 0);
            vm.SelectRangeCommand.Execute(new SpellDamageHistoryRange(start, start.AddHours(1)));
            await vm.FilterCompletion;
            vm.SelectRangeCommand.Execute(new SpellDamageHistoryRange(start.AddHours(1.5), start.AddHours(1.5)));
            await vm.FilterCompletion;
            var savedA = vm.RangeA;
            var savedB = vm.RangeB;
            var savedReport = vm.Report;
            var savedRows = vm.ComparisonRows.ToArray();

            var resources = (ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/EqLogOverlay;component/Views/Overlays/SpellDamageHistoryOverlay.xaml", UriKind.Relative));
            var body = (DockPanel)((DataTemplate)resources["SpellDamageHistoryOverlayViewModel.Body"]).LoadContent();
            body.DataContext = vm;
            var tabs = body.Children.OfType<TabControl>().Single();
            var chart = (SpellDamageHistoryChart)((TabItem)tabs.Items[0]).Content;
            vm.HoursText = "1";
            await vm.FilterCompletion;
            Layout(body);
            Assert.Equal([20L, 30L], vm.GraphReport!.Events.Select(e => e.Amount));
            Assert.Equal(start.AddHours(2), vm.GraphReport.End);
            Assert.Contains("latest log timestamp", vm.WindowStatus);

            vm.SelectACommand.Execute(null);
            Layout(body);
            var plot = chart.PlotBounds;
            Assert.True(chart.SelectRangeAt(new Point(plot.Left, plot.Top + plot.Height / 2)));
            Assert.Contains("Click TO", vm.SelectionPrompt);
            vm.HoursText = "0.5";
            await vm.FilterCompletion;
            Layout(body);
            Assert.Single(vm.GraphReport!.Events);
            Assert.Equal("", vm.FromText);
            Assert.Contains("Click FROM", vm.SelectionPrompt);
            plot = chart.PlotBounds;
            Assert.True(chart.SelectRangeAt(new Point(plot.Left, plot.Top + plot.Height / 2)));
            Assert.Contains("Click TO", vm.SelectionPrompt);
            Assert.Equal(savedA, vm.RangeA);

            vm.SelectBCommand.Execute(null);
            Layout(body);
            plot = chart.PlotBounds;
            Assert.True(chart.SelectRangeAt(new Point(plot.Right, plot.Top + plot.Height / 2)));
            Assert.Equal("", vm.ToText);
            Assert.Contains("Selecting B", vm.SelectionPrompt);
            Assert.Contains("Click TO", vm.SelectionPrompt);
            vm.CancelSelectionCommand.Execute(null);
            Assert.Equal("2026-10-21 18:30:00", vm.FromText);
            Assert.Equal(vm.FromText, vm.ToText);
            Assert.Contains("Click FROM", vm.SelectionPrompt);

            vm.SelectACommand.Execute(null);
            vm.SelectRangeCommand.Execute(new SpellDamageHistoryRange(start, start));
            var abandoned = vm.FilterCompletion;
            vm.SelectBCommand.Execute(null);
            await abandoned;
            Assert.Equal(savedA, vm.RangeA);

            vm.HoursText = "2";
            var abandonedView = vm.FilterCompletion;
            vm.HoursText = "bad";
            await abandonedView;
            Assert.Null(vm.GraphReport);
            foreach (string invalid in new[] { "bad", "0", "-1", "NaN", "Infinity" })
            {
                vm.HoursText = invalid;
                await vm.FilterCompletion;
                Assert.Null(vm.GraphReport);
                Assert.Contains("positive number", vm.SelectionPrompt);
                Assert.Equal(savedRows, vm.ComparisonRows);
            }
            vm.HoursText = "0.1";
            await vm.FilterCompletion;
            Assert.Empty(vm.GraphReport!.Events);
            Assert.Contains("No damage", vm.WindowStatus);
            Assert.Contains("No damage", vm.SelectionPrompt);
            vm.AllTimeCommand.Execute(null);
            await vm.FilterCompletion;
            Assert.Equal(3, vm.GraphReport!.Events.Count);
            Assert.Equal(savedA, vm.RangeA);
            Assert.Equal(savedB, vm.RangeB);
            Assert.Equal(savedRows, vm.ComparisonRows);
            Assert.Same(savedReport, vm.Report);
        });
    }

    [Fact]
    public Task RizlonaTabComparesTheChosenSpellWithinTheGraphWindowOrLastSelection()
    {
        return Run(async dispatcher =>
        {
            var source = new Source
            {
                Lines =
                [
                    "[Wed Oct 21 17:00:00 2026] You hit an orc for 100 points of fire damage by Sunstrike X.",
                    "[Wed Oct 21 17:00:01 2026] Rizlona's embers pulse through your body.",
                    "[Wed Oct 21 17:00:02 2026] You hit a goblin for 200 points of fire damage by Sunstrike X.",
                    "[Wed Oct 21 17:00:02 2026] You hit a goblin for 8000 points of fire damage by Sunstrike X. (Critical)",
                    "[Wed Oct 21 17:00:03 2026] You hit a goblin for 240 points of fire damage by Sunstrike X.",
                    "[Wed Oct 21 17:00:04 2026] The embers fade away.",
                    "[Wed Oct 21 17:00:05 2026] You hit a goblin for 100 points of fire damage by Sunstrike X.",
                    "[Wed Oct 21 17:00:05 2026] You hit a goblin for 9000 points of fire damage by Sunstrike X. (Critical)",
                    "[Wed Oct 21 17:00:06 2026] You hit a goblin for 120 points of fire damage by Sunstrike X.",
                    "[Wed Oct 21 17:00:07 2026] You hit a goblin for 12000 points of fire damage by Sunstrike X. (Critical)",
                    "[Wed Oct 21 18:00:00 2026] Rizlona's embers pulse through your body.",
                    "[Wed Oct 21 18:00:01 2026] You hit a goblin for 300 points of fire damage by Sunstrike X.",
                    "[Wed Oct 21 18:00:01 2026] You hit a goblin for 10000 points of fire damage by Sunstrike X. (Critical)",
                    "[Wed Oct 21 18:00:02 2026] The embers fade away.",
                    "[Wed Oct 21 18:00:03 2026] You hit a goblin for 150 points of fire damage by Sunstrike X.",
                    "[Wed Oct 21 18:00:03 2026] You hit a goblin for 11000 points of fire damage by Sunstrike X. (Critical)"
                ]
            };
            using var vm = Create(source, dispatcher);
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            vm.SelectedAbility = "Sunstrike X";
            await vm.FilterCompletion;
            Assert.Equal((740d / 3).ToString("N1"), vm.SongRows[0].With);
            Assert.Equal((470d / 4).ToString("N1"), vm.SongRows[0].Without);
            Assert.Equal("n/a", vm.SongRows[0].Unknown);
            Assert.Contains("within 6 seconds", vm.SongNote);
            Assert.Contains("Graph window: Sunstrike X", vm.SongScope);
            Assert.Equal(10, vm.SongMobRows.Count);
            Assert.Equal("2", vm.SongRows[4].With);
            Assert.Equal("3", vm.SongRows[4].Without);
            var goblinMean = vm.SongMobRows.Single(row => row.Mob.Equals("a goblin", StringComparison.OrdinalIgnoreCase) && row.Metric == "Mean damage / hit");
            Assert.Equal((740d / 3).ToString("N1"), goblinMean.With);
            Assert.Equal((370d / 3).ToString("N1"), goblinMean.Without);
            var orcMean = vm.SongMobRows.Single(row => row.Mob.Equals("an orc", StringComparison.OrdinalIgnoreCase) && row.Metric == "Mean damage / hit");
            Assert.Equal("n/a", orcMean.With);
            Assert.Equal("n/a", orcMean.Change);
            Assert.Equal(100d.ToString("N1"), orcMean.Without);

            var resources = (ResourceDictionary)System.Windows.Application.LoadComponent(
                new Uri("/EqLogOverlay;component/Views/Overlays/SpellDamageHistoryOverlay.xaml", UriKind.Relative));
            var body = (DockPanel)((DataTemplate)resources["SpellDamageHistoryOverlayViewModel.Body"]).LoadContent();
            body.DataContext = vm;
            vm.SelectedTabIndex = 3;
            Layout(body);
            var tabs = body.Children.OfType<TabControl>().Single();
            var scroll = (ScrollViewer)((TabItem)tabs.Items[3]).Content;
            var panel = (StackPanel)scroll.Content;
            var summary = panel.Children.OfType<DataGrid>().Single(grid => grid.Name == "HistorySongComparison");
            var mobSummary = panel.Children.OfType<DataGrid>().Single(grid => grid.Name == "HistorySongMobComparison");
            var hits = panel.Children.OfType<DataGrid>().Single(grid => grid.Name == "HistorySongEvents");
            Assert.Same(vm.SongRows, summary.ItemsSource);
            Assert.Same(vm.SongMobRows, mobSummary.ItemsSource);
            Assert.Equal(10, mobSummary.Items.Count);
            Assert.Equal(["Mob", "Metric", "Without song", "With song", "With vs without", "Unknown"],
                mobSummary.Columns.Select(column => column.Header));
            Assert.Same(vm.GraphReport!.Hits, hits.ItemsSource);
            Assert.Equal(["Metric", "Without song", "With song", "With vs without", "Unknown"],
                summary.Columns.Select(column => column.Header));
            Assert.Equal("Rizlona", hits.Columns[2].Header);

            vm.HoursText = "0.5";
            await vm.FilterCompletion;
            vm.SelectedTabIndex = 0;
            Layout(body);
            var chart = (SpellDamageHistoryChart)((TabItem)tabs.Items[0]).Content;
            Assert.Equal(4, chart.PlotPoints.Count);
            Assert.Equal(11000, chart.Report!.Events.Max(damage => damage.Amount));
            vm.SelectedTabIndex = 3;
            Layout(body);
            Assert.Equal(300d.ToString("N1"), vm.SongRows[0].With);
            Assert.Equal(150d.ToString("N1"), vm.SongRows[0].Without);
            Assert.Equal("n/a", vm.SongRows[0].Unknown);
            Assert.Equal(100d.ToString("+0.0;-0.0;0.0") + "%", vm.SongRows[0].Change);
            Assert.Equal(4, hits.Items.Count);
            Assert.Equal(5, mobSummary.Items.Count);
            Assert.Equal("1", vm.SongRows[4].With);
            Assert.Equal("1", vm.SongRows[4].Without);
            Assert.All(vm.SongMobRows, row => Assert.Equal("a goblin", row.Mob, ignoreCase: true));
            Assert.Contains("Small sample", vm.SongNote);

            var start = new DateTime(2026, 10, 21, 17, 0, 0);
            vm.SelectRangeCommand.Execute(new SpellDamageHistoryRange(start.AddSeconds(2), start.AddSeconds(5)));
            await vm.FilterCompletion;
            var useSelected = panel.Children.OfType<CheckBox>().Single();
            useSelected.IsChecked = true;
            useSelected.GetBindingExpression(ToggleButton.IsCheckedProperty)!.UpdateSource();
            Layout(body);
            Assert.True(vm.UseSelectedRangeForSong);
            Assert.Equal(220d.ToString("N1"), vm.SongRows[0].With);
            Assert.Equal(100d.ToString("N1"), vm.SongRows[0].Without);
            Assert.Contains("Last selection (A)", vm.SongScope);
            Assert.Same(vm.Report!.Hits, hits.ItemsSource);
            Assert.Equal(5, hits.Items.Count);
            Assert.Equal(5, mobSummary.Items.Count);
            Assert.Equal(220d.ToString("N1"), vm.SongMobRows[0].With);
            Assert.Equal(100d.ToString("N1"), vm.SongMobRows[0].Without);
            Assert.All(vm.Report.Hits, hit => Assert.NotEqual(RizlonaState.Unknown, hit.Rizlona));
            Assert.Equal(4, vm.GraphReport!.Events.Count);
            Assert.Equal(180d.ToString("N1"), vm.ComparisonRows[0].Baseline);
            Assert.Equal("2", vm.ComparisonRows[4].Baseline);

            var later = start.AddHours(1);
            vm.SelectRangeCommand.Execute(new SpellDamageHistoryRange(later.AddSeconds(1), later.AddSeconds(3)));
            await vm.FilterCompletion;
            Assert.Equal(225d.ToString("N1"), vm.ComparisonRows[0].Current);
            Assert.Equal(25d.ToString("+0.0;-0.0;0.0") + "%", vm.ComparisonRows[0].Change);
            Assert.Equal("2", vm.ComparisonRows[4].Current);

            var savedA = vm.RangeA;
            vm.SelectACommand.Execute(null);
            vm.SelectRangeCommand.Execute(new SpellDamageHistoryRange(start.AddSeconds(7), start.AddSeconds(7)));
            await vm.FilterCompletion;
            Assert.Equal(savedA, vm.RangeA);
            Assert.Contains("Only critical hits", vm.SelectionPrompt);
            Assert.Contains("critical hits excluded", vm.Status);
            Assert.Single(vm.Report!.Hits);
            Assert.Equal(0, vm.Report.Statistics.Count);
            Assert.Equal(1, vm.Report.Statistics.ExcludedCriticalHits);
            Assert.Equal("n/a", vm.SongRows[0].Without);
            Assert.Equal("1", vm.SongRows[4].Without);

            source.Failure = new IOException("Cannot read selected log");
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            Assert.Null(vm.SongReport);
            Assert.Empty(vm.SongMobRows);
            Assert.All(vm.SongRows, row => Assert.Equal("n/a", row.With));
            Assert.Contains("Cannot read damage history", vm.Status);
        });
    }

    [Fact]
    public Task SwitchingLogsCancelsLoadingAndRejectsLateResults()
    {
        return Run(async dispatcher =>
        {
            var source = new DelayedSource();
            (string Path, string Character)? selected = ("first.log", "Que");
            using var vm = new SpellDamageHistoryOverlayViewModel(
                OverlayPresenters.All.Single(def => def.Key == "spellhistory"), NullOverlayActions.Instance,
                new SpellDamageHistory(source), () => selected, dispatcher);
            var engine = new LogEngine();
            var now = DateTime.Now;
            var frame = new OverlayFrameMessage(
                new LogSessionFrame(engine.Snapshot(now), [], false, EngineQuerySnapshot.Capture(engine)), now, default);
            vm.Receive(frame);
            var first = vm.LoadCompletion;
            await source.Started.Task;

            selected = ("second.log", "Other");
            vm.Receive(frame);
            await vm.LoadCompletion;
            Assert.Equal(["Second"], vm.Abilities);
            vm.SelectedAbility = "Second";
            await vm.FilterCompletion;
            vm.ApplyRangeCommand.Execute(null);
            await vm.FilterCompletion;
            Assert.True(vm.ClearBaselineCommand.CanExecute(null));
            source.Release.SetResult();
            await first;
            Assert.True(source.FirstToken.IsCancellationRequested);
            Assert.Equal(["Second"], vm.Abilities);

            selected = null;
            vm.Receive(frame);
            await vm.LoadCompletion;
            Assert.Empty(vm.Abilities);
            Assert.Null(vm.Report);
            Assert.False(vm.ClearBaselineCommand.CanExecute(null));
            Assert.Contains("Select a log", vm.Status);
        });
    }

    [Fact]
    public Task RefreshReadsAgainAndFailureDoesNotLeaveStaleResults()
    {
        return Run(async dispatcher =>
        {
            var source = new Source();
            using var vm = Create(source, dispatcher);
            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;
            vm.SelectedAbility = "Fire";
            await vm.FilterCompletion;
            Assert.NotNull(vm.Report);
            source.Failure = new IOException("Cannot read selected log");

            vm.RefreshCommand.Execute(null);
            await vm.RefreshCommand.Completion;

            Assert.Equal(2, source.Reads);
            Assert.Null(vm.Report);
            Assert.Contains("Cannot read damage history", vm.Status);
            Assert.Contains("Refresh log", vm.Status);
        });
    }

    private static SpellDamageHistoryOverlayViewModel Create(Source source, Dispatcher dispatcher)
    {
        return new(OverlayPresenters.All.Single(def => def.Key == "spellhistory"), NullOverlayActions.Instance,
            new SpellDamageHistory(source), () => ("selected.log", "Que"), dispatcher);
    }

    private static void Layout(FrameworkElement view, double width = 680, double height = 400)
    {
        var size = new Size(width, height);
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
    }

    private static async Task Run(Func<Dispatcher, Task> action)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    await action(dispatcher);
                    completed.SetResult();
                }
                catch (Exception error)
                {
                    completed.SetException(error);
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private sealed class Source : ILogHistorySource
    {
        public int Reads { get; private set; }
        public Exception? Failure { get; set; }
        public IReadOnlyList<string>? Lines { get; set; }

        public Task ReadAsync(string path, Action<IReadOnlyList<string>> lines, Action<TailProgress> progress,
            CancellationToken cancellationToken)
        {
            Reads++;
            if (Failure is { } error)
            {
                throw error;
            }
            lines(Lines ??
            [
                "[Wed Oct 21 17:07:04 2026] You hit a goblin for 10 points of fire damage by Fire.",
                "[Wed Oct 21 17:07:04 2026] You hit a goblin for 20 points of fire damage by Fire.",
                "[Wed Oct 21 17:07:05 2026] You hit a goblin for 30 points of fire damage by Fire.",
                "[Wed Oct 21 17:07:04 2026] You hit a goblin for 90 points of fire damage by Fire II."
            ]);
            return Task.CompletedTask;
        }
    }

    private sealed class DelayedSource : ILogHistorySource
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken FirstToken { get; private set; }

        public async Task ReadAsync(string path, Action<IReadOnlyList<string>> lines, Action<TailProgress> progress,
            CancellationToken cancellationToken)
        {
            if (path == "first.log")
            {
                FirstToken = cancellationToken;
                Started.SetResult();
                await Release.Task;
            }
            lines(["[Wed Oct 21 17:07:04 2026] You hit a goblin for 10 points of fire damage by Second."]);
        }
    }
}
