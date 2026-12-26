using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FileHub.Core.Shell;

namespace FileHub.UI.Tools;

/// <summary>Asks for an archive's password, or for a new one (typed twice). What's typed is hidden unless "Show" is ticked, and goes to nobody but the caller.</summary>
internal sealed class ZipPasswordWindow : Window
{
    private readonly Box _first = new("ZipPassword", "Password"), _again = new("ZipPasswordAgain", "The same password again");
    private readonly TextBlock _problem = new() { Name = "ZipPasswordProblem", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly RadioButton _zip = new() { Name = "ZipPasswordZip", GroupName = "kind", Margin = new Thickness(0, 12, 0, 0), IsChecked = true, Content = Words(".zip: other programs can open it too, but not Windows' own Explorer. The file names stay readable.") };
    private readonly RadioButton _seven = new() { Name = "ZipPasswordSeven", GroupName = "kind", Margin = new Thickness(0, 6, 0, 0), Content = Words(".7z: hides the file names too. Needs 7-Zip or FileHub to open.") };
    private string? _password;   // taken when OK is pressed: a closed window's boxes count as hidden

    private string Ext => _seven.IsChecked == true ? ".7z" : ".zip";

    private ZipPasswordWindow(string title, string says, bool making)
    {
        Title = title;
        FileReportWindow.Dress(this);
        Width = 440; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        var show = new CheckBox { Name = "ZipPasswordShow", Content = "Show password", Margin = new Thickness(0, 8, 0, 0) };
        show.Click += (_, _) => { _first.Show(show.IsChecked == true); _again.Show(show.IsChecked == true); };
        var ok = new Button { Name = "ZipPasswordOk", Content = "OK", IsDefault = true, MinWidth = 80 };
        ok.Click += (_, _) =>
        {
            if ((making ? ZipPassword.Refused(_first.Text, _again.Text, Ext) : _first.Text.Length == 0 ? "Type the password." : null) is { } why) { Say(why); if (App.TestMode) Platform.Log.Info("Test password refused: " + why); return; }
            _password = _first.Text;
            Close();
        };
        var cancel = new Button { Name = "ZipPasswordCancel", Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close();
        _problem.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
        AutomationProperties.SetLiveSetting(_problem, AutomationLiveSetting.Assertive);
        var all = new StackPanel { Margin = new Thickness(16), Children = { Words(says), _first } };
        if (making) { all.Children.Add(new TextBlock { Text = "The same again:", Margin = new Thickness(0, 8, 0, 0) }); all.Children.Add(_again); }
        all.Children.Add(show);
        all.Children.Add(_problem);
        if (making) { all.Children.Add(_zip); all.Children.Add(_seven); }
        all.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Children = { ok, cancel } });
        Content = all;
        Loaded += (_, _) => { if (!App.TestMode) _first.Take(); };
    }

    private void Wait(IntPtr owner)
    {
        if (App.TestMode) Platform.Log.Info($"Test password question: {Title}{(_problem.Text.Length > 0 ? ", again" : "")}");
        FileReportWindow.Wait(this, owner);
    }

    private static TextBlock Words(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private void Say(string why) { _problem.Text = why; _problem.Visibility = Visibility.Visible; }

    /// <summary>The password typed for this archive; null when cancelled.</summary>
    /// <param name="then">what the user has to do afterwards</param>
    public static string? Ask(IntPtr owner, string archive, bool wrong, string then = "")
    {
        string name = System.IO.Path.GetFileName(archive);
        var w = new ZipPasswordWindow("Password for " + name, $"\"{name}\" is protected with a password. FileHub remembers it until it closes.{(then.Length > 0 ? " " + then : "")}", making: false);
        if (wrong) w.Say("That password doesn't open it. Mind capitals and the keyboard's language, and try again.");
        w.Wait(owner);
        return w._password;
    }

    /// <summary>A new archive's password and its kind (".zip" or ".7z"); null when cancelled.</summary>
    public static (string Password, string Ext)? New(IntPtr owner, string name)
    {
        var w = new ZipPasswordWindow("Compress with a password", $"Password for the new archive \"{name}\". Nobody can open it without, so keep it somewhere safe.", making: true);
        w.Wait(owner);
        return w._password is { } password ? (password, w.Ext) : null;
    }

    /// <summary>A password box that can show what's in it.</summary>
    private sealed class Box : Grid
    {
        private readonly PasswordBox _hidden = new() { MinHeight = 32, Padding = new Thickness(6, 5, 6, 5), VerticalContentAlignment = VerticalAlignment.Center };
        private readonly TextBox _shown = new() { Visibility = Visibility.Collapsed, IsUndoEnabled = false };

        public Box(string name, string says)
        {
            Margin = new Thickness(0, 6, 0, 0);
            _hidden.Name = name; _shown.Name = name + "Shown";
            foreach (Control c in new Control[] { _hidden, _shown }) { AutomationProperties.SetName(c, says); Children.Add(c); }
            _hidden.SetResourceReference(Control.BackgroundProperty, "InputBackgroundBrush");
            _hidden.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            _hidden.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
            _hidden.SetResourceReference(PasswordBox.CaretBrushProperty, "TextBrush");
        }

        public string Text => _shown.Visibility == Visibility.Visible ? _shown.Text : _hidden.Password;
        public void Take() => _hidden.Focus();

        public void Show(bool on)
        {
            if (on) _shown.Text = _hidden.Password; else { _hidden.Password = _shown.Text; _shown.Clear(); }
            _shown.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            _hidden.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
