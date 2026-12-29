using System;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealSights;

/// <summary>
/// Unity fills per-object lighting during culling, which anything drawn from a command buffer skips; the gun then comes
/// out black. These values replace it. Measured in the game on an M1 Garand: 1.3/255 mean difference from the original.
/// </summary>
internal static class GunLighting
{
    /// <param name="sun">Share of direct sunlight that reaches the object. It changes nothing in the shade.</param>
    public static void Fill(MaterialPropertyBlock block, Renderer renderer, Vector3 position, float sun = 1f)
    {
        Ambient(block, renderer, position);
        // z: how much of the main light reaches this object, in URP's forward rendering; y = 0: no additional lights.
        block.SetVector("unity_LightData", new Vector4(0f, 0f, sun, 0f));
        block.SetVector("unity_ProbesOcclusion", new Vector4(1f, 1f, 1f, 1f));
        block.SetVector("unity_LODFade", new Vector4(1f, 1f, 0f, 0f));
        block.SetVector("unity_RenderingLayer", new Vector4(BitConverter.Int32BitsToSingle(1), 0f, 0f, 0f));
        var sky = ReflectionProbe.defaultTexture;
        if (sky == null) return;
        block.SetTexture("unity_SpecCube0", sky);
        block.SetVector("unity_SpecCube0_HDR", ReflectionProbe.defaultTextureHDRDecodeValues);
    }

    /// <summary>Same packing of the light probe as in Unity's own shaders.</summary>
    private static void Ambient(MaterialPropertyBlock block, Renderer renderer, Vector3 position)
    {
        LightProbes.GetInterpolatedProbe(position, renderer, out var sh);
        // The structure is 27 floats: 9 coefficients of red, then green, then blue.
        var values = new float[27];
        for (var i = 0; i < values.Length; i++) values[i] = Unsafe.Add(ref Unsafe.As<SphericalHarmonicsL2, float>(ref sh), i);
        float At(int channel, int coefficient) => values[channel * 9 + coefficient];
        var names = new[] { "r", "g", "b" };
        for (var c = 0; c < 3; c++)
        {
            block.SetVector("unity_SHA" + names[c], new Vector4(At(c, 3), At(c, 1), At(c, 2), At(c, 0) - At(c, 6)));
            block.SetVector("unity_SHB" + names[c], new Vector4(At(c, 4), At(c, 5), At(c, 6) * 3f, At(c, 7)));
        }
        block.SetVector("unity_SHC", new Vector4(At(0, 8), At(1, 8), At(2, 8), 1f));
    }
}
