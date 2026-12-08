// 장식 그리기. 메시는 사각형 K개짜리 공용 인덱스 메시이고, 위치는 SV_VertexID로 인스턴스 버퍼에서 읽는다.
// 정점 4개 = 사각형 1개. 조각 렌더러마다 _DecoStart(시작 번호)와 _DecoCount(개수)를 준다.
// 텍스처 경로 두 가지: 쪽 배열(_DecoAtlas, 기본) / 원본 텍스처 여러 장(_DecoT0.., DECO_MULTI, 2c).
// DECO_MULTI: 조각마다 원본 텍스처를 최대 DECO_SLOTS장 붙이고, 인스턴스 플래그의 쪽 번호 자리에 몇 번째 텍스처인지 둔다(VRAM 이중 없음).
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
            #pragma multi_compile_local _ DECO_MULTI
            #include "UnityCG.cginc"
            #include "DecoCommon.hlsl"

            StructuredBuffer<DecoInst> _DecoInst;
            uint _DecoStart;
            uint _DecoCount;
            SamplerState linear_clamp_sampler;
        #if DECO_MULTI
            #define DECO_SLOTS 16
            float4 _DecoTexels[DECO_SLOTS];   // 자리마다 x=1/폭, y=1/높이, z=폭, w=높이
            Texture2D _DecoT0, _DecoT1, _DecoT2, _DecoT3, _DecoT4, _DecoT5, _DecoT6, _DecoT7,
                      _DecoT8, _DecoT9, _DecoT10, _DecoT11, _DecoT12, _DecoT13, _DecoT14, _DecoT15;
            SamplerState linear_repeat_sampler;

            // 자리 번호는 사각형마다 같아(nointerpolation) 분기가 갈리지 않는다.
            // 감싸기는 [branch] if로 먼저 가르고, 자리는 진짜 switch로 고른다. ?:로 고르면 HLSL이 양쪽을 모두 읽어 픽셀마다 텍스처를 두 번 읽는다(fxc 출력으로 확인).
            #define DECO_SWITCH(S) \
                [forcecase] switch (s) \
                { \
                    case 0: return _DecoT0.SampleLevel(S, uv, 0);    case 1: return _DecoT1.SampleLevel(S, uv, 0); \
                    case 2: return _DecoT2.SampleLevel(S, uv, 0);    case 3: return _DecoT3.SampleLevel(S, uv, 0); \
                    case 4: return _DecoT4.SampleLevel(S, uv, 0);    case 5: return _DecoT5.SampleLevel(S, uv, 0); \
                    case 6: return _DecoT6.SampleLevel(S, uv, 0);    case 7: return _DecoT7.SampleLevel(S, uv, 0); \
                    case 8: return _DecoT8.SampleLevel(S, uv, 0);    case 9: return _DecoT9.SampleLevel(S, uv, 0); \
                    case 10: return _DecoT10.SampleLevel(S, uv, 0);  case 11: return _DecoT11.SampleLevel(S, uv, 0); \
                    case 12: return _DecoT12.SampleLevel(S, uv, 0);  case 13: return _DecoT13.SampleLevel(S, uv, 0); \
                    case 14: return _DecoT14.SampleLevel(S, uv, 0);  default: return _DecoT15.SampleLevel(S, uv, 0); \
                }
            float4 SampleClamp(uint s, float2 uv) { DECO_SWITCH(linear_clamp_sampler) }
            float4 SampleRepeat(uint s, float2 uv) { DECO_SWITCH(linear_repeat_sampler) }
            float4 SampleSlot(uint s, float2 uv, bool wrap)
            {
                float4 t;
                [branch] if (wrap) t = SampleRepeat(s, uv); else t = SampleClamp(s, uv);
                return t;
            }
        #else
            float4 _DecoTexel;   // x=1/폭, y=1/높이, z=폭, w=높이 (쪽 크기)
            Texture2DArray _DecoAtlas;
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
            #if DECO_MULTI
                uint slot = min(DECO_PAGE(i.flags), (uint)(DECO_SLOTS - 1));
                float4 _DecoTexel = _DecoTexels[slot];
            #endif
                // 점 샘플링: 텍셀 중심으로 맞춘 뒤 쌍선형으로 읽는다 (텍셀 값 그대로)
                if (i.flags & DECO_POINT) uv = (floor(uv * _DecoTexel.zw) + 0.5) * _DecoTexel.xy;
                // Clamp 주소 지정 흉내: 사각형 UV 범위 안쪽 반 텍셀로 자른다 (쪽 배열의 이웃 이미지가 번지지 않음)
                float2 ht = 0.5 * _DecoTexel.xy;
                float2 lo = min(i.rect.xy, i.rect.xy + i.rect.zw) + ht;
                float2 hi = max(i.rect.xy, i.rect.xy + i.rect.zw) - ht;
            #if DECO_MULTI
                // 반복 타일(Sprites/Tile의 uv × 반복): 텍스처가 Repeat인 축은 자르지 않고 하드웨어 감싸기로 읽는다.
                // 그 축의 rect는 반복을 곱한 범위라 자르면 안 된다. 원본 텍스처 경로만 이 비트를 쓴다.
                bool wu = (i.flags & DECO_WRAPU) != 0u, wv = (i.flags & DECO_WRAPV) != 0u;
                uv = float2(wu ? uv.x : clamp(uv.x, lo.x, hi.x), wv ? uv.y : clamp(uv.y, lo.y, hi.y));
                float4 t = SampleSlot(slot, uv, wu || wv);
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
