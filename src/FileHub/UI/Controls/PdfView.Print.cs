using System.Windows;
using FileHub.UI.Tools;

namespace FileHub.UI.Controls;

/// <summary>Printing from the PDF viewer: its print window, one at a time.</summary>
public sealed partial class PdfView
{
    private PrintWindow? _printWindow;
    private string? _secret;   // the open file's password, in memory only while it's open: printing reads the file again

    /// <summary>Null when there's nothing to print yet.</summary>
    private PrintWindow? ShowPrint()
    {
        if (_path == null || _sizes == null || _layout == null) return null;
        if (_printWindow != null) { if (!App.TestMode) _printWindow.Activate(); return _printWindow; }
        var w = _printWindow = new PrintWindow(_path, _secret, _layout.Current(_y, ViewH)) { Owner = Window.GetWindow(this) };
        w.Closed += (_, _) => _printWindow = null;
        App.Present(w);
        return w;
    }
}
