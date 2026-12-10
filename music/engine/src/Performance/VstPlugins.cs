using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Junimo.Engine.Performance
{
    /// <summary>The VST3 plug-ins on this computer. The standard says where they are, on a Mac and on Windows.</summary>
    public static class VstPlugins
    {
        private const int Deepest = 4;      // vendors have folders of their own, and some have more inside

        /// <summary>The plug-ins installed for this user and for everyone, by name.</summary>
        public static List<string> Installed()
            => In(OperatingSystem.IsWindows()
                ? new[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Common", "VST3"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "VST3")
                }
                : new[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/Audio/Plug-Ins/VST3"),
                    "/Library/Audio/Plug-Ins/VST3"
                }, OperatingSystem.IsWindows());

        internal static List<string> In(IEnumerable<string> folders, bool windows)
            => folders.SelectMany(f => Search(f, windows, 0)).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToList();

        private static IEnumerable<string> Search(string folder, bool windows, int depth)
        {
            if (!Directory.Exists(folder))
                yield break;
            var all = new EnumerationOptions();     // but what's hidden or can't be read
            // on Windows a plug-in may be a single file, as they all were before there were bundles
            if (windows)
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*", all).Where(IsPlugin))
                    yield return file;
            }
            foreach (string inner in Directory.EnumerateDirectories(folder, "*", all))
            {
                if (IsPlugin(inner))
                {
                    if (!windows || Directory.Exists(Path.Combine(inner, "Contents", "x86_64-win")))
                        yield return inner;
                }
                else if (depth < Deepest)
                {
                    foreach (string found in Search(inner, windows, depth + 1))
                        yield return found;
                }
            }
        }

        private static bool IsPlugin(string path) => path.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase);
    }
}
