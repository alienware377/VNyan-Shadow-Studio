// Drawn over the finished opaque picture so cast shadows, painted shadows and a rim glow show on
// any shader, including toon shaders that ignore Unity's shadows.
//   0  rim glow on edges that face the rim lights (camera depth texture)
//   1  multiply: cast shadow mask x per-part amount, and painted shadows (screen quad)
//   2  depth-aware blur of a screen texture (soft shadow edges)
//   3  painted shadow amount of one part, from a per-vertex buffer
//   4  per-part values: R = how much shadow shows, G = softness in metres
Shader "Hidden/ShadowStudio/Overlay"
{
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        // 0: rim glow
        Pass
        {
            Blend One One, Zero One
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 _SSRimDir;    // xyz: direction towards the rim light in view space
            float4 _SSRimColor;  // rgb: colour times strength
            float4 _SSRimShape;  // x: width, z: debug view (1 = show depth)

            float EyeDepth(float2 uv) { return LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv)); }

            // An outline pixel facing the rim light has empty space (or something far behind it)
            // a little way towards the light on screen. The glow fades in with that depth gap.
            fixed4 frag (v2f_img i) : SV_Target
            {
                float d0 = EyeDepth(i.uv);
                if (_SSRimShape.z > 0.5) return fixed4(frac(d0).xxx, 0);
                if (d0 > _ProjectionParams.z * 0.9) return 0;
                float2 dir = _SSRimDir.xy;
                float len = length(dir);
                if (len < 1e-4) return 0;
                dir /= len;
                dir.x *= _ScreenParams.y / _ScreenParams.x;
                float2 step = dir * (_SSRimShape.x * 0.06) / max(d0, 0.1);
                float g = 0;
                g += smoothstep(0.04, 0.2, EyeDepth(i.uv + step * 0.35) - d0);
                g += smoothstep(0.04, 0.2, EyeDepth(i.uv + step * 0.7) - d0);
                g += smoothstep(0.04, 0.2, EyeDepth(i.uv + step) - d0);
                g /= 3;
                float behind = saturate(0.35 - _SSRimDir.z * 0.65);
                return fixed4(_SSRimColor.rgb * g * behind, 0);
            }
            ENDCG
        }

        // 1: multiply the picture by the shadows
        Pass
        {
            Blend DstColor Zero, Zero One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _SSMask, _SSPaint, _SSPart;
            float4 _SSShadowColor, _SSPaintColor;
            float _SSShadowOn, _SSPaintOn, _SSPartOn, _SSPaintShow;
            struct v2f { float4 pos : SV_POSITION; float4 sp : TEXCOORD0; };

            v2f vert (float4 v : POSITION)
            {
                v2f o;
                o.pos = float4(v.xy, 0.5, 1);
                o.sp = ComputeScreenPos(o.pos);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float2 uv = i.sp.xy / i.sp.w;
                float3 col = 1;
                if (_SSShadowOn > 0.5)
                {
                    float m = tex2D(_SSMask, uv).r;
                    if (_SSPartOn > 0.5) m = lerp(1, m, tex2D(_SSPart, uv).r);
                    col *= lerp(_SSShadowColor.rgb, 1.0.xxx, m);
                }
                if (_SSPaintOn > 0.5)
                {
                    float p = saturate(tex2D(_SSPaint, uv).r);
                    if (_SSPaintShow > 0.5) col *= lerp(1.0.xxx, float3(1, 0.35, 0.35), p);
                    else col *= lerp(1.0.xxx, _SSPaintColor.rgb, p);
                }
                return fixed4(col, 1);
            }
            ENDCG
        }

        // 2: blur along _SSBlur.xy, radius _SSBlur.z metres (or the per-part radius when w = 1),
        // stopping at depth edges so shadows do not bleed between parts or onto the background
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex, _SSPart;
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            float4 _SSBlur;
            float _SSPartOn;

            float EyeDepth(float2 uv) { return LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv)); }

            fixed4 frag (v2f_img i) : SV_Target
            {
                float4 c0 = tex2D(_MainTex, i.uv);
                float d0 = EyeDepth(i.uv);
                if (d0 > _ProjectionParams.z * 0.9) return c0;
                float radius = _SSBlur.z;
                if (_SSBlur.w > 0.5 && _SSPartOn > 0.5) radius = tex2D(_SSPart, i.uv).g;
                if (radius < 0.0005) return c0;
                // metres to pixels at this depth
                float px = radius * _ScreenParams.y * 0.5 * unity_CameraProjection._m11 / max(d0, 0.05);
                px = min(px, 60);
                float2 stepUv = _SSBlur.xy * (px / 4) / _ScreenParams.xy;
                float tol = 0.03 + 0.03 * d0;
                float sum = 0, wsum = 0;
                [unroll] for (int k = -4; k <= 4; k++)
                {
                    float2 uv = i.uv + stepUv * k;
                    float w = exp(-k * k / 8.0) * saturate(1 - abs(EyeDepth(uv) - d0) / tol);
                    sum += tex2D(_MainTex, uv).r * w;
                    wsum += w;
                }
                return fixed4(sum / max(wsum, 1e-4), c0.gba);
            }
            ENDCG
        }

        // 3: painted shadow amount, one value per vertex; hidden parts are dropped against the
        // camera depth texture
        Pass
        {
            BlendOp Max
            Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "UnityCG.cginc"

            StructuredBuffer<float> _SSPaintBuf;
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            struct appdata { float4 vertex : POSITION; uint id : SV_VertexID; };
            struct v2f { float4 pos : SV_POSITION; float4 sp : TEXCOORD0; float eye : TEXCOORD1; float val : TEXCOORD2; };

            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.sp = ComputeScreenPos(o.pos);
                o.eye = -UnityObjectToViewPos(v.vertex).z;
                o.val = _SSPaintBuf[v.id];
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                if (i.val < 0.003) discard;
                float scene = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, i.sp.xy / i.sp.w));
                if (i.eye > scene + 0.01 + 0.01 * i.eye) discard;
                return i.val;
            }
            ENDCG
        }

        // 4: per-part values where the part is seen
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float4 _SSPartVal;
            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            struct v2f { float4 pos : SV_POSITION; float4 sp : TEXCOORD0; float eye : TEXCOORD1; };

            v2f vert (float4 v : POSITION)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v);
                o.sp = ComputeScreenPos(o.pos);
                o.eye = -UnityObjectToViewPos(v).z;
                return o;
            }

            float4 frag (v2f i) : SV_Target
            {
                float scene = LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, i.sp.xy / i.sp.w));
                if (i.eye > scene + 0.005 + 0.005 * i.eye) discard;
                return float4(_SSPartVal.xy, 0, 1);
            }
            ENDCG
        }
    }
}
