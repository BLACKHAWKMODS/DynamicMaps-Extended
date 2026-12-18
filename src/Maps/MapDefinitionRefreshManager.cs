using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace DynamicMapsExtended
{
    // Keep DynamicMaps' own viewport controllers in sync when an artwork change also changes
    // calibrated world bounds. The native RequestMode(..., resize: true) path recalculates its
    // main/mini viewport constraints without unloading the MapView or deleting live markers.
    internal static class MapDefinitionRefreshManager
    {
        private static Type _screenType;
        private static Type _viewType;
        private static FieldInfo _mapViewField;
        private static FieldInfo _isShownField;
        private static PropertyInfo _displayModeProperty;
        private static PropertyInfo _currentMapDefProperty;
        private static PropertyInfo _boundsProperty;
        private static PropertyInfo _minProperty;
        private static PropertyInfo _maxProperty;
        private static PropertyInfo _rotationProperty;
        private static PropertyInfo _rectTransformProperty;
        private static MethodInfo _requestModeMethod;

        internal static void OnArtworkSettingChanged()
        {
            if (Plugin.Instance == null)
                return;

            RefreshVisibleViews();
        }

        private static void RefreshVisibleViews()
        {
            try
            {
                _screenType ??= AccessTools.TypeByName("DynamicMaps.UI.ModdedMapScreen");
                _viewType ??= AccessTools.TypeByName("DynamicMaps.UI.Components.MapView");
                if (_screenType == null || _viewType == null)
                    return;

                _mapViewField ??= AccessTools.Field(_screenType, "_mapView");
                _isShownField ??= AccessTools.Field(_screenType, "_isShown");
                _displayModeProperty ??= AccessTools.Property(_screenType, "DisplayMode");
                _requestModeMethod ??= AccessTools.Method(_screenType, "RequestMode");
                _currentMapDefProperty ??= AccessTools.Property(_viewType, "CurrentMapDef");
                _boundsProperty ??= AccessTools.Property(AccessTools.TypeByName("DynamicMaps.Data.MapDef"), "Bounds");
                _rotationProperty ??= AccessTools.Property(_viewType, "CoordinateRotation");
                _rectTransformProperty ??= AccessTools.Property(_viewType, "RectTransform");

                var refreshCount = 0;
                foreach (var screen in Resources.FindObjectsOfTypeAll(_screenType))
                {
                    if (!(screen is Component screenComponent) ||
                        screenComponent == null ||
                        !screenComponent.gameObject.activeInHierarchy)
                        continue;

                    var mapView = _mapViewField?.GetValue(screen) as Component;
                    if (mapView == null)
                        continue;

                    var mapDef = _currentMapDefProperty?.GetValue(mapView);
                    if (mapDef == null)
                        continue;

                    try
                    {
                        RasterCalibrationManager.PrepareMapDef(mapDef);
                        UpdateMapRootBounds(mapView, mapDef);

                        // The current native controller recalculates zoom limits from MapDef.Bounds.
                        // Resizing the active mode preserves its centre/zoom and leaves providers,
                        // live markers, floor selection and MapView contents intact.
                        var shown = _isShownField?.GetValue(screen) is bool isShown && isShown;
                        var mode = _displayModeProperty?.GetValue(screen);
                        if (shown && mode != null && _requestModeMethod != null)
                            _requestModeMethod.Invoke(screen, new[] { mode, (object)false, true });

                        ArtworkDisplayRefresh.Request(mapView);
                        refreshCount++;
                    }
                    catch (Exception e)
                    {
                        Plugin.Debug("Could not refresh calibrated MapView bounds: " + e);
                    }
                }

                if (refreshCount > 0)
                    Plugin.Debug($"Refreshed calibrated bounds on {refreshCount} active DynamicMaps view(s); native markers and providers were retained.");
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning("Could not refresh map after artwork change: " + e.Message);
            }
        }

        private static void UpdateMapRootBounds(Component mapView, object mapDef)
        {
            var bounds = _boundsProperty?.GetValue(mapDef);
            if (bounds == null)
                return;

            _minProperty ??= AccessTools.Property(bounds.GetType(), "Min");
            _maxProperty ??= AccessTools.Property(bounds.GetType(), "Max");
            if (!(_minProperty?.GetValue(bounds) is Vector2 min) ||
                !(_maxProperty?.GetValue(bounds) is Vector2 max))
                return;

            var rotation = _rotationProperty?.GetValue(mapView);
            if (!(rotation is float degrees))
                return;

            var angle = degrees * Mathf.Deg2Rad;
            var c = Mathf.Abs(Mathf.Cos(angle));
            var s = Mathf.Abs(Mathf.Sin(angle));
            var size = max - min;
            var desiredSize = new Vector2(size.x * c + size.y * s, size.x * s + size.y * c);
            var rect = _rectTransformProperty?.GetValue(mapView) as RectTransform ?? mapView.transform as RectTransform;
            if (rect != null && (rect.sizeDelta - desiredSize).sqrMagnitude > 0.0001f)
                rect.sizeDelta = desiredSize;
        }
    }
}