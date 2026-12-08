using System;
using HarmonyLib;
using UnityEngine;
using VPB.src.util;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace VPB
{
    internal static class DazCharacterTextureBlendHook
    {
        private const int OutputRowsPerBlock = 64;

        private struct BlendReadableTemps
        {
            public Texture2D TorsoTemp;
            public Texture2D GenTemp;
            public long Started;
            public bool Optimized;
            public string Stage;
        }

        public static void PatchAll(Harmony harmony)
        {
            if (harmony == null) return;
            try
            {
                var blend = AccessTools.Method(typeof(DAZCharacterTextureControl), "BlendGenitalTexture",
                    new Type[] { typeof(Texture2D), typeof(Texture2D), typeof(bool), typeof(bool), typeof(bool) });
                if (blend == null)
                {
                    LogUtil.LogWarning("DazCharacterTextureBlendHook: BlendGenitalTexture not found");
                    return;
                }

                harmony.Patch(blend,
                    prefix: new HarmonyMethod(typeof(DazCharacterTextureBlendHook), nameof(BlendGenitalTexture_Prefix)),
                    finalizer: new HarmonyMethod(typeof(DazCharacterTextureBlendHook), nameof(BlendGenitalTexture_Finalizer)));
                VPBLogger.Perf.LogMessage("[VPB.VaM] texture hook active: DAZCharacterTextureControl.BlendGenitalTexture; compact buffers with native fallback", showInGame: true);
            }
            catch (Exception ex)
            {
                LogUtil.LogError("DazCharacterTextureBlendHook.PatchAll failed: " + ex);
            }
        }

        private static bool BlendGenitalTexture_Prefix(
            ref Texture2D inTorsoTex,
            ref Texture2D inGenTex,
            bool linear,
            bool colorAdjust,
            bool isNormalMap,
            Texture2D ___genitalBlendMaskTexture,
            JSONStorableFloat ___autoBlendGenitalLightenDarkenJSON,
            JSONStorableFloat ___autoBlendGenitalHueOffsetJSON,
            JSONStorableFloat ___autoBlendGenitalSaturationOffsetJSON,
            ref Texture2D __result,
            out BlendReadableTemps __state)
        {
            __state = new BlendReadableTemps
            {
                Started = VpbPerfDiag.CachedEnabled ? Stopwatch.GetTimestamp() : 0,
                Stage = "readable_torso"
            };
            if (__state.Started != 0)
            {
                try
                {
                    VPBLogger.Perf.LogMessage("[VPB.VaM] texture blend begin normal=" + isNormalMap
                        + " torso=" + DescribeTexture(inTorsoTex) + " genital=" + DescribeTexture(inGenTex), showInGame: true);
                }
                catch { }
                __state.Started = Stopwatch.GetTimestamp();
            }
            try
            {
                Texture2D torso = SuperControllerHook.EnsureCpuReadableTexture(inTorsoTex, linear, false, "BlendGenital");
                if (torso != null && torso != inTorsoTex)
                {
                    __state.TorsoTemp = torso;
                    inTorsoTex = torso;
                }

                __state.Stage = "readable_genital";
                Texture2D gen = SuperControllerHook.EnsureCpuReadableTexture(inGenTex, linear, false, "BlendGenital");
                if (gen != null && gen != inGenTex)
                {
                    __state.GenTemp = gen;
                    inGenTex = gen;
                }

                __state.Stage = "compact_blend";
                Texture2D blended = BlendCompact(inTorsoTex, inGenTex, ___genitalBlendMaskTexture,
                    linear, isNormalMap, colorAdjust ? ___autoBlendGenitalLightenDarkenJSON.val : 0f,
                    colorAdjust ? ___autoBlendGenitalHueOffsetJSON.val : 0f,
                    colorAdjust ? ___autoBlendGenitalSaturationOffsetJSON.val : 0f);
                if (blended == null)
                {
                    __state.Stage = "native_blend";
                    if (__state.Started != 0)
                    {
                        try
                        {
                            VPBLogger.Perf.LogMessage("[VPB.VaM] texture blend using native path: "
                                + CompactFallbackReason(inTorsoTex, inGenTex, ___genitalBlendMaskTexture)
                                + " torso=" + DescribeTexture(inTorsoTex) + " genital=" + DescribeTexture(inGenTex)
                                + " mask=" + DescribeTexture(___genitalBlendMaskTexture), showInGame: true);
                        }
                        catch { }
                    }
                    return true;
                }
                __state.Optimized = true;
                __result = blended;
                return false;
            }
            catch (Exception ex)
            {
                try
                {
                    VPBLogger.Perf.LogWarning("[VPB.VaM] texture blend failed stage=" + __state.Stage
                        + " torso=" + DescribeTexture(inTorsoTex) + " genital=" + DescribeTexture(inGenTex)
                        + "; using native blend | " + ex, showInGame: true);
                    if (__state.Started != 0) LogUtil.PerfAdd("vam_texture_compact_failure", 0, 0, true);
                }
                catch { }
                __state.Stage = "native_blend_after_failure";
                return true;
            }
        }

        internal static Texture2D BlendCompact(Texture2D torso, Texture2D genital, Texture2D mask,
            bool linear, bool normalMap, float valueOffset, float hueOffset, float saturationOffset)
        {
            if (CompactFallbackReason(torso, genital, mask) != null) return null;

            Color32[] torsoPixels = torso.GetPixels32();
            Color32[] genitalPixels = genital.GetPixels32();
            Color32[] maskPixels = mask.GetPixels32();
            int width = torso.width;
            int height = torso.height;
            int blockRows = Math.Min(OutputRowsPerBlock, height);
            Color[] output = new Color[width * blockRows];
            bool torsoAlphaNormal = UsesAlphaNormal(torso.format);
            bool genitalAlphaNormal = UsesAlphaNormal(genital.format);
            var result = new Texture2D(width, height, TextureFormat.RGBA32, true, linear);
            try
            {
                for (int row = 0; row < height; row += blockRows)
                {
                    int rows = Math.Min(blockRows, height - row);
                    int count = rows * width;
                    if (output.Length != count) output = new Color[count];
                    BlendPixels(torsoPixels, genitalPixels, maskPixels, row * width, output,
                        normalMap, torsoAlphaNormal, genitalAlphaNormal, valueOffset, hueOffset, saturationOffset);
                    result.SetPixels(0, row, width, rows, output);
                }
                result.Apply();
                return result;
            }
            catch
            {
                UnityEngine.Object.Destroy(result);
                throw;
            }
        }

        internal static void BlendPixels(Color32[] torso, Color32[] genital, Color32[] mask, int offset,
            Color[] output, bool normalMap, bool torsoAlphaNormal, bool genitalAlphaNormal,
            float valueOffset, float hueOffset, float saturationOffset)
        {
            bool adjust = valueOffset != 0f || hueOffset != 0f || saturationOffset != 0f;
            for (int i = 0; i < output.Length; i++)
            {
                int source = offset + i;
                Color body = torso[source];
                Color detail = genital[source];
                if (adjust)
                {
                    HSVColor hsv = HSVColorPicker.RGBToHSV(detail.r, detail.g, detail.b);
                    hsv.V = Mathf.Clamp01(hsv.V + valueOffset);
                    hsv.H = Mathf.Clamp01(hsv.H + hueOffset);
                    hsv.S = Mathf.Clamp01(hsv.S + saturationOffset);
                    detail = HSVColorPicker.HSVToRGB(hsv);
                }
                float blend = ((Color)mask[source]).r;
                float bodyWeight = 1f - blend;
                if (normalMap)
                {
                    output[i] = new Color(
                        (torsoAlphaNormal ? body.a : body.r) * bodyWeight + (genitalAlphaNormal ? detail.a : detail.r) * blend,
                        body.g * bodyWeight + detail.g * blend, 1f, 1f);
                }
                else
                {
                    Color mixed = body * bodyWeight + detail * blend;
                    mixed.a = 1f;
                    output[i] = mixed;
                }
            }
        }

        private static bool UsesAlphaNormal(TextureFormat format)
        {
            return format == TextureFormat.DXT5 || format == TextureFormat.BC7;
        }

        internal static bool HasByteColorChannels(TextureFormat format)
        {
            return format == TextureFormat.RGB24 || format == TextureFormat.RGBA32
                || format == TextureFormat.ARGB32 || format == TextureFormat.BGRA32
                || format == TextureFormat.Alpha8 || format == TextureFormat.DXT1
                || format == TextureFormat.DXT5 || format == TextureFormat.BC7;
        }

        private static string CompactFallbackReason(Texture2D torso, Texture2D genital, Texture2D mask)
        {
            if (torso == null || genital == null || mask == null) return "missing texture or mask";
            if (torso.width != genital.width || torso.height != genital.height
                || torso.width != mask.width || torso.height != mask.height) return "texture dimensions differ";
            if (!HasByteColorChannels(torso.format) || !HasByteColorChannels(genital.format)
                || !HasByteColorChannels(mask.format)) return "texture format requires native blend";
            return null;
        }

        private static string DescribeTexture(Texture2D texture)
        {
            try
            {
                return texture == null ? "<none>" : texture.name + " " + texture.width + "x" + texture.height + " " + texture.format;
            }
            catch { return "<unavailable>"; }
        }

        private static Exception BlendGenitalTexture_Finalizer(Exception __exception, BlendReadableTemps __state,
            Texture2D inTorsoTex, Texture2D inGenTex)
        {
            try
            {
                double ms = __state.Started != 0 ? (Stopwatch.GetTimestamp() - __state.Started) * 1000d / Stopwatch.Frequency : 0;
                if (__exception != null)
                    VPBLogger.Perf.LogError("[VPB.VaM] DAZCharacterTextureControl.BlendGenitalTexture failed stage="
                        + __state.Stage + " torso=" + DescribeTexture(inTorsoTex) + " genital=" + DescribeTexture(inGenTex)
                        + "; original exception preserved | " + __exception, showInGame: true);
                if (__state.Started != 0)
                {
                    LogUtil.PerfAdd(__state.Optimized ? "vam_texture_compact_cpu" : "vam_texture_native_cpu", ms, 0, __exception != null);
                    VPBLogger.Perf.LogMessage("[VPB.VaM] texture blend end path=" + (__state.Optimized ? "compact" : "native")
                        + " stage=" + __state.Stage + " failed=" + (__exception != null)
                        + " cpu_ms=" + ms.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), showInGame: true);
                }
            }
            catch { }
            if (__state.TorsoTemp != null) UnityEngine.Object.Destroy(__state.TorsoTemp);
            if (__state.GenTemp != null) UnityEngine.Object.Destroy(__state.GenTemp);
            return __exception;
        }
    }
}
