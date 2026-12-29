using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealSights;

/// <summary>
/// Access to game and URP types by name. The plugin is not compiled against them, so an update of the game
/// that renames something costs one failed lookup instead of a plugin that does not load.
/// </summary>
internal static class Interop
{
    public const string GameAssembly = "Assembly-CSharp";
    public const string UrpAssembly = "Unity.RenderPipelines.Universal.Runtime";
    public const string UrpCoreAssembly = "Unity.RenderPipelines.Core.Runtime";

    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    public static Assembly Load(string name)
    {
        var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name);
        return loaded ?? Assembly.Load(name);
    }

    public static Type FindType(string assembly, string fullName)
    {
        var a = Load(assembly);
        return a.GetType(fullName) ?? a.GetType("Il2Cpp." + fullName)
            ?? throw new TypeLoadException(fullName + " not found in " + assembly);
    }

    public static object Wrap(Type type, Il2CppObjectBase obj) => Activator.CreateInstance(type, obj.Pointer);

    /// <summary>All scene instances of a type known only by name, already wrapped in that type.</summary>
    public static List<object> FindAll(Type type, bool includeInactive)
    {
        var found = Object.FindObjectsOfType(Il2CppType.From(type), includeInactive);
        var list = new List<object>();
        for (var i = 0; i < found.Length; i++)
            if (found[i] != null) list.Add(Wrap(type, found[i]));
        return list;
    }

    public static List<T> Components<T>(Component root, bool includeInactive) where T : Component
    {
        var found = root.GetComponentsInChildren(Il2CppType.Of<T>(), includeInactive);
        var list = new List<T>();
        for (var i = 0; i < found.Length; i++)
        {
            var c = found[i]?.TryCast<T>();
            if (c != null) list.Add(c);
        }
        return list;
    }

    public static object Get(object target, string name) => Get(target.GetType(), target, name);

    public static object Get(Type type, object target, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            var p = t.GetProperty(name, Any | BindingFlags.DeclaredOnly);
            if (p == null) continue;
            try
            {
                return p.GetValue(target);
            }
            catch (TargetInvocationException e)
            {
                throw e.InnerException ?? e;
            }
        }
        throw new MissingMemberException(type.FullName, name);
    }

    /// <summary>Elements of an IL2CPP List or array returned by reflection.</summary>
    public static List<object> Items(object collection)
    {
        var list = new List<object>();
        if (collection == null) return list;
        var type = collection.GetType();
        var count = Convert.ToInt32((type.GetProperty("Count") ?? type.GetProperty("Length")).GetValue(collection));
        var item = type.GetMethod("get_Item", new[] { typeof(int) });
        for (var i = 0; i < count; i++) list.Add(item.Invoke(collection, new object[] { i }));
        return list;
    }

    public static string PathOf(Transform t, Transform root = null)
    {
        var path = t.name;
        while (t.parent != null && t != root)
        {
            t = t.parent;
            path = t.name + "/" + path;
        }
        return path;
    }
}
