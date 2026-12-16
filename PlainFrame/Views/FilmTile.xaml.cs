using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PlainFrame.Models;
using PlainFrame.Services;

namespace PlainFrame.Views;

public sealed partial class FilmTile : UserControl
{
    private int _revision;
    private bool _removable;
    internal string? FilePath { get; private set; }
    internal event Action<FilmTile, bool>? Invoked;

    public FilmTile() => InitializeComponent();

    internal void Clear()
    {
        ++_revision;
        FilePath = null;
        Still.Source = null;
        Still.Opacity = 0;
        Remove.Visibility = Visibility.Collapsed;
        Invoked = null;
    }

    internal void Show(object item, bool inQueue, string removeLabel)
    {
        var movie = item as PlaylistItem;
        var folder = item as BrowseFolderItem;
        string title = folder?.Name ?? System.IO.Path.GetFileNameWithoutExtension(movie?.Name) ?? "";
        string path = folder?.Path ?? movie!.Path;
        FilePath = path;
        NameText.Text = title;
        ToolTipService.SetToolTip(Select, path);
        AutomationProperties.SetName(Select, title);
        AutomationProperties.SetName(Remove, removeLabel);
        ToolTipService.SetToolTip(Remove, removeLabel);
        _removable = inQueue && movie != null;
        Placeholder.Visibility = movie != null ? Visibility.Visible : Visibility.Collapsed;
        FolderArt.Visibility = folder is { IsDrive: false } ? Visibility.Visible : Visibility.Collapsed;
        DriveArt.Visibility = folder is { IsDrive: true } ? Visibility.Visible : Visibility.Collapsed;
        Enter.Visibility = folder != null ? Visibility.Visible : Visibility.Collapsed;
        Duration.Text = "";
        if (movie != null) _ = DisplayStillAsync(movie, ++_revision);
    }

    internal void Update(bool active, bool focused, string duration, double progress)
    {
        Outline.Visibility = active || focused ? Visibility.Visible : Visibility.Collapsed;
        Outline.Opacity = active ? 1 : .45;
        NameText.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        Playing.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        Duration.Text = duration;
        SetProgress(progress);
    }

    internal void SetProgress(double value) => Elapsed.ScaleX = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private async Task DisplayStillAsync(PlaylistItem movie, int revision)
    {
        var still = await FilmStills.GetAsync(movie.Path, movie.ModifiedTicks, () => _revision == revision);
        if (still is null || _revision != revision) return;
        Still.Source = still;
        Placeholder.Visibility = Visibility.Collapsed;
        FilmMotion.Reveal(Still, 155, 0, 0);
    }

    private void Activate(object sender, RoutedEventArgs e) => Invoked?.Invoke(this, false);
    private void Remove_Click(object sender, RoutedEventArgs e) => Invoked?.Invoke(this, true);

    private void HoverIn(object sender, PointerRoutedEventArgs e)
    {
        if (_removable)
        {
            Remove.Visibility = Visibility.Visible;
            FilmMotion.Reveal(Remove, 115, 0, 2);
        }
    }

    private void HoverOut(object sender, PointerRoutedEventArgs e) => Remove.Visibility = Visibility.Collapsed;
}
