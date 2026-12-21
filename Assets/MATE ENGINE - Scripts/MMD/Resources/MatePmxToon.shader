Shader "Mate Engine/PMX Toon"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Diffuse", 2D) = "white" {}
        [NoScaleOffset] _SphereTex ("Sphere", 2D) = "white" {}
        [NoScaleOffset] _ToonTex ("Toon", 2D) = "white" {}
        [HideInInspector] _TextureTint ("Texture morph", Vector) = (1,1,1,1)
        [HideInInspector] _SphereTint ("Sphere morph", Vector) = (1,1,1,1)
        [HideInInspector] _ToonTint ("Toon morph", Vector) = (1,1,1,1)
        _Color ("Diffuse RGBA", Vector) = (1,1,1,1)
        _Ambient ("Ambient", Vector) = (0.4,0.4,0.4,1)
        _Specular ("Specular", Vector) = (0,0,0,1)
        _Shininess ("Specular power", Float) = 0
        _SphereMode ("Sphere mode", Float) = 0
        _ToonMode ("Toon mode", Float) = 0
        _Shade ("Shared toon shadow", Vector) = (0.8,0.8,0.8,1)
        _VertexColour ("Vertex colour", Float) = 0
        _EdgeColor ("Edge RGBA", Vector) = (0,0,0,1)
        _EdgeSize ("Edge scale", Float) = 0
        _ReceiveShadows ("Receive shadows", Float) = 1
        [HideInInspector] _Portrait ("Portrait lighting", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        [Toggle] _ZWrite ("Write depth", Float) = 1
    }
    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="TransparentCutout" "IgnoreProjector"="True" }
        CGINCLUDE
        #include "UnityCG.cginc"
        sampler2D _MainTex;
        float4 _Color, _TextureTint, _SphereTint, _ToonTint;
        float _VertexColour;

        // PMX factors are authored in display colour space. Unity decodes
        // sampled colour textures, so convert the combined lighting separately.
        float3 workingSpace(float3 rgb)
        {
            #if defined(UNITY_COLORSPACE_GAMMA)
                return rgb;
            #else
                return GammaToLinearSpace(saturate(rgb));
            #endif
        }

        float4 extColour(float4 additional)
        {
            additional.y = 1.0 - additional.y; // undo the UV flip for PMX 2.1 vertex colours
            return lerp(float4(1,1,1,1), additional, _VertexColour);
        }
        ENDCG

        Pass
        {
            Name "FORWARD"
            Tags { "LightMode"="ForwardBase" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex pmxVert
            #pragma fragment pmxFrag
            #pragma multi_compile_fwdbase nolightmap nodirlightmap nodynlightmap novertexlight
            #include "Lighting.cginc"
            #include "AutoLight.cginc"

            sampler2D _SphereTex, _ToonTex;
            float3 _Ambient, _Specular, _Shade;
            float _Shininess, _SphereMode, _ToonMode, _ReceiveShadows, _Portrait;
            float4 _ToonTex_TexelSize, _SphereTex_TexelSize;

            struct InputPmx
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                float4 extra : TEXCOORD1;
            };
            struct LitPmx
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 extra : TEXCOORD1;
                float3 normal : TEXCOORD2;
                float3 view : TEXCOORD3;
                SHADOW_COORDS(4)
            };

            LitPmx pmxVert(InputPmx v)
            {
                LitPmx o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.extra = v.extra;
                o.normal = UnityObjectToWorldNormal(v.normal);
                float3 world = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.view = lerp(UnityWorldSpaceViewDir(world), UNITY_MATRIX_V[2].xyz, unity_OrthoParams.w);
                TRANSFER_SHADOW(o)
                return o;
            }

            float4 pmxFrag(LitPmx i, float facing : VFACE) : SV_Target
            {
                float4 baseMap = tex2D(_MainTex, i.uv) * float4(workingSpace(_TextureTint.rgb), _TextureTint.a);
                float4 vertexTint = extColour(i.extra);
                float alpha = saturate(baseMap.a * _Color.a * vertexTint.a);
                clip(alpha - 0.003);
                float3 n = normalize(i.normal) * (facing >= 0 ? 1 : -1);
                float3 view = normalize(i.view);
                float3 light = _WorldSpaceLightPos0.xyz;
                bool lit = _Portrait < 0.5 && dot(light, light) > 0.001;
                light = lit ? normalize(light) : normalize(view - 0.4 * UNITY_MATRIX_V[0].xyz + 0.6 * UNITY_MATRIX_V[1].xyz);
                float3 lightColour = lit ? _LightColor0.rgb : float3(1,1,1);
                float nl = dot(n, light);
                float visibility = lit ? lerp(1, SHADOW_ATTENUATION(i), _ReceiveShadows) : 1;
                float diffuse = _ToonMode > 0.5 ? 1.0 : saturate(nl) * visibility;
                float3 colour = baseMap.rgb * workingSpace(saturate(
                    _Ambient + _Color.rgb * (0.6 * diffuse) * lightColour) * vertexTint.rgb);

                if (_SphereMode > 0.5)
                {
                    float2 uv = mul((float3x3)UNITY_MATRIX_V, n).xy * 0.5 + 0.5;
                    float2 inset = abs(_SphereTex_TexelSize.xy) * 0.5;
                    uv = _SphereMode > 2.5 ? i.extra.xy : clamp(uv, inset, 1 - inset);
                    float4 sphere = tex2D(_SphereTex, uv) * float4(workingSpace(_SphereTint.rgb), _SphereTint.a);
                    if (_SphereMode > 1.5 && _SphereMode < 2.5)
                        colour += sphere.rgb * saturate(sphere.a);
                    else
                        colour *= lerp(1, sphere.rgb, saturate(sphere.a));
                }
                if (_ToonMode > 1.5)
                {
                    float shade = smoothstep(-0.08, 0.02, nl) * visibility;
                    float3 ramp = lerp(workingSpace(_Shade), float3(1,1,1), shade);
                    colour *= lerp(1, ramp * workingSpace(_ToonTint.rgb), saturate(_ToonTint.a));
                }
                else if (_ToonMode > 0.5)
                {
                    float2 inset = abs(_ToonTex_TexelSize.xy) * 0.5;
                    float y = clamp(nl * 0.5 + 0.5, inset.y, 1 - inset.y);
                    float3 ramp = tex2D(_ToonTex, float2(inset.x, y)).rgb;
                    float3 occluded = tex2D(_ToonTex, inset).rgb;
                    colour *= lerp(1, lerp(occluded, ramp, visibility) * workingSpace(_ToonTint.rgb), saturate(_ToonTint.a));
                }
                if (_Shininess > 0 && nl > 0)
                {
                    float highlight = pow(saturate(dot(n, normalize(light + view))), _Shininess);
                    colour += workingSpace(_Specular * highlight) * visibility * lightColour;
                }
                return float4(colour, alpha);
            }
            ENDCG
        }

        Pass
        {
            Name "EDGE"
            Tags { "LightMode"="Always" }
            Cull Front
            ZWrite [_ZWrite]
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            Offset 1, 1

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex edgeVert
            #pragma fragment edgeFrag
            float4 _EdgeColor;
            float _EdgeSize;
            struct EdgePmx
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float alpha : TEXCOORD1;
            };

            EdgePmx edgeVert(float4 vertex : POSITION, float3 normal : NORMAL,
                             float2 uv : TEXCOORD0, float4 extra : TEXCOORD1,
                             float scale : TEXCOORD2)
            {
                EdgePmx o;
                o.pos = UnityObjectToClipPos(vertex);
                float2 n = mul((float3x3)UNITY_MATRIX_V, UnityObjectToWorldNormal(normal)).xy;
                float width = clamp(scale * _EdgeSize, 0, 12);
                o.pos.xy += n * (2 * width / _ScreenParams.xy) * o.pos.w;
                o.uv = uv;
                o.alpha = width > 0 ? extColour(extra).a : 0;
                return o;
            }

            float4 edgeFrag(EdgePmx i) : SV_Target
            {
                float alpha = _EdgeColor.a * _Color.a * _TextureTint.a * tex2D(_MainTex, i.uv).a * i.alpha;
                clip(alpha - 0.003);
                return float4(workingSpace(_EdgeColor.rgb), saturate(alpha));
            }
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull [_Cull]
            ZWrite On
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex shadowVert
            #pragma fragment shadowFrag
            #pragma multi_compile_shadowcaster
            struct ShadowPmx
            {
                V2F_SHADOW_CASTER;
                float2 uv : TEXCOORD1;
                float alpha : TEXCOORD2;
            };
            ShadowPmx shadowVert(appdata_full v)
            {
                ShadowPmx o;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                o.uv = v.texcoord.xy;
                o.alpha = extColour(v.texcoord1).a * _Color.a * _TextureTint.a;
                return o;
            }
            float4 shadowFrag(ShadowPmx i) : SV_Target
            {
                clip(tex2D(_MainTex, i.uv).a * i.alpha - 0.5);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    Fallback Off
}
