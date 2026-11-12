using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Blockov.EditorTools
{
    /// <summary>
    /// 명령줄 빌드 (batchmode): 엄폐물 맵 임포트 후 WebGL 빌드 → Builds/WebGL.
    /// Unity.exe -batchmode -quit -projectPath client/escape_from_blockov -buildTarget WebGL -executeMethod Blockov.EditorTools.BlockovBuild.ImportAndBuildWebGL -logFile build.log
    /// 메뉴 Blockov/Build/Import Map + WebGL 로도 실행할 수 있다.
    /// </summary>
    public static class BlockovBuild
    {
        public const string OutputDir = "Builds/WebGL";

        [MenuItem("Blockov/Build/Import Map + WebGL", priority = 100)]
        public static void ImportAndBuildWebGL()
        {
            Debug.Log("[BlockovBuild] import obstacle map");
            ObstacleMapImporter.ImportDefault();
            BuildWebGL();
        }

        public static void BuildWebGL()
        {
            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            Debug.Log("[BlockovBuild] scenes: " + string.Join(", ", scenes));
            var opts = new BuildPlayerOptions { scenes = scenes, locationPathName = OutputDir, target = BuildTarget.WebGL, options = BuildOptions.None };
            var report = BuildPipeline.BuildPlayer(opts);
            var s = report.summary;
            Debug.Log($"[BlockovBuild] result {s.result}, errors {s.totalErrors}, size {s.totalSize}, time {s.totalTime}");
            if (Application.isBatchMode) EditorApplication.Exit(s.result == BuildResult.Succeeded ? 0 : 1);
        }
    }
}
