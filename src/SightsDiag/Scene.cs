using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SightsDiag;

/// <summary>A URP base camera with its overlay stack.</summary>
internal sealed class CameraGroup
{
    public Camera Base;
    public readonly List<Camera> All = new();

    public static List<CameraGroup> FindOnScreen()
    {
        var groups = new List<CameraGroup>();
        var cameras = Camera.allCameras;
        for (var i = 0; i < cameras.Length; i++)
        {
            var cam = cameras[i];
            if (cam == null || cam.targetTexture != null) continue;
            var data = UrpData(cam);
            if (data != null && Convert.ToInt32(Interop.Get(data, "renderType")) != 0) continue; // overlay
            var group = new CameraGroup { Base = cam };
            group.All.Add(cam);
            if (data != null)
                foreach (var o in Interop.Items(Interop.Get(data, "cameraStack")))
                    if (o is Camera c && c != null && c.isActiveAndEnabled) group.All.Add(c);
            groups.Add(group);
        }
        return groups;
    }

    public static object UrpData(Camera cam)
    {
        var c = cam.GetComponent("UniversalAdditionalCameraData");
        return c == null
            ? null
            : Interop.Wrap(Interop.FindType(Interop.UrpAssembly, "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData"), c);
    }

    /// <summary>The group that draws the given layers; the one drawn last wins, because that is what the player sees.</summary>
    public static CameraGroup Drawing(int layers) => FindOnScreen()
        .Where(g => g.All.Any(c => (c.cullingMask & layers) != 0))
        .OrderByDescending(g => g.Base.depth)
        .FirstOrDefault();
}

/// <summary>The weapon in the player's hands: the GenericGun whose aim point is nearest to the camera.</summary>
internal sealed class Gun
{
    private const float MaxDistance = 2f;

    public object Component;
    public Transform Transform;
    public readonly List<Transform> AimPositions = new();
    public float Distance;
    public List<Renderer> Renderers;

    public int LayerMask => Renderers.Aggregate(0, (m, r) => m | (1 << r.gameObject.layer));

    /// <summary>Aim point nearest to the camera, or the gun itself.</summary>
    public Transform EyePoint(Vector3 eye) =>
        AimPositions.OrderBy(t => Vector3.Distance(t.position, eye)).FirstOrDefault() ?? Transform;

    public static List<Gun> FindAll(Vector3 eye)
    {
        var list = new List<Gun>();
        foreach (var o in Interop.FindAll(Interop.FindType(Interop.GameAssembly, "GenericGun"), false))
        {
            var gun = new Gun { Component = o, Transform = ((Component)o).transform };
            try
            {
                foreach (var t in Interop.Items(Interop.Get(o, "aimPositions")))
                    if (t is Transform tr && tr != null) gun.AimPositions.Add(tr);
            }
            catch (Exception)
            {
                // The gun's own position is good enough to rank it.
            }
            gun.Distance = Vector3.Distance(gun.EyePoint(eye).position, eye);
            list.Add(gun);
        }
        return list.OrderBy(g => g.Distance).ToList();
    }

    public static Gun FindHeld(Vector3 eye)
    {
        foreach (var gun in FindAll(eye).Where(g => g.Distance < MaxDistance))
        {
            gun.Renderers = Interop.Components<Renderer>(gun.Transform, false)
                .Where(r => r.enabled && !r.forceRenderingOff).ToList();
            if (gun.Renderers.Count > 0) return gun;
        }
        return null;
    }

    public static Vector3 EyePosition()
    {
        var main = Camera.main;
        if (main != null) return main.transform.position;
        var group = CameraGroup.FindOnScreen().OrderByDescending(g => g.Base.depth).FirstOrDefault();
        if (group == null) throw new InvalidOperationException("no camera draws to the screen");
        return group.Base.transform.position;
    }
}
