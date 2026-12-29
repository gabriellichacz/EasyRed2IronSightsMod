using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SightsDiag;

/// <summary>Read-only part: what the game draws, with which cameras, and what the gun knows about its sights.</summary>
internal static class SceneReport
{
    private static readonly Regex BlurNames =
        new("blur|depthoffield|(^|_)dof|sight_?ads|ads_?mode|sightmode", RegexOptions.IgnoreCase);

    /// <summary>Independent steps, safest first. Each looks up the gun itself, because they run in different frames.</summary>
    public static IEnumerable<(string Title, Action Body)> Steps(Report r)
    {
        yield return ("Environment", () => Environment(r));
        yield return ("Layers", () =>
        {
            for (var i = 0; i < 32; i++)
                if (LayerMask.LayerToName(i) is { Length: > 0 }) r.Line("  " + Interop.Layer(i));
        });
        yield return ("Cameras", () => Cameras(r));
        yield return ("Guns near the camera", () =>
        {
            foreach (var g in Gun.FindAll(Gun.EyePosition()).Take(5))
                r.Line($"  {g.Distance:F3} m  layer {Interop.Layer(g.Transform.gameObject.layer)}  {Interop.PathOf(g.Transform)}");
            r.Line("Chosen: " + Held().Transform.name);
        });
        yield return ("Sight geometry", () => Geometry(r, Held()));
        yield return ("Gun renderers and materials", () =>
        {
            var gun = Held();
            foreach (var x in gun.Renderers) DescribeRenderer(r, x, gun.Transform);
        });
        yield return ("Other renderers within 1 m of the camera (arms, body, attachments)", () => Nearby(r));
        yield return ("Post-processing volumes", () => Volumes(r));
    }

    /// <summary>Steps that read many game fields by name. They matter least, so they run after the render tests.</summary>
    public static IEnumerable<(string Title, Action Body)> LateSteps(Report r)
    {
        yield return ("Gun fields", () => GunFields(r, Held()));
        yield return ("Names of game members related to sight blur", () => BlurNamesOnly(r));
        yield return ("Methods of the game's own render pass and blur settings", () => Methods(r));
        yield return ("Values of static blur settings", () => BlurValues(r));
    }

    private static Gun Held() =>
        Gun.FindHeld(Gun.EyePosition()) ?? throw new InvalidOperationException("no gun in hand found");

    private static void Environment(Report r)
    {
        r.Line("Unity " + Application.unityVersion + ", game " + Application.version);
        r.Line("GPU " + SystemInfo.graphicsDeviceName + ", " + SystemInfo.graphicsDeviceType);
        r.Line($"Screen {Screen.width}x{Screen.height}, colour space {QualitySettings.activeColorSpace}, quality level {QualitySettings.GetQualityLevel()}");
        var pipeline = GraphicsSettings.currentRenderPipeline;
        r.Line("Pipeline " + (pipeline == null ? "built-in" : Interop.RealType(pipeline) + " '" + pipeline.name + "'"));
        if (pipeline == null) return;
        var urp = Interop.Wrap(Interop.FindType(Interop.UrpAssembly, "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset"), pipeline);
        foreach (var p in new[] { "supportsHDR", "msaaSampleCount", "renderScale", "supportsCameraDepthTexture", "supportsCameraOpaqueTexture", "useSRPBatcher", "upscalingFilter" })
            r.Line("  " + p + " = " + Interop.TryText(urp, p));
    }

    private static void Cameras(Report r)
    {
        var cameras = Camera.allCameras;
        for (var i = 0; i < cameras.Length; i++)
        {
            var c = cameras[i];
            r.Line($"- {Interop.PathOf(c.transform)}{(c == Camera.main ? "  [Camera.main]" : "")}");
            r.Line($"    depth={c.depth} fov={c.fieldOfView:F2} near={c.nearClipPlane} far={c.farClipPlane} clear={c.clearFlags} target={(c.targetTexture == null ? "screen" : c.targetTexture.name)}");
            r.Line("    cullingMask=" + Interop.Mask(c.cullingMask));
            try
            {
                var data = CameraGroup.UrpData(c);
                if (data == null)
                {
                    r.Line("    no URP camera data");
                    continue;
                }
                r.Line("    " + string.Join(" ", new[] { "renderType", "renderPostProcessing", "antialiasing", "requiresDepthTexture", "requiresColorTexture" }
                    .Select(p => p + "=" + Interop.TryText(data, p))));
                if (Convert.ToInt32(Interop.Get(data, "renderType")) == 0)
                    r.Line("    stack: " + string.Join(", ", Interop.Items(Interop.Get(data, "cameraStack")).Select(Interop.Text)));
                var renderer = Interop.Get(data, "scriptableRenderer");
                r.Line("    renderer: " + Interop.RealType(renderer));
                foreach (var f in Interop.Items(Interop.Get(renderer, "rendererFeatures")))
                    r.Line("      feature " + Interop.RealType(f) + " " + Interop.Text(f) + " active=" + Interop.TryText(f, "isActive"));
            }
            catch (Exception e)
            {
                r.Line("    !! URP data: " + e.Message);
            }
        }
    }

