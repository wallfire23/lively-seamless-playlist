using System.Threading.Tasks;

namespace Lively.Services
{
    /// <summary>
    /// Automatically cycles wallpapers through the library.
    /// </summary>
    public interface IPlaylistService
    {
        void Start();
        void Stop();
        /// <summary>
        /// Switch to the next wallpaper now and restart the countdown.
        /// </summary>
        Task NextAsync();
    }
}
