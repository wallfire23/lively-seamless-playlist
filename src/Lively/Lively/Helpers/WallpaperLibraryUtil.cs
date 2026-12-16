using Lively.Common;
using System.Collections.Generic;
using System.IO;

namespace Lively.Helpers
{
    public static class WallpaperLibraryUtil
    {
        /// <summary>
        /// Folders of all wallpapers in the library (installed and user added), each expected to contain LivelyInfo.json.
        /// </summary>
        public static List<string> GetWallpaperFolders(string wallpaperDir)
        {
            var result = new List<string>();
            string[] folderPaths = {
                Path.Combine(wallpaperDir, Constants.CommonPartialPaths.WallpaperInstallDir),
                Path.Combine(wallpaperDir, Constants.CommonPartialPaths.WallpaperInstallTempDir)
            };
            foreach (var folderPath in folderPaths)
            {
                try
                {
                    result.AddRange(Directory.GetDirectories(folderPath, "*", SearchOption.TopDirectoryOnly));
                }
                catch { /* Folder missing or inaccessible. */ }
            }
            return result;
        }
    }
}
