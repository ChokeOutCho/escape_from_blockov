using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Blockov.EditorTools
{
    /// <summary>
    /// 서버 무기 표(server/GameServer/weapons.txt, CP949) → 클라 사본 Assets/Resources/Data/weapons.txt(UTF-8).
    /// 오프라인 연습장(PracticeRange)이 읽는다. 빌드 직전·플레이 시작 직전·에디터를 열 때 자동으로 맞춘다 (내용이 같으면 건드리지 않음).
    /// 메뉴: Blockov/Sync Weapon Table
    /// </summary>
    [InitializeOnLoad]
    public sealed class WeaponTableSync : IPreprocessBuildWithReport
    {
        public const string ClientPath = "Assets/Resources/Data/weapons.txt";
        // v17: 아이템 표도 같은 방식으로 (연습장 장비·설명)
        static readonly string[] Tables = { "weapons.txt", "items.txt" };
        public int callbackOrder => -100;

        static WeaponTableSync()
        {
            EditorApplication.playModeStateChanged += s => { if (s == PlayModeStateChange.ExitingEditMode) Sync(false); };
            EditorApplication.delayCall += () => Sync(false);
        }

        public void OnPreprocessBuild(BuildReport report) => Sync(true);

        [MenuItem("Blockov/Sync Weapon Table", priority = 50)]
        static void Menu() => Debug.Log(Sync(true));

        static string ServerPath(string file) => Path.GetFullPath(Path.Combine(Application.dataPath, "../../../server/GameServer/" + file));

        /// <summary>바뀌었으면 사본을 쓰고 다시 가져온다. 결과 한 줄</summary>
        public static string Sync(bool log)
        {
            string all = "";
            foreach (var t in Tables) all += (all.Length > 0 ? "\n" : "") + SyncOne(t, log);
            return all;
        }

        static string SyncOne(string file, bool log)
        {
            string src = ServerPath(file);
            string clientPath = "Assets/Resources/Data/" + file;
            if (!File.Exists(src))
            {
                string m = $"[WeaponTableSync] 서버 무기 표 없음: {src} (사본 그대로 사용)";
                if (log) Debug.LogWarning(m);
                return m;
            }
            var bytes = File.ReadAllBytes(src);
            string text;
            try { text = Encoding.GetEncoding(949).GetString(bytes); }
            catch (Exception)
            {
                // CP949를 못 읽는 환경: 주석(한글)은 버리고 숫자 줄만 (ASCII)
                var sb0 = new StringBuilder();
                foreach (var l in Encoding.ASCII.GetString(bytes).Split('\n'))
                    if (!l.TrimStart().StartsWith("#")) sb0.Append(l).Append('\n');
                text = sb0.ToString();
            }
            var sb = new StringBuilder();
            sb.Append("# 자동 생성 (WeaponTableSync): server/GameServer/" + file + " 사본. 직접 고치지 말고 서버 파일을 고칠 것\n");
            foreach (var line in text.Replace("\r", "").Split('\n'))
                sb.Append(line).Append('\n');
            string outText = sb.ToString().TrimEnd('\n') + "\n";
            string dst = Path.GetFullPath(Path.Combine(Application.dataPath, "..", clientPath));
            if (File.Exists(dst) && File.ReadAllText(dst, Encoding.UTF8) == outText)
                return "[WeaponTableSync] 변경 없음";
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            File.WriteAllText(dst, outText, new UTF8Encoding(false));
            AssetDatabase.ImportAsset(clientPath, ImportAssetOptions.ForceSynchronousImport);
            string msg = $"[WeaponTableSync] {src} → {clientPath}";
            Debug.Log(msg);
            return msg;
        }
    }
}
