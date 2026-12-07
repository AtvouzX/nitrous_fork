using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Managers;
using Nitrous.Mvvm;

namespace Nitrous.Ui;

public partial class DashboardViewModel
{
    private readonly ObservableCollection<ScenarioProfile> _scenarioProfiles = [];
    private ScenarioProfile? _selectedScenario;
    private bool _scenarioEnabled;
    private bool _scenarioRgbSupported;
    private int _scenarioRgbProbeStarted;
    private int _linkedAppsIconGeneration;
    private string _activeScenarioId = string.Empty;
    private string? _lastScenarioPayload;
    private string? _lastProfilesJson;
    private bool _hasUnsavedScenarioEdits;

    public ObservableCollection<ScenarioProfile> ScenarioProfiles => _scenarioProfiles;

    public ObservableCollection<PowerProfile> ScenarioAcPowerModes { get; } = [];
    public ObservableCollection<PowerProfile> ScenarioDcPowerModes { get; } = [];
    public ObservableCollection<PowerProfile> ScenarioPowerModes => ScenarioAcPowerModes;

    /// <summary>False on single-color / unreachable keyboards: RGB effect and zone editors hide.</summary>
    public bool ScenarioRgbSupported
    {
        get => _scenarioRgbSupported;
        private set => SetProperty(ref _scenarioRgbSupported, value);
    }

    public IReadOnlyList<FanProfile> ScenarioFanModes { get; } =
        [FanProfile.Auto, FanProfile.Quiet, FanProfile.Medium, FanProfile.Max];

    public IReadOnlyList<KeyboardEffect> ScenarioEffects { get; } =
        [KeyboardEffect.Static, KeyboardEffect.Breathing, KeyboardEffect.Neon, KeyboardEffect.Wave,
         KeyboardEffect.Shifting, KeyboardEffect.Zoom, KeyboardEffect.Meteor, KeyboardEffect.Twinkling];

    public ObservableCollection<string> ScenarioCurvePresets { get; } = ["Balanced"];
    public ObservableCollection<ScenarioAppItem> ScenarioLinkedApps { get; } = [];

    public IReadOnlyList<string> ScenarioFanControlKinds { get; } = ["Auto", "Quiet", "Max", "Fixed Speed", "Curve"];

    /// <summary>
    /// Single fan control choice shown to the user. Maps onto FanMode + FanCurvePreset:
    /// Auto/Quiet/Max are EC preset modes, Fixed Speed locks custom percents,
    /// Curve follows a temperature fan-curve preset.
    /// </summary>
    public string ScenarioFanControlKind
    {
        get
        {
            if (_selectedScenario == null) return "Auto";
            if (_selectedScenario.FanCurvePreset != "Auto") return "Curve";
            return _selectedScenario.FanMode switch
            {
                FanProfile.Medium => "Fixed Speed",
                FanProfile.Quiet => "Quiet",
                FanProfile.Max => "Max",
                _ => "Auto",
            };
        }
        set
        {
            if (_selectedScenario == null) return;
            switch (value)
            {
                case "Quiet":
                    _selectedScenario.FanMode = FanProfile.Quiet;
                    _selectedScenario.FanCurvePreset = "Auto";
                    break;
                case "Max":
                    _selectedScenario.FanMode = FanProfile.Max;
                    _selectedScenario.FanCurvePreset = "Auto";
                    break;
                case "Fixed Speed":
                    _selectedScenario.FanMode = FanProfile.Medium;
                    _selectedScenario.FanCurvePreset = "Auto";
                    break;
                case "Curve":
                    _selectedScenario.FanMode = FanProfile.Medium;
                    if (_selectedScenario.FanCurvePreset == "Auto")
                    {
                        _selectedScenario.FanCurvePreset = ScenarioCurvePresets.Contains("Balanced")
                            ? "Balanced"
                            : ScenarioCurvePresets.Count > 0 ? ScenarioCurvePresets[0] : "Balanced";
                    }
                    break;
                default:
                    _selectedScenario.FanMode = FanProfile.Auto;
                    _selectedScenario.FanCurvePreset = "Auto";
                    break;
            }
            _hasUnsavedScenarioEdits = true;
            NotifyFanControlChanged();
        }
    }

    public bool IsScenarioFixedFan => ScenarioFanControlKind == "Fixed Speed";
    public bool IsScenarioCurveFan => ScenarioFanControlKind == "Curve";

    private void NotifyFanControlChanged()
    {
        OnPropertyChanged(nameof(ScenarioFanControlKind));
        OnPropertyChanged(nameof(IsScenarioFixedFan));
        OnPropertyChanged(nameof(IsScenarioCurveFan));
        OnPropertyChanged(nameof(ScenarioFanMode));
        OnPropertyChanged(nameof(ScenarioCurvePreset));
    }

