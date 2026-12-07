using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using PlainFrame.Models;
using Windows.System;
using Windows.UI.Core;

namespace PlainFrame.Views;

public sealed partial class MainWindow
{
    private const int HoldThresholdMs = 230;

    private VirtualKey? _holdArrowKey;
    private bool _holdBoostTriggered;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer _holdArrowTimer = null!;

    private void InitializeShortcutTimers()
    {
        _holdArrowTimer = DispatcherQueue.CreateTimer();
        _holdArrowTimer.Interval = TimeSpan.FromMilliseconds(HoldThresholdMs);
        _holdArrowTimer.IsRepeating = false;
        _holdArrowTimer.Tick += (_, _) =>
        {
            if (!_holdArrowKey.HasValue || !_hasMedia) return;
            _holdBoostTriggered = true;
            StartBoost(_holdArrowKey.Value == VirtualKey.Right);
        };
    }

    private static bool IsModifierDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void ReleaseHoldArrow(bool triggerShortPress)
    {
        if (!_holdArrowKey.HasValue) return;
        var key = _holdArrowKey.Value;
        _holdArrowKey = null;
        _holdArrowTimer.Stop();

        if (_holdBoostTriggered)
        {
            _holdBoostTriggered = false;
            StopBoost();
        }
        else if (triggerShortPress && _hasMedia)
        {
            bool isRight = key == VirtualKey.Right;
            if (_isPaused) EnqueueFrameStep(isRight);
            else SeekBy(isRight ? 5 : -5, showHint: true);
        }
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = IsModifierDown(VirtualKey.Control);
        bool shift = IsModifierDown(VirtualKey.Shift);
        bool alt = IsModifierDown(VirtualKey.Menu);

        // Ctrl combinations
        if (ctrl && !alt && !shift)
        {
            switch (e.Key)
            {
                case VirtualKey.O:
                    e.Handled = true;
                    if (!e.KeyStatus.WasKeyDown) _ = OpenFileDialogAsync();
                    return;
                case VirtualKey.S:
                    if (_hasMedia)
                    {
                        e.Handled = true;
                        if (!e.KeyStatus.WasKeyDown) _ = TakeScreenshotAsync();
                    }
                    return;
                case (VirtualKey)188: // OEM_COMMA (Ctrl+,)
                    e.Handled = true;
                    if (!e.KeyStatus.WasKeyDown) ToggleSettings(SettingsTab.Settings);
                    return;
            }
            return;
        }

        if (ctrl || alt) return;

        // Delete / Shift+Delete (works both in Playlist sidebar and directly on playing video)
        if (e.Key == VirtualKey.Delete)
        {
            if (_hasMedia && _playlist.Count > 0 && !_settingsOpen && !_menuOpen)
            {
                e.Handled = true;
                if (e.KeyStatus.WasKeyDown) return;
                bool inActivePlaylist = _rightOpen && _rightTab == RightPanelTab.Playlist && IsViewingActivePlaylist();
                int target = inActivePlaylist && _focusedPlaylistIndex >= 0 && _focusedPlaylistIndex < _playlist.Count
                    ? _focusedPlaylistIndex
                    : _playlistIndex;
                if (target >= 0)
                {
                    if (shift) _ = TrashPlaylistIndexAsync(target);
                    else RemovePlaylistIndex(target, showOsd: true);
                }
            }
            return;
        }

        if (shift) return;

        // Holdable ArrowLeft / ArrowRight
        if (e.Key is VirtualKey.Right or VirtualKey.Left)
        {
            if (!_hasMedia) return;
            e.Handled = true;
            if (e.KeyStatus.WasKeyDown) return;
            if (_holdArrowKey.HasValue) ReleaseHoldArrow(triggerShortPress: true);
            _holdArrowKey = e.Key;
            _holdBoostTriggered = false;
            _holdArrowTimer.Start();
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Space:
                if (_hasMedia)
                {
                    e.Handled = true;
                    if (!e.KeyStatus.WasKeyDown) TogglePause();
                }
                break;

            case VirtualKey.Up:
                e.Handled = true;
                if (_rightOpen && _rightTab == RightPanelTab.Playlist && IsViewingActivePlaylist() && _playlist.Count > 0)
                {
                    _focusedPlaylistIndex = _focusedPlaylistIndex <= 0 ? 0 : _focusedPlaylistIndex - 1;
                    RebuildPlaylistUi();
                }
                else
                {
                    VolumeBy(5);
                }
                break;

            case VirtualKey.Down:
                e.Handled = true;
                if (_rightOpen && _rightTab == RightPanelTab.Playlist && IsViewingActivePlaylist() && _playlist.Count > 0)
                {
                    _focusedPlaylistIndex = _focusedPlaylistIndex < 0 ? 0 : Math.Min(_playlist.Count - 1, _focusedPlaylistIndex + 1);
                    RebuildPlaylistUi();
                }
                else
                {
                    VolumeBy(-5);
                }
                break;

            case VirtualKey.Enter:
                if (_rightOpen && _rightTab == RightPanelTab.Playlist && IsViewingActivePlaylist() &&
                    _focusedPlaylistIndex >= 0 && _focusedPlaylistIndex < _playlist.Count)
                {
                    e.Handled = true;
                    LoadPlaylistItem(_focusedPlaylistIndex);
                }
                break;

            case VirtualKey.Back:
                if (_rightOpen && _rightTab == RightPanelTab.Playlist && !_settingsOpen && !_menuOpen)
                {
                    string? parentDir = GetParentBrowseTarget(_browseDir);
                    if (parentDir is not null)
                    {
                        e.Handled = true;
                        if (!e.KeyStatus.WasKeyDown) NavigateBrowseDir(parentDir);
                    }
                }
                break;

            case VirtualKey.Tab:
                if ((_hasMedia || _rightOpen || GetValidLastOpenedDir() is not null) && !_settingsOpen && !_menuOpen)
                {
                    e.Handled = true;
                    if (!e.KeyStatus.WasKeyDown) ToggleRightPanel();
                }
                break;

            case VirtualKey.M:
                e.Handled = true;
                if (!e.KeyStatus.WasKeyDown) ToggleMute(showHint: true);
                break;

            case VirtualKey.F:
                e.Handled = true;
                if (!e.KeyStatus.WasKeyDown) ToggleFullscreen();
                break;

            case VirtualKey.T:
                e.Handled = true;
                if (!e.KeyStatus.WasKeyDown) ToggleAlwaysOnTop();
                break;

            case VirtualKey.F1:
                e.Handled = true;
                if (!e.KeyStatus.WasKeyDown) ToggleSettings(SettingsTab.Shortcuts);
                break;

            case VirtualKey.Escape:
                e.Handled = true;
                HandleEscape();
                break;

            case (VirtualKey)190: // '.' OEM_PERIOD
                if (_hasMedia)
                {
                    e.Handled = true;
                    EnqueueFrameStep(forward: true);
                }
                break;

            case (VirtualKey)188: // ',' OEM_COMMA
                if (_hasMedia)
                {
                    e.Handled = true;
                    EnqueueFrameStep(forward: false);
                }
                break;

            case VirtualKey.PageDown:
                if (_hasMedia)
                {
                    e.Handled = true;
                    PlayNext();
                }
                break;

            case VirtualKey.PageUp:
                if (_hasMedia)
                {
                    e.Handled = true;
                    PlayPrevious();
                }
                break;
        }
    }

    private void RootGrid_PreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (_holdArrowKey.HasValue && e.Key == _holdArrowKey.Value)
        {
            e.Handled = true;
            ReleaseHoldArrow(triggerShortPress: true);
        }
    }

    private void HandleEscape()
    {
        if (_menuOpen) { CloseContextMenu(); return; }
        if (_sortMenuOpen) { CloseSortPopover(); return; }
        if (_settingsOpen) { SetSettingsOpen(false); return; }
        if (_rightOpen) { SetRightOpen(false); return; }
        if (_isFullscreen) ToggleFullscreen();
    }
}
