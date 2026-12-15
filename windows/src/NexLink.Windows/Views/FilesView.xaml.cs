using System.Windows;
using NexLink.Windows.ViewModels;

namespace NexLink.Windows.Views;

public partial class FilesView : System.Windows.Controls.UserControl
{
    public FilesView()
    {
        InitializeComponent();
    }

    private void FilesView_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private async void FilesView_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (DataContext is FilesAndClipboardViewModel vm &&
            e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] paths &&
            paths.Length > 0)
        {
            await vm.HandleDroppedPathsAsync(paths);
        }
    }
}
