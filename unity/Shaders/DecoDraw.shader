// 장식 그리기. 메시는 사각형 K개짜리 공용 인덱스 메시이고, 위치는 SV_VertexID로 인스턴스 버퍼에서 읽는다.
// 정점 4개 = 사각형 1개. 조각 렌더러마다 _DecoStart(시작 번호)와 _DecoCount(개수)를 준다.
// 텍스처 경로 두 가지: 쪽 배열(_DecoAtlas, 기본) / 원본 텍스처 하나(_DecoTex, DECO_SINGLE).
Shader "DecoRenderer/DecoDraw"
{
    Properties
    {
        // 마스크 대상 조각: 안쪽 LessEqual(4)/1, 바깥 Greater(5)/1. 기본은 Always(8)로 스텐실을 보지 않는다.
        _StencilRef ("Stencil Ref", Int) = 0
        _StencilComp ("Stencil Comp", Int) = 8
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Cull Off
        ZWrite Off
        Lighting Off
        Blend One OneMinusSrcAlpha
        Stencil { Ref [_StencilRef] Comp [_StencilComp] Pass Keep }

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
        #if DECO_SINGLE
            SamplerState linear_repeat_sampler;
        #endif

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
            #if DECO_SINGLE
                // 반복 타일(Sprites/Tile의 uv × 반복): 텍스처가 Repeat인 축은 자르지 않고 하드웨어 감싸기로 읽는다.
                // 그 축의 rect는 반복을 곱한 범위라 자르면 안 된다. 원본 텍스처 경로만 이 비트를 쓴다.
                bool wu = (i.flags & DECO_WRAPU) != 0u, wv = (i.flags & DECO_WRAPV) != 0u;
                uv = float2(wu ? uv.x : clamp(uv.x, lo.x, hi.x), wv ? uv.y : clamp(uv.y, lo.y, hi.y));
                float4 t = (wu || wv) ? _DecoTex.SampleLevel(linear_repeat_sampler, uv, 0) : _DecoTex.SampleLevel(linear_clamp_sampler, uv, 0);
            #else
                uv = clamp(uv, lo, hi);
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
