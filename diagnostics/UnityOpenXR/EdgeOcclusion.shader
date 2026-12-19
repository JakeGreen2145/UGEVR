Shader "Hidden/UGEVR/EdgeOcclusion"
{
    Properties { _Code ("Raw RGB code", Vector) = (0,0,0,255) }
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            Cull Off
            ZWrite On
            ZTest LEqual
            Blend Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 _Code;
            float4 vert(float4 position : POSITION) : SV_POSITION
            {
                return UnityObjectToClipPos(position);
            }
            float4 frag() : SV_Target
            {
                return _Code / 255.0;
            }
            ENDCG
        }
    }
}
