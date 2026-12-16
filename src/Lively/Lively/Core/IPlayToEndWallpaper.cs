using System;
using System.Threading.Tasks;

namespace Lively.Core
{
    /// <summary>
    /// Wallpaper that plays its media once (no loop) and reports progress, used by the playlist.
    /// </summary>
    public interface IPlayToEndWallpaper
    {
        /// <summary>
        /// True if the media plays once and holds its last frame instead of looping.
        /// </summary>
        bool IsPlayToEnd { get; }
        /// <summary>
        /// A few seconds before the end, time to prepare the next wallpaper.
        /// </summary>
        event EventHandler NearingEnd;
        /// <summary>
        /// Media reached its end and is holding the last frame.
        /// </summary>
        event EventHandler Ended;
        /// <summary>
        /// Completes once the first frame is shown, or after the timeout.
        /// </summary>
        Task WaitForFirstFrameAsync(TimeSpan timeout);
    }
}
