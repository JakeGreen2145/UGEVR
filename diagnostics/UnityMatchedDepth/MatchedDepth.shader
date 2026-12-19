Shader "Hidden/UGEVR/MatchedDepth"
{
    SubShader
    {
        Pass
        {
            ZTest Always ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Fragment

            Texture2D<float> _CameraDepthTexture;
            float4 _UGEVRDepthExtent;

            float4 Vertex(uint id : SV_VertexID) : SV_POSITION
            {
                return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1);
            }

            float Fragment(float4 pixel : SV_POSITION) : SV_Target
            {
                uint width, height;
                _CameraDepthTexture.GetDimensions(width, height);
                if (width != (uint)_UGEVRDepthExtent.x || height != (uint)_UGEVRDepthExtent.y)
                    return -1;
                // D3D11 source and destination use the same top-left pixel coordinates.
                return _CameraDepthTexture.Load(int3(int2(pixel.xy), 0));
            }
            ENDHLSL
        }
    }
}
