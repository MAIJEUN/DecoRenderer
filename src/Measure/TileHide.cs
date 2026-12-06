using System.Collections.Generic;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>
    /// 상한 측정용: 판이 도는 동안 타일(scrFloor)의 렌더러를 끈다.
    /// 타일 위치·이동 이벤트·판정은 그대로다(행성이 타일 위치를 따라가므로 위치는 건드리지 않는다).
    /// 렌더러가 꺼지면 게임이 화면 밖 타일처럼 scrFloor 자체를 꺼서, 색·아이콘·빛 갱신도 멈춘다.
    /// 다중 행성 타일의 가짜 행성(PlanetRenderer)과 장식은 건드리지 않는다.
    /// </summary>
    internal static class TileHide
    {
        // (렌더러, 원래 켜져 있었는지). 꺼져 있던 것도 끈 채로 두었다가 원래 값으로 되돌린다.
        static readonly List<(Renderer r, bool was)> hidden = new List<(Renderer, bool)>();
        public static bool Active => hidden.Count > 0;

        public static int Begin(out int floorCount)
        {
            End();
            floorCount = 0;
            var lm = scrLevelMaker.instance;
            if (lm == null || lm.listFloors == null) return 0;
            var buf = new List<Renderer>();
            foreach (var f in lm.listFloors)
            {
                if (f == null) continue;
                floorCount++;
                // 타일 빛(topGlow)처럼 밟을 때 오브젝트가 켜지는 자식도 있으므로 꺼진 자식까지 모은다.
                // 렌더러 컴포넌트를 꺼 두면 나중에 오브젝트가 켜져도 그려지지 않는다.
                f.GetComponentsInChildren(true, buf);
                foreach (var r in buf)
                {
                    if (r == null) continue;
                    if (r.GetComponentInParent<PlanetRenderer>(true) != null) continue;
                    if (r.GetComponentInParent<scrDecoration>(true) != null) continue;
                    hidden.Add((r, r.enabled));
                    r.enabled = false;
                }
            }
            return hidden.Count;
        }

        public static void End()
        {
            foreach (var (r, was) in hidden) if (r != null) r.enabled = was;
            hidden.Clear();
        }
    }
}
