using System.Globalization;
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

    private void RefreshDurations(bool force = false)
    {
        if (!force && DurationsGrid.IsKeyboardFocusWithin)
        {
            return;
        }

        var list = _session.SpellDurations();
        string signature = string.Join('|', list.Select(d => $"{d.Spell}:{d.Samples}:{d.LearnedSeconds:F0}:{d.OverrideSeconds}:{d.Tracked}:{d.WikiSeconds}"));
        if (signature == _durationsSignature)
        {
            return;
        }

        _durationsSignature = signature;
        _durationRows.Clear();
        foreach (var d in list.OrderBy(d => d.Spell, StringComparer.OrdinalIgnoreCase))
        {
            _durationRows.Add(new DurationRow
            {
                Tracked = d.Tracked,
                Spell = d.Spell,
                Learned = d.LearnedSeconds is double s ? OverlayPresenters.Clock(s) : "-",
                Wiki = d.WikiSeconds is double wiki ? OverlayPresenters.Clock(wiki) : "-",
                Samples = d.Samples,
                Override = d.OverrideSeconds?.ToString("0.#", CultureInfo.CurrentCulture) ?? "",
            });
        }
    }



    private void AddDuration_Click(object sender, RoutedEventArgs e)
    {
        string spell = NewDurationSpellBox.Text.Trim();
        if (spell.Length == 0 || !TryReadSpellDuration(NewDurationSecondsBox.Text.Trim(), out double seconds))
        {
            MessageBox.Show(_dock, "Enter a spell name and a positive, finite duration in seconds.", "Add spell");
            return;
        }
        if (!DurationsGrid.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !DurationsGrid.CommitEdit(DataGridEditingUnit.Row, true))
        {
            return;
        }

        _session.AddSpellDuration(spell, seconds);
        _durationsSignature = "";
        RefreshDurations(force: true);
        NewDurationSpellBox.Clear();
        NewDurationSecondsBox.Clear();
        _ = SaveQuietlyAsync(_session.SaveSpellDurationsAsync(_tracking));
    }



    private void RemoveDuration_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DurationRow row })
        {
            return;
        }
        if (!DurationsGrid.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !DurationsGrid.CommitEdit(DataGridEditingUnit.Row, true))
        {
            return;
        }
        if (MessageBox.Show(_dock,
            $"Remove {row.Spell}, its learned samples and its override? It will stay removed until you manually add this spell again.",
            "Remove spell", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        _session.RemoveSpellDuration(row.Spell);
        _durationsSignature = "";
        RefreshDurations(force: true);
        _ = SaveQuietlyAsync(_session.SaveSpellDurationsAsync(_tracking));
    }



    private void RelearnDuration_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DurationRow row })
        {
            return;
        }
        if (!DurationsGrid.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !DurationsGrid.CommitEdit(DataGridEditingUnit.Row, true))
        {
            return;
        }
        if (MessageBox.Show(_dock,
            $"Forget the learned duration for {row.Spell} ({row.Learned} from {row.Samples} samples) and measure it again from your next casts? Its override and Track setting are kept.",
            "Relearn spell", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        _session.RelearnSpellDuration(row.Spell);
        _durationsSignature = "";
        RefreshDurations(force: true);
        _ = SaveQuietlyAsync(_session.SaveSpellDurationsAsync(_tracking));
    }



    private static bool TryReadSpellDuration(string text, out double seconds)
    {
        return GameSession.TryReadSpellDuration(text, out seconds);
    }



    private void DurationTrack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: DurationRow row } box)
        {
            _session.SetSpellTracked(row.Spell, box.IsChecked == true);
            _durationsSignature = "";
            _ = SaveQuietlyAsync(_session.SaveSpellDurationsAsync(_tracking));
        }
    }



    private void Durations_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit || e.Row.Item is not DurationRow row || e.EditingElement is not TextBox box)
        {
            return;
        }

        string text = box.Text.Trim();
        if (text.Length == 0)
        {
            _session.SetSpellDurationOverride(row.Spell, null);
        }
        else if (TryReadSpellDuration(text, out double seconds))
        {
            _session.SetSpellDurationOverride(row.Spell, seconds);
        }
        else
        {
            e.Cancel = true;
            MessageBox.Show(_dock, "Enter a positive, finite duration in seconds, or leave it empty to use the learned value or wiki estimate.", "Override");
            return;
        }

        _durationsSignature = "";
        _ = SaveQuietlyAsync(_session.SaveSpellDurationsAsync(_tracking));
    }



    private void RefreshSpawns(bool force = false)
    {
        if (!force && System.Windows.Input.Keyboard.FocusedElement is TextBox editing && SpawnsGrid.IsAncestorOf(editing))
        {
            return;
        }

        var query = _session.SpawnQueries(ShowAllMobsBox.IsChecked == true);
        string? zone = query.SpawnZone;
        bool all = ShowAllMobsBox.IsChecked == true;
        var list = query.SpawnCandidates;
        string signature = zone + "|" + all + "|" + string.Join('|', list.Select(c => $"{c.Mob}:{c.Kills}:{c.LastKilled:O}:{c.Info?.Samples}:{c.Info?.LearnedSeconds}:{c.Info?.WikiSeconds}:{c.Info?.OverrideSeconds}:{c.Info?.Tracked}"));
        if (!force && signature == _spawnsSignature)
        {
            return;
        }

        _spawnsSignature = signature;
        SpawnZoneText.Text = zone is null ? "Zone: not known yet" : $"Zone: {zone}";
        _spawnRows.Clear();
        if (zone is null)
        {
            return;
        }

        foreach (var c in list)
        {
            _spawnRows.Add(new SpawnRow
            {
                Zone = zone,
                Mob = c.Mob,
                Kills = c.Kills,
                LastKilled = c.LastKilled is DateTime k ? k.ToString("HH:mm:ss", CultureInfo.CurrentCulture) : "",
                Learned = c.Info?.LearnedSeconds is double s ? OverlayPresenters.Clock(s) : "-",
                Wiki = c.Info?.WikiSeconds is double wiki ? OverlayPresenters.Clock(wiki) : "-",
                Samples = c.Info?.Samples ?? 0,
                Override = c.Info?.OverrideSeconds is double o ? OverlayPresenters.Clock(o) : "",
                Tracked = c.Info?.Tracked == true,
            });
        }
    }



    private void ShowAllMobs_Click(object sender, RoutedEventArgs e)
    {
        RefreshSpawns(force: true);
    }



    private void SpawnTrack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SpawnRow row } && sender is CheckBox box)
        {
            _session.SetSpawnTracked(row.Zone, row.Mob, box.IsChecked == true);
            CheckSpawnWiki();
            _ = SaveQuietlyAsync(_session.SaveSpawnsAsync(_tracking));
        }
    }



    private void RelearnSpawn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SpawnRow row })
        {
            return;
        }
        if (!SpawnsGrid.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !SpawnsGrid.CommitEdit(DataGridEditingUnit.Row, true))
        {
            return;
        }
        if (MessageBox.Show(_dock,
            $"Forget the learned respawn time for {row.Mob} ({row.Learned} from {row.Samples} samples) and measure it again from your next kill? Its override and Track setting are kept.",
            "Relearn spawn", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        _session.RelearnSpawn(row.Zone, row.Mob);
        CheckSpawnWiki();
        RefreshSpawns(force: true);
        _ = SaveQuietlyAsync(_session.SaveSpawnsAsync(_tracking));
    }



    private void Spawns_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit || e.Row.Item is not SpawnRow row || e.EditingElement is not TextBox box)
        {
            return;
        }

        string text = box.Text.Trim();
        if (text.Length == 0)
        {
            _session.SetSpawnOverride(row.Zone, row.Mob, null);
        }
        else if (GameSession.TryReadSpawnDuration(text, out double seconds))
        {
            _session.SetSpawnOverride(row.Zone, row.Mob, seconds);
        }
        else
        {
            e.Cancel = true;
            MessageBox.Show(_dock, "Enter a respawn time as seconds (960) or minutes:seconds (16:00), or leave it empty to use the learned time or wiki fallback.", "Override");
            return;
        }

        _spawnsSignature = "";
        _ = SaveQuietlyAsync(_session.SaveSpawnsAsync(_tracking));
    }


}
