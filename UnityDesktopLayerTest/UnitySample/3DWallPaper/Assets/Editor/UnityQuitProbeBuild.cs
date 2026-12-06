using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace DesktopLayerTest.Editor
{
    public static class UnityQuitProbeBuild
    {
        [MenuItem("Desktop Layer Test/Build Quit Probe")]
        public static void Build()
        {
            BuildPlayer("QuitProbe", runInBackground: false);
        }

        [MenuItem("Desktop Layer Test/Build Input and PC State Probe")]
        public static void BuildInputAndStateProbe()
        {
            BuildPlayer("InputStateProbe", runInBackground: true);
        }

        private static void BuildPlayer(string buildName, bool runInBackground)
        {
            var projectRoot = Directory.GetParent(Application.dataPath).FullName;
            var outputDirectory = Path.GetFullPath(Path.Combine(projectRoot, "..", "..", "UnityBuild", buildName));
            Directory.CreateDirectory(outputDirectory);

            var scenes = EditorBuildSettings.scenes
                .Where(scene => scene.enabled)
                .Select(scene => scene.path)
                .ToArray();
            if (scenes.Length == 0)
                throw new InvalidOperationException("No enabled scenes are configured in EditorBuildSettings.");

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = Path.Combine(outputDirectory, "3DWallPaper.exe"),
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            };

            var previousRunInBackground = PlayerSettings.runInBackground;
            BuildReport report;
            try
            {
                PlayerSettings.runInBackground = runInBackground;
                Debug.Log($"Building Unity {buildName} to {options.locationPathName}; runInBackground={runInBackground}");
                report = BuildPipeline.BuildPlayer(options);
            }
            finally
            {
                PlayerSettings.runInBackground = previousRunInBackground;
            }
            Debug.Log($"Unity {buildName} build result: {report.summary.result}; errors={report.summary.totalErrors}; warnings={report.summary.totalWarnings}; output={report.summary.outputPath}");
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException($"Unity {buildName} build failed: {report.summary.result} ({report.summary.totalErrors} errors).");
        }
    }
}
