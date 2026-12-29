using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace RealSights;

internal static class CameraData
{
    public static object UrpData(Camera cam)
    {
        var c = cam.GetComponent("UniversalAdditionalCameraData");
        return c == null
            ? null
            : Interop.Wrap(Interop.FindType(Interop.UrpAssembly, "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData"), c);
    }
}

/// <summary>A GenericGun in the scene, ranked by the distance of its aim point from the camera.</summary>
internal sealed class Gun
{
    public object Component;
    public Transform Transform;
    public readonly List<Transform> AimPositions = new();
    public float Distance;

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
}
