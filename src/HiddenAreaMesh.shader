Shader "Hidden/UGEVR/HiddenAreaMesh"
{
    SubShader
    {
        Pass
        {
            Name "HiddenAreaDepth"
            ColorMask 0
            ZWrite On
            ZTest Always
            Cull Off
            HLSLPROGRAM
            #pragma only_renderers d3d11
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Vert(float3 position : POSITION) : SV_POSITION { return float4(position, 1); }
            float4 Frag() : SV_Target { return 0; }
            ENDHLSL
        }
    }
    Fallback Off
}
