using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealSights;

/// <summary>
/// First-person arms and sleeves. They are skinned, so only the renderer itself knows their current shape, and their lighting has to be attached to the renderer instead of the draw command.
/// </summary>
internal sealed class Hands
{
    private readonly List<(SkinnedMeshRenderer Renderer, MaterialPropertyBlock Original)> _parts = new();
    private readonly List<(Renderer, Material, int)> _draws = new();
    private readonly List<Action> _restore = new();

    public Hands(Transform gun, Camera camera)
    {
        // Everything first-person hangs under one object next to the camera
        var root = gun;

        while (root.parent != null && root.parent != camera.transform.parent)
        {
            root = root.parent;
        }

        if (root.parent == null)
        {
            return;
        }
        
        foreach (var r in Interop.Components<SkinnedMeshRenderer>(root, false))
        {
            if (!r.enabled || r.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
            {
                continue;
            }

            MaterialPropertyBlock original = null;

            if (r.HasPropertyBlock())
            {
                original = new MaterialPropertyBlock();
                r.GetPropertyBlock(original);
            }

            _parts.Add((r, original));
        }
    }

    public int Count => _parts.Count;

    /// <summary>To be called every frame before rendering, because the light changes as the player moves.</summary>
    public void Light()
    {
        foreach (var (r, _) in _parts)
        {
            if (r == null)
            {
                continue;
            }

            var block = new MaterialPropertyBlock();
            r.GetPropertyBlock(block);
            GunLighting.Fill(block, r, r.bounds.center);
            r.SetPropertyBlock(block);
        }
    }

    public void Prepare()
    {
        _draws.Clear();
        foreach (var (r, _) in _parts)
        {
            if (r == null || !r.enabled)
            {
                continue;
            }

            var materials = r.sharedMaterials;

            for (var i = 0; i < materials.Length; i++)
            {
                if (materials[i] != null) _draws.Add((r, materials[i], i));
            }
        }
    }

    public void Draw(CommandBuffer cmd)
    {
        foreach (var (r, material, i) in _draws) cmd.DrawRenderer(r, material, i, 0);
    }

    public void Hide()
    {
        if (_restore.Count > 0)
        {
            return;
        }

        foreach (var (r, _) in _parts)
        {
            if (r == null)
            {
                continue;
            }

            var x = r;
            var old = r.shadowCastingMode;
            _restore.Add(() => { if (x != null) x.shadowCastingMode = old; });
            r.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            // The game no longer sees it, but its shape must keep following the bones.
            var offscreen = r.updateWhenOffscreen;
            _restore.Add(() => { if (x != null) x.updateWhenOffscreen = offscreen; });
            r.updateWhenOffscreen = true;
        }
    }

    public void Show()
    {
        foreach (var undo in _restore)
        {
            undo();
        }
        
        _restore.Clear();

        foreach (var (r, original) in _parts)
        {
            if (r != null)
            {
                r.SetPropertyBlock(original);
            }
        }
    }
}
