using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace UnityMcp.Control;

public sealed class HttpRequest
{
    public string Method;
    public string Path;
    public Dictionary<string, string> Query = new(StringComparer.OrdinalIgnoreCase);
    public string Body = "";

    private JObject m_Json;

    /// <summary>The JSON body, or an empty object. Query-string values are merged in, body wins.</summary>
    public JObject Json
    {
        get
        {
            if (m_Json != null)
            {
                return m_Json;
            }

            m_Json = string.IsNullOrWhiteSpace(Body) ? new JObject() : JObject.Parse(Body);
            foreach (KeyValuePair<string, string> pair in Query)
            {
                if (m_Json[pair.Key] == null)
                {
                    m_Json[pair.Key] = pair.Value;
                }
            }

            return m_Json;
        }
    }

    public bool Has(string key) => Json[key] != null && Json[key].Type != JTokenType.Null;

    public string Str(string key, string fallback = null) => Has(key) ? Json[key].ToString() : fallback;

    public float Float(string key, float fallback) => Has(key) ? Json[key].ToObject<float>() : fallback;

    public float Float(string key)
    {
        if (!Has(key))
        {
            throw new ApiException(400, $"missing '{key}'");
        }

        return Json[key].ToObject<float>();
    }

    public int Int(string key, int fallback) => Has(key) ? Json[key].ToObject<int>() : fallback;

    public bool Bool(string key, bool fallback) => Has(key) ? Json[key].ToObject<bool>() : fallback;
}

public sealed class HttpResponse
{
    public int Status = 200;
    public string ContentType = "application/json";
    public byte[] Body = Array.Empty<byte>();

    private static readonly JsonSerializerSettings Settings = new()
    {
        Formatting = Formatting.Indented,
        ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
        NullValueHandling = NullValueHandling.Include,
    };

    public static HttpResponse Json(object value, int status = 200) => new()
    {
        Status = status,
        ContentType = "application/json",
        Body = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value, Settings)),
    };

    public static HttpResponse Error(int status, string message) => Json(new { error = message }, status);

    public static HttpResponse Bytes(byte[] body, string contentType) => new()
    {
        ContentType = contentType,
        Body = body,
    };
}

/// <summary>Thrown by a handler to answer with an error status instead of a 500.</summary>
public sealed class ApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
