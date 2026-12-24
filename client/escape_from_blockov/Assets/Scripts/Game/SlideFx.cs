using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// v19 슬라이딩 속도감 (game-spec 32장), 내 화면만: 화면 가장자리에서 바깥으로 흐르는 속도선 + 바람 소리.
    /// 세기 = CameraRig.SlideSpeed01 (0 = 14 m/s 이하, 1 = 16 m/s 이상). 시야각·카메라 떨림은 CameraRig, 눈가루는 CharacterView.SlidePuff.
    /// 조준에 방해되지 않게 가운데(화면 짧은 변의 33% 안)는 비워 둔다 (슬라이딩 중에는 사격 불가)
    /// </summary>
    public sealed class SlideFx : MonoBehaviour
    {
        const int Lines = 30;
        readonly float[] _angle = new float[Lines], _born = new float[Lines], _life = new float[Lines], _len = new float[Lines];
        float _k;
        AudioSource _src;

        void Update()
        {
            _k = Mathf.Lerp(_k, CameraRig.SlideSpeed01, 1f - Mathf.Exp(-7f * Time.deltaTime));
            if (_k < 0.01f)
            {
                if (_src != null && _src.isPlaying) _src.Stop();
                return;
            }
            float now = Time.time;
            for (int i = 0; i < Lines; i++)
            {
                if (now < _born[i] + _life[i]) continue;
                _angle[i] = Random.value * 360f;
                _life[i] = Random.Range(0.12f, 0.28f);
                _born[i] = now + Random.value * 0.1f;
                _len[i] = Random.Range(0.10f, 0.26f);
            }
            if (_src == null)
            {
                _src = SoundManager.MakeSource(gameObject);
                _src.clip = SoundManager.GetClip(SoundManager.SlideWind);
                _src.loop = true;
            }
            if (_src.clip == null) return;
            _src.volume = SoundManager.MasterVolume * 0.55f * _k;
            _src.pitch = Mathf.Lerp(0.75f, 1.3f, _k);
            if (!_src.isPlaying) _src.Play();
        }

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            float s = _k;
            if (s <= 0f || !CameraRig.Shoulder) return;
            GUI.depth = 50;      // HUD 뒤
            var center = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            float inner = Mathf.Min(Screen.width, Screen.height) * 0.33f, outer = center.magnitude;
            var m = GUI.matrix;
            var col = GUI.color;
            float now = Time.time;
            for (int i = 0; i < Lines; i++)
            {
                float t = (now - _born[i]) / Mathf.Max(0.01f, _life[i]);
                if (t < 0f || t > 1f) continue;
                float from = Mathf.Lerp(inner * 1.15f, outer * 0.95f, t), len = outer * _len[i] * (0.5f + 0.5f * s);
                GUI.matrix = m;
                GUIUtility.RotateAroundPivot(_angle[i], center);
                GUI.color = new Color(1f, 1f, 1f, 0.5f * s * Mathf.Sin(Mathf.PI * t));
                GUI.DrawTexture(new Rect(center.x + from, center.y - 1f, len, Mathf.Lerp(1.5f, 3.5f, t)), Texture2D.whiteTexture);
            }
            GUI.matrix = m;
            GUI.color = col;
        }
    }
}
