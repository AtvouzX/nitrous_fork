using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nitrous.Helpers;
using Nitrous.Managers;

namespace Nitrous.Ui;

public partial class DashboardViewModel
{
    // ---- Actions ----

    private void RunScenarioAction(Action action)
    {
        try { action(); }
        catch (Exception ex) { LogManager.Warn($"Scenario action failed: {ex.Message}", "ScenarioVM"); }
    }

    public void ReloadScenarios()
    {
        // Cheap no-change skip: SyncSettings fires on every settings save in the
        // UI process; rebuilding would re-extract app icons and replace the
        // profile object currently being edited.
        string payload = CurrentScenarioPayload();
        if (payload == _lastScenarioPayload && _scenarioProfiles.Count > 0) return;

        string profilesJson = SettingsManager.GetString(ScenarioStore.ProfilesKey, string.Empty);
        if (_hasUnsavedScenarioEdits && _scenarioProfiles.Count > 0 && profilesJson == _lastProfilesJson)
        {
            // App Sync or master toggle changed in Tray without altering profile definitions;
            // keep the user's in-progress editor buffer intact.
            _lastScenarioPayload = payload;
            _scenarioEnabled = ScenarioStore.IsEnabled;
            OnPropertyChanged(nameof(ScenarioEnabled));
            _activeScenarioId = ScenarioStore.GetActiveId();
            OnPropertyChanged(nameof(IsSelectedScenarioActive));
            return;
        }

        _lastScenarioPayload = payload;
        _lastProfilesJson = profilesJson;
        _hasUnsavedScenarioEdits = false;

        string? keepId = _selectedScenario?.Id;
        var profiles = ScenarioStore.SeedIfAbsent();

        _scenarioProfiles.Clear();
        foreach (var p in profiles) _scenarioProfiles.Add(p);

        _scenarioEnabled = ScenarioStore.IsEnabled;
        OnPropertyChanged(nameof(ScenarioEnabled));
        _activeScenarioId = ScenarioStore.GetActiveId();

        RefreshCurvePresets();
        SelectedScenario = ScenarioResolver.FindProfile(_scenarioProfiles, keepId)
                           ?? ScenarioResolver.FindProfile(_scenarioProfiles, _activeScenarioId)
                           ?? (_scenarioProfiles.Count > 0 ? _scenarioProfiles[0] : null);
        OnPropertyChanged(nameof(IsScenarioLimitReached));
        _lastScenarioPayload = CurrentScenarioPayload(); // seeding may have written keys
        _lastProfilesJson = SettingsManager.GetString(ScenarioStore.ProfilesKey, string.Empty);
    }

    private static string CurrentScenarioPayload() =>
        SettingsManager.GetString(ScenarioStore.ProfilesKey, string.Empty)
        + "|" + ScenarioStore.GetActiveId()
        + "|" + ScenarioStore.GetSelectedId()
        + "|" + ScenarioStore.IsEnabled;

    public void SaveScenarios()
    {
        string? keepId = _selectedScenario?.Id;
        var saved = ScenarioStore.SaveProfiles(_scenarioProfiles);
        _hasUnsavedScenarioEdits = false;
        _lastScenarioPayload = CurrentScenarioPayload();
        _lastProfilesJson = SettingsManager.GetString(ScenarioStore.ProfilesKey, string.Empty);

        _scenarioProfiles.Clear();
        foreach (var p in saved) _scenarioProfiles.Add(p);
        SelectedScenario = ScenarioResolver.FindProfile(_scenarioProfiles, keepId)
                           ?? (_scenarioProfiles.Count > 0 ? _scenarioProfiles[0] : null);
        OnPropertyChanged(nameof(IsScenarioLimitReached));
    }

    private void CreateScenario()
    {
        var template = _selectedScenario?.Clone() ?? new ScenarioProfile();
        template.Id = Guid.NewGuid().ToString("N");
        template.Name = string.Empty; // sanitizer assigns a unique default name
        template.LinkedApps = [];
        _scenarioProfiles.Add(template);
        SaveScenarios();
        SelectedScenario = ScenarioResolver.FindProfile(_scenarioProfiles, template.Id);
    }

