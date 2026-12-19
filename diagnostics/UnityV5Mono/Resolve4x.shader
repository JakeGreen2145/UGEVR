Shader "Hidden/UGEVR/Resolve4x"
{
    SubShader
    {
        CGINCLUDE
        float4 frag(uint sampleIndex : SV_SampleIndex) : SV_Target
        {
            const float value = 252.0 / 255.0;
            return sampleIndex == 0 ? float4(value, 0, 0, 1) : float4(0, 0, value, 1);
        }
        ENDCG
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 vert(float4 vertex : POSITION) : SV_POSITION
            {
                return UnityObjectToClipPos(vertex);
            }
            ENDCG
        }
    }
    Fallback Off
}