    public ICommand CreateScenarioCommand { get; private set; } = null!;
    public ICommand DuplicateScenarioCommand { get; private set; } = null!;
    public ICommand DeleteScenarioCommand { get; private set; } = null!;
    public ICommand SaveScenarioCommand { get; private set; } = null!;
    public ICommand ApplyScenarioCommand { get; private set; } = null!;
    public ICommand RestoreScenarioCommand { get; private set; } = null!;

    private void InitializeScenarios()
    {
        ScenarioAcPowerModes.Clear();
        ScenarioAcPowerModes.Add(PowerProfile.Quiet);
        ScenarioAcPowerModes.Add(PowerProfile.Balanced);
        ScenarioAcPowerModes.Add(PowerProfile.Performance);
        if (IsTurboSupported) ScenarioAcPowerModes.Add(PowerProfile.Turbo);

        ScenarioDcPowerModes.Clear();
        if (IsEcoSupported) ScenarioDcPowerModes.Add(PowerProfile.Eco);
        ScenarioDcPowerModes.Add(PowerProfile.Quiet);
        ScenarioDcPowerModes.Add(PowerProfile.Balanced);
        ScenarioDcPowerModes.Add(PowerProfile.Performance);
        if (IsTurboSupported) ScenarioDcPowerModes.Add(PowerProfile.Turbo);

        if (IsTestHost())
        {
            try
            {
                ScenarioRgbSupported = AcerKeyboard.IsAvailable()
                                       && AcerCapabilitiesProvider.Current.Smbios.KeyboardColor != 1;
            }
            catch (Exception ex)
            {
                ScenarioRgbSupported = false;
                LogManager.Debug($"Scenario RGB support probe failed: {ex.Message}", "ScenarioVM");
            }
        }
        else
        {
            _scenarioRgbSupported = false;
        }

        CreateScenarioCommand = new RelayCommand(_ => RunScenarioAction(CreateScenario), _ => _scenarioProfiles.Count < ScenarioProfileCodec.MaxProfiles);
        DuplicateScenarioCommand = new RelayCommand(_ => RunScenarioAction(DuplicateScenario), _ => _selectedScenario != null && _scenarioProfiles.Count < ScenarioProfileCodec.MaxProfiles);
        DeleteScenarioCommand = new RelayCommand(_ => RunScenarioAction(DeleteScenario), _ => _selectedScenario != null && _scenarioProfiles.Count > 1);
        SaveScenarioCommand = new RelayCommand(_ => RunScenarioAction(SaveScenarios), _ => _selectedScenario != null);
        ApplyScenarioCommand = new RelayCommand(_ => RunScenarioAction(ApplyScenario), _ => _selectedScenario != null);
        RestoreScenarioCommand = new RelayCommand(_ => RunScenarioAction(RestoreScenario), _ => _selectedScenario != null);

        ReloadScenarios();
    }