    private void DuplicateScenario()
    {
        if (_selectedScenario == null) return;
        var copy = _selectedScenario.Clone();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = _selectedScenario.Name + " Copy";
        copy.LinkedApps = []; // links are exclusive; duplicates start unlinked
        _scenarioProfiles.Add(copy);
        SaveScenarios();
        SelectedScenario = ScenarioResolver.FindProfile(_scenarioProfiles, copy.Id);
    }

    private void DeleteScenario()
    {
        if (_selectedScenario == null || _scenarioProfiles.Count <= 1) return;
        string deletedId = _selectedScenario.Id;
        bool wasActive = deletedId == ScenarioStore.GetActiveId();

        using (SettingsManager.BeginBatch())
        {
            _scenarioProfiles.Remove(_selectedScenario);
            SaveScenarios();

            SelectedScenario = _scenarioProfiles.Count > 0 ? _scenarioProfiles[0] : null;
            if (wasActive && SelectedScenario != null)
            {
                ScenarioStore.SetSelectedId(SelectedScenario.Id);
                ScenarioStore.SetActiveId(SelectedScenario.Id);
                if (ScenarioStore.IsEnabled) ScenarioStore.RequestApply();
                _activeScenarioId = SelectedScenario.Id;
                OnPropertyChanged(nameof(IsSelectedScenarioActive));
            }
        }
        _lastScenarioPayload = CurrentScenarioPayload();
    }

    private void ApplyScenario()
    {
        if (_selectedScenario == null) return;
        ScenarioProfile target;
        using (SettingsManager.BeginBatch())
        {
            SaveScenarios();
            target = ScenarioResolver.FindProfile(_scenarioProfiles, _selectedScenario.Id) ?? _selectedScenario;
            SelectedScenario = target;

            ScenarioStore.SetSelectedId(target.Id);
            ScenarioStore.SetActiveId(target.Id);
            _activeScenarioId = target.Id;
            if (!_scenarioEnabled)
            {
                _scenarioEnabled = true;
                OnPropertyChanged(nameof(ScenarioEnabled));
                ScenarioStore.SetEnabled(true);
            }
            _lastScenarioPayload = CurrentScenarioPayload();
            ScenarioStore.RequestApply();
        }
        OnPropertyChanged(nameof(IsSelectedScenarioActive));
        LogManager.Info($"Scenario selected for apply: {target.Name}", "ScenarioVM");
    }

    private void RestoreScenario()
    {
        if (_selectedScenario == null) return;
        var templates = ScenarioStore.CreateSeedProfiles();
        var template = ScenarioResolver.FindProfileByName(templates, _selectedScenario.Name) ?? templates[0];

        string id = _selectedScenario.Id;
        string name = _selectedScenario.Name;
        var restored = template.Clone();
        restored.Id = id;
        restored.Name = name;
        restored.LinkedApps = [];

        int index = _scenarioProfiles.IndexOf(_selectedScenario);
        if (index >= 0) _scenarioProfiles[index] = restored;
        SaveScenarios();
        SelectedScenario = ScenarioResolver.FindProfile(_scenarioProfiles, id);
    }

    // ---- App links (T7) ----

    public bool AddLinkedApp(string? path)
    {
        if (_selectedScenario == null || string.IsNullOrWhiteSpace(path)) return false;
        string fileName = Path.GetFileName(path);
        if (fileName.Length == 0) return false;

        bool alreadyInSelected = _selectedScenario.LinkedApps.Any(
            a => string.Equals(Path.GetFileName(a), fileName, StringComparison.OrdinalIgnoreCase));
        if (!alreadyInSelected && _selectedScenario.LinkedApps.Count >= ScenarioProfileCodec.MaxLinkedApps)
            return false;

        // Exclusive: strip this exe from every other profile.
        foreach (var p in _scenarioProfiles)
        {
            if (p.Id == _selectedScenario.Id) continue;
            p.LinkedApps.RemoveAll(a => string.Equals(Path.GetFileName(a), fileName, StringComparison.OrdinalIgnoreCase));
        }

        _selectedScenario.LinkedApps.RemoveAll(a => string.Equals(Path.GetFileName(a), fileName, StringComparison.OrdinalIgnoreCase));
        _selectedScenario.LinkedApps.Add(path);
        SaveScenarios();
        SelectedScenario = ScenarioResolver.FindProfile(_scenarioProfiles, _selectedScenario?.Id);
        return true;
    }

