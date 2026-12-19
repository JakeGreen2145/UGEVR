Shader "Hidden/UGEVR/HeadContactWorldFade"
{
    Properties
    {
        _MainTex ("World", 2D) = "white" {}
        _Opacity ("Opacity", Range(0,1)) = 0
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _Opacity;

            float4 frag(v2f_img input) : SV_Target
            {
                float4 world = tex2D(_MainTex, input.uv);
                return float4(world.rgb * (1.0 - saturate(_Opacity)), world.a);
            }
            ENDCG
        }
    }
    Fallback Off
}
