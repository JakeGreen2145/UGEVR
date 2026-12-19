Shader "Hidden/UGEVR/FrameGrid"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex VS
            #pragma fragment PS
            float4 _Grid;
            float4 VS(uint id : SV_VertexID) : SV_POSITION
            {
                return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0, 1);
            }
            float4 PS(float4 position : SV_POSITION) : SV_Target
            {
                // D3D row zero is the top. Keep this witness out of the desktop camera.
                int2 cell = (int2)floor(10 * position.xy / _Grid.xy - 3);
                if (any(cell < 0) || any(cell > 3)) return float4(0,0,0,1);
                float bit = ((uint)_Grid.z >> (15 - cell.y * 4 - cell.x)) & 1;
                return float4(bit, bit, bit, 1);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