    internal void EnsureScenarioRgbProbedAsync(Func<bool>? probeOverride = null)
    {
        if (IsTestHost() && probeOverride == null) return;
        if (Interlocked.CompareExchange(ref _scenarioRgbProbeStarted, 1, 0) != 0) return;

        var startupToken = _lifecycleCts.Token;
        Task.Run(() =>
        {
            if (startupToken.IsCancellationRequested || _disposed) return;
            bool supported = false;
            try
            {
                supported = probeOverride != null
                    ? probeOverride()
                    : AcerKeyboard.IsAvailable() && AcerCapabilitiesProvider.Current.Smbios.KeyboardColor != 1;
            }
            catch (Exception ex)
            {
                LogManager.Debug($"Scenario RGB support probe failed: {ex.Message}", "ScenarioVM");
            }
            if (startupToken.IsCancellationRequested || _disposed) return;

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished && dispatcher.Thread.IsAlive)
            {
                dispatcher.InvokeAsync(() =>
                {
                    if (!startupToken.IsCancellationRequested && !_disposed)
                    {
                        ScenarioRgbSupported = supported;
                    }
                });
            }
            else if (!startupToken.IsCancellationRequested && !_disposed)
            {
                ScenarioRgbSupported = supported;
            }
        }, startupToken);
    }

    public bool ScenarioEnabled
    {
        get => _scenarioEnabled;
        set
        {
            if (!SetProperty(ref _scenarioEnabled, value)) return;
            try { ScenarioStore.SetEnabled(value); }
            catch (Exception ex) { LogManager.Warn($"Scenario enable save failed: {ex.Message}", "ScenarioVM"); }
        }
    }

    public ScenarioProfile? SelectedScenario
    {
        get => _selectedScenario;
        set
        {
            if (!SetProperty(ref _selectedScenario, value)) return;
            RefreshLinkedApps();
            NotifyScenarioEditorChanged();
        }
    }

    public bool IsSelectedScenarioActive =>
        _selectedScenario != null && _selectedScenario.Id == _activeScenarioId;

    public bool IsScenarioLimitReached => _scenarioProfiles.Count >= ScenarioProfileCodec.MaxProfiles;

    // ---- Editor proxies (write into SelectedScenario; Save persists) ----

    public string ScenarioName
    {
        get => _selectedScenario?.Name ?? string.Empty;
        set { if (_selectedScenario != null) { _selectedScenario.Name = value; _hasUnsavedScenarioEdits = true; } }
    }

    public PowerProfile ScenarioAcMode
    {
        get => _selectedScenario?.AcMode ?? PowerProfile.Balanced;
        set
        {
            if (_selectedScenario != null)
            {
                _selectedScenario.AcMode = value == PowerProfile.Eco ? PowerProfile.Balanced : value;
                _hasUnsavedScenarioEdits = true;
            }
        }
    }

    public PowerProfile ScenarioDcMode
    {
        get => _selectedScenario?.DcMode ?? PowerProfile.Balanced;
        set { if (_selectedScenario != null) { _selectedScenario.DcMode = value; _hasUnsavedScenarioEdits = true; } }
    }

    public FanProfile ScenarioFanMode
    {
        get => _selectedScenario?.FanMode ?? FanProfile.Auto;
        set { if (_selectedScenario != null) { _selectedScenario.FanMode = value; _hasUnsavedScenarioEdits = true; NotifyFanControlChanged(); } }
    }

    public int ScenarioFanSpeedCpu
    {
        get => _selectedScenario?.CustomFanSpeedCpu ?? 50;
        set
        {
            if (_selectedScenario == null) return;
            _selectedScenario.CustomFanSpeedCpu = Math.Clamp(value, 0, 100);
            _hasUnsavedScenarioEdits = true;
            OnPropertyChanged(nameof(ScenarioFanSpeedCpu));
        }
    }

    public int ScenarioFanSpeedGpu
    {
        get => _selectedScenario?.CustomFanSpeedGpu ?? 50;
        set
        {
            if (_selectedScenario == null) return;
            _selectedScenario.CustomFanSpeedGpu = Math.Clamp(value, 0, 100);
            _hasUnsavedScenarioEdits = true;
            OnPropertyChanged(nameof(ScenarioFanSpeedGpu));
        }
    }

    public string ScenarioCurvePreset
    {
        get => _selectedScenario?.FanCurvePreset ?? "Auto";
        set
        {
            if (_selectedScenario != null)
            {
                _selectedScenario.FanCurvePreset = value;
                if (!string.Equals(value, "Auto", StringComparison.OrdinalIgnoreCase))
                {
                    _selectedScenario.FanMode = FanProfile.Medium;
                }
                _hasUnsavedScenarioEdits = true;
                NotifyFanControlChanged();
            }
        }
    }

    public bool ScenarioBacklightTimeout
    {
        get => _selectedScenario?.BacklightTimeout ?? true;
        set { if (_selectedScenario != null) { _selectedScenario.BacklightTimeout = value; _hasUnsavedScenarioEdits = true; } }
    }

    public KeyboardEffect ScenarioLightingEffect
    {
        get => _selectedScenario?.LightingEffect ?? KeyboardEffect.Static;
        set { if (_selectedScenario != null) { _selectedScenario.LightingEffect = value; _hasUnsavedScenarioEdits = true; } }
    }

    public bool ScenarioAppSyncEnabled
    {
        get => _selectedScenario?.AppSyncEnabled ?? true;
        set { if (_selectedScenario != null) { _selectedScenario.AppSyncEnabled = value; _hasUnsavedScenarioEdits = true; } }
    }

    public string ScenarioZoneColor1
    {
        get => ZoneColor(0);
        set => SetZoneColor(0, value);
    }

    public string ScenarioZoneColor2
    {
        get => ZoneColor(1);
        set => SetZoneColor(1, value);
    }

    public string ScenarioZoneColor3
    {
        get => ZoneColor(2);
        set => SetZoneColor(2, value);
    }

    public string ScenarioZoneColor4
    {
        get => ZoneColor(3);
        set => SetZoneColor(3, value);
    }

    private string ZoneColor(int index) =>
        _selectedScenario != null && index < _selectedScenario.ZoneColors.Count
            ? _selectedScenario.ZoneColors[index]
            : "#FFFFFF";

    private void SetZoneColor(int index, string value)
    {
        if (_selectedScenario == null) return;
        while (_selectedScenario.ZoneColors.Count <= index) _selectedScenario.ZoneColors.Add("#FFFFFF");
        _selectedScenario.ZoneColors[index] = value;
        _hasUnsavedScenarioEdits = true;
    }
}
