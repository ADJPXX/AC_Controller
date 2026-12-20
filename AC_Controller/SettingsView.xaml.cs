using System.ComponentModel;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using AC_Controller.Services;

namespace AC_Controller;

public partial class SettingsView : UserControl
{
    internal event Action<bool>? ThemeSelected;
    internal Action<LocalFile> OpenFile { get; set; } = LocalFiles.Open;

    public SettingsView()
    {
        InitializeComponent();
        LogName.Text = Path.GetFileName(LocalFiles.GetPath(LocalFile.Log));
        SettingsName.Text = Path.GetFileName(LocalFiles.GetPath(LocalFile.Settings));
        OpenLogButton.ToolTip = LocalFiles.GetPath(LocalFile.Log);
        OpenSettingsButton.ToolTip = LocalFiles.GetPath(LocalFile.Settings);
        SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 550;
            Body.Margin = new Thickness(compact ? 14 : 28, compact ? 14 : 24, compact ? 14 : 28, 20);
            Appearance.Padding = Files.Padding = compact ? new Thickness(12, 14, 12, 14) : new Thickness(22, 18, 22, 20);
        };
    }

    internal void SelectTheme(bool darkMode) => (darkMode ? DarkChoice : LightChoice).IsChecked = true;

    private void ThemeChecked(object sender, RoutedEventArgs e) => ThemeSelected?.Invoke(sender == DarkChoice);

    private void OpenClick(object sender, RoutedEventArgs e)
    {
        var file = sender == OpenLogButton ? LocalFile.Log : LocalFile.Settings;
        FileWarning.Visibility = Visibility.Collapsed;
        try
        {
            OpenFile(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException
                                   or Win32Exception or InvalidOperationException)
        {
            FileError.Text = $"Não foi possível abrir {Path.GetFileName(LocalFiles.GetPath(file))}. {ex.Message}";
            FileWarning.Visibility = Visibility.Visible;
            FileWarning.BringIntoView();
        }
    }
}
