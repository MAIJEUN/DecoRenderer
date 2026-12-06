using System.Runtime.InteropServices;
using UnityEngine;

namespace DecoRenderer
{
    /// <summary>GPU 장식 인스턴스. unity/Shaders/DecoCommon.hlsl의 DecoInst와 순서·크기(64바이트)가 같아야 한다.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct DecoInst
    {
        public Vector2 axisX;
        public Vector2 axisY;
        public Vector2 origin;
        public float z;
        public uint flags;
        public Vector4 color;
        public Vector4 uvRect;

        public const int Stride = 64;
        public const uint Visible = 1u, Point = 2u;
    }
}
