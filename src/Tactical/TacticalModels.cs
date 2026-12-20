using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace DynamicMapsExtended
{
    [Serializable]
    internal sealed class TacticalDocument
    {
        public int Version { get; set; } = 1;
        public string MapId { get; set; } = "";
        public List<TacticalAnnotation> Annotations { get; set; } = new List<TacticalAnnotation>();
    }

    [Serializable]
    internal sealed class TacticalAnnotation
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Kind { get; set; } = "Enemy";
        public string Label { get; set; } = "";
        public string Colour { get; set; } = "#E74C3C";
        public int Floor { get; set; }
        public long CreatedUtcTicks { get; set; } = DateTime.UtcNow.Ticks;
        public long ExpiresUtcTicks { get; set; }
        public List<TacticalPoint> Points { get; set; } = new List<TacticalPoint>();
    }

    [Serializable]
    internal struct TacticalPoint
    {
        public float X { get; set; }
        public float Y { get; set; }

        public TacticalPoint(float x, float y)
        {
            X = x;
            Y = y;
        }

        public static TacticalPoint FromUnity(UnityEngine.Vector2 value)
            => new TacticalPoint(value.x, value.y);

        public UnityEngine.Vector2 ToUnity()
            => new UnityEngine.Vector2(X, Y);
    }

    internal sealed class TacticalSyncOperation
    {
        public int Version { get; set; } = 1;
        public string Operation { get; set; } = "";
        public string MapId { get; set; } = "";
        public string AnnotationId { get; set; } = "";
        public int Floor { get; set; }
        public TacticalAnnotation Annotation { get; set; }
    }

    public static class TacticalSyncBridge
    {
        // Optional Fika integration subscribes to OutgoingOperation. The main DME
        // assembly has no compile-time dependency on Fika.
        public static event Action<string> OutgoingOperation;
        internal static event Action<string> RemoteOperation;

        internal static void PublishUpsert(string mapId, TacticalAnnotation annotation)
        {
            Publish(new TacticalSyncOperation
            {
                Operation = "upsert",
                MapId = mapId ?? "",
                AnnotationId = annotation?.Id ?? "",
                Floor = annotation?.Floor ?? 0,
                Annotation = annotation
            });
        }

        internal static void PublishDelete(string mapId, string annotationId, int floor)
        {
            Publish(new TacticalSyncOperation
            {
                Operation = "delete",
                MapId = mapId ?? "",
                AnnotationId = annotationId ?? "",
                Floor = floor
            });
        }

        internal static void PublishClearFloor(string mapId, int floor)
        {
            Publish(new TacticalSyncOperation
            {
                Operation = "clear-floor",
                MapId = mapId ?? "",
                Floor = floor
            });
        }

        private static void Publish(TacticalSyncOperation operation)
        {
            try
            {
                OutgoingOperation?.Invoke(JsonConvert.SerializeObject(operation));
            }
            catch (Exception e)
            {
                Plugin.Debug("Could not publish tactical operation: " + e.Message);
            }
        }

        // Called by the optional Fika transport on the receiving client or host.
        public static bool ReceiveFromNetwork(string json)
        {
            if (!TacticalStore.ApplyRemote(json))
                return false;

            RemoteOperation?.Invoke(json);
            return true;
        }

        // Used by the optional Fika host to seed the current session for late joiners.
        // Only persistent planning annotations are included; temporary contact reports
        // belong to the raid in which they were created.
        public static string[] ExportSavedOperations()
            => TacticalStore.ExportSavedOperations();
    }

    internal static class TacticalStore
    {
        private const int CurrentVersion = 1;
        internal const int MaxAnnotations = 1000;
        internal const int MaximumSyncPayloadBytes = 24000;
        private const int MaxPointsPerAnnotation = 512;
        private static readonly HashSet<string> AllowedKinds = new HashSet<string>(StringComparer.Ordinal)
        {
            "Enemy", "Boss", "Scav", "Danger", "Raider", "Rogue", "Cultist", "SniperScav",
            "Attack", "Defend", "Loot", "Rally", "Draw", "Arrow", "Circle", "Route"
        };

        internal static TacticalDocument Load(string mapId)
        {
            var empty = new TacticalDocument { MapId = mapId ?? "" };
            try
            {
                var path = GetPath(mapId);
                if (!File.Exists(path))
                    return empty;

                var document = JsonConvert.DeserializeObject<TacticalDocument>(File.ReadAllText(path));
                if (document == null)
                    return empty;

                document.Version = CurrentVersion;
                document.MapId = mapId ?? "";
                var now = DateTime.UtcNow.Ticks;
                document.Annotations = (document.Annotations ?? new List<TacticalAnnotation>())
                    .Where(IsValid)
                    .Where(a => a.ExpiresUtcTicks <= 0 || a.ExpiresUtcTicks > now)
                    .Take(MaxAnnotations)
                    .ToList();

                return document;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("Could not load tactical plan. A new empty plan will be used: " + e.Message);
                return empty;
            }
        }

        internal static string[] ExportSavedOperations()
        {
            var result = new List<string>();
            try
            {
                var root = Path.Combine(BepInEx.Paths.ConfigPath, "DynamicMapsExtended", "TacticalPlans");
                if (!Directory.Exists(root))
                    return result.ToArray();

                foreach (var file in Directory.GetFiles(root, "*.json").Take(100))
                {
                    TacticalDocument document;
                    try { document = JsonConvert.DeserializeObject<TacticalDocument>(File.ReadAllText(file)); }
                    catch { continue; }

                    if (document == null || string.IsNullOrWhiteSpace(document.MapId))
                        continue;

                    foreach (var annotation in (document.Annotations ?? new List<TacticalAnnotation>())
                        .Where(a => IsValid(a) && a.ExpiresUtcTicks == 0))
                    {
                        var operation = new TacticalSyncOperation
                        {
                            Operation = "upsert",
                            MapId = document.MapId,
                            AnnotationId = annotation.Id,
                            Floor = annotation.Floor,
                            Annotation = annotation
                        };
                        var json = JsonConvert.SerializeObject(operation);
                        if (Encoding.UTF8.GetByteCount(json) <= MaximumSyncPayloadBytes)
                            result.Add(json);
                        if (result.Count >= 2000)
                            return result.ToArray();
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("Could not export saved tactical plans for Fika: " + e.Message);
            }

            return result.ToArray();
        }

        internal static bool ApplyRemote(string json)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(json) || json.Length > 32768)
                    return false;

                var operation = JsonConvert.DeserializeObject<TacticalSyncOperation>(json);
                if (operation == null || operation.Version != 1 ||
                    string.IsNullOrWhiteSpace(operation.MapId) || operation.MapId.Length > 1024)
                    return false;

                if (operation.AnnotationId != null && operation.AnnotationId.Length > 64)
                    return false;
                if (operation.Floor < -100 || operation.Floor > 100)
                    return false;

                var document = Load(operation.MapId);
                switch (operation.Operation)
                {
                    case "upsert":
                        if (!IsValid(operation.Annotation) || operation.Annotation.Floor != operation.Floor ||
                            !string.Equals(operation.Annotation.Id, operation.AnnotationId, StringComparison.Ordinal) ||
                            operation.Annotation.ExpiresUtcTicks > 0 && operation.Annotation.ExpiresUtcTicks <= DateTime.UtcNow.Ticks)
                            return false;

                        var existingIndex = document.Annotations.FindIndex(a =>
                            string.Equals(a.Id, operation.Annotation.Id, StringComparison.Ordinal));
                        if (existingIndex >= 0)
                            document.Annotations[existingIndex] = operation.Annotation;
                        else if (document.Annotations.Count < MaxAnnotations)
                            document.Annotations.Add(operation.Annotation);
                        else
                            return false;
                        break;

                    case "delete":
                        if (string.IsNullOrWhiteSpace(operation.AnnotationId))
                            return false;
                        document.Annotations.RemoveAll(a =>
                            string.Equals(a.Id, operation.AnnotationId, StringComparison.Ordinal));
                        break;

                    case "clear-floor":
                        document.Annotations.RemoveAll(a => a.Floor == operation.Floor);
                        break;

                    default:
                        return false;
                }

                return Save(document);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("Rejected incoming tactical operation: " + e.Message);
                return false;
            }
        }

        internal static bool Save(TacticalDocument document)
        {
            if (document == null)
                return false;

            string temporary = null;
            try
            {
                document.Version = CurrentVersion;
                document.Annotations = (document.Annotations ?? new List<TacticalAnnotation>())
                    .Where(IsValid)
                    .Take(MaxAnnotations)
                    .ToList();

                var path = GetPath(document.MapId);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                temporary = path + ".tmp";
                File.WriteAllText(temporary, JsonConvert.SerializeObject(document, Formatting.Indented), new UTF8Encoding(false));

                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("Could not save tactical plan: " + e.Message);
                return false;
            }
            finally
            {
                try
                {
                    if (!string.IsNullOrEmpty(temporary) && File.Exists(temporary))
                        File.Delete(temporary);
                }
                catch { }
            }
        }

        private static bool IsValid(TacticalAnnotation annotation)
        {
            if (annotation == null || string.IsNullOrWhiteSpace(annotation.Id) || annotation.Id.Length > 64 ||
                string.IsNullOrWhiteSpace(annotation.Kind) || !AllowedKinds.Contains(annotation.Kind) ||
                annotation.Label == null || annotation.Label.Length > 32 ||
                annotation.Colour == null || annotation.Colour.Length > 16 ||
                annotation.Floor < -100 || annotation.Floor > 100 ||
                annotation.Points == null || annotation.Points.Count == 0 ||
                annotation.Points.Count > MaxPointsPerAnnotation)
                return false;

            if (!UnityEngine.ColorUtility.TryParseHtmlString(annotation.Colour, out _))
                return false;

            foreach (var point in annotation.Points)
            {
                if (float.IsNaN(point.X) || float.IsInfinity(point.X) || Math.Abs(point.X) > 1000000f ||
                    float.IsNaN(point.Y) || float.IsInfinity(point.Y) || Math.Abs(point.Y) > 1000000f)
                    return false;
            }

            return true;
        }

        private static string GetPath(string mapId)
        {
            var root = Path.Combine(BepInEx.Paths.ConfigPath, "DynamicMapsExtended", "TacticalPlans");
            var bytes = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(mapId ?? "unknown-map"));
            var key = BitConverter.ToString(bytes).Replace("-", "").Substring(0, 24).ToLowerInvariant();
            return Path.Combine(root, key + ".json");
        }
    }
}
