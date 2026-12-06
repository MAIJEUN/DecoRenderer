using System.Runtime.InteropServices;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>장식마다 잘 바뀌지 않는 값. unity/Shaders/DecoCommon.hlsl의 DecoStatic과 순서·크기(80바이트)가 같아야 한다.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct DecoStatic
    {
        public Vector2 lo, ax, ay, tsm;
        public Vector4 uvRect;
        public Vector2 tex, cropped;
        public float startRot, z;
        public uint flags, pad;

        public const int Stride = 80;
        public const uint Aspect = 32u;   // CameraAspect 배치 (DecoState의 LockScale·LockRot·Clamp 비트와 함께 쓴다)
    }

    /// <summary>구간 표 한 칸: 값 = probe &lt; 0 ? end : start + change × 탐침[probe]. HLSL에서는 uint4로 읽는다(16바이트).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct TrackCell
    {
        public float start, change, end;
        public int probe;
        public TrackCell(float start, float change, float end, int probe) { this.start = start; this.change = change; this.end = end; this.probe = probe; }
    }

    /// <summary>구간 표 한 칸 고치기. HLSL TrackPatch와 같아야 한다(20바이트).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct TrackPatch
    {
        public uint idx;
        public TrackCell v;
        public const int Stride = 20;
    }

    /// <summary>고정값 한 장식 고치기. HLSL StaticPatch와 같아야 한다(96바이트).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct StaticPatch
    {
        public uint idx, p0, p1, p2;
        public DecoStatic s;
        public const int Stride = 96;
    }

    /// <summary>구간 표의 속성 번호. HLSL TR_* 와 같아야 한다.</summary>
    internal static class Tr
    {
        public const int Count = 16;
        public const int PosX = 0, PosY = 1, POffX = 2, POffY = 3, PivX = 4, PivY = 5, Rot = 6, ScX = 7, ScY = 8,
            ColR = 9, ColG = 10, ColB = 11, ColA = 12, Opac = 13, ParX = 14, ParY = 15;

        public const int All = 0xFFFF;
        public const int Pos = (1 << PosX) | (1 << PosY) | (1 << PivX) | (1 << PivY);
        public const int Color = (1 << ColR) | (1 << ColG) | (1 << ColB) | (1 << ColA);
        public const int Parallax = (1 << ParX) | (1 << ParY);
    }
}
