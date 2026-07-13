// UGUI soft drop-shadow shader: renders a disc-blurred silhouette of the sprite's alpha,
// tinted by the vertex color, on a quad inflated past the sprite so the blur has room.
// The shadow color/opacity has no material property — it rides the vertex color (Image.color
// × the CanvasGroup's inherited alpha), so hotspot fades and pulses dim the shadow for free.
// Structure is a clone of the built-in UI/Default (stencil, clip rect, premultiplied blend)
// so it composes with Masks and CanvasGroups.
// _OuterUV carries the sprite's outer-UV rect (sprites may be sub-rects of a Multiple-mode
// sheet); blur taps outside that rect contribute zero so neighboring sub-sprites never bleed
// into the shadow. _OuterUV = 0 (no sprite) degenerates the remap and renders nothing.
// Driven per-Image by Kondo.UI.IconShadowGraphic (IMaterialModifier).
Shader "Kondo/UI/IconShadow"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)

        _OuterUV ("Sprite outer UV (xy=min, zw=max; 0,0,0,0 disables)", Vector) = (0,0,1,1)
        _PadUV ("Padding as fraction of the padded quad, per axis (x,y)", Vector) = (0,0,0,0)
        _RadiusUV ("Blur radius in sprite-normalized units, per axis (x,y)", Vector) = (0,0,0,0)

        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255

        _ColorMask ("Color Mask", Float) = 15

        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "Default"
        CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 2.0

            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP

            struct appdata_t
            {
                float4 vertex   : POSITION;
                float4 color    : COLOR;
                float2 texcoord : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex        : SV_POSITION;
                fixed4 color         : COLOR;
                // Sprite-normalized UV: [0,1] spans the un-padded sprite rect centered in the
                // padded quad; the padding margins land outside [0,1]. Affine in texcoord, so
                // computing it per vertex and interpolating is exact.
                float2 suv           : TEXCOORD0;
                float4 worldPosition : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            fixed4 _Color;
            float4 _ClipRect;
            float4 _OuterUV;
            float4 _PadUV;
            float4 _RadiusUV;

            v2f vert(appdata_t v)
            {
                v2f OUT;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.worldPosition = v.vertex;
                OUT.vertex = UnityObjectToClipPos(OUT.worldPosition);
                OUT.color = v.color * _Color;
                // A Simple Image writes the sprite's outer UV across the quad corners; recover
                // quad-normalized [0,1], then shrink so [0,1] in suv spans the un-padded sprite
                // rect. The max() guards double as the null-sprite kill switch: _OuterUV = 0
                // drives suv far outside [0,1], so every blur tap lands outside and the shadow
                // vanishes instead of rendering a solid rectangle.
                float2 quadUV = (v.texcoord - _OuterUV.xy) / max(_OuterUV.zw - _OuterUV.xy, 1e-5);
                OUT.suv = (quadUV - _PadUV.xy) / max(1.0 - 2.0 * _PadUV.xy, 1e-5);
                return OUT;
            }

            fixed4 frag(v2f IN) : SV_Target
            {
                // 24-tap golden-angle spiral ≈ a uniform disc; alpha channel only. Under
                // [unroll] the sin/cos fold to compile-time constants.
                half coverage = 0;
                [unroll] for (int i = 0; i < 24; i++)
                {
                    float ang = i * 2.39996323;          // golden angle, radians
                    float rad = sqrt((i + 0.5) / 24.0);  // uniform-area disc distribution
                    float2 tap = IN.suv + float2(cos(ang), sin(ang)) * (rad * _RadiusUV.xy);
                    float inside = step(0.0, tap.x) * step(tap.x, 1.0)
                                 * step(0.0, tap.y) * step(tap.y, 1.0);
                    coverage += tex2D(_MainTex, lerp(_OuterUV.xy, _OuterUV.zw, saturate(tap))).a * inside;
                }
                coverage /= 24.0;

                // Vertex color carries the shadow tint (Image.color) and the CanvasGroup's
                // inherited alpha, so hotspot fades keep working through this shader.
                half4 color;
                color.rgb = IN.color.rgb;
                color.a = coverage * IN.color.a;

                #ifdef UNITY_UI_CLIP_RECT
                color.a *= UnityGet2DClipping(IN.worldPosition.xy, _ClipRect);
                #endif

                #ifdef UNITY_UI_ALPHACLIP
                clip(color.a - 0.001);
                #endif

                // Premultiply for the One OneMinusSrcAlpha blend.
                color.rgb *= color.a;

                return color;
            }
        ENDCG
        }
    }
}
