using System;
using System.Reflection;
using Newtonsoft.Json;

namespace UnityMcp.Control;

/// <summary>
/// The game's Mono has no Reflection.Emit, which Newtonsoft.Json uses to read objects fast unless it finds code generation
/// forbidden. It has no public switch for that, so what it would find is set before its first use; plain reflection then serves.
/// </summary>
internal static class JsonWithoutEmit
{
    public static void Apply()
    {
        Type reflector = typeof(JsonConvert).Assembly.GetType("Newtonsoft.Json.Serialization.JsonTypeReflector");
        FieldInfo field = reflector?.GetField("_dynamicCodeGeneration", BindingFlags.Static | BindingFlags.NonPublic);
        if (field == null)
        {
            ControlPlugin.Log.LogError("This Newtonsoft.Json has no dynamic code switch: answers will fail");
            return;
        }

        field.SetValue(null, (bool?)false);
    }
}
