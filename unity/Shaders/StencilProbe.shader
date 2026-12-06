// 조사용: 단색 + 스텐실 비교. Diag.MaskProbe가 Unity 스프라이트 마스크의 스텐실 값을 재는 데 쓴다.
Shader "DecoRenderer/StencilProbe"
{
    Properties
    {
        _Color ("Color", Color) = (1,0,0,1)
        _StencilRef ("Stencil Ref", Int) = 0
        _StencilComp ("Stencil Comp", Int) = 8
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Stencil { Ref [_StencilRef] Comp [_StencilComp] Pass Keep }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 _Color;
            float4 vert(float4 v : POSITION) : SV_POSITION { return UnityObjectToClipPos(v); }
            float4 frag() : SV_Target { return _Color; }
            ENDHLSL
        }
    }
}
