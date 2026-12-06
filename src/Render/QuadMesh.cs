using UnityEngine;
using UnityEngine.Rendering;

namespace DecoRenderer
{
    /// <summary>
    /// 사각형 K개짜리 공용 메시. 정점 위치는 쓰지 않고(셰이더가 SV_VertexID로 인스턴스 버퍼를 읽음),
    /// 인덱스만 의미가 있다. 컬링되지 않게 경계 상자를 크게 잡는다.
    /// </summary>
    internal static class QuadMesh
    {
        public static Mesh Create(int quads)
        {
            var mesh = new Mesh { name = "DecoRenderer.Quads" + quads, indexFormat = quads * 4 > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.vertices = new Vector3[quads * 4];
            var idx = new int[quads * 6];
            for (int q = 0, v = 0, i = 0; q < quads; q++, v += 4)
            {
                idx[i++] = v; idx[i++] = v + 1; idx[i++] = v + 2;
                idx[i++] = v; idx[i++] = v + 2; idx[i++] = v + 3;
            }
            mesh.SetIndices(idx, MeshTopology.Triangles, 0, false);
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(1e6f, 1e6f, 1e6f));
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
