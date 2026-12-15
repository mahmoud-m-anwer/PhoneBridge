using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace NexLinkSetup;

public static class Program
{
    private const string UninstallRegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PhoneBridge";

    [STAThread]
    public static int Main(string[] args)
    {
        string defaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "PhoneBridge");

        if (args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase))
        {
            string target = args.SkipWhile(a => !a.Equals("--dir", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault()
                            ?? defaultDir;
            PerformUninstall(target);
            return 0;
        }

        if (args.Contains("--silent", StringComparer.OrdinalIgnoreCase))
        {
            string target = args.SkipWhile(a => !a.Equals("--dir", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault()
                            ?? defaultDir;
            ExtractAndRegister(target, createDesktopShortcut: false, createStartMenuShortcut: false);
            return 0;
        }

        var app = new Application();
        app.Run(CreateInstallerWindow(defaultDir));
        return 0;
    }

    private static Window CreateInstallerWindow(string defaultDir)
    {
        var bg = new SolidColorBrush(Color.FromRgb(8, 10, 16));
        var cardBg = new SolidColorBrush(Color.FromRgb(17, 20, 28));
        var accent = new SolidColorBrush(Color.FromRgb(94, 106, 210));
        var textPrimary = new SolidColorBrush(Color.FromRgb(247, 248, 248));
        var textSecondary = new SolidColorBrush(Color.FromRgb(156, 163, 175));

        var window = new Window
        {
            Title = "PhoneBridge Setup v1.0.0",
            Width = 560,
            Height = 420,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            Background = bg,
            Foreground = textPrimary
        };

        try
        {
            window.Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/PhoneBridge.ico"));
        }
        catch
        {
        }

        var root = new StackPanel { Margin = new Thickness(28) };

        var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 20) };
        try
        {
            var logoImg = new Image
            {
                Width = 48,
                Height = 48,
                Margin = new Thickness(0, 0, 14, 0),
                Source = new BitmapImage(new Uri("pack://application:,,,/Assets/PhoneBridge.png"))
            };
            RenderOptions.SetBitmapScalingMode(logoImg, BitmapScalingMode.HighQuality);
            headerRow.Children.Add(logoImg);
        }
        catch
        {
        }

        var headerStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        headerStack.Children.Add(new TextBlock
        {
            Text = "PhoneBridge",
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = textPrimary
        });
        headerStack.Children.Add(new TextBlock
        {
            Text = "Encrypted Android-to-Windows Connectivity Ecosystem (v1.0.0)",
            FontSize = 12.5,
            Foreground = textSecondary,
            Margin = new Thickness(0, 2, 0, 0)
        });
        headerRow.Children.Add(headerStack);
        root.Children.Add(headerRow);

        var card = new Border
        {
            Background = cardBg,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(18),
            Margin = new Thickness(0, 0, 0, 18)
        };

        var form = new StackPanel();
        form.Children.Add(new TextBlock
        {
            Text = "Installation Directory:",
            FontSize = 12.5,
            Foreground = textSecondary,
            Margin = new Thickness(0, 0, 0, 6)
        });

        var dirBox = new TextBox
        {
            Text = defaultDir,
            Padding = new Thickness(10, 7, 10, 7),
            Background = bg,
            Foreground = textPrimary,
            Margin = new Thickness(0, 0, 0, 14)
        };
        form.Children.Add(dirBox);

        var desktopChk = new CheckBox
        {
            Content = "Create Desktop Shortcut (PhoneBridge)",
            IsChecked = true,
            Foreground = textPrimary,
            Margin = new Thickness(0, 0, 0, 8)
        };
        var startMenuChk = new CheckBox
        {
            Content = "Create Start Menu Entry",
            IsChecked = true,
            Foreground = textPrimary,
            Margin = new Thickness(0, 0, 0, 8)
        };
        var launchChk = new CheckBox
        {
            Content = "Launch PhoneBridge when installation finishes",
            IsChecked = true,
            Foreground = textPrimary
        };

        form.Children.Add(desktopChk);
        form.Children.Add(startMenuChk);
        form.Children.Add(launchChk);
        card.Child = form;
        root.Children.Add(card);

        var statusText = new TextBlock
        {
            Text = "Ready to install local-first PhoneBridge desktop workspace.",
            FontSize = 12.5,
            Foreground = textSecondary,
            Margin = new Thickness(0, 0, 0, 14)
        };
        root.Children.Add(statusText);

        var installBtn = new Button
        {
            Content = "Install PhoneBridge",
            Height = 42,
            FontWeight = FontWeights.Bold,
            Background = accent,
            Foreground = Brushes.White
        };

        installBtn.Click += async (_, _) =>
        {
            installBtn.IsEnabled = false;
            string target = dirBox.Text.Trim();
            bool makeDesktop = desktopChk.IsChecked == true;
            bool makeStart = startMenuChk.IsChecked == true;
            bool launchAfter = launchChk.IsChecked == true;

            try
            {
                statusText.Text = "Extracting PhoneBridge application binaries...";
                await Task.Run(() => ExtractAndRegister(target, makeDesktop, makeStart));
                statusText.Text = "Installation completed successfully!";

                if (launchAfter)
                {
                    string exePath = Path.Combine(target, "PhoneBridge.exe");
                    if (File.Exists(exePath))
                    {
                        Process.Start(new ProcessStartInfo { FileName = exePath, UseShellExecute = true });
                    }
                }
                window.Close();
            }
            catch (Exception ex)
            {
                statusText.Text = $"Installation error: {ex.Message}";
                installBtn.IsEnabled = true;
            }
        };

        root.Children.Add(installBtn);
        window.Content = root;
        return window;
    }

    private static void ExtractAndRegister(string targetDirectory, bool createDesktopShortcut, bool createStartMenuShortcut)
    {
        using Stream? payloadStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PhoneBridge.Payload.zip")
            ?? throw new InvalidOperationException("Embedded application payload stream not found.");

        Directory.CreateDirectory(targetDirectory);
        ZipFile.ExtractToDirectory(payloadStream, targetDirectory, overwriteFiles: true);

        string installedExe = Path.Combine(targetDirectory, "PhoneBridge.exe");
        string selfInstallerCopy = Path.Combine(targetDirectory, "PhoneBridgeUninstall.exe");
        string? currentProcessPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(currentProcessPath) && File.Exists(currentProcessPath))
        {
            File.Copy(currentProcessPath, selfInstallerCopy, overwrite: true);
        }

        using RegistryKey? reg = Registry.CurrentUser.CreateSubKey(UninstallRegKey);
        if (reg is not null)
        {
            reg.SetValue("DisplayName", "PhoneBridge");
            reg.SetValue("DisplayVersion", "1.0.0");
            reg.SetValue("Publisher", "PhoneBridge");
            reg.SetValue("InstallLocation", targetDirectory);
            reg.SetValue("DisplayIcon", installedExe);
            reg.SetValue("UninstallString", $"\"{selfInstallerCopy}\" --uninstall --dir \"{targetDirectory}\"");
            reg.SetValue("NoModify", 1, RegistryValueKind.DWord);
            reg.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        if (createDesktopShortcut)
        {
            string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PhoneBridge.lnk");
            TryCreateShortcut(desktopLnk, installedExe, targetDirectory);
        }

        if (createStartMenuShortcut)
        {
            string startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "PhoneBridge");
            Directory.CreateDirectory(startDir);
            TryCreateShortcut(Path.Combine(startDir, "PhoneBridge.lnk"), installedExe, targetDirectory);
        }
    }

    private static void TryCreateShortcut(string shortcutPath, string targetExe, string workingDir)
    {
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetExe;
            shortcut.WorkingDirectory = workingDir;
            shortcut.IconLocation = $"{targetExe},0";
            shortcut.Description = "PhoneBridge — Android & Windows Bridge";
            shortcut.Save();
        }
        catch
        {
        }
    }

    private static void PerformUninstall(string targetDirectory)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(UninstallRegKey, throwOnMissingSubKey: false);
            string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PhoneBridge.lnk");
            if (File.Exists(desktopLnk)) File.Delete(desktopLnk);

            string startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "PhoneBridge");
            if (Directory.Exists(startDir)) Directory.Delete(startDir, recursive: true);

            if (Directory.Exists(targetDirectory))
            {
                foreach (string f in Directory.EnumerateFiles(targetDirectory))
                {
                    try { File.Delete(f); } catch { }
                }
            }
        }
        catch
        {
        }
    }
}
