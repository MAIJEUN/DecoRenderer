// 장식 그리기. 메시는 사각형 K개짜리 공용 인덱스 메시이고, 위치는 SV_VertexID로 인스턴스 버퍼에서 읽는다.
// 정점 4개 = 사각형 1개. 구간 렌더러마다 _DecoStart로 시작 번호를 준다.
Shader "DecoRenderer/DecoDraw"
{
    Properties { }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "PreviewType"="Plane" }
        Cull Off
        ZWrite Off
        Lighting Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "UnityCG.cginc"
            #include "DecoCommon.hlsl"

            StructuredBuffer<DecoInst> _DecoInst;
            uint _DecoStart;
            UNITY_DECLARE_TEX2DARRAY_NOSAMPLER(_DecoAtlas);
            SamplerState linear_clamp_sampler;
            SamplerState point_clamp_sampler;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                nointerpolation float4 color : COLOR;
                nointerpolation uint flags : TEXCOORD1;
            };

            v2f vert(uint vid : SV_VertexID)
            {
                v2f o;
                DecoInst d = _DecoInst[_DecoStart + (vid >> 2)];
                uint c = vid & 3u;
                float2 k = float2((c == 1u || c == 2u) ? 1.0 : 0.0, (c >= 2u) ? 1.0 : 0.0);
                if ((d.flags & DECO_VISIBLE) == 0u || d.color.a <= 0.0)
                {
                    o.pos = float4(0, 0, 0, 1);   // 네 정점이 한 점: 픽셀 비용 없음
                    o.uv = 0; o.color = 0; o.flags = 0;
                    return o;
                }
                float2 w = d.origin + d.axisX * k.x + d.axisY * k.y;
                o.pos = mul(UNITY_MATRIX_VP, float4(w, d.z, 1.0));
                o.uv = d.uvRect.xy + d.uvRect.zw * k;
                o.color = d.color;
                o.flags = d.flags;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                float3 uvw = float3(i.uv, (float)DECO_PAGE(i.flags));
                float4 t = (i.flags & DECO_POINT) ? _DecoAtlas.SampleLevel(point_clamp_sampler, uvw, 0)
                                                  : _DecoAtlas.SampleLevel(linear_clamp_sampler, uvw, 0);
                return t * i.color;
            }
            ENDHLSL
        }
    }
}
