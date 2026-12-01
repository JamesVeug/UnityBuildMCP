using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using TotS;
using TotS.Streaming;
using UnityEngine.SceneManagement;

namespace UnityMcp.Control;

/// <summary>
/// The streamed world as the game's <see cref="StreamingManager"/> keeps it (GET /world/streaming): every
/// <see cref="StreamingScene"/> (<c>m_Scenes</c>, keyed by the lower-cased scene path), its loader's state, the
/// <see cref="StreamingWorldScene.LoadCount"/> the streaming zones give it, and its buffer (<c>m_Buffer</c>): the scene's
/// state as <see cref="StreamingScene.Write"/> left it when the scene last unloaded or the game last saved (or as the save
/// read it), which the next <c>LoadEnd</c> reads back.
/// </summary>
internal static class Streaming
{
    // StreamingScene.Write's layout (version 1): int version, then the dynamic items (sentinel, count, each one an int size
    // and that many bytes: save id, item instance id or "none", then its data), then the static items (sentinel, count, each
    // an int size and that many bytes), then the end sentinel. The sizes let a reader skip each item.
    private const uint DynamicStart = 1146703483u;
    private const uint DynamicEnd = 2101631310u;
    private const uint StaticStart = 1398031227u;
    private const uint StaticEnd = 2102613059u;
    private const ulong NoInstance = ulong.MaxValue;

    public static object Describe(HttpRequest request)
    {
        if (!Singleton<StreamingManager>.TryGetInstance(out StreamingManager manager) || manager == null || manager.m_Scenes == null)
        {
            throw new ApiException(409, "no streamed world: the game is not in a world");
        }

        string name = request.Str("name");
        bool? loadedFilter = request.Has("loaded") ? request.Bool("loaded", true) : null;
        bool worldOnly = request.Bool("world", false);
        bool hash = request.Bool("hash", false);
        int limit = Math.Max(1, request.Int("limit", 500));

        // The streaming zones' load counts per scene (several StreamingWorldScenes could point at one scene: summed)
        Dictionary<string, (int count, StreamingWorldScene first)> world = new(StringComparer.Ordinal);
        foreach (StreamingWorldScene worldScene in manager.m_WorldScenes ?? new List<StreamingWorldScene>())
        {
            if (worldScene == null || string.IsNullOrEmpty(worldScene.ScenePath))
            {
                continue;
            }

            string key = worldScene.ScenePath.ToLowerInvariant();
            world[key] = world.TryGetValue(key, out var seen) ? (seen.count + worldScene.LoadCount, seen.first) : (worldScene.LoadCount, worldScene);
        }

        // What Unity has loaded, by name: what /state `scenes` lists
        HashSet<string> unityLoaded = new(Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(s => s.isLoaded).Select(s => s.name),
            StringComparer.Ordinal);

        List<SceneInfo> all = manager.m_Scenes.Select(pair => Read(pair.Key, pair.Value, world, unityLoaded, hash))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        List<SceneInfo> shown = all
            .Where(s => name == null || s.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 || s.Key.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
            .Where(s => loadedFilter == null || s.Loaded == loadedFilter)
            .Where(s => !worldOnly || s.LoadCount != null)
            .ToList();

        return new
        {
            scenes = all.Count,
            loaded = all.Count(s => s.Loaded),
            worldScenes = all.Count(s => s.LoadCount != null),
            withState = all.Count(s => s.HasState),
            withBuffer = all.Count(s => s.Buffer != null),
            bufferBytes = all.Sum(s => s.Buffer?.Bytes ?? 0),
            // Scenes the streaming manager and Unity disagree on (loaded here, not in Unity's list, or the other way). While a
            // scene loads or unloads (state Loading, PostLoading, UnloadQueued, PreUnloading, Unloading) this is expected. The
            // manager's own scene (state Always: DontDestroyOnLoad, which Unity's scene list leaves out) is not counted
            notAsUnitySays = all.Where(s => s.State != "Always" && s.Loaded != s.UnityLoaded).Select(s => new { scene = s.Name, state = s.State, unityLoaded = s.UnityLoaded }).ToList(),
            // Scenes Unity has loaded that the streaming manager does not stream (GameManager, EmptyPlaceHolder)
            unityOnly = unityLoaded.Except(all.Select(s => s.Name), StringComparer.Ordinal).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            shown = Math.Min(shown.Count, limit),
            list = shown.Take(limit).Select(s => s.ToJson()).ToList(),
        };
    }

    private static SceneInfo Read(string key, StreamingScene scene, Dictionary<string, (int count, StreamingWorldScene first)> world, HashSet<string> unityLoaded, bool hash)
    {
        StreamingSceneLoader loader = scene.m_Loader;
        string sceneName = loader?.SceneName;
        if (string.IsNullOrEmpty(sceneName))
        {
            sceneName = Path.GetFileNameWithoutExtension(key);
        }

        bool inWorld = world.TryGetValue(key, out var zones);
        StreamedScene streamed = scene.m_StreamedScene;
        return new SceneInfo
        {
            Name = sceneName,
            Key = key,
            Path = loader?.ScenePath,
            Loader = loader switch
            {
                StreamingSceneLoaderAddressable => "addressable",
                StreamingSceneLoaderByPath => "path",
                StreamingSceneLoaderNull => "null",
                null => null,
                _ => loader.GetType().Name,
            },
            // The loader's step: Unloaded, LoadQueued, Loading, PostLoading, Active, UnloadQueued, PreUnloading, Unloading,
            // Ignore, InitialLoadQueued, InitialLoad, PostInitialLoad, LoadFail. A null loader (the system scene) is always loaded
            State = loader is StreamingSceneLoaderRuntime runtime ? runtime.m_State.ToString() : loader != null ? "Always" : "NoLoader",
            Loaded = scene.IsLoaded,
            UnityLoaded = unityLoaded.Contains(sceneName),
            LoadCount = inWorld ? zones.count : null,
            Type = inWorld ? zones.first.SceneType.ToString() : null,
            Grid = inWorld && zones.first.SceneType == StreamingSceneType.Grid ? new[] { zones.first.GridCoordinates.x, zones.first.GridCoordinates.y } : null,
            HasState = streamed != null,
            LiveDynamicItems = streamed != null ? scene.m_DynamicItems?.Count ?? 0 : null,
            LiveStaticItems = streamed != null ? streamed.GetNumStaticItems() : null,
            Buffer = scene.m_Buffer != null ? ParseBuffer(scene.m_Buffer, hash) : null,
        };
    }

