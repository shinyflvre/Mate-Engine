using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace MateEngine.Mmd
{
    // PMX stores material parameters and texture references. External MME effects
    // are separate programs and are never loaded as part of an avatar.
    public static class PmxMaterials
    {
        const int DoubleSided = 1, GroundShadow = 2, CastShadow = 4,
            ReceiveShadow = 8, Outline = 16, VertexColour = 32;

        // Approximate shade colours when there is no shared toon library on disk.
        static readonly Color[] SharedShades =
        {
            new Color(.80f, .80f, .80f), new Color(.99f, .82f, .80f),
            new Color(.60f, .60f, .60f), new Color(1f, .92f, .90f),
            new Color(.93f, .71f, .68f), new Color(.50f, .50f, .50f),
            new Color(.38f, .38f, .38f), new Color(.80f, .78f, .92f),
            new Color(.70f, .77f, .93f), new Color(.60f, .69f, .84f)
        };

        public static Material[] Build(PmxData data, string path, MmdAssets assets)
        {
            var mtoon = Shader.Find("VRM/MToon");
            var shader = Resources.Load<Shader>("MatePmxToon");
            var textures = new PmxTextures(path, data.Textures, assets);
            var result = new Material[data.Materials.Length];
            for (int i = 0; i < result.Length; ++i)
            {
                var src = data.Materials[i];
                var main = textures.Get(src.Texture);
                var sphere = src.SphereMode >= 1 && src.SphereMode <= 3 ? textures.Get(src.Sphere) : null;
                bool shared = src.SharedToon && (uint)src.Toon < SharedShades.Length;
                var toon = shared ? textures.SharedToon(src.Toon) : src.SharedToon ? null : textures.Get(src.Toon, true);
                // MToon has an additive matcap. Multiply, sub-UV and vertex colour
                // need the PMX-specific passes to preserve their authored blend.
                bool convert = mtoon && mtoon.isSupported && (!sphere || src.SphereMode == 2) &&
                    (src.Flags & VertexColour) == 0;
                if (!convert && (!shader || !shader.isSupported))
                    throw new InvalidOperationException("No compatible PMX toon shader is available.");
                var mat = result[i] = assets.Own(new Material(convert ? mtoon : shader));
                mat.name = !string.IsNullOrEmpty(src.Name) ? src.Name : src.EnglishName ?? "PMX " + i;
                if (main) mat.SetTexture("_MainTex", main);
                mat.SetShaderPassEnabled("ShadowCaster", (src.Flags & (GroundShadow | CastShadow)) != 0);
                if (convert)
                {
                    src.Shadow = toon ? textures.Shadow(toon) : shared ? SharedShades[src.Toon] : new Color(.77f,.71f,.82f);
                    if (main)
                    {
                        mat.SetTexture("_ShadeTexture", main);
                        mat.SetTexture("_EmissionMap", main);
                    }
                    if (sphere) mat.SetTexture("_SphereAdd", sphere);
                    mat.SetInt("_CullMode", (int)((src.Flags & DoubleSided) != 0 ? CullMode.Off : CullMode.Back));
                    mat.SetFloat("_ShadeToony", .97f);
                    mat.SetFloat("_ShadeShift", -.16f);
                    mat.SetFloat("_ReceiveShadowRate", (src.Flags & ReceiveShadow) != 0 ? .45f : 0f);
                    mat.SetFloat("_LightColorAttenuation", .94f);
                    mat.SetFloat("_IndirectLightIntensity", 0f);
                    mat.SetFloat("_Cutoff", .45f);
                    mat.SetFloat("_OutlineLightingMix", 0f);
                    ApplyMToon(i, mat, src, new PmxTint {
                        Diffuse = src.Diffuse, Ambient = src.Ambient, Edge = src.EdgeColor, EdgeSize = src.EdgeSize,
                        Texture = Color.white, Toon = Color.white
                    });
                    continue;
                }
                mat.SetVector("_Color", src.Diffuse);
                mat.SetVector("_Ambient", src.Ambient);
                mat.SetVector("_Specular", src.Specular);
                mat.SetFloat("_Shininess", Mathf.Max(0, src.Shininess));
                mat.SetFloat("_VertexColour", (src.Flags & VertexColour) != 0 ? 1f : 0f);
                if (sphere)
                {
                    mat.SetTexture("_SphereTex", sphere);
                    mat.SetFloat("_SphereMode", src.SphereMode);
                }

                if (toon)
                {
                    mat.SetFloat("_ToonMode", 1f);
                    mat.SetTexture("_ToonTex", toon);
                }
                else if (shared)
                {
                    mat.SetFloat("_ToonMode", 2f);
                    mat.SetVector("_Shade", SharedShades[src.Toon]);
                }

                bool edges = (src.Flags & Outline) != 0 && src.EdgeSize > 0 && src.EdgeColor.a > 0;
                mat.SetVector("_EdgeColor", src.EdgeColor);
                mat.SetFloat("_EdgeSize", edges ? src.EdgeSize : 0f);
                mat.SetShaderPassEnabled("Always", edges);
                mat.SetFloat("_ReceiveShadows", (src.Flags & ReceiveShadow) != 0 ? 1f : 0f);
                mat.SetInt("_Cull", (int)((src.Flags & DoubleSided) != 0 ? CullMode.Off : CullMode.Back));

                // Preserve PMX submesh ordering. Alpha-masked hair/face atlases
                // still need depth testing, even when stored as RGBA textures.
                bool translucent = src.Diffuse.a < .999f;
                mat.SetInt("_ZWrite", translucent ? 0 : 1);
                mat.SetOverrideTag("RenderType", translucent ? "Transparent" : "TransparentCutout");
                mat.renderQueue = translucent ? (int)RenderQueue.Transparent + Math.Min(i, 999)
                                              : (int)RenderQueue.Geometry + Math.Min(i, 499);
            }
            return result;
        }

        internal static void ApplyMToon(int id, Material m, PmxMaterial source, PmxTint tint)
        {
            // PMX colours are display-space factors. Keep the painted colour under
            // coloured desktop lighting and use the ramp for the second light band.
            Color lit = (tint.Diffuse * .5f + tint.Ambient) * tint.Texture;
            lit.r = Mathf.Clamp01(lit.r);
            lit.g = Mathf.Clamp01(lit.g);
            lit.b = Mathf.Clamp01(lit.b);
            lit.a = Mathf.Clamp01(tint.Diffuse.a * tint.Texture.a);
            Color emission = QualitySettings.activeColorSpace == ColorSpace.Linear ? lit.linear * .36f : lit * .28f;
            float key = QualitySettings.activeColorSpace == ColorSpace.Linear ? .87f : .76f;
            lit.r *= key;
            lit.g *= key;
            lit.b *= key;
            Color shade = lit * source.Shadow * tint.Toon;
            shade.a = lit.a;
            m.SetColor("_Color", lit);
            m.SetColor("_ShadeColor", shade);
            m.SetColor("_EmissionColor", emission);
            bool edges = (source.Flags & Outline) != 0 && tint.EdgeSize > 0 && tint.Edge.a > 0;
            m.SetColor("_OutlineColor", tint.Edge);
            m.SetFloat("_OutlineWidth", edges ? Mathf.Clamp(tint.EdgeSize * .12f, .01f, .5f) : 0);
            m.SetInt("_OutlineWidthMode", edges ? 1 : 0);
            if (edges)
            {
                m.EnableKeyword("MTOON_OUTLINE_WIDTH_WORLD");
                m.EnableKeyword("MTOON_OUTLINE_COLOR_FIXED");
            }
            else
            {
                m.DisableKeyword("MTOON_OUTLINE_WIDTH_WORLD");
                m.DisableKeyword("MTOON_OUTLINE_COLOR_FIXED");
            }
            bool transparent = lit.a < .999f;
            m.SetInt("_BlendMode", transparent ? 2 : 1);
            m.SetInt("_SrcBlend", (int)(transparent ? BlendMode.SrcAlpha : BlendMode.One));
            m.SetInt("_DstBlend", (int)(transparent ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
            m.SetInt("_ZWrite", transparent ? 0 : 1);
            m.SetOverrideTag("RenderType", transparent ? "Transparent" : "TransparentCutout");
            if (transparent) { m.EnableKeyword("_ALPHABLEND_ON"); m.DisableKeyword("_ALPHATEST_ON"); }
            else { m.EnableKeyword("_ALPHATEST_ON"); m.DisableKeyword("_ALPHABLEND_ON"); }
            m.renderQueue = transparent ? (int)RenderQueue.Transparent + Math.Min(id, 999)
                                        : (int)RenderQueue.Geometry + Math.Min(id, 499);
        }
    }
}