    private static void Volumes(Report r)
    {
        foreach (var v in Interop.FindAll(Interop.FindType(Interop.UrpCoreAssembly, "UnityEngine.Rendering.Volume"), false))
        {
            r.Line($"- {Interop.Text(v)} global={Interop.TryText(v, "isGlobal")} weight={Interop.TryText(v, "weight")} priority={Interop.TryText(v, "priority")}");
            var profile = Interop.Get(v, "sharedProfile");
            if (profile == null) continue;
            foreach (var c in Interop.Items(Interop.Get(profile, "components")))
                r.Line("    " + Interop.RealType(c) + " active=" + Interop.TryText(c, "active"));
        }
    }

    private static void GunFields(Report r, Gun gun)
    {
        for (var t = gun.Component.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
            foreach (var p in Interop.OwnProperties(t))
            {
                if (!Interop.IsField(p) || p.GetMethod == null || p.GetMethod.IsStatic) continue;
                var wanted = p.Name.IndexOf("aim", StringComparison.OrdinalIgnoreCase) >= 0
                             || p.Name.IndexOf("sight", StringComparison.OrdinalIgnoreCase) >= 0;
                // Other value types are not read: a wrongly guessed struct layout can crash the process.
                var readable = Interop.IsSimple(p.PropertyType) || wanted && !p.PropertyType.IsValueType;
                if (!readable) continue;
                r.Line("  " + p.Name + " : " + p.PropertyType.Name);
                r.Line("    = " + Interop.TryText(gun.Component, p.Name));
            }
        foreach (var name in new[] { "sight_ads_realistic", "sight_ads_enlarged" })
            foreach (var o in Interop.Items(Interop.Get(gun.Component, name)))
                if (o is GameObject go && go != null)
                    r.Line("  " + name + ": " + Interop.PathOf(go.transform, gun.Transform) + " active=" + go.activeInHierarchy);
    }

    private static void Geometry(Report r, Gun gun)
    {
        var group = CameraGroup.Drawing(gun.LayerMask);
        if (group == null) throw new InvalidOperationException("no on-screen camera draws the gun's layers");
        var cam = group.All.Last(c => (c.cullingMask & gun.LayerMask) != 0);
        var eye = cam.transform;
        r.Line($"Camera drawing the gun: {cam.name}, fov {cam.fieldOfView:F2}, near plane {cam.nearClipPlane} m");
        r.Line("Positions are in camera space, in metres: x right, y up, z forward (z = distance from the eye).");
        foreach (var a in gun.AimPositions)
            r.Line("  aimPosition " + a.name + " " + Interop.V(eye.InverseTransformPoint(a.position)));
        r.Line("If aiming, one aimPosition should be near (0, 0, 0). Parts in front of the eye, nearest first:");
        foreach (var x in gun.Renderers.OrderBy(x => eye.InverseTransformPoint(x.bounds.center).z))
        {
            // World bounds overestimate a rotated part; the local ones and the scale allow an exact calculation.
            var scale = x.transform.lossyScale;
            r.Line("  " + Interop.PathOf(x.transform, gun.Transform));
            r.Line("     centre " + Interop.V(eye.InverseTransformPoint(x.bounds.center)) + " pivot " + Interop.V(eye.InverseTransformPoint(x.transform.position)));
            r.Line("     local bounds centre " + Interop.V(x.localBounds.center) + " size " + Interop.V(x.localBounds.size) + " scale " + Interop.V(scale));
        }
    }

    private static void DescribeRenderer(Report r, Renderer x, Transform root)
    {
        r.Line("- " + Interop.PathOf(x.transform, root) + " <" + Interop.RealType(x) + ">");
        r.Line($"    layer={Interop.Layer(x.gameObject.layer)} renderingLayers=0x{x.renderingLayerMask:X} shadows={x.shadowCastingMode} receive={x.receiveShadows} visible={x.isVisible}");
        var mesh = x.TryCast<SkinnedMeshRenderer>()?.sharedMesh;
        if (mesh == null)
        {
            var filter = x.GetComponent(Il2CppInterop.Runtime.Il2CppType.Of<MeshFilter>())?.TryCast<MeshFilter>();
            if (filter != null) mesh = filter.sharedMesh;
        }
        if (mesh != null) r.Line($"    mesh={mesh.name} vertices={mesh.vertexCount} readable={mesh.isReadable}");
        var materials = x.sharedMaterials;
        for (var i = 0; i < materials.Length; i++)
        {
            var m = materials[i];
            if (m == null) continue;
            r.Line($"    material={m.name} shader={m.shader.name} queue={m.renderQueue} type={m.GetTag("RenderType", false)} keywords=[{Keywords(m)}]");
            r.Line("      passes: " + string.Join(", ", Enumerable.Range(0, m.passCount).Select(m.GetPassName)));
        }
    }

    private static string Keywords(Material m)
    {
        var k = m.shaderKeywords;
        return string.Join(" ", Enumerable.Range(0, k.Length).Select(i => k[i]));
    }

    private static void Nearby(Report r)
    {
        var eye = Gun.EyePosition();
        var gun = Gun.FindHeld(eye);
        var known = new HashSet<IntPtr>(gun?.Renderers.Select(x => x.Pointer) ?? Enumerable.Empty<IntPtr>());
        var all = Object.FindObjectsOfType(Il2CppInterop.Runtime.Il2CppType.Of<Renderer>());
        var near = new List<Renderer>();
        for (var i = 0; i < all.Length; i++)
        {
            var x = all[i]?.TryCast<Renderer>();
            if (x == null || !x.enabled || known.Contains(x.Pointer)) continue;
            // Terrain-sized objects contain the camera without being "near" it.
            if (x.bounds.SqrDistance(eye) < 1f && x.bounds.size.magnitude < 4f) near.Add(x);
        }
        r.Line($"{all.Length} renderers in the scene, {near.Count} nearby");
        foreach (var x in near.Take(40)) DescribeRenderer(r, x, null);
    }

    private static IEnumerable<System.Reflection.PropertyInfo> BlurProperties() =>
        Interop.TypesOf(Interop.Load(Interop.GameAssembly))
            .SelectMany(Interop.OwnProperties)
            .Where(p => BlurNames.IsMatch(p.Name));

    private static void BlurNamesOnly(Report r)
    {
        foreach (var t in Interop.TypesOf(Interop.Load(Interop.GameAssembly)))
            if (BlurNames.IsMatch(t.Name) && !t.Name.StartsWith("MethodInfoStoreGeneric")) r.Line("type " + t.FullName);
        foreach (var p in BlurProperties())
            r.Line("  " + p.DeclaringType.FullName + "." + p.Name + " : " + p.PropertyType.Name
                   + (p.GetMethod?.IsStatic == true ? " static" : "") + (Interop.IsField(p) ? " field" : ""));
    }

    private static void Methods(Report r)
    {
        foreach (var name in new[] { "CorvostudioRenderFeature", "CorvostudioRenderPass", "VolumeGUI", "GameSettingsGraphic" })
        {
            var type = Interop.FindType(Interop.GameAssembly, name);
            r.Line("type " + type.FullName + " : " + type.BaseType?.FullName);
            foreach (var m in type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
                                              | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly))
                if (!m.IsSpecialName)
                    r.Line("  " + (m.IsStatic ? "static " : "") + m.ReturnType.Name + " " + m.Name
                           + "(" + string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)) + ")");
        }
    }

    private static void BlurValues(Report r)
    {
        foreach (var p in BlurProperties())
        {
            if (p.GetMethod?.IsStatic != true || p.DeclaringType.ContainsGenericParameters) continue;
            if (!Interop.IsField(p) || !Interop.IsSimple(p.PropertyType)) continue;
            // The name goes out first, so after a crash the last line says which field caused it.
            r.Line("  reading " + p.DeclaringType.FullName + "." + p.Name);
            try
            {
                r.Line("    = " + Interop.Text(p.GetValue(null)));
            }
            catch (Exception e)
            {
                r.Line("    <" + e.GetType().Name + ">");
            }
        }
    }
}
