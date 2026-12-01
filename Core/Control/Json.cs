using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>Small helpers for building JSON-friendly values (Unity structs serialize badly on their own).</summary>
internal static class Json
{
    public static float R(float value) => (float)Math.Round(value, 3);

    public static object V(Vector3 v) => new { x = R(v.x), y = R(v.y), z = R(v.z) };

    public static object V(Vector2 v) => new { x = R(v.x), y = R(v.y) };

    public static string Path(Transform t)
    {
        string path = t.name;
        while (t.parent != null)
        {
            t = t.parent;
            path = t.name + "/" + path;
        }

        return path;
    }

    /// <summary>
    /// The simple (string, number, bool, enum) public properties and fields of an object, read by reflection.
    /// For reporting on types this plugin does not reference, such as the Multiplayer mod's.
    /// </summary>
    public static Dictionary<string, object> SimpleMembers(object obj)
    {
        Dictionary<string, object> result = new();
        if (obj == null)
        {
            return result;
        }

        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
        foreach (PropertyInfo property in obj.GetType().GetProperties(flags))
        {
            if (property.GetIndexParameters().Length > 0 || !IsSimple(property.PropertyType))
            {
                continue;
            }

            try
            {
                result[property.Name] = Simplify(property.GetValue(obj, null));
            }
            catch (Exception)
            {
                // a throwing getter: leave it out
            }
        }

        foreach (FieldInfo field in obj.GetType().GetFields(flags))
        {
            if (IsSimple(field.FieldType))
            {
                result[field.Name] = Simplify(field.GetValue(obj));
            }
        }

        return result;
    }

    /// <summary>An object's public properties as a dictionary without the null ones: a compact row (anonymous objects only, one level).</summary>
    public static Dictionary<string, object> NoNulls(object obj)
    {
        Dictionary<string, object> result = new();
        foreach (PropertyInfo property in obj.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            object value = property.GetValue(obj, null);
            if (value != null)
            {
                result[property.Name] = value;
            }
        }

        return result;
    }

    private static bool IsSimple(Type type) => type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal);

    private static object Simplify(object value) => value is Enum ? value.ToString() : value;
}
