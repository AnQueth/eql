using System.IO;
using System.Windows.Threading;
using EqLog.Application.Sessions;
using EqLog.Core.Parsing;

namespace EqLog.Overlay;

public partial class MainWindow
{

    /// <summary>Copies window positions into the settings; must run on the UI thread before settings are serialized.</summary>
    private void CaptureLayout()
    {
        foreach (var (key, w) in _overlays)
        {
            if (!double.IsFinite(w.Left) || !double.IsFinite(w.Top) || !double.IsFinite(w.Width) || !double.IsFinite(w.Height))
            {
                continue;
            }

            var p = _settings.Overlays[key];
            p.Left = w.Left;
            p.Top = w.Top;
            p.Width = w.Width;
            p.Height = w.Height;
        }

        _dock.SaveBounds();
    }



    /// <summary>
    /// Captures UI-owned state and delegates independent ordered saves to the application coordinator.
    /// </summary>
    private async Task<PersistenceResult> StartSaves()
    {
        if (_dataReady)
        {
            return await _persistence.SaveAsync(_settings, _session);
        }
        try
        {
            await _settingsPersistence.SaveAsync(_settings);
            return new([new(PersistedFeature.Settings, null)]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.Text.Json.JsonException or InvalidOperationException)
        {
            return new([new(PersistedFeature.Settings, error)]);
        }
    }



    /// <summary>Saves window layout, settings and everything learned. Runs every few seconds, on close and before updating.</summary>
    /// <param name="throwOnError">Fail on the first save error, or when a store is protected because it failed to load.</param>
    private async Task SaveAllAsync(bool throwOnError = false)
    {
        CaptureLayout();
        var result = await StartSaves();
        var generalErrors = new List<string>();
        foreach (var outcome in result.Outcomes)
        {
            if (outcome.Error is not { } error)
            {
                if (outcome.Feature == PersistedFeature.Npcs && _npcSaveEnabled)
                {
                    SetNpcStorageError(null);
                }
                if (outcome.Feature == PersistedFeature.Leveling)
                {
                    _levelingStorageError = null;
                }
                continue;
            }
            UsageTelemetry.TrackError(error, outcome.Feature == PersistedFeature.Wiki ? UsageErrorSource.Wiki : UsageErrorSource.StartupData);
            string message = $"Could not save {outcome.Feature}: {error.Message}. Changes remain retryable; protected files are unchanged.";
            switch (outcome.Feature)
            {
                case PersistedFeature.Inventory:
                    QuestLookupStatus.Text = message;
                    break;
                case PersistedFeature.Wiki:
                    ResetWikiCacheStatus.Text = message;
                    break;
                case PersistedFeature.Npcs:
                    SetNpcStorageError(message);
                    break;
                case PersistedFeature.Mobs:
                    SetMobInfoStatus(message);
                    break;
                case PersistedFeature.Leveling:
                    _levelingStorageError = message;
                    generalErrors.Add(message);
                    break;
                default:
                    generalErrors.Add(message);
                    break;
            }
        }
        if (generalErrors.Count > 0)
        {
            ResetTrackingDataStatus.Text = string.Join(" ", generalErrors);
        }
        if (throwOnError && result.Failures.FirstOrDefault() is { } failure)
        {
            throw new IOException($"Saving {failure.Feature} failed: {failure.Error!.Message}", failure.Error);
        }
    }



    /// <summary>Periodic save; skipped while the previous one is still writing.</summary>
    private void SaveAllInBackground()
    {
        if (_periodicSave.IsCompleted)
        {
            _periodicSave = SaveAllAsync();
        }
    }



    /// <summary>
    /// Windows logoff/shutdown only allows a synchronous handler, so this is the one place that blocks on IO.
    /// The saves run on the thread pool (the UI thread is parked, so nothing mutates state meanwhile) and never
    /// resume on the dispatcher, which keeps the wait deadlock-free.
    /// </summary>
    private void SaveAllBlocking()
    {
        _sessionEnding = true;
        CaptureLayout();
        try
        {
            var saving = Task.Run(StartSaves);
            if (!saving.Wait(TimeSpan.FromSeconds(15)))
            {
                UsageTelemetry.TrackError(new TimeoutException("Session-ending save exceeded 15 seconds."), UsageErrorSource.StartupData);
            }
            else
            {
                foreach (var failure in saving.Result.Failures)
                {
                    UsageTelemetry.TrackError(failure.Error!, UsageErrorSource.StartupData);
                }
            }
        }
        catch (AggregateException ex)
        {
            UsageTelemetry.TrackError(ex.GetBaseException(), UsageErrorSource.StartupData);
        }
    }

    /// <summary>Settings save for UI handlers that can't await; <paramref name="onError"/> receives the failure message.</summary>
    private async void SaveSettingsInBackground(Action<string>? onError = null)
    {
        try
        {
            await _settingsPersistence.SaveAsync(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            UsageTelemetry.TrackError(ex, UsageErrorSource.StartupData);
            onError?.Invoke(ex.Message);
            if (onError is null)
            {
                ResetTrackingDataStatus.Text = $"Could not save settings: {ex.Message}";
            }
        }
    }



    /// <summary>For small learned-data saves; a failed write stays dirty and the periodic save retries it.</summary>
    private async Task SaveQuietlyAsync(Task save)
    {
        try
        {
            await save;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            UsageTelemetry.TrackError(ex, UsageErrorSource.StartupData);
            ResetTrackingDataStatus.Text = $"Could not save tracking data: {ex.Message}. Changes remain dirty; periodic saves retry.";
        }
    }
}
