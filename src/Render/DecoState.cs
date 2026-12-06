using System.Runtime.InteropServices;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>장식 상태. unity/Shaders/DecoCommon.hlsl의 DecoState와 순서·크기(128바이트)가 같아야 한다.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct DecoState
    {
        public Vector2 pivot, mult, parOff, scale, childLocal, screenRel;
        public float rot, z;
        public uint flags, pad;
        public Vector4 color, uvRect;
        public Vector2 lo, ax, ay, pad2;

        public const int Stride = 128;
        public const uint LockScale = 4u, LockRot = 8u, Clamp = 16u;
    }

    /// <summary>장식 매니저 LateUpdate 시점의 카메라 값(설계 결정 3). 원래 장식 위치가 이 값으로 계산된다.</summary>
    internal static class CameraCapture
    {
        public static Vector4 Cam;        // xy 위치, z 회전(도), w lockScale 배수
        public static Matrix4x4 InvVP;
        public static bool Valid;
        public static int Frame = -1;

        public static void Capture()
        {
            var c = scrController.instance;
            var camy = c != null ? c.camy : null;
            if (camy == null || camy.camobj == null) return;
            var t = camy.transform;
            var cam = camy.camobj;
            var p = t.position;
            float zoom = 100f;
            var cl = ADOBase.customLevel;
            if (cl != null && cl.levelData != null) zoom = cl.levelData.camZoom;
            Cam = new Vector4(p.x, p.y, t.rotation.eulerAngles.z, cam.orthographicSize * 0.2f / (zoom / 100f));
            InvVP = (cam.projectionMatrix * cam.worldToCameraMatrix).inverse;
            Valid = true;
            Frame = Time.frameCount;
        }
    }
}