    public void RemoveLinkedApp(string? path)
    {
        if (_selectedScenario == null || path == null) return;
        _selectedScenario.LinkedApps.RemoveAll(a => string.Equals(a, path, StringComparison.OrdinalIgnoreCase));
        SaveScenarios();
        SelectedScenario = ScenarioResolver.FindProfile(_scenarioProfiles, _selectedScenario?.Id);
    }

    private void RefreshLinkedApps()
    {
        int generation = Interlocked.Increment(ref _linkedAppsIconGeneration);
        ScenarioLinkedApps.Clear();
        if (_selectedScenario == null) return;

        var items = new List<ScenarioAppItem>(_selectedScenario.LinkedApps.Count);
        foreach (string app in _selectedScenario.LinkedApps)
        {
            var item = new ScenarioAppItem
            {
                Path = app,
                DisplayName = Path.GetFileNameWithoutExtension(app),
            };
            ScenarioLinkedApps.Add(item);
            items.Add(item);
        }

        if (items.Count == 0 || IsTestHost()) return;

        var token = _lifecycleCts.Token;
        Task.Run(() =>
        {
            foreach (var item in items)
            {
                if (token.IsCancellationRequested || _disposed || generation != Volatile.Read(ref _linkedAppsIconGeneration))
                    return;

                var icon = ExtractAppIcon(item.Path);
                if (icon == null) continue;

                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished && dispatcher.Thread.IsAlive)
                {
                    dispatcher.InvokeAsync(() =>
                    {
                        if (!token.IsCancellationRequested && !_disposed && generation == Volatile.Read(ref _linkedAppsIconGeneration))
                        {
                            item.Icon = icon;
                        }
                    });
                }
            }
        }, token);
    }

    private static ImageSource? ExtractAppIcon(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;
            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception ex)
        {
            LogManager.Debug($"App icon extraction failed for {Path.GetFileName(path)}: {ex.Message}", "ScenarioVM");
            return null;
        }
    }

    private void RefreshCurvePresets()
    {
        ScenarioCurvePresets.Clear();
        foreach (string preset in new[] { "Quiet", "Balanced", "Performance", "Turbo" }) ScenarioCurvePresets.Add(preset);
        string saved = SettingsManager.GetString("FanCurvePresets", string.Empty);
        foreach (string preset in saved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!string.Equals(preset, "Auto", StringComparison.OrdinalIgnoreCase) && !ScenarioCurvePresets.Contains(preset))
            {
                ScenarioCurvePresets.Add(preset);
            }
        }
    }

    private void NotifyScenarioEditorChanged()
    {
        OnPropertyChanged(nameof(ScenarioName));
        OnPropertyChanged(nameof(ScenarioAcMode));
        OnPropertyChanged(nameof(ScenarioDcMode));
        OnPropertyChanged(nameof(ScenarioFanMode));
        OnPropertyChanged(nameof(ScenarioFanControlKind));
        OnPropertyChanged(nameof(IsScenarioFixedFan));
        OnPropertyChanged(nameof(IsScenarioCurveFan));
        OnPropertyChanged(nameof(ScenarioFanSpeedCpu));
        OnPropertyChanged(nameof(ScenarioFanSpeedGpu));
        OnPropertyChanged(nameof(ScenarioCurvePreset));
        OnPropertyChanged(nameof(ScenarioBacklightTimeout));
        OnPropertyChanged(nameof(ScenarioLightingEffect));
        OnPropertyChanged(nameof(ScenarioAppSyncEnabled));
        OnPropertyChanged(nameof(ScenarioZoneColor1));
        OnPropertyChanged(nameof(ScenarioZoneColor2));
        OnPropertyChanged(nameof(ScenarioZoneColor3));
        OnPropertyChanged(nameof(ScenarioZoneColor4));
        OnPropertyChanged(nameof(IsSelectedScenarioActive));
    }
}
