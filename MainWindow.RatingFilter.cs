using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using ToggleButton = Microsoft.UI.Xaml.Controls.Primitives.ToggleButton;

namespace KoikatsuSceneGallery;

public sealed partial class MainWindow
{
    // ------------------------------------------------------------ rating filter

    // Set while ApplyRatingFilter marks the stored set, so the Checked/Unchecked
    // events it causes are not read as the user's.
    private bool _syncingRatingToggles;

    private (ToggleButton Button, RatingSet Rating, string Label, FrameworkElement On, FrameworkElement Off)[] RatingToggles =>
    [
        (RatingToggleG, RatingSet.General, RatingLabels.General, RatingToggleGOn, RatingToggleGOff),
        (RatingToggleR18, RatingSet.R18, RatingLabels.R18, RatingToggleR18On, RatingToggleR18Off),
        (RatingToggleR18G, RatingSet.R18G, RatingLabels.R18G, RatingToggleR18GOn, RatingToggleR18GOff),
    ];

    /// <summary>
    /// The three rating toggles in the title bar: one badge per rating, on
    /// (coloured) or off (grey outline). Any non-empty combination is a choice.
    /// </summary>
    private void BuildRatingFilterMenu()
    {
        AutomationProperties.SetName(RatingFilterGroup, UiText.Get("TitleBar_RatingFilter"));
        foreach (var (button, _, _, _, _) in RatingToggles)
            // Its own tooltip object, so a refused click can open it.
            ToolTipService.SetToolTip(button, new ToolTip());
        ShapeRatingSegments();
    }

    /// <summary>
    /// Gives all three pills the frame's inside corner, so a lifted pill's
    /// fill follows the track instead of poking past its rounded ends. Read
    /// from the resource, so the square-corners setting squares them too.
    /// </summary>
    private void ShapeRatingSegments()
    {
        var frame = (CornerRadius)Application.Current.Resources["ControlCornerRadius"];
        var radius = new CornerRadius(Math.Max(0, frame.TopLeft - 2));
        foreach (var (button, _, _, _, _) in RatingToggles)
            button.CornerRadius = radius;
    }

    /// <summary>
    /// A toggle changed by click, keyboard (Space/Enter) or UI Automation's
    /// Toggle pattern; all three raise Checked/Unchecked. The last rating that
    /// is on cannot be turned off: the button is put back on at once and its
    /// tooltip ("至少要顯示一種分級") is shown, which reads better than a button
    /// that looks disabled while it is the only one on and would no longer
    /// explain itself on hover.
    /// </summary>
    private void RatingToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingRatingToggles || sender is not ToggleButton { Tag: string tag } button) return;
        if (!Enum.TryParse<RatingSet>(tag, out var rating)) return;
        var settings = App.Services.GetRequiredService<SettingsViewModel>();
        if (button.IsChecked != true && RatingFilterRule.IsLast(settings.RatingFilter, rating))
        {
            _syncingRatingToggles = true;
            button.IsChecked = true;
            _syncingRatingToggles = false;
            if (ToolTipService.GetToolTip(button) is ToolTip tip)
            {
                tip.Content = UiText.Get("TitleBar_RatingLast");
                tip.IsOpen = true;
            }
            return;
        }
        settings.RatingFilter = RatingFilterRule.Toggle(settings.RatingFilter, rating);
        // Shown at once; ApplyRatingFilter follows through the settings event.
        PaintRatingToggle(button);
    }

    private void PaintRatingToggle(ToggleButton button)
    {
        foreach (var (b, _, _, on, off) in RatingToggles)
        {
            if (!ReferenceEquals(b, button)) continue;
            on.Visibility = b.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            off.Visibility = b.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>
    /// Shows the stored set on the three toggles (hidden while filtering is
    /// switched off in the settings) and pushes the filter that applies into
    /// the scene gallery, which every scene view reads.
    /// </summary>
    private void ApplyRatingFilter()
    {
        var settings = App.Services.GetRequiredService<SettingsViewModel>();
        UpdateRatingFilterLayout();
        var set = RatingFilterRule.Effective(enabled: true, settings.RatingFilter);
        _syncingRatingToggles = true;
        foreach (var (button, rating, label, _, _) in RatingToggles)
        {
            var on = (set & rating) != 0;
            button.IsChecked = on;
            PaintRatingToggle(button);
            var name = UiText.Format(on ? "TitleBar_RatingOn" : "TitleBar_RatingOff", label);
            AutomationProperties.SetName(button, name);
            var last = RatingFilterRule.IsLast(set, rating);
            // The only one on says why it will not turn off, to the eye and to a screen reader.
            AutomationProperties.SetHelpText(button, last ? UiText.Get("TitleBar_RatingLast") : "");
            if (ToolTipService.GetToolTip(button) is ToolTip tip)
            {
                tip.IsOpen = false;
                tip.Content = last ? $"{name}\n{UiText.Get("TitleBar_RatingLast")}" : name;
            }
        }
        _syncingRatingToggles = false;
        App.Services.GetRequiredService<GalleryViewModel>().RatingFilter = settings.EffectiveRatingFilter;
    }

    /// <summary>
    /// The segments, unless rating filtering is switched off in the settings. At
    /// about 150 px they need no narrow-window fallback.
    /// </summary>
    private void UpdateRatingFilterLayout()
    {
        if (RatingFilterFrame is null) return;
        var enabled = App.Services.GetRequiredService<SettingsViewModel>().RatingFilterEnabled;
        // The launcher has nothing to filter: the segments step aside there.
        RatingFilterFrame.Visibility = enabled && !_launcherChrome ? Visibility.Visible : Visibility.Collapsed;
    }
}
