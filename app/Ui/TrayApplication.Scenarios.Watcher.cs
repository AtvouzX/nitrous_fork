using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Nitrous.Helpers;
using Nitrous.Hooks;
using Nitrous.Managers;

namespace Nitrous.Ui;

public partial class TrayApplication
{
    internal void StartScenarioWatcher()
    {
        try
        {
            _foregroundWatcher = new ForegroundAppWatcher();
            _foregroundWatcher.ForegroundExeChanged += OnForegroundExeChanged;
            _scenarioDebounceTimer = new System.Threading.Timer(OnScenarioDebounceElapsed, null, Timeout.Infinite, Timeout.Infinite);
            SystemEvents.SessionSwitch += OnScenarioSessionSwitch;
            _foregroundWatcher.Start();
        }
        catch (Exception ex)
        {
            LogManager.Warn($"Scenario watcher start failed: {ex.Message}", "AppSync");
        }
    }

    private void OnScenarioSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            lock (_syncStateLock)
            {
                _scenarioSessionLocked = true;
                _pendingForegroundExe = null;
            }
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            lock (_syncStateLock) { _scenarioSessionLocked = false; }
            _foregroundWatcher?.RaiseCurrentForeground();
        }
    }

    private void OnForegroundExeChanged(object? sender, string? exeFileName)
    {
        if (exeFileName == null) return;

        lock (_syncStateLock)
        {
            if (_scenarioSessionLocked) return;

            // Manual apply suppresses App Sync re-match for the same foreground exe
            // until focus moves to a different exe. Prevents watcher fighting the user.
            if (_suppressedForegroundExe != null)
            {
                if (string.Equals(exeFileName, _suppressedForegroundExe, StringComparison.OrdinalIgnoreCase)) return;
                _suppressedForegroundExe = null;
            }

            if (string.Equals(exeFileName, _lastForegroundExe, StringComparison.OrdinalIgnoreCase)) return;

            _pendingForegroundExe = exeFileName;
            try
            {
                _scenarioDebounceTimer?.Change(750, Timeout.Infinite);
            }
            catch (ObjectDisposedException ex)
            {
                LogManager.Debug($"Scenario debounce timer disposed during shutdown: {ex.Message}", "AppSync");
            }
        }
    }

    private async void OnScenarioDebounceElapsed(object? state)
    {
        try
        {
            string? exe;
            lock (_syncStateLock)
            {
                exe = _pendingForegroundExe;
                _pendingForegroundExe = null;
                if (exe == null || _scenarioSessionLocked) return;
                _lastForegroundExe = exe;
            }
            if (!ScenarioStore.IsEnabled) return;

            var profiles = ScenarioStore.LoadProfiles();

            // Only an exe explicitly linked to an enabled profile can become a
            // combine contributor. Unmatched foreground apps must never be
            // attributed to the currently active profile.
            var matchedProfile = ScenarioResolver.FindLinkedProfile(profiles, exe);
            if (matchedProfile == null) return;

            AddSyncContributor(exe, matchedProfile.Id);

            bool onlyMatchedContributor;
            string? syncActiveId;
            lock (_syncStateLock)
            {
                onlyMatchedContributor = _syncContributors.All(c => c.ProfileId == matchedProfile.Id);
                syncActiveId = _appSyncActiveId;
            }

            bool alreadyApplied = matchedProfile.Id == ScenarioStore.GetActiveId()
                                  && syncActiveId == matchedProfile.Id
                                  && onlyMatchedContributor;
            if (alreadyApplied)
            {
                WatchContributors();
                return;
            }

            await RecomputeSyncContributorsAsync();
        }
        catch (Exception ex)
        {
            LogManager.Warn($"App Sync switch failed: {ex.Message}", "AppSync");
        }
    }

    private void AddSyncContributor(string exeFileName, string profileId)
    {
        lock (_syncStateLock)
        {
            _syncContributors.RemoveAll(c => string.Equals(c.Exe, exeFileName, StringComparison.OrdinalIgnoreCase));
            _syncContributors.Add((exeFileName, profileId));
        }
    }

    /// <summary>
    /// Rebuilds the effective App Sync state from every linked app still running:
    /// one contributor applies its profile; several merge per setting (highest wins
    /// per group, see ScenarioCombiner); none reverts to the selected profile.
    /// Event-driven via Process.Exited; no polling.
    /// </summary>
    private async Task RecomputeSyncContributorsAsync()
    {
        if (Volatile.Read(ref _cleanedUp) != 0) return;
        bool acquired = false;
        try
        {
            await _scenarioApplyGate.WaitAsync(_engineCts.Token).ConfigureAwait(false);
            acquired = true;
            if (Volatile.Read(ref _cleanedUp) != 0) return;
            await RecomputeSyncContributorsCoreAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException ex)
        {
            LogManager.Debug($"App Sync recompute aborted after dispose: {ex.Message}", "AppSync");
        }
        finally
        {
            if (acquired)
            {
                try { _scenarioApplyGate.Release(); }
                catch (ObjectDisposedException ex)
                {
                    LogManager.Debug($"App Sync gate already disposed on release: {ex.Message}", "AppSync");
                }
            }
        }
    }

    private async Task RecomputeSyncContributorsCoreAsync()
    {
        var profiles = ScenarioStore.LoadProfiles();

        List<(string Exe, string ProfileId)> contributors;
        string? syncActiveId;
        bool syncIsCombined;
        lock (_syncStateLock)
        {
            // Rare event path (match/exit only): process checks under the gate are fine.
            _syncContributors.RemoveAll(c => !IsExeRunning(c.Exe));
            contributors = [.. _syncContributors];
            syncActiveId = _appSyncActiveId;
            syncIsCombined = _appSyncIsCombined;
        }

        if (contributors.Count == 0)
        {
            // Discover a linked app that runs but never took focus.
            var discovered = ScenarioResolver.FindRunningLinkedProfile(profiles, syncActiveId, IsExeRunning);
            if (discovered != null)
            {
                AddSyncContributor(discovered.Value.ExeFileName, discovered.Value.Profile.Id);
                lock (_syncStateLock) { contributors = [.. _syncContributors]; }
            }
        }

        if (contributors.Count == 0)
        {
            var exitResolution = ScenarioResolver.ResolveAppExit(
                profiles, ScenarioStore.GetActiveId(), ScenarioStore.GetSelectedId(), syncActiveId, syncIsCombined);
            ClearSyncState();
            if (exitResolution.Reason == ScenarioSwitchReason.Revert)
            {
                await ApplyScenarioCoreAsync(exitResolution.TargetActiveId, "AppSync:Exit").ConfigureAwait(false);
            }
            return;
        }

        var contributorProfiles = new List<ScenarioProfile>();
        foreach (var contributor in contributors)
        {
            var profile = ScenarioResolver.FindProfile(profiles, contributor.ProfileId);
            if (profile != null && contributorProfiles.All(p => p.Id != profile.Id))
            {
                contributorProfiles.Add(profile);
            }
        }

        if (contributorProfiles.Count == 0)
        {
            ClearSyncState();
            return;
        }

        var effective = contributorProfiles.Count == 1
            ? contributorProfiles[0]
            : ScenarioCombiner.Combine(contributorProfiles);
        lock (_syncStateLock)
        {
            _appSyncActiveId = effective.Id;
            _appSyncIsCombined = contributorProfiles.Count > 1;
        }

        await ApplyScenarioProfileCoreAsync(effective, contributorProfiles.Count == 1 ? "AppSync:Match" : "AppSync:Combine").ConfigureAwait(false);
        WatchContributors();
    }

    private void WatchContributors()
    {
        ClearProcessWatches();

        List<string> contributorExes;
        lock (_syncStateLock)
        {
            if (Volatile.Read(ref _cleanedUp) != 0) return;
            _appExitTimer ??= new System.Threading.Timer(OnAppExitCheck, null, Timeout.Infinite, Timeout.Infinite);
            contributorExes = _syncContributors.Select(c => c.Exe).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        var newWatches = new List<Process>();
        foreach (string exe in contributorExes)
        {
            string processName = Path.GetFileNameWithoutExtension(exe);
            try
            {
                foreach (var process in Process.GetProcessesByName(processName))
                {
                    try
                    {
                        process.EnableRaisingEvents = true;
                        process.Exited += OnWatchedAppExited;
                        newWatches.Add(process);
                    }
                    catch (Exception ex)
                    {
                        LogManager.Debug($"App Sync watch failed for pid {process.Id}: {ex.Message}", "AppSync");
                        process.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.Warn($"App Sync watch setup failed: {ex.Message}", "AppSync");
            }
        }

        lock (_syncStateLock)
        {
            if (Volatile.Read(ref _cleanedUp) == 0)
            {
                _watchedAppProcesses.AddRange(newWatches);
                return;
            }
        }

        foreach (var process in newWatches)
        {
            try { process.Exited -= OnWatchedAppExited; process.Dispose(); }
            catch (Exception ex) { LogManager.Debug($"App Sync late cleanup failed: {ex.Message}", "AppSync"); }
        }
    }

    private void OnWatchedAppExited(object? sender, EventArgs e)
    {
        // Short delay absorbs exit/restart races before the still-running check.
        lock (_syncStateLock)
        {
            try { _appExitTimer?.Change(1000, Timeout.Infinite); }
            catch (ObjectDisposedException ex)
            {
                LogManager.Debug($"App Sync exit timer disposed: {ex.Message}", "AppSync");
            }
        }
    }

    private static bool IsExeRunning(string exeFileName)
    {
        try
        {
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exeFileName));
            bool any = processes.Length > 0;
            foreach (var p in processes) p.Dispose();
            return any;
        }
        catch (Exception ex)
        {
            LogManager.Debug($"App Sync running check failed for {exeFileName}: {ex.Message}", "AppSync");
            return false;
        }
    }

    private async void OnAppExitCheck(object? state)
    {
        try
        {
            bool hasContributors;
            lock (_syncStateLock) { hasContributors = _syncContributors.Count > 0; }
            if (!hasContributors || !ScenarioStore.IsEnabled) return;
            await RecomputeSyncContributorsAsync();
        }
        catch (Exception ex)
        {
            LogManager.Warn($"App Sync exit check failed: {ex.Message}", "AppSync");
        }
    }

    private void ClearProcessWatches()
    {
        List<Process> snapshot;
        lock (_syncStateLock)
        {
            if (_watchedAppProcesses.Count == 0) return;
            snapshot = [.. _watchedAppProcesses];
            _watchedAppProcesses.Clear();
        }

        foreach (var process in snapshot)
        {
            try
            {
                process.Exited -= OnWatchedAppExited;
                process.Dispose();
            }
            catch (Exception ex)
            {
                LogManager.Debug($"App Sync watch cleanup failed: {ex.Message}", "AppSync");
            }
        }
    }

    internal void SuppressPendingForegroundForManualApply()
    {
        lock (_syncStateLock)
        {
            _suppressedForegroundExe = _pendingForegroundExe ?? _lastForegroundExe;
            _pendingForegroundExe = null;
            try
            {
                _scenarioDebounceTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
            catch (ObjectDisposedException ex)
            {
                LogManager.Debug($"Scenario debounce timer disposed during manual suppress: {ex.Message}", "AppSync");
            }
        }
    }

    internal void SeedPendingForegroundForTesting(string pendingExe, string? lastExe = null)
    {
        lock (_syncStateLock)
        {
            _pendingForegroundExe = pendingExe;
            _lastForegroundExe = lastExe;
        }
    }

    internal string? SuppressedForegroundExeForTesting
    {
        get { lock (_syncStateLock) return _suppressedForegroundExe; }
    }

    internal string? PendingForegroundExeForTesting
    {
        get { lock (_syncStateLock) return _pendingForegroundExe; }
    }

    internal void ClearSyncState()
    {
        ClearProcessWatches();
        lock (_syncStateLock)
        {
            _syncContributors.Clear();
            _appSyncActiveId = null;
            _appSyncIsCombined = false;
        }
    }
}
