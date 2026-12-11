using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Services;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KoikatsuSceneGallery.Controls.Settings;

public sealed partial class SettingsAdvancedTab : UserControl
{
    public SettingsViewModel ViewModel { get; }

    public SettingsAdvancedTab()
    {
        ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
        => UiEventGuard.Run(App.Services.GetRequiredService<IAppLogger>(), "Settings.ClearCache", async () =>
            await ViewModel.ClearCacheCommand.ExecuteAsync(null));
}
