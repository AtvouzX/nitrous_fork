using System.Windows.Media;
using Nitrous.Mvvm;

namespace Nitrous.Ui;

/// <summary>App Sync list row: app icon + display name; full path kept for matching/tooltip.</summary>
public sealed class ScenarioAppItem : ObservableObject
{
    public required string Path { get; init; }
    public required string DisplayName { get; init; }

    private ImageSource? _icon;

    public ImageSource? Icon
    {
        get => _icon;
        set => SetProperty(ref _icon, value);
    }
}
