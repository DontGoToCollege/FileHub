using System.Windows;
using System.Windows.Controls;
using FileHub.Core.Settings;
using FileHub.Core.Update;

namespace FileHub.UI.Hub;

/// <summary>Hub → Settings: this version, whether a newer one is there (<see cref="Updater"/>), Check now, Restart to update, and
/// the switch for doing it by itself.</summary>
public sealed class UpdateCard : UserControl
{
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button _check = new() { Name = "CheckForUpdate", Content = "Check now", Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _restart = new() { Name = "RestartToUpdate", Content = "Restart to update", ToolTip = "Closes FileHub, installs the new version and opens it again" };
    private string? _refused;

    public UpdateCard()
    {
        var title = new TextBlock { Text = "Updates", Margin = new Thickness(0, 0, 0, 8) };
        title.SetResourceReference(StyleProperty, "SectionHeader");
        _status.SetResourceReference(StyleProperty, "Secondary");
        _restart.SetResourceReference(StyleProperty, "AccentButton");
        var auto = new CheckBox { Name = "KeepUpToDate", Content = "Keep FileHub up to date (new versions come from its GitHub page and are installed when it next starts)", IsChecked = AppSettings.Current.General.KeepUpToDate, Margin = new Thickness(0, 10, 0, 0) };
        auto.Click += (_, _) => Updater.SetAutomatic(auto.IsChecked == true);
        _check.Click += (_, _) => { _refused = null; _ = Task.Run(() => Updater.CheckAsync(asked: true)); };
        _restart.Click += async (_, _) => { _refused = await Updater.RestartNow(); Show(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(_check); buttons.Children.Add(_restart);
        var all = new StackPanel();
        foreach (var part in new UIElement[] { title, new TextBlock { Text = "This is version " + App.Version }, _status, auto, buttons }) all.Children.Add(part);
        var card = new Border { Child = all };
        card.SetResourceReference(StyleProperty, "Card");
        Content = card;
        void OnChanged() => Dispatcher.BeginInvoke(Show);
        Loaded += (_, _) => { Updater.Changed += OnChanged; Show(); };
        Unloaded += (_, _) => Updater.Changed -= OnChanged;
    }

    private void Show()
    {
        _status.Text = _refused ?? Updater.Status;
        _check.IsEnabled = !Updater.Busy;
        _restart.Visibility = Updater.ReadyVersion != null && !Updater.Busy ? Visibility.Visible : Visibility.Collapsed;
    }
}
