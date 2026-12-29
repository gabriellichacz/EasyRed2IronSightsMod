using System;
using System.Collections.Generic;
using System.Linq;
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
    public bool RearSight;
}

/// <summary>The gun in first-person view: its sights, its meshes, and hiding it from the game's own rendering.</summary>
internal sealed class HeldGun
{
    private readonly Dictionary<IntPtr, Action> _restore = new();
    private const string Scene = "in the scene";
    private readonly Transform _muzzle;
    private readonly float _defaultFocus;
    private readonly List<Transform> _rearSights = new(), _movingSights = new();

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

        FindRearSights(component);
        Refresh();
    }

    /// <summary>The mod is made for the game's "Iron sight size: Always realistic" setting.</summary>
    public readonly bool EnlargedSight;

    public bool Hidden => _restore.Count > 0;
    public bool Alive => Transform != null && Transform.gameObject.activeInHierarchy;

    /// <summary>
    /// First-person gun of the given camera, or null with the reason. Returns the known gun when it is still the one.
    /// </summary>
    /// <param name="everywhere">Search the whole scene when the player has no gun. Very slow in a mission.</param>
    public static HeldGun Find(Camera camera, HeldGun known, bool everywhere, out string reason)
    {
        var type = Interop.FindType(Interop.GameAssembly, "GenericGun");
        var eye = camera.transform.position;
        var parent = camera.transform.parent;
        var place = "next to the camera";
        var candidates = Under(parent, type);
        if (candidates.Count == 0)
        {
            place = "on the player";
            candidates = Under(parent == null ? null : parent.parent, type);
            candidates.RemoveAll(c => Vector3.Distance(((Component)c).transform.position, eye) > 1f);
        }
        if (candidates.Count == 0 && everywhere)
        {
            place = Scene;
            candidates.AddRange(Gun.FindAll(eye).Where(g => g.Distance < 0.5f).Select(g => g.Component));
        }

        reason = $"no gun near camera '{Interop.PathOf(camera.transform)}'";
        HeldGun best = null;
        foreach (var c in candidates)
        {
            var gun = known != null && ((Component)c).transform == known.Transform ? known : new HeldGun(c) { Place = place };
            if (gun.AimPositions.Count > 0 && gun.Parts.Count > 0)
            {
                if (best == null || gun.DistanceFromSights(eye) < best.DistanceFromSights(eye)) best = gun;
                continue;
            }
            
            reason = $"gun '{gun.Name}' was skipped: {gun.AimPositions.Count} aim positions, {gun.Parts.Count} visible meshes";
        }
        return best;
    }

    public bool InScene => Place == Scene;

    /// <summary>Where the gun was found, for the log.</summary>
    public string Place { get; private init; }

    private static List<object> Under(Transform root, Type type)
    {
        var list = new List<object>();
        if (root == null) return list;
        var found = root.GetComponentsInChildren(Il2CppInterop.Runtime.Il2CppType.From(type), false);
        for (var i = 0; i < found.Length; i++) list.Add(Interop.Wrap(type, found[i]));
        return list;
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
            parts.Add(new GunPart { Renderer = r, Transform = r.transform, Mesh = filter.sharedMesh, Materials = materials, RearSight = IsRearSight(r.transform, filter.sharedMesh) });
        }
        Parts = parts;
    }

    /// <summary>
    /// The game names the rear sight in one of two ways: as the part it swaps for the sight size setting (M1 Garand),
    /// or as the part that moves with the range setting (Kar98k). On the Garand the latter is only a knob.
    /// </summary>
    private void FindRearSights(object component)
    {
        foreach (var field in new[] { "sight_ads_realistic", "sight_ads_enlarged" })
            foreach (var o in Interop.Items(Interop.Get(component, field)))
                if (o is GameObject go && go != null) _rearSights.Add(go.transform);
        _movingSights.AddRange(_rearSights);
        foreach (var field in new[] { "sight_up", "sight_down" })
            if (Interop.Get(component, field) is GameObject go && go != null) _movingSights.Add(go.transform);
        if (Interop.Get(component, "adjustableSight") is not Component c || c == null) return;
        _movingSights.Add(c.transform);
        if (_rearSights.Count == 0) _rearSights.Add(c.transform);
    }

    /// <summary>Where the movable sights are on the gun, see <see cref="GunPose"/>.</summary>
    public float[] SightPose()
    {
        var pose = new List<float>();
        foreach (var t in _movingSights)
            if (t != null && t.gameObject.activeInHierarchy) AddPose(pose, Transform, t);
        foreach (var p in Parts)
            if (p.RearSight && p.Transform != null) AddPose(pose, Transform, p.Transform);
        return pose.ToArray();
    }

    /// <summary>Where the gun is in front of the eye, and all its parts on it.</summary>
    public float[] PartsPose(Transform eye)
    {
        var pose = new List<float>();
        AddPose(pose, eye, Transform);
        foreach (var p in Parts)
            if (p.Transform != null) AddPose(pose, Transform, p.Transform);
        return pose.ToArray();
    }

    private static void AddPose(List<float> pose, Transform origin, Transform t)
    {
        Add(origin.InverseTransformPoint(t.position));
        Add(origin.InverseTransformDirection(t.forward));
        Add(origin.InverseTransformDirection(t.up));

        void Add(Vector3 v)
        {
            pose.Add(v.x);
            pose.Add(v.y);
            pose.Add(v.z);
        }
    }

    private bool IsRearSight(Transform part, Mesh mesh)
    {
        // Anything longer is more than a sight, for example a whole gun in one piece; the front sight must stay as it is.
        var size = mesh.bounds.size;
        if (Math.Max(size.x, Math.Max(size.y, size.z)) > 0.15f || !_rearSights.Any(s => s != null && part.IsChildOf(s))) return false;
        // The size setting may swap front sights on some guns; those sit close to the muzzle.
        if (AimPositions.Count == 0) return false;
        var eye = AimPositions[0].position;
        var muzzle = _muzzle == null ? _defaultFocus : Vector3.Distance(eye, _muzzle.position);
        return Vector3.Distance(eye, part.TransformPoint(mesh.bounds.center)) < muzzle * 0.75f;
    }

    public float DistanceFromSights(Vector3 eye)
    {
        var best = float.MaxValue;
        foreach (var t in AimPositions)
            if (t != null) best = Math.Min(best, Vector3.Distance(t.position, eye));
        return best;
    }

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
