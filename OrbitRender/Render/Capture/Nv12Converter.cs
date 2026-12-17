using System;
using OrbitRender.Core.Formats;
using OrbitRender.Render.Encoders;
using OrbitRender.UI.Toolkit;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace OrbitRender.Render.Capture
{
    // Flips and converts frames to NV12 on the GPU. Readback and pipe traffic
    // drop from 3 to 1.5 bytes per pixel and FFmpeg no longer runs swscale.
    internal sealed class Nv12Converter : IDisposable
    {
        private readonly Material material;
        private readonly RenderTexture packed;

        private Nv12Converter(Shader shader, int width, int height)
        {
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            packed = new RenderTexture(width, PackedHeight(height), 0, GraphicsFormat.R8_UNorm) {
                name = "OrbitRender NV12 Readback", antiAliasing = 1, useMipMap = false,
                autoGenerateMips = false, filterMode = FilterMode.Point
            };
            if (packed.Create()) return;
            Dispose();
            throw new InvalidOperationException("Cannot allocate the NV12 readback target.");
        }

        // Main thread only. Returns why this render needs RGB frames, or null
        // when the GPU can deliver NV12. The encoder is checked separately by
        // the preflight. Only 8-bit 4:2:0 output keeps its precision and chroma.
        internal static string UnavailableReason(string codec, string pixelFormat, int width, int height)
        {
            try
            {
                if (Environment.GetEnvironmentVariable("ORBITRENDER_GPU_NV12") == "0")
                    return "disabled by ORBITRENDER_GPU_NV12=0";
                if (!FFmpegEncoder.SupportsNv12Input(codec, pixelFormat))
                    return codec + " output is not 8-bit 4:2:0";
                if ((width & 1) != 0 || (height & 1) != 0) return "odd frame size " + width + "x" + height;
                if (!SystemInfo.supportsAsyncGPUReadback) return "async GPU readback is not supported";
                // The shader expects gamma-encoded samples.
                if (QualitySettings.activeColorSpace != ColorSpace.Gamma)
                    return "color space is " + QualitySettings.activeColorSpace;
                if (PackedHeight(height) > SystemInfo.maxTextureSize)
                    return "frame exceeds the maximum texture size " + SystemInfo.maxTextureSize;
                if (!SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.Render)
                    || !SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.ReadPixels))
                    return "R8 render targets cannot be read back";
                var shader = UiToolkit.LoadShader("Nv12");
                if (shader == null) return "ui.bundle does not contain the NV12 shader";
                return shader.isSupported ? null : "the NV12 shader does not support " + SystemInfo.graphicsDeviceType;
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Returns null when the resources cannot be created; the caller then uses RGB.
        internal static Nv12Converter TryCreate(int width, int height)
        {
            try { return new Nv12Converter(UiToolkit.LoadShader("Nv12"), width, height); }
            catch (Exception ex)
            {
                Main.Entry.Logger.Log("[Render] NV12 input unavailable; using RGB: " + ex.Message);
                return null;
            }
        }

        // The Y plane followed by the half-height interleaved chroma plane.
        internal static int PackedHeight(int height) => height + height / 2;

        internal RenderTexture Convert(RenderTexture source)
        {
            Graphics.Blit(source, packed, material);
            return packed;
        }

        public void Dispose()
        {
            if (packed != null) { packed.Release(); UnityEngine.Object.Destroy(packed); }
            if (material != null) UnityEngine.Object.Destroy(material);
        }
    }
}
