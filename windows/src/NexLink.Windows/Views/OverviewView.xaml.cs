using System.Windows;
using NexLink.Core.Models;
using NexLink.Windows.Themes;
using NexLink.Windows.ViewModels;

namespace NexLink.Windows.Views;

public partial class OverviewView : System.Windows.Controls.UserControl
{
    private bool _playedInitialEntrance;

    public OverviewView()
    {
        InitializeComponent();

        Loaded += (_, _) =>
        {
            if (_playedInitialEntrance) return;
            _playedInitialEntrance = true;

            var intensity = DataContext is MainShellViewModel vm
                ? vm.Host.ThemeEngine.Current.Animation
                : AnimationIntensity.Standard;

            NexMotion.PlayOverviewStaggerWave(
                LeadHeroContainer,
                SupportDropContainer,
                SupportActivityGrid,
                intensity);
        };
    }

    private void SmartDropZone_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            SmartDropZone.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentPrimaryBrush");
        }
        else
        {
            e.Effects = System.Windows.DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void SmartDropZone_DragLeave(object sender, System.Windows.DragEventArgs e)
    {
        SmartDropZone.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush");
    }

    private async void SmartDropZone_Drop(object sender, System.Windows.DragEventArgs e)
    {
        SmartDropZone.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush");
        if (DataContext is MainShellViewModel vm &&
            e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            await vm.FilesVm.HandleDroppedPathsAsync(files);
            vm.ShowEphemeralToast($"Queued {files.Length} item(s) for encrypted transfer.");
        }
    }
}
