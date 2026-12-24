using UnityEngine;

namespace Blockov.Game
{
    /// <summary>
    /// 플레이를 시작할 때마다 정적 상태를 처음으로 돌린다.
    /// 이 프로젝트는 에디터 Enter Play Mode Options(도메인·씬 리로드 끔)를 쓰므로, 정적 필드가 이전 플레이 값을 그대로 갖고 시작한다
    /// (예: 연습장에서 멈추면 GameSession.Practice가 남아 다음 판이 서버 패킷을 받지 않음). 빌드에서는 한 번만 불린다.
    /// </summary>
    static class PlaySessionReset
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetAll()
        {
            GameSession.ResetStatics();
            ObstacleMap.ResetStatics();
            CameraRig.ResetStatics();
            VirtualCursor.ResetStatics();
            SoundManager.ResetStatics();
            OccluderFade.ResetStatics();
            SmokeCloud.ResetStatics();
            ItemIcons.ResetStatics();
            CharacterModel.ResetStatics();
            WarSession.Reset();
            BrSession.Reset();
        }
    }
}