    /// <summary>Reads the buffer's layout (no game code runs): how much of it is used and the items it holds.</summary>
    private static BufferInfo ParseBuffer(byte[] buffer, bool hash)
    {
        // StreamingScene keeps MemoryStream.GetBuffer(): the whole array, with unused capacity after the data (saved too)
        BufferInfo info = new() { Bytes = buffer.Length };
        try
        {
            using BinaryReader reader = new(new MemoryStream(buffer, false));
            info.Version = reader.ReadInt32();
            if (info.Version != 1)
            {
                info.Problem = $"unknown layout version {info.Version}";
                return info;
            }

            Expect(reader, DynamicStart, "dynamic start");
            int dynamicCount = reader.ReadInt32();
            Dictionary<long, int> slots = new();
            int withItem = 0;
            for (int i = 0; i < dynamicCount; i++)
            {
                int size = reader.ReadInt32();
                long start = reader.BaseStream.Position;
                reader.ReadInt32(); // the item's id within this buffer
                ulong id = reader.ReadUInt64();
                if (id != NoInstance)
                {
                    withItem++;
                    long slot = (long)(id >> 32); // G-09: an item ID is slot × 2^32 + number; slot 0 is the host's (and an unmodded game's)
                    slots[slot] = slots.TryGetValue(slot, out int n) ? n + 1 : 1;
                }

                reader.BaseStream.Position = start + size;
            }

            Expect(reader, DynamicEnd, "dynamic end");
            Expect(reader, StaticStart, "static start");
            int staticCount = reader.ReadInt32();
            for (int i = 0; i < staticCount; i++)
            {
                int size = reader.ReadInt32();
                reader.BaseStream.Position += size;
            }

            Expect(reader, StaticEnd, "static end");
            info.Used = (int)reader.BaseStream.Position;
            info.DynamicItems = dynamicCount;
            info.Items = withItem;
            info.StaticItems = staticCount;
            info.ItemSlots = slots.Count == 0 ? null : slots.OrderBy(p => p.Key).ToDictionary(p => p.Key.ToString(), p => p.Value);
            if (hash)
            {
                using SHA1 sha = SHA1.Create();
                info.Hash = BitConverter.ToString(sha.ComputeHash(buffer, 0, info.Used.Value)).Replace("-", "").Substring(0, 16).ToLowerInvariant();
            }
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or IOException or ArgumentException)
        {
            info.Problem ??= $"could not read it: {e.Message}";
        }

        return info;
    }

    private static void Expect(BinaryReader reader, uint sentinel, string what)
    {
        long at = reader.BaseStream.Position;
        uint value = reader.ReadUInt32();
        if (value != sentinel)
        {
            throw new InvalidDataException($"expected the {what} sentinel at byte {at}, found {value}");
        }
    }

    private sealed class SceneInfo
    {
        public string Name;
        public string Key;
        public string Path;
        public string Loader;
        public string State;
        public bool Loaded;
        public bool UnityLoaded;
        public int? LoadCount;
        public string Type;
        public int[] Grid;
        public bool HasState;
        public int? LiveDynamicItems;
        public int? LiveStaticItems;
        public BufferInfo Buffer;

        public object ToJson() => new
        {
            name = Name,
            key = Key,
            path = Path,
            loader = Loader,
            state = State,
            // The loader is Active (StreamingScene.IsLoaded); unityLoaded: Unity lists a loaded scene of that name (/state `scenes`)
            loaded = Loaded,
            unityLoaded = UnityLoaded,
            // The streaming zones' count (loaded or queued while above zero); null: no StreamingWorldScene (loaded start to end)
            loadCount = LoadCount,
            type = Type,
            grid = Grid,
            // A StreamedScene holding world state is in the scene (only while loaded)
            hasState = HasState,
            // While loaded: the scene's items now (dynamic: placed or dropped things; static: the scene's own streamed objects)
            liveDynamicItems = LiveDynamicItems,
            liveStaticItems = LiveStaticItems,
            // The scene's state as last written (unload or save) or read from the save; null: never written (the next load
            // makes its initial items)
            buffer = Buffer?.ToJson(),
        };
    }

    private sealed class BufferInfo
    {
        public int Bytes;
        public int? Used;
        public int Version;
        public int? DynamicItems;
        public int? Items;
        public int? StaticItems;
        public Dictionary<string, int> ItemSlots;
        public string Hash;
        public string Problem;

        public object ToJson() => new
        {
            // The array's length (what the save stores); used: the bytes the layout takes, the rest is spare capacity
            bytes = Bytes,
            used = Used,
            version = Version,
            dynamicItems = DynamicItems,
            // Dynamic items attached to an item instance (ItemManager), and how many per item ID slot (G-09)
            items = Items,
            itemSlots = ItemSlots,
            staticItems = StaticItems,
            // {hash: true}: SHA-1 of the used bytes, first 16 hex digits (equal on two games = the same state)
            hash = Hash,
            problem = Problem,
        };
    }
}
