using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DynamicMapsExtended
{
    internal static class TacticalSettings
    {
        internal static BepInEx.Configuration.ConfigEntry<bool> Enabled { get; private set; }
        internal static BepInEx.Configuration.ConfigEntry<KeyCode> QuickPingKey { get; private set; }

        internal static void Bind(BepInEx.Configuration.ConfigFile config)
        {
            Enabled = config.Bind(
                "Tactical Map",
                "EnableTacticalTools",
                true,
                "Show the tactical planning toolbar on the DynamicMaps map. Shared annotations use the optional DME Fika Sync companion when Fika Core is installed.");

            QuickPingKey = config.Bind(
                "Tactical Map",
                "QuickPingKey",
                KeyCode.P,
                "When the DynamicMaps map is open, press this key to place a temporary Danger ping at the cursor. Set to None to disable.");
        }
    }

    [HarmonyPatch]
    internal static class TacticalMapLoadPatch
    {
        private static MethodBase TargetMethod()
        {
            var viewType = AccessTools.TypeByName("DynamicMaps.UI.Components.MapView");
            if (viewType == null)
                throw new MissingMemberException("DynamicMaps.UI.Components.MapView not found.");

            var method = AccessTools.Method(viewType, "LoadMap");
            if (method == null)
                throw new MissingMethodException(viewType.FullName, "LoadMap");

            return method;
        }

        private static void Postfix(object __instance)
        {
            if (!PluginDetection.Loaded(Plugin.FikaHeadlessGuid) && __instance is Component component)
                TacticalMapLayer.Attach(component);
        }
    }


    [HarmonyPatch]
    internal static class TacticalMapDragGuard
    {
        private static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("DynamicMaps.UI.Components.MapScrollRect");
            if (type == null)
                throw new MissingMemberException("DynamicMaps.UI.Components.MapScrollRect not found.");

            var method = AccessTools.Method(type, "OnBeginDrag", new[] { typeof(PointerEventData) });
            if (method == null)
                throw new MissingMethodException(type.FullName, "OnBeginDrag");
            return method;
        }

        private static bool Prefix(Component __instance)
            => !ShouldBlockDrag(__instance);

        private static bool ShouldBlockDrag(Component scrollRect)
        {
            if (scrollRect == null)
                return false;

            var tacticalLayer = scrollRect.GetComponentInChildren<TacticalMapLayer>(true);
            return tacticalLayer != null && tacticalLayer.SuppressNativeMapDragging;
        }
    }

    [HarmonyPatch]
    internal static class TacticalMapDragUpdateGuard
    {
        private static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("DynamicMaps.UI.Components.MapScrollRect");
            if (type == null)
                throw new MissingMemberException("DynamicMaps.UI.Components.MapScrollRect not found.");

            var method = AccessTools.Method(type, "OnDrag", new[] { typeof(PointerEventData) });
            if (method == null)
                throw new MissingMethodException(type.FullName, "OnDrag");
            return method;
        }

        private static bool Prefix(Component __instance)
        {
            if (__instance == null)
                return true;

            var tacticalLayer = __instance.GetComponentInChildren<TacticalMapLayer>(true);
            return tacticalLayer == null || !tacticalLayer.SuppressNativeMapDragging;
        }
    }
    internal sealed class TacticalMapLayer : MonoBehaviour
    {
        private enum Tool
        {
            None,
            Enemy,
            Boss,
            Scav,
            Danger,
            Raider,
            Rogue,
            Cultist,
            SniperScav,
            Attack,
            Defend,
            Loot,
            Rally,
            Draw,
            Arrow,
            Circle,
            Route,
            Erase
        }

        private sealed class ToolbarButton
        {
            internal RectTransform Rect;
            internal Image Background;
            internal Text Label;
            internal Action Click;
            internal Color Normal;
        }

        private const int MaxDrawingPoints = 512;
        private static Sprite _whiteSprite;
        private static Sprite _circleSprite;
        private static Font _font;
        private static Type _mapScreenType;

        private Component _mapView;
        private Component _mapScreen;
        private PropertyInfo _displayModeProperty;
        private RectTransform _mapRect;
        private RectTransform _viewportRect;
        private RectTransform _annotationRoot;
        private RectTransform _toolbarRect;
        private ScrollRect _scrollRect;
        private bool _scrollSuppressed;
        private bool _scrollWasEnabled;
        private bool _editing;
        private bool _drawing;
        private bool _bound;
        private float _nextExpiryCheck;
        private string _mapId;
        private int _selectedFloor;
        private Tool _tool;
        private readonly List<TacticalPoint> _drawPoints = new List<TacticalPoint>();
        private readonly List<ToolbarButton> _buttons = new List<ToolbarButton>();
        private TacticalDocument _document;

        internal bool SuppressNativeMapDragging
            => _bound && _editing && TacticalSettings.Enabled != null && TacticalSettings.Enabled.Value && IsMainMapMode();

        internal static void Attach(Component mapView)
        {
            if (mapView == null)
                return;

            var layer = mapView.GetComponent<TacticalMapLayer>();
            if (layer == null)
                layer = mapView.gameObject.AddComponent<TacticalMapLayer>();

            layer.Bind(mapView);
        }

        private void Bind(Component mapView)
        {
            _mapView = mapView;
            _mapRect = mapView.transform as RectTransform;
            _viewportRect = mapView.transform.parent as RectTransform;
            _scrollRect = mapView.GetComponentInParent<ScrollRect>();

            var mapId = ResolveMapId(mapView);
            if (string.IsNullOrEmpty(mapId) || _mapRect == null || _viewportRect == null)
                return;

            if (_bound && string.Equals(_mapId, mapId, StringComparison.OrdinalIgnoreCase))
            {
                UpdateFloor();
                return;
            }

            if (_drawing)
                FinishDrawing();
            Save();
            SetScrollSuppressed(false);
            DestroyOwnedObjects();

            _mapId = mapId;
            _document = TacticalStore.Load(_mapId);
            _selectedFloor = ReadSelectedFloor();
            CreateAnnotationRoot();
            CreateToolbar();
            _bound = true;
            RenderAnnotations();

            // Saved planning annotations are offered to the optional squad transport.
            // If Fika is absent, the event has no subscribers and local-only mode is unchanged.
            foreach (var annotation in _document.Annotations.Where(a => a.ExpiresUtcTicks == 0))
                TacticalSyncBridge.PublishUpsert(_mapId, annotation);

            Plugin.Log?.LogInfo($"Tactical map ready: {_mapId}; saved annotations={_document.Annotations.Count}. Local planning is available; optional Fika sync shares annotations when Fika Core and the companion plugin are active.");
        }

        private void Update()
        {
            if (!_bound || _mapView == null || _mapRect == null || _viewportRect == null)
                return;

            var enabled = TacticalSettings.Enabled != null && TacticalSettings.Enabled.Value;
            var mainMapOpen = IsMainMapMode();
            if (_toolbarRect != null)
                _toolbarRect.gameObject.SetActive(enabled && mainMapOpen);
            if (!enabled || !mainMapOpen)
            {
                SetScrollSuppressed(false);
                if (_drawing)
                    FinishDrawing();
                return;
            }

            UpdateFloor();
            if (Time.unscaledTime >= _nextExpiryCheck)
            {
                _nextExpiryCheck = Time.unscaledTime + 1f;
                PurgeExpiredContacts();
            }

            var overToolbar = IsOverToolbar(Input.mousePosition);
            SetScrollSuppressed(_editing || overToolbar);

            if (!_viewportRect.gameObject.activeInHierarchy || !_mapView.gameObject.activeInHierarchy)
            {
                if (_drawing)
                    FinishDrawing();
                return;
            }

            if (HandleQuickPingInput())
                return;

            if (HandleToolbarInput())
                return;

            if (!_editing || !IsInsideViewport(Input.mousePosition) || IsOverToolbar(Input.mousePosition))
            {
                if (_drawing && !Input.GetMouseButton(0))
                    FinishDrawing();
                return;
            }

            HandleMapInput();
        }

        private void OnDestroy()
        {
            TacticalSyncBridge.RemoteOperation -= OnRemoteOperation;
            if (_drawing)
                FinishDrawing();
            SetScrollSuppressed(false);
            Save();
            DestroyOwnedObjects();
        }

        private void OnEnable()
        {
            TacticalSyncBridge.RemoteOperation += OnRemoteOperation;
        }

        private void OnRemoteOperation(string json)
        {
            if (!_bound || _document == null)
                return;

            _document = TacticalStore.Load(_mapId);
            RenderAnnotations();
        }

        private void CreateAnnotationRoot()
        {
            var parent = ResolveMarkerContainer() ?? _mapView.transform;
            var go = new GameObject("DME Tactical Annotations", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            _annotationRoot = go.GetComponent<RectTransform>();
            Stretch(_annotationRoot);
            _annotationRoot.SetAsFirstSibling();
        }

        private Transform ResolveMarkerContainer()
        {
            try
            {
                var property = AccessTools.Property(_mapView.GetType(), "MapMarkerContainer");
                var markerContainer = property?.GetValue(_mapView) as GameObject;
                return markerContainer == null ? null : markerContainer.transform;
            }
            catch (Exception e)
            {
                Plugin.Debug("Could not resolve DynamicMaps marker container: " + e.Message);
                return null;
            }
        }

        private void CreateToolbar()
        {
            if (_viewportRect == null)
                return;

            var panel = new GameObject("DME Tactical Toolbar", typeof(RectTransform), typeof(Image));
            panel.transform.SetParent(_viewportRect, false);
            _toolbarRect = panel.GetComponent<RectTransform>();
            _toolbarRect.anchorMin = Vector2.one;
            _toolbarRect.anchorMax = Vector2.one;
            _toolbarRect.pivot = Vector2.one;
            _toolbarRect.sizeDelta = new Vector2(540f, 185f);
            _toolbarRect.anchoredPosition = new Vector2(-10f, -10f);

            var panelImage = panel.GetComponent<Image>();
            panelImage.sprite = WhiteSprite;
            panelImage.color = new Color(0.035f, 0.045f, 0.055f, 0.90f);
            panelImage.raycastTarget = true;

            _buttons.Clear();
            AddButton("EDIT: OFF", Tool.None, 0, 0, ToggleEditing, new Color(0.16f, 0.18f, 0.21f));
            AddButton("ENEMY", Tool.Enemy, 1, 0, null, new Color(0.70f, 0.16f, 0.14f));
            AddButton("BOSS", Tool.Boss, 2, 0, null, new Color(0.66f, 0.42f, 0.10f));
            AddButton("SCAV", Tool.Scav, 3, 0, null, new Color(0.58f, 0.48f, 0.24f));
            AddButton("DANGER", Tool.Danger, 4, 0, null, new Color(0.76f, 0.25f, 0.12f));

            AddButton("RAIDER", Tool.Raider, 0, 1, null, new Color(0.62f, 0.19f, 0.18f));
            AddButton("ROGUE", Tool.Rogue, 1, 1, null, new Color(0.40f, 0.28f, 0.65f));
            AddButton("CULTIST", Tool.Cultist, 2, 1, null, new Color(0.48f, 0.38f, 0.22f));
            AddButton("SNIPER", Tool.SniperScav, 3, 1, null, new Color(0.72f, 0.58f, 0.22f));
            AddButton("ATTACK", Tool.Attack, 4, 1, null, new Color(0.58f, 0.18f, 0.16f));

            AddButton("DEFEND", Tool.Defend, 0, 2, null, new Color(0.14f, 0.36f, 0.60f));
            AddButton("LOOT", Tool.Loot, 1, 2, null, new Color(0.40f, 0.48f, 0.18f));
            AddButton("RALLY", Tool.Rally, 2, 2, null, new Color(0.15f, 0.48f, 0.38f));
            AddButton("DRAW", Tool.Draw, 3, 2, null, new Color(0.12f, 0.42f, 0.52f));
            AddButton("ARROW", Tool.Arrow, 4, 2, null, new Color(0.14f, 0.40f, 0.55f));

            AddButton("CIRCLE", Tool.Circle, 0, 3, null, new Color(0.14f, 0.40f, 0.55f));
            AddButton("ROUTE", Tool.Route, 1, 3, null, new Color(0.12f, 0.48f, 0.56f));
            AddButton("ERASE", Tool.Erase, 2, 3, null, new Color(0.32f, 0.34f, 0.38f));
            AddButton("UNDO", Tool.None, 3, 3, UndoLast, new Color(0.20f, 0.30f, 0.35f));
            AddButton("CLEAR FLOOR", Tool.None, 4, 3, ClearFloor, new Color(0.32f, 0.18f, 0.18f));

            UpdateToolbarVisuals();
        }

        private void AddButton(string label, Tool tool, int column, int row, Action action, Color normal)
        {
            var go = new GameObject("DME_Tool_" + label.Replace(' ', '_'), typeof(RectTransform), typeof(Image));
            go.transform.SetParent(_toolbarRect, false);

            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.sizeDelta = new Vector2(101f, 36f);
            rect.anchoredPosition = new Vector2(9f + column * 106f, -8f - row * 43f);

            var background = go.GetComponent<Image>();
            background.sprite = WhiteSprite;
            background.color = normal;
            background.raycastTarget = true;

            var textObject = new GameObject("Label", typeof(RectTransform), typeof(Text));
            textObject.transform.SetParent(go.transform, false);
            var textRect = textObject.GetComponent<RectTransform>();
            Stretch(textRect);

            var text = textObject.GetComponent<Text>();
            text.font = BuiltinFont;
            text.fontSize = 13;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = Color.white;
            text.text = label;
            text.raycastTarget = false;

            var button = new ToolbarButton
            {
                Rect = rect,
                Background = background,
                Label = text,
                Click = action ?? (() => SelectTool(tool)),
                Normal = normal
            };
            _buttons.Add(button);
        }

        private void ToggleEditing()
        {
            SetEditing(!_editing);
        }

        private void SetEditing(bool value)
        {
            _editing = value;
            if (!value)
            {
                if (_drawing)
                    FinishDrawing();
                _tool = Tool.None;
            }
            UpdateToolbarVisuals();
        }

        private void SelectTool(Tool tool)
        {
            if (_drawing)
                FinishDrawing();

            _editing = true;
            _tool = tool;
            UpdateToolbarVisuals();
        }

        private void UpdateToolbarVisuals()
        {
            foreach (var button in _buttons)
            {
                var label = button.Label.text;
                var selected = false;

                if (label.StartsWith("EDIT:", StringComparison.Ordinal))
                {
                    button.Label.text = _editing ? "EDIT: ON" : "EDIT: OFF";
                    selected = _editing;
                }
                else if (label == "UNDO" || label == "CLEAR FLOOR")
                {
                    selected = false;
                }
                else
                {
                    selected = _editing && string.Equals(label, ToolLabel(_tool), StringComparison.Ordinal);
                }

                button.Background.color = selected
                    ? Color.Lerp(button.Normal, Color.white, 0.24f)
                    : button.Normal;
            }
        }

        private static string ToolLabel(Tool tool)
        {
            switch (tool)
            {
                case Tool.Enemy: return "ENEMY";
                case Tool.Boss: return "BOSS";
                case Tool.Scav: return "SCAV";
                case Tool.Danger: return "DANGER";
                case Tool.Raider: return "RAIDER";
                case Tool.Rogue: return "ROGUE";
                case Tool.Cultist: return "CULTIST";
                case Tool.SniperScav: return "SNIPER";
                case Tool.Attack: return "ATTACK";
                case Tool.Defend: return "DEFEND";
                case Tool.Loot: return "LOOT";
                case Tool.Rally: return "RALLY";
                case Tool.Draw: return "DRAW";
                case Tool.Arrow: return "ARROW";
                case Tool.Circle: return "CIRCLE";
                case Tool.Route: return "ROUTE";
                case Tool.Erase: return "ERASE";
                default: return "";
            }
        }

        private bool IsMainMapMode()
        {
            try
            {
                _mapScreenType ??= AccessTools.TypeByName("DynamicMaps.UI.ModdedMapScreen");
                if (_mapScreenType == null || _mapView == null)
                    return false;

                _mapScreen ??= _mapView.GetComponentInParent(_mapScreenType);
                if (_mapScreen == null)
                    return false;

                _displayModeProperty ??= AccessTools.Property(_mapScreen.GetType(), "DisplayMode");
                var mode = _displayModeProperty?.GetValue(_mapScreen)?.ToString();
                return string.Equals(mode, "Main", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e)
            {
                Plugin.Debug("Could not read DynamicMaps display mode for tactical UI: " + e.Message);
                return false;
            }
        }

        private bool HandleQuickPingInput()
        {
            var key = TacticalSettings.QuickPingKey == null ? KeyCode.None : TacticalSettings.QuickPingKey.Value;
            if (key == KeyCode.None || !Input.GetKeyDown(key) ||
                !IsInsideViewport(Input.mousePosition) || IsOverToolbar(Input.mousePosition))
                return false;

            if (TryGetMapPoint(Input.mousePosition, out var point))
            {
                AddMarker(Tool.Danger, point);
                return true;
            }

            return false;
        }

        private bool HandleToolbarInput()
        {
            if (!Input.GetMouseButtonDown(0) || _toolbarRect == null || !IsOverToolbar(Input.mousePosition))
                return false;

            foreach (var button in _buttons)
            {
                if (!RectTransformUtility.RectangleContainsScreenPoint(button.Rect, Input.mousePosition, GetEventCamera()))
                    continue;

                button.Click?.Invoke();
                return true;
            }

            return true;
        }

        private void HandleMapInput()
        {
            if (_tool == Tool.None)
                return;

            if (Input.GetMouseButtonDown(0))
            {
                if (!TryGetMapPoint(Input.mousePosition, out var point))
                    return;

                if (IsMarkerTool(_tool))
                {
                    AddMarker(_tool, point);
                    return;
                }

                if (_tool == Tool.Erase)
                {
                    EraseAt(point);
                    return;
                }

                _drawing = true;
                _drawPoints.Clear();
                _drawPoints.Add(TacticalPoint.FromUnity(point));
            }

            if (_drawing && (_tool == Tool.Draw || _tool == Tool.Route) && Input.GetMouseButton(0))
            {
                if (TryGetMapPoint(Input.mousePosition, out var point))
                {
                    var previous = _drawPoints[_drawPoints.Count - 1].ToUnity();
                    if ((point - previous).sqrMagnitude >= 36f && _drawPoints.Count < MaxDrawingPoints)
                    {
                        _drawPoints.Add(TacticalPoint.FromUnity(point));
                        DrawSegment(_annotationRoot, previous, point, ColourForTool(_tool), 7f);
                    }
                }
            }

            if (_drawing && Input.GetMouseButtonUp(0))
                FinishDrawing();
        }

        private void FinishDrawing()
        {
            if (!_drawing)
                return;

            _drawing = false;
            if (TryGetMapPoint(Input.mousePosition, out var end))
            {
                var appendEnd = _drawPoints.Count < MaxDrawingPoints &&
                                (_drawPoints.Count == 0 || (end - _drawPoints[_drawPoints.Count - 1].ToUnity()).sqrMagnitude >= 1f);
                if (appendEnd)
                    _drawPoints.Add(TacticalPoint.FromUnity(end));
            }

            var minPoints = _tool == Tool.Draw ? 2 : 2;
            if (_drawPoints.Count >= minPoints)
            {
                if (_document.Annotations.Count >= TacticalStore.MaxAnnotations)
                {
                    Plugin.Log?.LogWarning($"Tactical annotation limit reached for {_mapId}; remove some markers or drawings before adding more.");
                    _drawPoints.Clear();
                    RenderAnnotations();
                    return;
                }

                var annotation = new TacticalAnnotation
                {
                    Kind = _tool.ToString(),
                    Label = ToolLabel(_tool),
                    Colour = ColourHex(ColourForTool(_tool)),
                    Floor = _selectedFloor,
                    Points = new List<TacticalPoint>(_drawPoints)
                };
                _document.Annotations.Add(annotation);
                Save();
                TacticalSyncBridge.PublishUpsert(_mapId, annotation);
            }

            _drawPoints.Clear();
            RenderAnnotations();
        }

        private void AddMarker(Tool tool, Vector2 point)
        {
            if (_document.Annotations.Count >= TacticalStore.MaxAnnotations)
            {
                Plugin.Log?.LogWarning($"Tactical annotation limit reached for {_mapId}; remove some markers or drawings before adding more.");
                return;
            }

            var colour = ColourForTool(tool);
            var annotation = new TacticalAnnotation
            {
                Kind = tool.ToString(),
                Label = ToolLabel(tool),
                Colour = ColourHex(colour),
                Floor = _selectedFloor,
                ExpiresUtcTicks = IsTemporaryContact(tool) ? DateTime.UtcNow.AddMinutes(30).Ticks : 0,
                Points = new List<TacticalPoint> { TacticalPoint.FromUnity(point) }
            };

            _document.Annotations.Add(annotation);
            Save();
            TacticalSyncBridge.PublishUpsert(_mapId, annotation);
            RenderAnnotations();
        }

        private void EraseAt(Vector2 point)
        {
            var zoom = Mathf.Max(0.01f, _mapRect.localScale.x);
            var maxDistance = 36f / zoom;
            TacticalAnnotation nearest = null;
            var best = maxDistance * maxDistance;

            foreach (var annotation in _document.Annotations.Where(a => a.Floor == _selectedFloor))
            {
                var points = annotation.Points.Select(p => p.ToUnity()).ToList();
                var distance = float.MaxValue;

                if (annotation.Kind == "Circle" && points.Count >= 2)
                {
                    var radius = Vector2.Distance(points[0], points[1]);
                    distance = Mathf.Abs(Vector2.Distance(points[0], point) - radius);
                }
                else if (points.Count == 1)
                {
                    distance = Vector2.Distance(points[0], point);
                }
                else
                {
                    for (var i = 1; i < points.Count; i++)
                        distance = Mathf.Min(distance, DistanceToSegment(point, points[i - 1], points[i]));
                }

                var distanceSquared = distance * distance;
                if (distanceSquared < best)
                {
                    best = distanceSquared;
                    nearest = annotation;
                }
            }

            if (nearest == null)
                return;

            _document.Annotations.Remove(nearest);
            Save();
            TacticalSyncBridge.PublishDelete(_mapId, nearest.Id, nearest.Floor);
            RenderAnnotations();
        }

        private void UndoLast()
        {
            var last = _document.Annotations.LastOrDefault(a => a.Floor == _selectedFloor);
            if (last == null)
                return;

            _document.Annotations.Remove(last);
            Save();
            TacticalSyncBridge.PublishDelete(_mapId, last.Id, last.Floor);
            RenderAnnotations();
        }

        private void ClearFloor()
        {
            _document.Annotations.RemoveAll(a => a.Floor == _selectedFloor);
            Save();
            TacticalSyncBridge.PublishClearFloor(_mapId, _selectedFloor);
            RenderAnnotations();
        }

        private static float DistanceToSegment(Vector2 point, Vector2 start, Vector2 end)
        {
            var segment = end - start;
            var lengthSquared = segment.sqrMagnitude;
            if (lengthSquared < 0.0001f)
                return Vector2.Distance(point, start);

            var t = Mathf.Clamp01(Vector2.Dot(point - start, segment) / lengthSquared);
            return Vector2.Distance(point, start + segment * t);
        }

        private void PurgeExpiredContacts()
        {
            if (_document == null)
                return;

            var now = DateTime.UtcNow.Ticks;
            var expired = _document.Annotations
                .Where(a => a.ExpiresUtcTicks > 0 && a.ExpiresUtcTicks <= now)
                .ToList();
            if (expired.Count > 0)
            {
                foreach (var annotation in expired)
                {
                    _document.Annotations.Remove(annotation);
                    TacticalSyncBridge.PublishDelete(_mapId, annotation.Id, annotation.Floor);
                }
                Save();
                RenderAnnotations();
            }
        }

        private static bool IsTemporaryContact(Tool tool)
            => tool == Tool.Enemy || tool == Tool.Boss || tool == Tool.Scav || tool == Tool.Danger ||
               tool == Tool.Raider || tool == Tool.Rogue || tool == Tool.Cultist || tool == Tool.SniperScav;

        private void UpdateFloor()
        {
            var floor = ReadSelectedFloor();
            if (floor == _selectedFloor)
                return;

            if (_drawing)
                FinishDrawing();
            _selectedFloor = floor;
            RenderAnnotations();
        }

        private int ReadSelectedFloor()
        {
            try
            {
                var property = AccessTools.Property(_mapView.GetType(), "SelectedLevel");
                var value = property?.GetValue(_mapView);
                return value is int level ? level : 0;
            }
            catch
            {
                return 0;
            }
        }

        private static string ResolveMapId(Component mapView)
        {
            try
            {
                var mapDef = AccessTools.Property(mapView.GetType(), "CurrentMapDef")?.GetValue(mapView);
                if (mapDef == null)
                    return null;

                var type = mapDef.GetType();
                var selectionId = AccessTools.Property(type, "SelectionId")?.GetValue(mapDef) as string;
                var displayName = AccessTools.Property(type, "DisplayName")?.GetValue(mapDef) as string ?? "Unknown Map";
                var internalNames = AccessTools.Property(type, "MapInternalNames")?.GetValue(mapDef) as IEnumerable<string>;
                var ids = internalNames == null ? "" : string.Join("|", internalNames);
                var mapId = !string.IsNullOrWhiteSpace(selectionId)
                    ? selectionId.Trim().Replace('\\', '/')
                    : displayName + "|" + ids;

                // Newer MapVariants APIs expose an owner:variant identity. Keep tactical
                // plans isolated between different world versions when that identity is
                // available, but never require MapVariants for ordinary map usage.
                var locationId = DynamicMapsBridge.GetCurrentLocationOrNull();
                if (string.IsNullOrWhiteSpace(locationId))
                    locationId = internalNames?.FirstOrDefault();

                if (!string.IsNullOrWhiteSpace(locationId))
                {
                    var variant = MapVariantsBridge.Resolve(locationId);
                    if (variant.Managed && variant.Decided && !string.IsNullOrWhiteSpace(variant.SelectedId))
                        mapId += "|variant=" + variant.SelectedId;
                }

                return mapId;
            }
            catch (Exception e)
            {
                Plugin.Debug("Could not identify current DynamicMaps definition: " + e.Message);
                return null;
            }
        }

        private void RenderAnnotations()
        {
            if (_annotationRoot == null || _document == null)
                return;

            for (var i = _annotationRoot.childCount - 1; i >= 0; i--)
                Destroy(_annotationRoot.GetChild(i).gameObject);

            var zoom = Mathf.Max(0.01f, _mapRect.localScale.x);
            var constantScreenScale = 1f / zoom;

            foreach (var annotation in _document.Annotations.Where(a => a.Floor == _selectedFloor))
            {
                if (annotation.Points == null || annotation.Points.Count == 0)
                    continue;

                var points = annotation.Points.Select(p => p.ToUnity()).ToList();
                var colour = ParseColour(annotation.Colour, ColourForKind(annotation.Kind));

                switch (annotation.Kind)
                {
                    case "Draw":
                        for (var i = 1; i < points.Count; i++)
                            DrawSegment(_annotationRoot, points[i - 1], points[i], colour, 7f, constantScreenScale);
                        break;

                    case "Arrow":
                        if (points.Count >= 2)
                            DrawArrow(_annotationRoot, points[0], points[points.Count - 1], colour, constantScreenScale);
                        break;

                    case "Route":
                        for (var i = 1; i < points.Count; i++)
                            DrawSegment(_annotationRoot, points[i - 1], points[i], colour, 5f, constantScreenScale);
                        for (var i = 0; i < points.Count; i++)
                            CreateMarkerVisual(_annotationRoot, points[i], (i + 1).ToString(), colour, constantScreenScale);
                        break;

                    case "Circle":
                        if (points.Count >= 2)
                            DrawCircle(_annotationRoot, points[0], Vector2.Distance(points[0], points[1]), colour, constantScreenScale);
                        break;

                    default:
                        CreateMarkerVisual(_annotationRoot, points[0], annotation.Label, colour, constantScreenScale);
                        break;
                }
            }
        }

        private static void CreateMarkerVisual(Transform parent, Vector2 point, string label, Color colour, float scale)
        {
            var go = new GameObject("DME Marker " + label, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = point;
            rect.sizeDelta = new Vector2(46f, 46f);
            rect.localScale = Vector3.one * scale;

            var image = go.GetComponent<Image>();
            image.sprite = CircleSprite;
            image.color = colour;
            image.raycastTarget = false;

            var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
            textGo.transform.SetParent(go.transform, false);
            var textRect = textGo.GetComponent<RectTransform>();
            Stretch(textRect);

            var text = textGo.GetComponent<Text>();
            text.font = BuiltinFont;
            text.fontSize = label != null && label.Length > 4 ? 9 : 11;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = Color.white;
            text.text = label ?? "";
            text.raycastTarget = false;
        }

        private static void DrawArrow(Transform parent, Vector2 start, Vector2 end, Color colour, float scale)
        {
            DrawSegment(parent, start, end, colour, 7f, scale);
            var direction = (end - start).normalized;
            if (direction.sqrMagnitude < 0.001f)
                return;

            var headLength = 28f;
            var left = Quaternion.Euler(0f, 0f, 150f) * direction;
            var right = Quaternion.Euler(0f, 0f, -150f) * direction;
            DrawSegment(parent, end, end + left * headLength, colour, 7f, scale);
            DrawSegment(parent, end, end + right * headLength, colour, 7f, scale);
        }

        private static void DrawCircle(Transform parent, Vector2 center, float radius, Color colour, float scale)
        {
            if (radius < 1f)
                return;

            const int segments = 40;
            var previous = center + new Vector2(radius, 0f);
            for (var i = 1; i <= segments; i++)
            {
                var angle = Mathf.PI * 2f * i / segments;
                var next = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                DrawSegment(parent, previous, next, colour, 6f, scale);
                previous = next;
            }
        }

        private static void DrawSegment(Transform parent, Vector2 start, Vector2 end, Color colour, float width, float scale = 1f)
        {
            var delta = end - start;
            var length = delta.magnitude;
            if (length < 0.5f)
                return;

            var go = new GameObject("DME Line", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = (start + end) * 0.5f;
            rect.sizeDelta = new Vector2(length, width);
            rect.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg);
            rect.localScale = Vector3.one * scale;

            var image = go.GetComponent<Image>();
            image.sprite = WhiteSprite;
            image.color = colour;
            image.raycastTarget = false;
        }

        private bool TryGetMapPoint(Vector2 screenPoint, out Vector2 mapPoint)
        {
            mapPoint = Vector2.zero;
            if (!RectTransformUtility.RectangleContainsScreenPoint(_viewportRect, screenPoint, GetEventCamera()))
                return false;

            return RectTransformUtility.ScreenPointToLocalPointInRectangle(_mapRect, screenPoint, GetEventCamera(), out mapPoint);
        }

        private bool IsInsideViewport(Vector2 screenPoint)
            => _viewportRect != null &&
               RectTransformUtility.RectangleContainsScreenPoint(_viewportRect, screenPoint, GetEventCamera());

        private bool IsOverToolbar(Vector2 screenPoint)
            => _toolbarRect != null && _toolbarRect.gameObject.activeInHierarchy &&
               RectTransformUtility.RectangleContainsScreenPoint(_toolbarRect, screenPoint, GetEventCamera());

        private Camera GetEventCamera()
        {
            var canvas = _viewportRect == null ? null : _viewportRect.GetComponentInParent<Canvas>();
            if (canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay)
                return null;
            return canvas.worldCamera;
        }

        private void SetScrollSuppressed(bool suppress)
        {
            if (_scrollRect == null)
                return;

            if (suppress && !_scrollSuppressed)
            {
                _scrollWasEnabled = _scrollRect.enabled;
                _scrollRect.enabled = false;
                _scrollSuppressed = true;
            }
            else if (!suppress && _scrollSuppressed)
            {
                _scrollRect.enabled = _scrollWasEnabled;
                _scrollSuppressed = false;
            }
        }

        private void Save()
        {
            if (_document != null)
                TacticalStore.Save(_document);
        }

        private void DestroyOwnedObjects()
        {
            if (_annotationRoot != null)
                Destroy(_annotationRoot.gameObject);
            if (_toolbarRect != null)
                Destroy(_toolbarRect.gameObject);

            _annotationRoot = null;
            _toolbarRect = null;
            _buttons.Clear();
            _bound = false;
        }

        private static bool IsMarkerTool(Tool tool)
            => (int)tool >= (int)Tool.Enemy && (int)tool <= (int)Tool.Rally;

        private static Color ColourForTool(Tool tool)
        {
            switch (tool)
            {
                case Tool.Enemy: return new Color(0.88f, 0.20f, 0.17f, 0.95f);
                case Tool.Boss: return new Color(0.95f, 0.61f, 0.12f, 0.98f);
                case Tool.Scav: return new Color(0.78f, 0.67f, 0.28f, 0.95f);
                case Tool.Danger: return new Color(0.96f, 0.30f, 0.12f, 0.95f);
                case Tool.Raider: return new Color(0.72f, 0.18f, 0.18f, 0.95f);
                case Tool.Rogue: return new Color(0.52f, 0.36f, 0.78f, 0.95f);
                case Tool.Cultist: return new Color(0.58f, 0.45f, 0.28f, 0.95f);
                case Tool.SniperScav: return new Color(0.84f, 0.66f, 0.24f, 0.95f);
                case Tool.Attack: return new Color(0.88f, 0.25f, 0.20f, 0.95f);
                case Tool.Defend: return new Color(0.20f, 0.48f, 0.82f, 0.95f);
                case Tool.Loot: return new Color(0.64f, 0.76f, 0.30f, 0.95f);
                case Tool.Rally: return new Color(0.16f, 0.76f, 0.56f, 0.95f);
                case Tool.Route: return new Color(0.12f, 0.78f, 0.90f, 0.95f);
                default: return new Color(0.12f, 0.78f, 0.90f, 0.95f);
            }
        }

        private static Color ColourForKind(string kind)
        {
            if (Enum.TryParse(kind, true, out Tool tool))
                return ColourForTool(tool);
            return new Color(0.12f, 0.78f, 0.90f, 0.95f);
        }

        private static string ColourHex(Color colour)
            => "#" + ColorUtility.ToHtmlStringRGB(colour);

        private static Color ParseColour(string value, Color fallback)
            => ColorUtility.TryParseHtmlString(value, out var colour) ? colour : fallback;

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            rect.pivot = new Vector2(0.5f, 0.5f);
        }

        private static Sprite WhiteSprite
        {
            get
            {
                if (_whiteSprite == null)
                {
                    var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    texture.SetPixel(0, 0, Color.white);
                    texture.Apply(false, true);
                    texture.hideFlags = HideFlags.HideAndDontSave;
                    _whiteSprite = Sprite.Create(texture, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f));
                    _whiteSprite.hideFlags = HideFlags.HideAndDontSave;
                }
                return _whiteSprite;
            }
        }

        private static Sprite CircleSprite
        {
            get
            {
                if (_circleSprite == null)
                {
                    const int size = 64;
                    var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
                    var pixels = new Color32[size * size];
                    for (var y = 0; y < size; y++)
                    {
                        for (var x = 0; x < size; x++)
                        {
                            var dx = x - (size - 1) * 0.5f;
                            var dy = y - (size - 1) * 0.5f;
                            var inside = dx * dx + dy * dy <= (size * 0.46f) * (size * 0.46f);
                            pixels[y * size + x] = inside
                                ? new Color32(255, 255, 255, 255)
                                : new Color32(255, 255, 255, 0);
                        }
                    }
                    texture.SetPixels32(pixels);
                    texture.Apply(false, true);
                    texture.hideFlags = HideFlags.HideAndDontSave;
                    _circleSprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
                    _circleSprite.hideFlags = HideFlags.HideAndDontSave;
                }
                return _circleSprite;
            }
        }

        private static Font BuiltinFont
        {
            get
            {
                if (_font == null)
                    _font = Resources.GetBuiltinResource<Font>("Arial.ttf");
                return _font;
            }
        }
    }
}
