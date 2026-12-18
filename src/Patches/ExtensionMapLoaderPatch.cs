using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;

namespace DynamicMapsExtended
{
    [HarmonyPatch]
    internal static class ExtensionMapLoaderPatch
    {
        // Extension map definitions are deliberately .jsonc only. The Maps folder also contains
        // JSON manifests/provenance files; treating those as MapDef files would make DynamicMaps
        // attempt to deserialize asset metadata as maps.
        private static readonly HashSet<string> AcceptableExtensions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jsonc" };

        private static FieldInfo _writeTimesField;
        private static FieldInfo _mapDefsField;
        private static FieldInfo _nameFilterField;
        private static MethodInfo _mapDefLoadMethod;
        private static bool _mapDefLoadTakesAddonName;
        private static MethodInfo _filteredMethod;
        private static MethodInfo _changeAvailableMethod;
        private static Type _mapDefType;
        private static readonly HashSet<string> WarnedUnavailableDefinitions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex ImagePathRegex =
            new Regex(@"""ImagePath""\s*:\s*""(?<path>[^""]+)""", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("DynamicMaps.UI.Controls.MapSelectDropdown")
                ?? throw new MissingMemberException("DynamicMaps.UI.Controls.MapSelectDropdown not found");

            return AccessTools.Method(type, "LoadMapDefsFromPath", new[] { typeof(string) })
                ?? throw new MissingMethodException(type.FullName, "LoadMapDefsFromPath");
        }

