using System.IO;
using System.Windows;
using System.Windows.Input;
using NexLink.Windows.ViewModels;

namespace NexLink.Windows.Views;

public partial class PhotosView : System.Windows.Controls.UserControl
{
    public PhotosView()
    {
        InitializeComponent();
    }

    private void PhotoCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement { Tag: GalleryTileViewModel tile } &&
            DataContext is PhotosAndMediaViewModel vm)
        {
            vm.OpenLightboxCommand.Execute(tile);
            return;
        }

        // Support dragging a photo directly into external Windows applications!
        if (e.LeftButton == MouseButtonState.Pressed &&
            sender is FrameworkElement { Tag: GalleryTileViewModel dragTile } &&
            !string.IsNullOrWhiteSpace(dragTile.ThumbnailBase64))
        {
            try
            {
                string dragDir = Path.Combine(Path.GetTempPath(), "NexLinkDragCache");
                Directory.CreateDirectory(dragDir);
                string tempFile = Path.Combine(dragDir, dragTile.FileName);
                File.WriteAllBytes(tempFile, Convert.FromBase64String(dragTile.ThumbnailBase64));

                var dataObj = new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, new[] { tempFile });
                DragDrop.DoDragDrop((DependencyObject)sender, dataObj, System.Windows.DragDropEffects.Copy);
            }
            catch
            {
            }
        }
    }
}
