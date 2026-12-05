using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace UnityDesktopLayerTest;

internal sealed record UnityPlayerCandidate(string ExePath, string ProductVersion, DateTime LastWriteTimeUtc);

internal static class UnityPlayerLocator
{
    private static readonly HashSet<string> SkippedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "Library", "Temp", "Logs", "obj", "Packages", "Assets", "ProjectSettings", "UserSettings",
        "MemoryCaptures", "Recordings", "BurstDebugInformation_DoNotShip"
    };

    internal static IReadOnlyList<UnityPlayerCandidate> FindKnown()
    {
        var testRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
        var working = Environment.CurrentDirectory;
        var roots = new[]
        {
            Path.Combine(testRoot, "UnityBuild"),
            Path.Combine(testRoot, "UnityBuilds"),
            Path.Combine(testRoot, "Build"),
            Path.Combine(testRoot, "Builds"),
            Path.Combine(testRoot, "UnitySample", "3DWallPaper", "Build"),
            Path.Combine(testRoot, "UnitySample", "3DWallPaper", "Builds"),
            Path.Combine(working, "UnityDesktopLayerTest", "UnityBuild"),
            Path.Combine(working, "UnityBuild")
        };
        return FindInRoots(roots);
    }

    internal static IReadOnlyList<UnityPlayerCandidate> FindInFolder(string root) => FindInRoots([root]);

    private static IReadOnlyList<UnityPlayerCandidate> FindInRoots(IEnumerable<string> roots)
    {
        var results = new Dictionary<string, UnityPlayerCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(Directory.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(directory, "*.exe", SearchOption.TopDirectoryOnly).ToArray(); }
                catch { continue; }

                foreach (var exe in files)
                {
                    var name = Path.GetFileNameWithoutExtension(exe);
                    if (name.Contains("CrashHandler", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("UnityCrashHandler64", StringComparison.OrdinalIgnoreCase)) continue;
                    var dataFolder = Path.Combine(directory, name + "_Data");
                    var playerDll = Path.Combine(directory, "UnityPlayer.dll");
                    if (!Directory.Exists(dataFolder) || !File.Exists(playerDll)) continue;
                    try
                    {
                        var info = new FileInfo(exe);
                        var version = FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "Unknown";
                        results[Path.GetFullPath(exe)] = new(exe, version, info.LastWriteTimeUtc);
                    }
                    catch { }
                }

                IEnumerable<string> children;
                try { children = Directory.EnumerateDirectories(directory).ToArray(); }
                catch { continue; }
                foreach (var child in children)
                    if (!SkippedDirectoryNames.Contains(Path.GetFileName(child))) pending.Push(child);
            }
        }
        return results.Values.OrderByDescending(x => x.LastWriteTimeUtc).ToArray();
    }
}
