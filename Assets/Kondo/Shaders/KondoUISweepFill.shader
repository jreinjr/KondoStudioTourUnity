// UGUI sprite shader that sweeps opacity across the sprite as pulsing sine waves: crests
// travel toward the sweep direction at the given frequency, spaced by the wavelength, and
// alpha oscillates between the min/max. A wavelength much larger than the sprite (~10)
// degenerates into a whole-sprite pulse. Structure is a clone of the built-in UI/Default
// (stencil, clip rect, premultiplied blend) so it composes with Masks and CanvasGroups.
// The sweep runs in sprite-UV space (texcoord0), so sprites must be standalone (no atlas)
// with Mesh Type = Full Rect for the 0..1 span to hold.
// Driven per-Image by Kondo.UI.SweepFillGraphic (IMaterialModifier).
Shader "Kondo/UI/SweepFill"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)

        _SweepDirDegrees ("Sweep Direction (deg, 0 = +U/right, 90 = +V/up)", Float) = 90
        _WavelengthUV ("Wavelength (UV units)", Float) = 0.5
        _Frequency ("Frequency (cycles/sec, _Time-driven — zeroed in play mode)", Float) = 1.5
        _Phase ("Phase (cycles, driven by SweepFillGraphic in play mode)", Float) = 0
        _MinAlpha ("Min Alpha", Range(0, 1)) = 0.1
        _MaxAlpha ("Max Alpha", Range(0, 1)) = 1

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
                float2 texcoord      : TEXCOORD0;
                float4 worldPosition : TEXCOORD1;
                // Sweep coordinate in wave cycles. Linear in UV, so computing it per vertex and
                // interpolating is exact — and keeps the cos/sin off the per-pixel path.
                float sweep          : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            fixed4 _Color;
            fixed4 _TextureSampleAdd;
            float4 _ClipRect;
            float4 _MainTex_ST;
            float _SweepDirDegrees;
            float _WavelengthUV;
            float _Frequency;
            float _Phase;
            float _MinAlpha;
            float _MaxAlpha;

            v2f vert(appdata_t v)
            {
                v2f OUT;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.worldPosition = v.vertex;
                OUT.vertex = UnityObjectToClipPos(OUT.worldPosition);
                OUT.texcoord = TRANSFORM_TEX(v.texcoord, _MainTex);
                OUT.color = v.color * _Color;
                float2 dir = float2(cos(radians(_SweepDirDegrees)), sin(radians(_SweepDirDegrees)));
                OUT.sweep = dot(OUT.texcoord, dir) / max(_WavelengthUV, 1e-4);
                return OUT;
            }

            fixed4 frag(v2f IN) : SV_Target
            {
                // Vertex color carries the Image tint and the CanvasGroup's inherited alpha,
                // so cursor fades keep working through this shader.
                half4 color = IN.color * (tex2D(_MainTex, IN.texcoord) + _TextureSampleAdd);

                // _Time drives the editor preview ("Animated Materials"); in play mode the
                // frequency uniform is zeroed and SweepFillGraphic advances _Phase instead,
                // keeping precision over multi-day kiosk uptime.
                float phase = IN.sweep - (_Time.y * _Frequency + _Phase);
                color.a *= lerp(_MinAlpha, _MaxAlpha, 0.5 + 0.5 * sin(phase * UNITY_TWO_PI));

                #ifdef UNITY_UI_CLIP_RECT
                color.a *= UnityGet2DClipping(IN.worldPosition.xy, _ClipRect);
                #endif

                #ifdef UNITY_UI_ALPHACLIP
                clip(color.a - 0.001);
                #endif

                // Premultiply for the One OneMinusSrcAlpha blend; the sweep must modulate alpha
                // before this line.
                color.rgb *= color.a;

                return color;
            }
        ENDCG
        }
    }
}
