using System.Collections.ObjectModel;
using System.Collections.Specialized;
using KoikatsuSceneGallery.Helpers;
using KoikatsuSceneGallery.Models;
using KoikatsuSceneGallery.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KoikatsuSceneGallery;

/// <summary>
/// The title bar's activity button: renders whatever long-running jobs are
/// active in <see cref="IBackgroundActivityCenter"/>, each with its progress
/// and — where it can be stopped — its cancel button.
/// </summary>
public sealed partial class MainWindow
{
    private readonly ObservableCollection<ActivityItem> _activities = [];
    private IBackgroundActivityCenter? _activityCenter;
    private Action? _onActivitiesChanged;
    private NotifyCollectionChangedEventHandler? _onActivityCollectionChanged;
    private bool _activityDisposed;

    private void InitializeActivity()
    {
        ActivityList.ItemsSource = _activities;
        _onActivityCollectionChanged = (_, _) => UpdateActivityButton();
        _activities.CollectionChanged += _onActivityCollectionChanged;

        _activityCenter = App.Services.GetRequiredService<IBackgroundActivityCenter>();
        _onActivitiesChanged = () => OnUi(SyncActivities);
        _activityCenter.Changed += _onActivitiesChanged;

        SyncActivities();
        UpdateActivityButton();
    }

    internal void CleanupActivity()
    {
        _activityDisposed = true;
        if (_activityCenter is not null && _onActivitiesChanged is not null)
            _activityCenter.Changed -= _onActivitiesChanged;
        if (_onActivityCollectionChanged is not null)
            _activities.CollectionChanged -= _onActivityCollectionChanged;
        _activityCenter = null;
        _onActivitiesChanged = null;
        _onActivityCollectionChanged = null;
    }

    private void OnUi(Action action)
    {
        if (_activityDisposed) return;
        if (DispatcherQueue.HasThreadAccess) action();
        else DispatcherQueue.TryEnqueue(() =>
        {
            if (!_activityDisposed) action();
        });
    }

    private void SyncActivities()
    {
        if (_activityDisposed || _activityCenter is null) return;

        var snapshots = _activityCenter.Snapshot();
        var activeIds = new HashSet<string>(snapshots.Count, StringComparer.Ordinal);
        foreach (var snapshot in snapshots)
            activeIds.Add(snapshot.Id);

        for (var i = _activities.Count - 1; i >= 0; i--)
        {
            if (!activeIds.Contains(_activities[i].Id))
                _activities.RemoveAt(i);
        }

        for (var i = 0; i < snapshots.Count; i++)
        {
            var snapshot = snapshots[i];
            var existingIndex = IndexOfActivity(snapshot.Id);
            ActivityItem item;
            if (existingIndex < 0)
            {
                item = new ActivityItem(snapshot.Id);
                _activities.Insert(Math.Min(i, _activities.Count), item);
            }
            else
            {
                item = _activities[existingIndex];
                if (existingIndex != i && i < _activities.Count)
                    _activities.Move(existingIndex, i);
            }

            item.Title = snapshot.Title;
            item.Detail = snapshot.Detail;
            item.Progress = snapshot.Progress;
            item.Cancel = snapshot.Cancel;
        }
    }

    private int IndexOfActivity(string id)
    {
        for (var i = 0; i < _activities.Count; i++)
        {
            if (string.Equals(_activities[i].Id, id, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    private void UpdateActivityButton()
    {
        if (_activityDisposed) return;
        var count = _activities.Count;
        ActivityButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActivityRing.IsActive = count > 0;
        ActivityCount.Text = count > 1 ? count.ToString() : "";
        var name = UiText.Format("Activity_ButtonName", count);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ActivityButton, name);
        ToolTipService.SetToolTip(ActivityButton, name);
        // Nothing left to show: a flyout left open would be an empty card.
        if (count == 0) ActivityFlyout.Hide();
    }

    private void ActivityCancel_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ActivityItem { Cancel: { } cancel })
            cancel();
    }
}
