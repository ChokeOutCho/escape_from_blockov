using System.IO;
using UnityEditor;
using UnityEngine;

namespace Blockov.EditorTools
{
    /// <summary>
    /// v0.20 지형 머티리얼 (game-spec 21장). 텍스처 에셋 없이 타일링되는 노이즈를 합성해 PNG로 저장하고
    /// URP Lit 머티리얼을 만든다. 순서 = 지형 청크 메시의 서브메시 2~6: 언덕 윗면, 절벽, 물면, 강가, 다리.
    /// 이미 있으면 그대로 쓴다 (바꾸려면 Assets/Materials/Arena/Terrain 폴더를 지우고 다시 가져오기).
    /// </summary>
    public static class TerrainMaterials
    {
        const string Dir = "Assets/Materials/Arena/Terrain";
        const int TexSize = 128;

        public static Material[] GetOrCreate()
        {
            Directory.CreateDirectory(Dir);
            return new[]
            {
                Get("HillTop", 6f, 0.05f, HillTop),
                Get("Cliff", 4f, 0.1f, Cliff),
                Get("Water", 10f, 0.85f, Water),
                Get("Bank", 5f, 0.05f, Bank),
                Get("Bridge", 3f, 0.15f, Bridge),
            };
        }

        delegate Color Painter(float u, float v);

        static Material Get(string name, float tileMeters, float smooth, Painter paint)
        {
            string matPath = $"{Dir}/M_Terrain_{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat != null) return mat;

            string texPath = $"{Dir}/T_Terrain_{name}.png";
            var tex = new Texture2D(TexSize, TexSize, TextureFormat.RGBA32, false);
            var px = new Color[TexSize * TexSize];
            for (int y = 0; y < TexSize; y++)
                for (int x = 0; x < TexSize; x++)
                    px[y * TexSize + x] = paint((float)x / TexSize, (float)y / TexSize);
            tex.SetPixels(px);
            tex.Apply();
            File.WriteAllBytes(texPath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(texPath);
            if (AssetImporter.GetAtPath(texPath) is TextureImporter ti)
            {
                ti.wrapMode = TextureWrapMode.Repeat;
                ti.mipmapEnabled = true;
                ti.filterMode = FilterMode.Bilinear;
                ti.SaveAndReimport();
            }
            var saved = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);

            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            mat = new Material(shader) { enableInstancing = true };
            mat.SetColor("_BaseColor", Color.white);
            mat.SetColor("_Color", Color.white);
            if (mat.HasProperty("_BaseMap")) { mat.SetTexture("_BaseMap", saved); mat.SetTextureScale("_BaseMap", Vector2.one / tileMeters); }
            if (mat.HasProperty("_MainTex")) { mat.SetTexture("_MainTex", saved); mat.SetTextureScale("_MainTex", Vector2.one / tileMeters); }
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smooth);
            AssetDatabase.CreateAsset(mat, matPath);
            return mat;
        }

        // ── 타일링되는 값 노이즈 (격자를 period로 감싼다) ──
        static float Hash(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 2147483647);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xFFFF) / 65535f;
            }
        }
        static float Value(float u, float v, int period, int seed)
        {
            float x = u * period, y = v * period;
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
            float fx = x - x0, fy = y - y0;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
            int Wrap(int a) => ((a % period) + period) % period;
            float a00 = Hash(Wrap(x0), Wrap(y0), seed), a10 = Hash(Wrap(x0 + 1), Wrap(y0), seed);
            float a01 = Hash(Wrap(x0), Wrap(y0 + 1), seed), a11 = Hash(Wrap(x0 + 1), Wrap(y0 + 1), seed);
            return Mathf.Lerp(Mathf.Lerp(a00, a10, fx), Mathf.Lerp(a01, a11, fx), fy);
        }
        static float Fbm(float u, float v, int seed, int baseP = 4, int oct = 4)
        {
            float s = 0, amp = 0.5f, norm = 0;
            for (int i = 0; i < oct; i++) { s += Value(u, v, baseP << i, seed + i * 17) * amp; norm += amp; amp *= 0.5f; }
            return s / norm;
        }

        // ── 칠하기 ──
        static Color HillTop(float u, float v)
        {
            float n = Fbm(u, v, 11), d = Fbm(u, v, 29, 8, 3);
            var grass = Color.Lerp(new Color(0.30f, 0.38f, 0.20f), new Color(0.42f, 0.48f, 0.26f), n);
            return Color.Lerp(grass, new Color(0.45f, 0.37f, 0.25f), Mathf.Clamp01((d - 0.55f) * 3f));    // 군데군데 흙
        }
        static Color Cliff(float u, float v)
        {
            float n = Fbm(u, v, 41);
            float strata = 0.5f + 0.5f * Mathf.Sin((v * 6f + Fbm(u, v, 53, 2, 2) * 1.5f) * Mathf.PI * 2f);   // 가로 지층
            float k = Mathf.Clamp01(n * 0.7f + strata * 0.3f);
            return Color.Lerp(new Color(0.30f, 0.26f, 0.22f), new Color(0.52f, 0.46f, 0.38f), k);
        }
        static Color Water(float u, float v)
        {
            float n = Fbm(u, v, 61, 4, 3), r = Fbm(u * 1f, v * 1f, 67, 16, 2);
            var c = Color.Lerp(new Color(0.10f, 0.28f, 0.45f), new Color(0.18f, 0.42f, 0.60f), n);
            return Color.Lerp(c, new Color(0.55f, 0.72f, 0.82f), Mathf.Clamp01((r - 0.72f) * 4f));          // 잔물결 반짝임
        }
        static Color Bank(float u, float v)
        {
            float n = Fbm(u, v, 71, 8, 3);
            return Color.Lerp(new Color(0.55f, 0.50f, 0.38f), new Color(0.68f, 0.62f, 0.48f), n);
        }
        static Color Bridge(float u, float v)
        {
            const int planks = 4;
            float p = u * planks;
            int idx = Mathf.FloorToInt(p);
            float edge = Mathf.Min(p - idx, 1 - (p - idx));                     // 판자 이음매
            float grain = Fbm(u * 0.25f + idx * 0.37f, v, 83, 2, 4);
            float tone = Hash(idx, 0, 89) * 0.15f;
            var c = Color.Lerp(new Color(0.40f, 0.28f, 0.17f), new Color(0.58f, 0.42f, 0.26f), grain * 0.8f + tone);
            return edge < 0.04f ? c * 0.55f : c;
        }
    }
}