        private static void Postfix(object __instance)
        {
            if (__instance == null) return;

            try
            {
                LoadExtensionDefinitions(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log?.LogError($"Could not load DynamicMaps Extended definitions: {e}");
            }
        }

        private static void EnsureReflection(object dropdown)
        {
            var dropdownType = dropdown.GetType();
            _writeTimesField ??= AccessTools.Field(dropdownType, "_writeTimes");
            _mapDefsField ??= AccessTools.Field(dropdownType, "_mapDefs");
            _nameFilterField ??= AccessTools.Field(dropdownType, "_nameFilter");
            _filteredMethod ??= AccessTools.Method(dropdownType, "FilteredMapDefs");
            _changeAvailableMethod ??= AccessTools.Method(dropdownType, "ChangeAvailableMapDefs");

            _mapDefType ??= AccessTools.TypeByName("DynamicMaps.Data.MapDef")
                ?? throw new MissingMemberException("DynamicMaps.Data.MapDef not found");

            // DynamicMaps 1.3.x added the optional addonName argument. Reflection still
            // requires both parameters to be supplied, even though the second is optional.
            // Retain the one-argument fallback for older DynamicMaps builds.
            _mapDefLoadMethod ??= AccessTools.Method(_mapDefType, "LoadFromPath", new[] { typeof(string), typeof(string) })
                ?? AccessTools.Method(_mapDefType, "LoadFromPath", new[] { typeof(string) });
            if (_mapDefLoadMethod == null)
                throw new MissingMethodException(_mapDefType.FullName, "LoadFromPath");
            _mapDefLoadTakesAddonName = _mapDefLoadMethod.GetParameters().Length == 2;
        }

        private static void LoadExtensionDefinitions(object dropdown)
        {
            var mapsRoot = Plugin.MapsRoot;
            if (string.IsNullOrEmpty(mapsRoot) || !Directory.Exists(mapsRoot))
            {
                Plugin.Debug($"Extension Maps folder not found: {mapsRoot}");
                return;
            }

            EnsureReflection(dropdown);

            if (!(_writeTimesField?.GetValue(dropdown) is IDictionary writeTimes) ||
                !(_mapDefsField?.GetValue(dropdown) is IDictionary mapDefs))
                throw new MissingMemberException("DynamicMaps map-definition dictionaries were not found.");

            var changed = false;
            foreach (var path in Directory.EnumerateFiles(mapsRoot, "*.*", SearchOption.AllDirectories)
                         .Where(p => AcceptableExtensions.Contains(Path.GetExtension(p))))
            {
                if (!ShouldLoadDefinition(path))
                    continue;

                var writeTime = File.GetLastWriteTimeUtc(path);
                if (writeTimes.Contains(path) && writeTimes[path] is DateTime previous && previous == writeTime)
                    continue;

                var definitionToLoad = PrepareDefinitionForDynamicMaps(path);
                var loadArguments = _mapDefLoadTakesAddonName
                    ? new object[] { definitionToLoad, null }
                    : new object[] { definitionToLoad };
                var mapDef = _mapDefLoadMethod.Invoke(null, loadArguments);
                if (mapDef == null)
                {
                    Plugin.Log?.LogWarning($"DynamicMaps Extended could not load MapDef: {path}");
                    continue;
                }

                // Loading a staged copy gives DynamicMaps absolute artwork paths for its
                // stricter 1.3.x validation. Keep the stable selection ID tied to the
                // original definition rather than the generated runtime copy.
                AccessTools.Property(mapDef.GetType(), "SelectionId")?.SetValue(
                    mapDef,
                    Path.GetRelativePath(DynamicMapsBridge.PluginPath, path).Replace('\\', '/'));

                CopyNativePresentationMetadata(mapDef, mapDefs);
                writeTimes[path] = writeTime;
                mapDefs[path] = mapDef;
                changed = true;

                var displayName = AccessTools.Property(mapDef.GetType(), "DisplayName")?.GetValue(mapDef) as string ?? Path.GetFileName(path);
                Plugin.Debug($"Extension MapDef loaded: {displayName} ({path})");
            }

            if (!changed) return;

            RefreshDropdown(dropdown);
            Plugin.Debug("DynamicMaps dropdown refreshed with extension MapDefs.");
        }

        private static bool ShouldLoadDefinition(string path)
        {
            var p = path.Replace('\\', '/').ToLowerInvariant();

            if (p.Contains("/factory_classic/") && !PluginDetection.Loaded(Plugin.FactoryClassicGuid))
                return false;
            if (p.Contains("/interchange_backport/") && !PluginDetection.Loaded(Plugin.ManimalInterchangeGuid))
                return false;
            if (p.Contains("/labs_backport/") && !PluginDetection.Loaded(Plugin.ManimalLabsGuid))
                return false;
            if (p.Contains("/icebreaker/") && !PluginDetection.Loaded(Plugin.ManimalIcebreakerGuid))
                return false;
            if (p.Contains("/labyrinth_fallback/") && NativeLabyrinthDefinitionExists())
                return false;

            // Extension-only maps are useful only when every artwork file referenced by their
            // MapDef is actually present. Missing optional third-party packs must never create
            // blank/duplicate Character -> Maps entries or throw while DynamicMaps opens.
            return DefinitionAssetsAvailable(path);
        }

        private static bool NativeLabyrinthDefinitionExists()
        {
            try
            {
                var expected = Path.Combine(DynamicMapsBridge.PluginPath, "Maps", "Labyrinth", "Labyrinth_TarkovData.jsonc");
                return File.Exists(expected) && new FileInfo(expected).Length > 0;
            }
            catch
            {
                return false;
            }
        }

        private static string PrepareDefinitionForDynamicMaps(string definitionPath)
        {
            var source = File.ReadAllText(definitionPath);
            var rewritten = ImagePathRegex.Replace(source, match =>
            {
                var imagePath = match.Groups["path"].Value;
                var absolutePath = ResolveBundledArtworkPath(imagePath);
                if (string.IsNullOrEmpty(absolutePath))
                    return match.Value;

                var pathGroup = match.Groups["path"];
                var relativeStart = pathGroup.Index - match.Index;
                return match.Value.Substring(0, relativeStart)
                    + absolutePath.Replace('\\', '/')
                    + match.Value.Substring(relativeStart + pathGroup.Length);
            });

            // Native DynamicMaps-relative image paths do not need rewriting. Definitions
            // containing extension artwork are staged outside Maps so DynamicMaps' own
            // recursive loader cannot mistake the generated copies for separate map entries.
            if (string.Equals(source, rewritten, StringComparison.Ordinal))
                return definitionPath;

            var relativeDefinition = Path.GetRelativePath(Plugin.MapsRoot, definitionPath);
            if (Path.IsPathRooted(relativeDefinition) ||
                relativeDefinition.Equals("..", StringComparison.Ordinal) ||
                relativeDefinition.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relativeDefinition.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException($"Map definition is outside the extension Maps folder: {definitionPath}");

            var stagingRoot = Path.Combine(Plugin.ExtensionRoot, ".runtime", "MapDefs");
            var stagingPath = GetContainedPath(stagingRoot, relativeDefinition);
            var stagingDirectory = Path.GetDirectoryName(stagingPath);
            if (!string.IsNullOrEmpty(stagingDirectory))
                Directory.CreateDirectory(stagingDirectory);

            if (!File.Exists(stagingPath) ||
                !string.Equals(File.ReadAllText(stagingPath), rewritten, StringComparison.Ordinal))
                File.WriteAllText(stagingPath, rewritten);

            Plugin.Debug($"Prepared DynamicMaps-compatible MapDef: {Path.GetFileName(definitionPath)}");
            return stagingPath;
        }

        private static string ResolveBundledArtworkPath(string imagePath)
        {
            const string dynamicMapsPrefix = "DMROOT/";
            const string extensionMapsPrefix = "Maps/";

            string root;
            string relativePath;
            if (imagePath.StartsWith(dynamicMapsPrefix, StringComparison.OrdinalIgnoreCase))
            {
                root = DynamicMapsBridge.PluginPath;
                relativePath = imagePath.Substring(dynamicMapsPrefix.Length);
            }
            else if (imagePath.StartsWith(extensionMapsPrefix, StringComparison.OrdinalIgnoreCase))
            {
                root = Plugin.ExtensionRoot;
                relativePath = imagePath;
            }
            else
            {
                // Marker images and other DynamicMaps-owned resources keep their native paths.
                return null;
            }

            var fullPath = GetContainedPath(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath) || new FileInfo(fullPath).Length == 0)
                throw new FileNotFoundException($"Map artwork is missing or empty: {fullPath}");
            return fullPath;
        }

        private static string GetContainedPath(string root, string relativePath)
        {
            var fullRoot = Path.GetFullPath(root)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var fullPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
            if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Artwork path escapes its owning plugin folder: {relativePath}");
            return fullPath;
        }

        private static void CopyNativePresentationMetadata(object extensionMapDef, IDictionary mapDefs)
        {
            if (extensionMapDef == null || mapDefs == null)
                return;

            string nativeInternalName = null;
            if (HasInternalName(extensionMapDef, MapAliasPatch.InterchangeAlias))
                nativeInternalName = "Interchange";
            else if (HasInternalName(extensionMapDef, MapAliasPatch.LabsAlias))
                nativeInternalName = "Laboratory";
            else if (HasInternalName(extensionMapDef, MapAliasPatch.ReserveSatelliteAlias))
                nativeInternalName = "RezervBase";

            if (string.IsNullOrEmpty(nativeInternalName))
                return;

            object native = null;
            foreach (DictionaryEntry pair in mapDefs)
            {
                if (pair.Value != null && HasInternalName(pair.Value, nativeInternalName))
                {
                    native = pair.Value;
                    break;
                }
            }

            if (native == null)
                return;

            foreach (var propertyName in new[] { "Labels", "StaticMarkers" })
            {
                var sourceProperty = AccessTools.Property(native.GetType(), propertyName);
                var targetProperty = AccessTools.Property(extensionMapDef.GetType(), propertyName);
                if (sourceProperty == null || targetProperty == null || !targetProperty.CanWrite)
                    continue;

                targetProperty.SetValue(extensionMapDef, sourceProperty.GetValue(native));
            }

            Plugin.Debug($"Copied native DynamicMaps labels/static markers into alias for {nativeInternalName}.");
        }

        private static bool DefinitionAssetsAvailable(string definitionPath)
        {
            try
            {
                var text = File.ReadAllText(definitionPath);
                foreach (Match match in ImagePathRegex.Matches(text))
                {
                    var imagePath = match.Groups["path"].Value;
                    if (string.IsNullOrWhiteSpace(imagePath))
                        continue;

                    string absolute;
                    const string dmRootPrefix = "DMROOT/";
                    if (imagePath.StartsWith(dmRootPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        absolute = Path.GetFullPath(Path.Combine(
                            DynamicMapsBridge.PluginPath,
                            imagePath.Substring(dmRootPrefix.Length).Replace('/', Path.DirectorySeparatorChar)));
                    }
                    else if (imagePath.StartsWith("Maps/", StringComparison.OrdinalIgnoreCase))
                    {
                        absolute = Path.GetFullPath(Path.Combine(
                            Plugin.ExtensionRoot,
                            imagePath.Replace('/', Path.DirectorySeparatorChar)));
                    }
                    else
                    {
                        // Native DynamicMaps relative artwork is not owned/validated here.
                        continue;
                    }

                    if (File.Exists(absolute) && new FileInfo(absolute).Length > 0)
                        continue;

                    if (WarnedUnavailableDefinitions.Add(definitionPath))
                    {
                        Plugin.Log?.LogWarning(
                            $"Skipping optional DynamicMaps Extended map definition because bundled artwork is missing: " +
                            $"{Path.GetFileName(definitionPath)} -> {absolute}");
                    }
                    return false;
                }

                return true;
            }
            catch (Exception e)
            {
                if (WarnedUnavailableDefinitions.Add(definitionPath))
                    Plugin.Log?.LogWarning($"Skipping unreadable DynamicMaps Extended map definition {definitionPath}: {e.Message}");
                return false;
            }
        }

        internal static void RefreshDropdown(object dropdown)
        {
            EnsureReflection(dropdown);

            if (_filteredMethod == null || _changeAvailableMethod == null)
                throw new MissingMemberException("DynamicMaps dropdown refresh methods were not found.");

            var filtered = _filteredMethod.Invoke(dropdown, null);
            var nameFilter = _nameFilterField?.GetValue(dropdown) as string;

            // Character -> Maps hides implementation-only aliases, except Manimal Interchange:
            // normal Interchange and Manimal Interchange are intentionally separate user choices.
            if (string.IsNullOrEmpty(nameFilter))
                filtered = RemoveAliasOnlyDefinitions(filtered);

            _changeAvailableMethod.Invoke(dropdown, new[] { filtered });
        }

        private static object RemoveAliasOnlyDefinitions(object enumerable)
        {
            if (!(enumerable is IEnumerable source) || _mapDefType == null)
                return enumerable;

            var listType = typeof(List<>).MakeGenericType(_mapDefType);
            var list = (IList)Activator.CreateInstance(listType);

            foreach (var mapDef in source)
            {
                if (mapDef == null)
                    continue;

                // Most extension alias MapDefs remain implementation details and stay hidden.
                // Manimal Interchange and Factory Classic are deliberate user-facing variants, so
                // both remain visible as separate selectable Character -> Maps rows.
                if (IsAliasOnly(mapDef) &&
                    !HasInternalName(mapDef, MapAliasPatch.InterchangeAlias) &&
                    !HasInternalName(mapDef, MapAliasPatch.FactoryClassicAlias))
                    continue;

                list.Add(mapDef);
            }

            return list;
        }

        private static bool HasInternalName(object mapDef, string expected)
        {
            var namesObj = AccessTools.Property(mapDef.GetType(), "MapInternalNames")?.GetValue(mapDef);
            if (!(namesObj is IEnumerable names))
                return false;

            foreach (var value in names)
            {
                if (value is string name && string.Equals(name, expected, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool IsAliasOnly(object mapDef)
        {
            var namesObj = AccessTools.Property(mapDef.GetType(), "MapInternalNames")?.GetValue(mapDef);
            if (!(namesObj is IEnumerable names))
                return false;

            var sawName = false;
            foreach (var value in names)
            {
                var name = value as string;
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                sawName = true;
                if (!name.StartsWith("dmext_", StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            return sawName;
        }


    }

    [HarmonyPatch]
    internal static class MapDropdownLogicalGroupingPatch
    {
        private static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("DynamicMaps.UI.Controls.MapSelectDropdown")
                ?? throw new MissingMemberException("DynamicMaps.UI.Controls.MapSelectDropdown not found");
            return AccessTools.Method(type, "ClearFilter")
                ?? throw new MissingMethodException(type.FullName, "ClearFilter");
        }

        private static void Postfix(object __instance)
        {
            if (__instance == null) return;

            try
            {
                ExtensionMapLoaderPatch.RefreshDropdown(__instance);
            }
            catch (Exception e)
            {
                Plugin.Debug("Logical map dropdown grouping failed: " + e.Message);
            }
        }
    }
}