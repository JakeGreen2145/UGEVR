Shader "Hidden/UGEVR/ProbeColor"
{
    SubShader
    {
        Pass
        {
            Blend Off
            ColorMask RGBA
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 vert(float4 position : POSITION) : SV_POSITION
            {
                return UnityObjectToClipPos(position);
            }
            float4 frag() : SV_Target
            {
                // Raw UNORM codes. No material color or texture import conversion.
                return (_WorldSpaceCameraPos.x < 0 ? float4(32,128,192,73)
                                                  : float4(160,64,96,181)) / 255.0;
            }
            ENDCG
        }
    }
}
