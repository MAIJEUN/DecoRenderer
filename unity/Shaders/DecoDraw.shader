// 장식 그리기. 메시는 사각형 K개짜리 공용 인덱스 메시이고, 위치는 SV_VertexID로 인스턴스 버퍼에서 읽는다.
// 정점 4개 = 사각형 1개. 조각 렌더러마다 _DecoStart(시작 번호)와 _DecoCount(개수)를 준다.
// 텍스처 경로 두 가지: 쪽 배열(_DecoAtlas, 기본) / 원본 텍스처 하나(_DecoTex, DECO_SINGLE).
Shader "DecoRenderer/DecoDraw"
{
    Properties { }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Cull Off
        ZWrite Off
        Lighting Off
        Blend One OneMinusSrcAlpha

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_local _ DECO_SINGLE
            #include "UnityCG.cginc"
            #include "DecoCommon.hlsl"

            StructuredBuffer<DecoInst> _DecoInst;
            uint _DecoStart;
            uint _DecoCount;
            float4 _DecoTexel;   // x=1/폭, y=1/높이, z=폭, w=높이 (쪽 배열이면 쪽 크기)
        #if DECO_SINGLE
            Texture2D _DecoTex;
        #else
            Texture2DArray _DecoAtlas;
        #endif
            SamplerState linear_clamp_sampler;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                nointerpolation float4 color : COLOR;
                nointerpolation float4 rect : TEXCOORD1;
                nointerpolation uint flags : TEXCOORD2;
            };

            v2f vert(uint vid : SV_VertexID)
            {
                v2f o;
                uint q = vid >> 2;
                DecoInst d = _DecoInst[_DecoStart + min(q, max(_DecoCount, 1u) - 1u)];
                uint c = vid & 3u;
                float2 k = float2((c == 1u || c == 2u) ? 1.0 : 0.0, (c >= 2u) ? 1.0 : 0.0);
                if (q >= _DecoCount || (d.flags & DECO_VISIBLE) == 0u || d.color.a <= 0.0)
                {
                    o.pos = float4(0, 0, 0, 1);   // 네 정점이 한 점: 픽셀 비용 없음
                    o.uv = 0; o.color = 0; o.rect = 0; o.flags = 0;
                    return o;
                }
                float2 w = d.origin + d.axisX * k.x + d.axisY * k.y;
                o.pos = mul(UNITY_MATRIX_VP, float4(w, d.z, 1.0));
                o.uv = d.uvRect.xy + d.uvRect.zw * k;
                o.color = d.color;
                o.rect = d.uvRect;
                o.flags = d.flags;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                float2 uv = i.uv;
                // 점 샘플링: 텍셀 중심으로 맞춘 뒤 쌍선형으로 읽는다 (텍셀 값 그대로)
                if (i.flags & DECO_POINT) uv = (floor(uv * _DecoTexel.zw) + 0.5) * _DecoTexel.xy;
                // Clamp 주소 지정 흉내: 사각형 UV 범위 안쪽 반 텍셀로 자른다 (쪽 배열의 이웃 이미지가 번지지 않음)
                float2 ht = 0.5 * _DecoTexel.xy;
                float2 lo = min(i.rect.xy, i.rect.xy + i.rect.zw) + ht;
                float2 hi = max(i.rect.xy, i.rect.xy + i.rect.zw) - ht;
                uv = clamp(uv, lo, hi);
            #if DECO_SINGLE
                float4 t = _DecoTex.SampleLevel(linear_clamp_sampler, uv, 0);
            #else
                float4 t = _DecoAtlas.SampleLevel(linear_clamp_sampler, float3(uv, (float)DECO_PAGE(i.flags)), 0);
            #endif
                float4 col = t * i.color;
                col.rgb *= col.a;   // 미리 곱한 알파 (Blend One OneMinusSrcAlpha)
                return col;
            }
            ENDHLSL
        }
    }
}
