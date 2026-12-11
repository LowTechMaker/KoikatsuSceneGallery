using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace KoikatsuSceneGallery.Controls.Settings;

public sealed partial class SettingsExperimentalTab : UserControl
{
    public SettingsViewModel ViewModel { get; }

    public SettingsExperimentalTab()
    {
        ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
    }
}
