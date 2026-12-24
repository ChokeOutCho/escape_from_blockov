using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Blockov.EditorTools
{
    /// <summary>
    /// 명령줄 빌드 (batchmode): 게임 맵(v18 남극) 적용(엄폐물 임포트 + 대응표 화면, MapV11Builder.ApplyToArena) 후 WebGL 빌드 → Builds/WebGL.
    /// Unity.exe -batchmode -quit -projectPath client/escape_from_blockov -buildTarget WebGL -executeMethod Blockov.EditorTools.BlockovBuild.ImportAndBuildWebGL -logFile build.log
    /// 메뉴 Blockov/Build/Import Map + WebGL 로도 실행할 수 있다. 빌드 전에 시작 로고 끄기·WebGL 템플릿(Blockov)을 적용한다.
    /// </summary>
    public static class BlockovBuild
    {
        public const string OutputDir = "Builds/WebGL";

        [MenuItem("Blockov/Build/Import Map + WebGL", priority = 100)]
        public static void ImportAndBuildWebGL()
        {
            Debug.Log("[BlockovBuild] import antarctic map (obstacles + catalog visuals)");
            Debug.Log(MapV11Builder.ApplyToArena());
            // v19: 명령줄에서는 에디터 자동 갱신(delayCall)이 돌지 않으므로 펭귄 클립·컨트롤러를 여기서 만든다
            string peng = PenguinAnimatorBuilder.Build();
            Debug.Log(peng);
            if (peng.Contains("[오류]")) throw new System.Exception(peng);
            BuildWebGL();
        }

        public const string WebGLTemplate = "PROJECT:Blockov";     // Assets/WebGLTemplates/Blockov (v9: Unity 로고 없음, 모바일 가로 안내)

        /// <summary>v9 (19.9): 시작 Unity 로고 끄기 + Blockov WebGL 템플릿</summary>
        public static void ApplyPlayerSettings()
        {
            PlayerSettings.SplashScreen.show = false;
            PlayerSettings.SplashScreen.showUnityLogo = false;
            PlayerSettings.WebGL.template = WebGLTemplate;
            AssetDatabase.SaveAssets();
            Debug.Log($"[BlockovBuild] splash off, template {PlayerSettings.WebGL.template}");
        }

        public static void BuildWebGL()
        {
            ApplyPlayerSettings();
            Debug.Log(WeaponTableSync.Sync(true));     // 연습장 무기 표 사본 (Resources/Data/weapons.txt)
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
