/// <summary>An Explorer window opened to pick a file for another program's Open or Save window: a bar says so, double-click or Enter on a file picks it and closes the window; Cancel, Esc or closing it picks nothing.</summary>
using System.Windows;
using System.Windows.Controls;
using FileHub.UI.Common;
using FileHub.UI.Explorer;

namespace FileHub.UI.Explorer
{
    public partial class ExplorerWindow
    {
        private Action<string>? _picking;
        private Border? _pickBar;
        private RowDefinition? _pickRow;
        /// <summary>Opened for picking: its folder and size aren't kept as the last window's.</summary>
        private bool _forPick;

        public bool Picking => _picking != null;

        public void StartPick(string program, Action<string> picked)
        {
            _picking = picked; _forPick = true;
            Closed += (_, _) => _picking = null;   // Cancel, Esc and the X: nothing is picked
            var text = new TextBlock
            {
                Text = $"Picking a file for {program}: double-click it, or select it and press Enter. You press Open or Save there yourself.",
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 12, 0),
            };
            var cancel = new Button { Name = "PickCancel", Content = "Cancel", MinWidth = 90, Margin = new Thickness(0, 6, 10, 6) };
            UI.Common.KeyDispatcher.SetTipKey(cancel, UI.Common.KeyDispatcher.None);
            cancel.Click += (_, _) => Close();
            var bar = new DockPanel();
            DockPanel.SetDock(cancel, Dock.Right);
            bar.Children.Add(cancel); bar.Children.Add(text);
            _pickBar = new Border { Child = bar, BorderThickness = new Thickness(0, 2, 0, 0) };
            _pickBar.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            _pickBar.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
            Grid.SetRow(_pickBar, Root.RowDefinitions.Count);
            Root.RowDefinitions.Add(_pickRow = new RowDefinition { Height = GridLength.Auto });
            Root.Children.Add(_pickBar);
        }

        /// <summary>A file was opened in a picking window: hands it over and closes. False: this one can't be picked.</summary>
        public bool Pick(FileItem item)
        {
            if (_picking is not { } picked || item.InArchive || !Core.Shell.OpenSaveText.IsPath(item.FullPath)) return false;
            _picking = null;
            picked(item.FullPath);
            Close();
            return true;
        }

        /// <summary>The program's window is gone: an ordinary window from here on.</summary>
        public void EndPick()
        {
            if (_picking == null) return;
            _picking = null;
            Root.Children.Remove(_pickBar);
            Root.RowDefinitions.Remove(_pickRow!);
        }
    }
}

namespace FileHub
{
    public partial class App
    {
        /// <summary>A new Explorer window of its own for "Pick in FileHub".</summary>
        public static ExplorerWindow NewPickWindow(string? folder)
        {
            ShowExplorer(folder, newWindow: true);
            return Instance._explorers[^1];
        }
    }
}
