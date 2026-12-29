using System.IO;
using System.Windows;
using System.Windows.Controls;
using FileHub.Core.Search;
using FileHub.Core.Shell;
using FileHub.Platform;

namespace FileHub.UI.Hub;

/// <summary>Where FileHub's data is, what it weighs, and moving, copying or bringing it (<see cref="DataFolder"/> does the work).</summary>
public partial class MigrationPage : UserControl, IRefreshablePage
{
    public MigrationPage() => InitializeComponent();

    public async void RefreshPage()
    {
        string dir = Paths.DataDir;
        bool here = string.Equals(dir, Paths.Portable, StringComparison.OrdinalIgnoreCase);
        WhereText.Text = dir;
        MoveButton.IsEnabled = CopyButton.IsEnabled = UseButton.IsEnabled = BringButton.IsEnabled = Paths.Override == null;
        DefaultButton.IsEnabled = Paths.Override == null && !here;
        DefaultText.Text = Paths.Override != null ? "The data folder is set by FILEHUB_DATA, so it can't be changed here."
            : here ? "FileHub is using the default folder." : $"The default: {Paths.Portable}";

        var sizes = await Task.Run(() => DataFolder.Sizes(dir));
        SizeGrid.Children.Clear(); SizeGrid.RowDefinitions.Clear();
        foreach (var (name, bytes) in DataFolder.PartNames.Zip(sizes).Append(("Total", sizes.Sum())))
        {
            int row = SizeGrid.RowDefinitions.Count;
            SizeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = name };
            var size = new TextBlock { Text = SizeRange.Format(bytes), HorizontalAlignment = HorizontalAlignment.Right };
            if (name == "Total") label.FontWeight = size.FontWeight = FontWeights.SemiBold;
            Grid.SetRow(label, row); Grid.SetRow(size, row); Grid.SetColumn(size, 1);
            SizeGrid.Children.Add(label); SizeGrid.Children.Add(size);
        }
    }

    private void Open_Click(object sender, RoutedEventArgs e) => ShellUtil.Open(Paths.DataDir);
    private void Move_Click(object sender, RoutedEventArgs e) => Pick(DataOp.Move, "Move FileHub's data to (a FileHub-Data folder is made inside)");
    private void Copy_Click(object sender, RoutedEventArgs e) => Pick(DataOp.Copy, "Copy FileHub's data to (a FileHub-Data folder is made inside)");
    private void Use_Click(object sender, RoutedEventArgs e) => Pick(DataOp.Use, "Choose the folder that holds your FileHub data");
    private void Bring_Click(object sender, RoutedEventArgs e) => Pick(DataOp.Bring, "Choose the folder that holds your FileHub data");

    private void Default_Click(object sender, RoutedEventArgs e) =>
        // the default folder may still hold data left there by "Use an existing folder": that is used, never written over
        Ask(Directory.Exists(Paths.Portable) && DataFolder.Inspect(Paths.Portable) == null ? DataOp.Use : DataOp.Move, Paths.Portable);

    private void Pick(DataOp op, string title)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = title };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) Ask(op, dlg.FolderName);
    }

    /// <summary>Says exactly what will happen, or why it can't, before FileHub restarts for it.</summary>
    private static void Ask(DataOp op, string folder)
    {
        string now = Paths.DataDir;
        var (error, source, target) = DataFolder.Check(op, folder, now, Paths.Portable);
        if (error != null) { MessageBox.Show(error, "FileHub's data", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        // data that's already there may be old: say when it was last used
        string used = op is DataOp.Use or DataOp.Bring && Directory.EnumerateFiles(source).Select(File.GetLastWriteTime).DefaultIfEmpty().Max() is var at && at != default
            ? $" (last used {at:d MMMM yyyy, HH:mm})" : "";
        string what = op switch
        {
            DataOp.Move => $"copy its data to\n{target}\ncheck every byte, put the old folder in the Recycle Bin",
            DataOp.Copy => $"copy its data to\n{target}\ncheck every byte (it keeps using {now})",
            DataOp.Use => $"use the data in\n{source}{used}\n(the data it uses now stays in {now})",
            _ => $"copy\n{source}{used}\nto\n{target}\ncheck every byte and use the copy (the data it uses now stays in {now})",
        };
        string wait = op == DataOp.Use ? "" : "\n\nMany GB take a few minutes, during which FileHub isn't running.";
        if (MessageBox.Show($"FileHub will close, {what}, and start again.{wait}", "FileHub's data", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
            App.ChangeData(op, folder, interactive: true);
    }
}
