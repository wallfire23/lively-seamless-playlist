using Lively.Common;
using Lively.Common.Factories;
using Lively.Common.Helpers.Storage;
using Lively.Common.Services;
using Lively.Core;
using Lively.Core.Display;
using Lively.Core.Suspend;
using Lively.Helpers;
using Lively.Models;
using Lively.Models.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Lively.Services
{
    /// <summary>
    /// Cycles wallpapers through the whole library.
    /// Videos play once to the end; the next one is loaded underneath a few seconds early
    /// and swapped in on the last frame so playback looks continuous.
    /// Other wallpapers (no end) change on a timer.
    /// Shuffle plays every wallpaper once before reshuffling.
    /// A timed change that falls due while wallpapers are paused (fullscreen app, lock screen, pause rules)
    /// is held until playback resumes.
    /// </summary>
    public class PlaylistService : IPlaylistService, IDisposable
    {
        private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

        private readonly IUserSettingsService userSettings;
        private readonly IDesktopCore desktopCore;
        private readonly IDisplayManager displayManager;
        private readonly IPlayback playback;
        private readonly IWallpaperLibraryFactory wallpaperLibraryFactory;

        private readonly DispatcherTimer timer;
        private readonly Dispatcher dispatcher;
        private readonly Random rng = new();
        private readonly List<DisplayMonitor> pausedDisplays = new();
        private readonly List<IPlayToEndWallpaper> subscribed = new();
        private readonly List<PreparedItem> prepared = new();
        private bool isAllPaused;
        private bool isSwitching;
        private bool isPendingLogged;
        private DateTime lastChange = DateTime.Now;
        private PlaylistState state = new();
        /// <summary>
        /// Shuffle setting the current queue was built with.
        /// </summary>
        private bool? queueShuffle;
        private bool disposedValue;

        public PlaylistService(IUserSettingsService userSettings,
            IDesktopCore desktopCore,
            IDisplayManager displayManager,
            IPlayback playback,
            IWallpaperLibraryFactory wallpaperLibraryFactory)
        {
            this.userSettings = userSettings;
            this.desktopCore = desktopCore;
            this.displayManager = displayManager;
            this.playback = playback;
            this.wallpaperLibraryFactory = wallpaperLibraryFactory;

            // Created on the UI thread at startup.
            dispatcher = Dispatcher.CurrentDispatcher;
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timer.Tick += Timer_Tick;
        }

        public void Start()
        {
            LoadState();
            lastChange = DateTime.Now;
            playback.WallpaperControlChanged += Playback_WallpaperControlChanged;
            desktopCore.WallpaperChanged += DesktopCore_WallpaperChanged;
            UpdateSubscriptions();
            timer.Start();
            Logger.Info($"Playlist service started (enabled: {userSettings.Settings.PlaylistEnabled}, every {IntervalMinutes} min, shuffle: {userSettings.Settings.PlaylistShuffle}).");
        }

        public void Stop()
        {
            timer.Stop();
            playback.WallpaperControlChanged -= Playback_WallpaperControlChanged;
            desktopCore.WallpaperChanged -= DesktopCore_WallpaperChanged;
            foreach (var item in subscribed)
            {
                item.NearingEnd -= Wallpaper_NearingEnd;
                item.Ended -= Wallpaper_Ended;
            }
            subscribed.Clear();
            foreach (var item in prepared.ToList())
                Discard(item);
        }

        public async Task NextAsync()
        {
            if (isSwitching)
                return;

            isSwitching = true;
            try
            {
                foreach (var display in GetTargetDisplays())
                {
                    var stale = prepared.FirstOrDefault(x => x.Display.Equals(display));
                    if (stale != null)
                        Discard(stale);
                    if (!await SwitchDisplayAsync(display))
                        break;
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
            finally
            {
                isSwitching = false;
                lastChange = DateTime.Now;
                isPendingLogged = false;
            }
        }

        private int IntervalMinutes => Math.Max(1, userSettings.Settings.PlaylistIntervalMinutes);

        private bool IsAway => isAllPaused || pausedDisplays.Count > 0;

        #region video end driven

        private void Wallpaper_NearingEnd(object sender, EventArgs e)
        {
            dispatcher.InvokeAsync(async () => await PrepareNextAsync(sender as IWallpaper));
        }

        private void Wallpaper_Ended(object sender, EventArgs e)
        {
            dispatcher.InvokeAsync(async () => await AdvanceAsync(sender as IWallpaper));
        }

        private async Task PrepareNextAsync(IWallpaper source)
        {
            try
            {
                if (!userSettings.Settings.PlaylistEnabled || source is null || !IsOnScreen(source))
                    return;

                var display = source.Screen;
                if (prepared.Any(x => x.Display.Equals(display)))
                    return;

                var item = new PreparedItem(display, source);
                prepared.Add(item);

                var next = PopNext(GetExcludedFolders());
                SaveState();
                if (next is null)
                {
                    prepared.Remove(item);
                    return;
                }

                Logger.Info($"Playlist: preparing {next.Title} for {display.DeviceName}");
                item.Wallpaper = await desktopCore.PrepareWallpaperAsync(next, display);
                item.IsReady = true;

                if (item.Wallpaper is null || !prepared.Contains(item) || !IsOnScreen(source))
                {
                    // Failed, or the user changed wallpaper meanwhile.
                    Discard(item);
                    return;
                }

                if (item.IsSourceEnded)
                    await CommitAsync(item);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        private async Task AdvanceAsync(IWallpaper source)
        {
            try
            {
                if (source is null || !IsOnScreen(source))
                    return;

                if (!userSettings.Settings.PlaylistEnabled)
                {
                    // Playlist switched off after this video started: keep looping it.
                    source.SetPlaybackPos(0, PlaybackPosType.absolutePercent);
                    source.Play();
                    return;
                }

                var item = prepared.FirstOrDefault(x => x.Source == source);
                if (item != null)
                {
                    if (item.IsReady)
                        await CommitAsync(item);
                    else
                        item.IsSourceEnded = true; // Commit as soon as it is ready.
                    return;
                }

                // Ended without a prepared successor (very short video or missed signal).
                Logger.Info("Playlist: video ended before next was prepared.");
                isSwitching = true;
                try
                {
                    await SwitchDisplayAsync(source.Screen);
                }
                finally
                {
                    isSwitching = false;
                    lastChange = DateTime.Now;
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        private async Task CommitAsync(PreparedItem item)
        {
            prepared.Remove(item);
            isSwitching = true;
            try
            {
                if (!await desktopCore.CommitPreparedWallpaperAsync(item.Wallpaper))
                {
                    Logger.Info("Playlist: prepared wallpaper unavailable, switching directly.");
                    await SwitchDisplayAsync(item.Display);
                }
            }
            finally
            {
                isSwitching = false;
                lastChange = DateTime.Now;
            }
        }

        private void Discard(PreparedItem item)
        {
            prepared.Remove(item);
            if (item.Wallpaper != null)
                desktopCore.DiscardPreparedWallpaper(item.Wallpaper);
        }

        /// <summary>
        /// Switch one display to the next wallpaper, seamlessly when possible.
        /// </summary>
        private async Task<bool> SwitchDisplayAsync(DisplayMonitor display)
        {
            var next = PopNext(GetExcludedFolders());
            SaveState();
            if (next is null)
            {
                Logger.Info("Playlist: no wallpaper available to switch to.");
                return false;
            }

            Logger.Info($"Playlist: switching {display.DeviceName} to {next.Title}");
            var ready = await desktopCore.PrepareWallpaperAsync(next, display);
            if (ready is null || !await desktopCore.CommitPreparedWallpaperAsync(ready))
                await desktopCore.SetWallpaperAsync(next, display);
            return true;
        }

        private bool IsOnScreen(IWallpaper wallpaper) => desktopCore.Wallpapers.Contains(wallpaper);

        private List<string> GetExcludedFolders()
        {
            // What is on screen or already queued up should not be picked again.
            var result = desktopCore.Wallpapers.Select(x => x.Model.LivelyInfoFolderPath).ToList();
            result.AddRange(prepared.Where(x => x.Wallpaper != null).Select(x => x.Wallpaper.Model.LivelyInfoFolderPath));
            return result;
        }

        private void UpdateSubscriptions()
        {
            var current = desktopCore.Wallpapers
                .OfType<IPlayToEndWallpaper>()
                .Where(x => x.IsPlayToEnd)
                .ToList();

            foreach (var item in subscribed.Except(current).ToList())
            {
                item.NearingEnd -= Wallpaper_NearingEnd;
                item.Ended -= Wallpaper_Ended;
                subscribed.Remove(item);
            }
            foreach (var item in current.Except(subscribed).ToList())
            {
                item.NearingEnd += Wallpaper_NearingEnd;
                item.Ended += Wallpaper_Ended;
                subscribed.Add(item);
            }

            // Drop prepared wallpapers whose predecessor is gone (user picked another wallpaper).
            foreach (var item in prepared.Where(x => x.IsReady && !IsOnScreen(x.Source)).ToList())
                Discard(item);
        }

        #endregion //video end driven

        #region timer driven

        private void Timer_Tick(object sender, EventArgs e)
        {
            if (!userSettings.Settings.PlaylistEnabled)
            {
                // Countdown starts from the moment the playlist is switched on.
                lastChange = DateTime.Now;
                return;
            }

            // Videos that play to the end advance themselves.
            if (desktopCore.Wallpapers.Count > 0 &&
                desktopCore.Wallpapers.All(x => x is IPlayToEndWallpaper p && p.IsPlayToEnd))
            {
                lastChange = DateTime.Now;
                return;
            }

            if (isSwitching || DateTime.Now - lastChange < TimeSpan.FromMinutes(IntervalMinutes))
                return;

            if (IsAway)
            {
                if (!isPendingLogged)
                {
                    Logger.Info("Playlist: change due, waiting for desktop to be visible.");
                    isPendingLogged = true;
                }
                return;
            }

            _ = NextAsync();
        }

        private void Playback_WallpaperControlChanged(object sender, WallpaperControlEventArgs e)
        {
            switch (e.Action)
            {
                case WallpaperControlAction.Pause when e.Display is null:
                    isAllPaused = true;
                    pausedDisplays.Clear();
                    break;
                case WallpaperControlAction.Play when e.Display is null:
                    isAllPaused = false;
                    pausedDisplays.Clear();
                    break;
                case WallpaperControlAction.Pause:
                    // Per display events mean playback is being evaluated per display.
                    isAllPaused = false;
                    if (!pausedDisplays.Any(x => x.Equals(e.Display)))
                        pausedDisplays.Add(e.Display);
                    break;
                case WallpaperControlAction.Play:
                    isAllPaused = false;
                    pausedDisplays.RemoveAll(x => x.Equals(e.Display));
                    break;
            }
        }

        private void DesktopCore_WallpaperChanged(object sender, EventArgs e)
        {
            // User picked a wallpaper themselves: give it a full interval.
            if (!isSwitching)
                lastChange = DateTime.Now;

            dispatcher.InvokeAsync(UpdateSubscriptions);
        }

        private List<DisplayMonitor> GetTargetDisplays()
        {
            switch (userSettings.Settings.WallpaperArrangement)
            {
                case WallpaperArrangement.span:
                case WallpaperArrangement.duplicate:
                    return new List<DisplayMonitor> { displayManager.PrimaryDisplayMonitor };
                case WallpaperArrangement.per:
                default:
                    {
                        // Only change screens that have a wallpaper, so empty screens stay empty.
                        var result = new List<DisplayMonitor>();
                        foreach (var display in desktopCore.Wallpapers.Select(x => x.Screen))
                        {
                            if (display != null
                                && displayManager.DisplayMonitors.Any(x => x.Equals(display))
                                && !result.Any(x => x.Equals(display)))
                                result.Add(display);
                        }
                        if (result.Count == 0)
                            result.Add(displayManager.PrimaryDisplayMonitor);
                        return result;
                    }
            }
        }

        #endregion //timer driven

        #region queue

        /// <summary>
        /// Take the next wallpaper from the queue, skipping excluded folders and refilling when the pass ends.
        /// </summary>
        private LibraryModel PopNext(List<string> exclude)
        {
            var library = WallpaperLibraryUtil.GetWallpaperFolders(userSettings.Settings.WallpaperDir);
            if (library.Count == 0)
                return null;

            var librarySet = new HashSet<string>(library, StringComparer.OrdinalIgnoreCase);
            var excludeSet = new HashSet<string>(exclude.Where(x => x != null), StringComparer.OrdinalIgnoreCase);
            // Drop wallpapers deleted since the queue was made.
            state.Queue.RemoveAll(x => !librarySet.Contains(x));
            // Shuffle switched on/off: start a new pass in the new order.
            if (queueShuffle.HasValue && queueShuffle != userSettings.Settings.PlaylistShuffle)
                state.Queue.Clear();
            queueShuffle = userSettings.Settings.PlaylistShuffle;
            // State saved before played tracking existed: assume everything not queued was played.
            state.Played ??= library.Except(state.Queue, StringComparer.OrdinalIgnoreCase).ToList();
            state.Played.RemoveAll(x => !librarySet.Contains(x));
            AddNewWallpapersToPass(library, excludeSet);

            var refilled = false;
            for (int attempt = 0; attempt < library.Count * 2 + 2; attempt++)
            {
                if (state.Queue.Count == 0)
                {
                    if (refilled)
                        return null;
                    Refill(library, excludeSet);
                    refilled = true;
                }

                var index = state.Queue.FindIndex(x => !excludeSet.Contains(x));
                if (index < 0)
                {
                    if (!refilled)
                    {
                        // Only excluded wallpapers left in this pass: start a new one.
                        Refill(library, excludeSet);
                        refilled = true;
                        continue;
                    }
                    // Library is too small to avoid a repeat.
                    index = 0;
                }

                var folder = state.Queue[index];
                state.Queue.RemoveAt(index);
                state.Played.Add(folder);
                try
                {
                    return wallpaperLibraryFactory.CreateFromDirectory(folder);
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Playlist: skipping unreadable wallpaper {folder}: {ex.Message}");
                }
            }
            return null;
        }

        /// <summary>
        /// Wallpapers added to the library during a pass join it now instead of waiting for the next pass.
        /// </summary>
        private void AddNewWallpapersToPass(List<string> library, HashSet<string> exclude)
        {
            var known = new HashSet<string>(state.Queue.Concat(state.Played), StringComparer.OrdinalIgnoreCase);
            var added = library.Where(x => !known.Contains(x) && !exclude.Contains(x)).ToList();
            if (added.Count == 0)
                return;

            foreach (var folder in added)
            {
                if (userSettings.Settings.PlaylistShuffle)
                    state.Queue.Insert(rng.Next(state.Queue.Count + 1), folder);
                else
                    state.Queue.Add(folder);
            }
            Logger.Info($"Playlist: added {added.Count} new wallpaper(s) to the current pass.");
        }

        private void Refill(List<string> library, HashSet<string> exclude)
        {
            state.Played = new List<string>();
            if (userSettings.Settings.PlaylistShuffle)
            {
                var list = new List<string>(library);
                // Fisher-Yates shuffle
                for (int n = list.Count - 1; n > 0; n--)
                {
                    int k = rng.Next(n + 1);
                    (list[k], list[n]) = (list[n], list[k]);
                }
                // Avoid starting the new pass with what is on screen now.
                if (list.Count > 1 && exclude.Contains(list[0]))
                {
                    var swap = list.FindIndex(x => !exclude.Contains(x));
                    if (swap > 0)
                        (list[0], list[swap]) = (list[swap], list[0]);
                }
                state.Queue = list;
            }
            else
            {
                state.Queue = library
                    .Select(folder =>
                    {
                        try { return (folder, title: wallpaperLibraryFactory.GetMetadata(folder)?.Title ?? string.Empty); }
                        catch { return (folder, title: string.Empty); }
                    })
                    .OrderBy(x => x.title, StringComparer.CurrentCultureIgnoreCase)
                    .Select(x => x.folder)
                    .ToList();

                // In order: continue after the current wallpaper.
                var current = exclude.Count > 0 ? state.Queue.FindIndex(x => exclude.Contains(x)) : -1;
                if (current >= 0)
                    state.Queue = state.Queue.Skip(current + 1).Concat(state.Queue.Take(current + 1)).ToList();
            }
            Logger.Info($"Playlist: new pass of {state.Queue.Count} wallpapers.");
        }

        private void LoadState()
        {
            try
            {
                if (File.Exists(Constants.CommonPaths.PlaylistStatePath))
                    state = JsonStorage<PlaylistState>.LoadData(Constants.CommonPaths.PlaylistStatePath);
            }
            catch (Exception ex)
            {
                Logger.Warn($"Playlist: could not read saved state, starting fresh: {ex.Message}");
            }
            state ??= new PlaylistState();
            state.Queue ??= new List<string>();
        }

        private void SaveState()
        {
            try
            {
                JsonStorage<PlaylistState>.StoreData(Constants.CommonPaths.PlaylistStatePath, state);
            }
            catch (Exception ex)
            {
                Logger.Warn($"Playlist: could not save state: {ex.Message}");
            }
        }

        #endregion //queue

        protected virtual void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                if (disposing)
                    Stop();
                disposedValue = true;
            }
        }

        public void Dispose()
        {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        private class PreparedItem
        {
            public PreparedItem(DisplayMonitor display, IWallpaper source)
            {
                Display = display;
                Source = source;
            }

            public DisplayMonitor Display { get; }
            /// <summary>
            /// Wallpaper on screen that this one follows.
            /// </summary>
            public IWallpaper Source { get; }
            public IWallpaper Wallpaper { get; set; }
            public bool IsReady { get; set; }
            public bool IsSourceEnded { get; set; }
        }

        public class PlaylistState
        {
            /// <summary>
            /// Wallpaper folders still to play in the current pass.
            /// </summary>
            public List<string> Queue { get; set; } = new();
            /// <summary>
            /// Wallpaper folders already played in the current pass (null in state saved by older builds).
            /// </summary>
            public List<string> Played { get; set; }
        }
    }
}
