// Packs an RGB frame into one R8 texture laid out as NV12: the Y plane fills
// the first H rows, interleaved Cb/Cr the next H/2. Rows are written top-down,
// so the readback needs neither vflip nor swscale in FFmpeg.
// BT.709, limited range. Chroma is sited left, the MPEG-2/H.264 default.
Shader "Hidden/OrbitRender/Nv12"
{
    Properties { _MainTex ("Texture", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always Blend Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"

            Texture2D<float4> _MainTex;
            float4 _MainTex_TexelSize;

            float3 Pixel(int x, int y, int2 size)
            {
                return saturate(_MainTex.Load(int3(clamp(x, 0, size.x - 1), y, 0)).rgb);
            }

            float4 frag(v2f_img i) : SV_Target
            {
                int2 size = int2(_MainTex_TexelSize.zw + 0.5);
                // uv row 0 is the first row of the readback on every graphics API.
                int2 p = int2(floor(i.uv * float2(size.x, size.y * 1.5)));
                const float3 luma = float3(0.2126, 0.7152, 0.0722);
                if (p.y < size.y)
                    return (16.0 + 219.0 * dot(Pixel(p.x, size.y - 1 - p.y, size), luma)) / 255.0;

                int component = p.x & 1;
                int x = p.x - component;
                int y = size.y - 1 - 2 * (p.y - size.y);
                float3 rgb = (Pixel(x - 1, y, size) + Pixel(x - 1, y - 1, size)
                    + 2.0 * (Pixel(x, y, size) + Pixel(x, y - 1, size))
                    + Pixel(x + 1, y, size) + Pixel(x + 1, y - 1, size)) / 8.0;
                float yy = dot(rgb, luma);
                float chroma = component == 0 ? (rgb.b - yy) / 1.8556 : (rgb.r - yy) / 1.5748;
                return (128.0 + 224.0 * chroma) / 255.0;
            }
            ENDCG
        }
    }
    Fallback Off
}
