using System.IO;
using Blockov.Game;
using UnityEditor;
using UnityEngine;

namespace Blockov.EditorTools
{
    /// <summary>
    /// 아이템 옮기기 규칙 비교 (game-spec 34장): 서버가 만든 server/GameServer/test/item_vectors.txt를 클라 ItemRules(연습장)로 돌려 같은 상태가 되는지 본다.
    /// 메뉴 Blockov/Test/Item Vectors. 벡터 다시 만들기는 test/item_vectors_gen.cpp 머리말
    /// </summary>
    public static class ItemVectorTest
    {
        [MenuItem("Blockov/Test/Item Vectors", priority = 301)]
        public static void RunMenu()
        {
            if (EditorApplication.isPlaying) Debug.LogWarning("[ItemRules] 플레이를 멈추고 실행하세요");
            else Run();
        }

        public static void RunBatch() => EditorApplication.Exit(Run() == 0 ? 0 : 1);

        static int Run()
        {
            string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "..", "server", "GameServer", "test", "item_vectors.txt"));
            GameSession.LoadBundledTables();
            int fails = ItemRules.RunVectors(File.ReadAllText(path), out var report);
            if (fails == 0) Debug.Log(report); else Debug.LogError(report);
            return fails;
        }
    }
}
