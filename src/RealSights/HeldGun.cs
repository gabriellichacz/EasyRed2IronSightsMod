using System;
using System.Collections.Generic;
using System.Linq;
using SightsDiag;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealSights;

/// <summary>One mesh of the gun, as it is drawn for each pupil point.</summary>
internal sealed class GunPart
{
    public Renderer Renderer;
    public Transform Transform;
    public Mesh Mesh;
    public Material[] Materials;
}

/// <summary>The gun in first-person view: its sights, its meshes, and hiding it from the game's own rendering.</summary>
internal sealed class HeldGun
{
    private readonly Dictionary<IntPtr, Action> _restore = new();
    private readonly Transform _muzzle;
    private readonly float _defaultFocus;

    public readonly Transform Transform;
    public readonly string Name;
    public readonly List<Transform> AimPositions = new();
    public List<GunPart> Parts = new();

    private HeldGun(object component)
    {
        Transform = ((Component)component).transform;
        Name = Transform.name;

        foreach (var t in Interop.Items(Interop.Get(component, "aimPositions")))
        {
            if (t is Transform tr && tr != null)
            {
                AimPositions.Add(tr);   
            }
        }

        _muzzle = Interop.Get(component, "firePos") as Transform;
        _defaultFocus = Convert.ToSingle(Interop.Get(component, "distanceBwEyeAndFrontSight"));

        foreach (var o in Interop.Items(Interop.Get(component, "sight_ads_enlarged")))
        {
            if (o is GameObject go && go != null && go.activeInHierarchy)
            {
                EnlargedSight = true;
            }
        }

        Refresh();
    }

    /// <summary>The mod is made for the game's "Iron sight size: Always realistic" setting.</summary>
    public readonly bool EnlargedSight;

    public bool Hidden => _restore.Count > 0;
    public bool Alive => Transform != null && Transform.gameObject.activeInHierarchy;

    /// <summary>First-person gun of the given camera, or null with the reason.</summary>
    public static HeldGun Find(Camera camera, out string reason)
    {
        var type = Interop.FindType(Interop.GameAssembly, "GenericGun");
        var candidates = new List<object>();

        var root = camera.transform.parent;
        if (root != null)
        {
            var found = root.GetComponentsInChildren(Il2CppInterop.Runtime.Il2CppType.From(type), false);
            for (var i = 0; i < found.Length; i++) candidates.Add(Interop.Wrap(type, found[i]));
        }

        var under = candidates.Count;

        // The search that the diagnostic plugin used, in case the gun hangs elsewhere.
        if (under == 0) candidates.AddRange(Gun.FindAll(camera.transform.position).Where(g => g.Distance < 0.5f).Select(g => g.Component));

        reason = $"no gun near camera '{Interop.PathOf(camera.transform)}' ({under} under its parent, {candidates.Count} in total)";
        HeldGun best = null;
        foreach (var c in candidates)
        {
            var gun = new HeldGun(c);
            if (gun.AimPositions.Count > 0 && gun.Parts.Count > 0)
            {
                var eye = camera.transform.position;
                if (best == null || gun.DistanceFromSights(eye) < best.DistanceFromSights(eye)) best = gun;
                continue;
            }
            
            reason = $"gun '{gun.Name}' was skipped: {gun.AimPositions.Count} aim positions, {gun.Parts.Count} visible meshes";
        }
        return best;
    }

    /// <summary>Magazines and clips come and go, so the list of meshes is rebuilt from time to time.</summary>
    public void Refresh()
    {
        var parts = new List<GunPart>();
        foreach (var r in Interop.Components<Renderer>(Transform, false))
        {
            if (!r.enabled) continue;
            if (Hidden) HidePart(r);
            // The far version of each mesh sits next to the near one; first person always shows the near one.
            if (r.name.EndsWith("_lod", StringComparison.OrdinalIgnoreCase)) continue;
            if (!_restore.ContainsKey(r.Pointer) && (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly || r.forceRenderingOff)) continue;
            var filter = r.GetComponent(Il2CppInterop.Runtime.Il2CppType.Of<MeshFilter>())?.TryCast<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;
            var shared = r.sharedMaterials;
            var materials = new Material[shared.Length];
            for (var i = 0; i < materials.Length; i++) materials[i] = shared[i];
            parts.Add(new GunPart { Renderer = r, Transform = r.transform, Mesh = filter.sharedMesh, Materials = materials });
        }
        Parts = parts;
    }

    public float DistanceFromSights(Vector3 eye) => AimPositions.Min(t => t == null ? float.MaxValue : Vector3.Distance(t.position, eye));

    /// <summary>The front sight sits at the muzzle, near enough for focusing.</summary>
    public float FrontSightDistance(Transform eye)
    {
        var z = _muzzle == null ? 0f : eye.InverseTransformPoint(_muzzle.position).z;
        return z > 0.25f ? z : Math.Max(_defaultFocus, 0.25f);
    }

    /// <summary>Removes the gun from the game's image but keeps its shadow.</summary>
    public void Hide()
    {
        foreach (var r in Interop.Components<Renderer>(Transform, false))
            if (r.enabled) HidePart(r);
    }

    private void HidePart(Renderer r)
    {
        if (_restore.ContainsKey(r.Pointer)) return;
        if (r.shadowCastingMode == ShadowCastingMode.Off)
        {
            var old = r.forceRenderingOff;
            _restore[r.Pointer] = () => { if (r != null) r.forceRenderingOff = old; };
            r.forceRenderingOff = true;
        }
        else
        {
            var old = r.shadowCastingMode;
            _restore[r.Pointer] = () => { if (r != null) r.shadowCastingMode = old; };
            r.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
        }
    }

    public void Show()
    {
        foreach (var undo in _restore.Values)
            try
            {
                undo();
            }
            catch (Exception e)
            {
                Plugin.Logger.LogWarning("Could not show a gun part again: " + e.Message);
            }
        _restore.Clear();
    }
}
