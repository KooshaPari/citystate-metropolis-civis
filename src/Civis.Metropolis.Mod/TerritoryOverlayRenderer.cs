using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Renders Civis Metropolis living-world territory borders, physical site rings/markers,
    /// polity centroid labels, claimable frontier markers, and lightweight native cursor
    /// territory badges using Citystate Metropolis's native SGModDraw API.
    /// Grounded dynamically to SGModEdit.GroundHeight(point) + 2f.
    /// </summary>
    public sealed class TerritoryOverlayRenderer : IDisposable
    {
        private const float GroundElevationOffset = 2f;
        private const float BorderLineWidthMeters = 8f;
        private const float SiteCircleWidthMeters = 4.5f;
        private const float BorderInsetMeters = 4f;
        private const float HoverMoveThresholdSq = 16f; // 4m movement threshold

        private sealed class ConstructionPulse
        {
            public Vector3 Position;
            public string Label;
            public Color Color;
            public float StartTime;
            public float Duration;
        }

        private SGModDraw _territoryDraw;
        private SGModDraw _cursorDraw;
        private SGModDraw _hoverDraw;
        private SGModDraw _pulseDraw;
        private readonly List<ConstructionPulse> _pulses = new List<ConstructionPulse>();
        private float _lastPulseDrawTime;
        private bool _dirty = true;
        private bool _disposed;

        private bool _hasHoverState;
        private TileCoord _lastHoverTile;
        private Vector3 _lastHoverPoint;

        public bool Visible
        {
            get { return _territoryDraw != null && _territoryDraw.visible; }
            set
            {
                if (_territoryDraw != null)
                {
                    _territoryDraw.visible = value;
                }
            }
        }

        public TerritoryOverlayRenderer()
        {
            _territoryDraw = new SGModDraw();
            _cursorDraw = new SGModDraw();
            _hoverDraw = new SGModDraw();
            _pulseDraw = new SGModDraw();
            _territoryDraw.visible = true;
            _cursorDraw.visible = true;
            _hoverDraw.visible = true;
            _pulseDraw.visible = true;
        }

        public void AddConstructionPulse(Vector3 worldPos, string label, Color color, float durationSeconds = 4.5f)
        {
            if (_disposed || _pulseDraw == null)
            {
                return;
            }

            float y = SampleGroundY(worldPos.x, worldPos.z) + 1.5f;
            _pulses.Add(new ConstructionPulse
            {
                Position = new Vector3(worldPos.x, y, worldPos.z),
                Label = string.IsNullOrWhiteSpace(label) ? "Constructing..." : label,
                Color = color,
                StartTime = Time.unscaledTime,
                Duration = Mathf.Max(1.5f, durationSeconds)
            });

            // Keep active pulse list compact
            if (_pulses.Count > 16)
            {
                _pulses.RemoveAt(0);
            }

            _lastPulseDrawTime = -1f;
        }

        public void UpdateConstructionPulses(float now)
        {
            if (_disposed || _pulseDraw == null)
            {
                return;
            }

            if (_pulses.Count == 0)
            {
                return;
            }

            if (_lastPulseDrawTime >= 0f && (now - _lastPulseDrawTime) < 0.08f)
            {
                return;
            }

            _lastPulseDrawTime = now;
            _pulseDraw.Clear();

            for (int i = _pulses.Count - 1; i >= 0; i--)
            {
                ConstructionPulse p = _pulses[i];
                float elapsed = now - p.StartTime;
                if (elapsed >= p.Duration)
                {
                    _pulses.RemoveAt(i);
                    continue;
                }

                float t = Mathf.Clamp01(elapsed / p.Duration);
                float alpha = 1f - t;
                float radius = Mathf.Lerp(18f, 62f, t);
                Color ringColor = new Color(p.Color.r, p.Color.g, p.Color.b, Mathf.Clamp01(alpha * 0.95f));
                Color innerColor = new Color(1f, 0.92f, 0.35f, Mathf.Clamp01(alpha * 0.9f));

                _pulseDraw.Circle(p.Position, radius, ringColor, 4.5f);
                _pulseDraw.Circle(p.Position, radius * 0.55f, innerColor, 3f);
                _pulseDraw.Label(p.Position + Vector3.up * (14f + t * 8f), p.Label, innerColor);
            }
        }

        public void MarkDirty()
        {
            _dirty = true;
            _hasHoverState = false;
        }

        public void SyncVisibility(bool visible)
        {
            if (_territoryDraw != null)
            {
                _territoryDraw.visible = visible;
            }
        }

        public void RenderIfDirty(LivingWorldController controller)
        {
            if (_disposed || !_dirty || _territoryDraw == null || controller == null || !controller.IsInitialized)
            {
                return;
            }

            _dirty = false;
            CivisMapMode mapMode = (controller.SandboxSettings == null || !controller.SandboxSettings.OverlayVisible)
                ? CivisMapMode.Off
                : controller.SandboxSettings.MapMode;

            bool shouldShow = mapMode != CivisMapMode.Off;
            _territoryDraw.visible = shouldShow;
            _territoryDraw.Clear();

            if (!shouldShow)
            {
                return;
            }

            TerritoryOverlaySnapshot snapshot = TerritoryOverlayBuilder.Build(
                controller.World,
                controller.Grid,
                mapMode,
                LivingWorldController.PlayerPolityId,
                BorderInsetMeters,
                controller.SettlementStates);

            IReadOnlyList<BorderSegment> segments = snapshot.BorderSegments;
            for (int i = 0; i < segments.Count; i++)
            {
                BorderSegment seg = segments[i];
                Color color = ParseColor(seg.ColorHex, Color.cyan);
                Vector3 from = new Vector3(seg.X1, SampleGroundY(seg.X1, seg.Z1), seg.Z1);
                Vector3 to = new Vector3(seg.X2, SampleGroundY(seg.X2, seg.Z2), seg.Z2);
                _territoryDraw.Line(from, to, color, BorderLineWidthMeters);
            }

            bool showStrategicSiteRings = mapMode != CivisMapMode.Off && !IsCameraZoomedIn();
            if (showStrategicSiteRings)
            {
                IReadOnlyList<SiteMarker> markers = snapshot.SiteMarkers;
                for (int i = 0; i < markers.Count; i++)
                {
                    SiteMarker marker = markers[i];
                    Color color = ParseColor(marker.ColorHex, Color.yellow);
                    Vector3 center = new Vector3(marker.X, SampleGroundY(marker.X, marker.Z), marker.Z);
                    float radius = ResolveSiteRingRadius(marker.SiteType);
                    float markerSize = marker.SiteType == SiteType.MainHQ ? 22f : 14f;

                    _territoryDraw.Circle(center, radius, color, SiteCircleWidthMeters);
                    _territoryDraw.Marker(center, color, markerSize);
                    _territoryDraw.Label(center + Vector3.up * 12f, marker.Label, Color.white);
                }
            }

            IReadOnlyList<PolityLabel> labels = snapshot.PolityLabels;
            for (int i = 0; i < labels.Count; i++)
            {
                PolityLabel label = labels[i];
                Color color = ParseColor(label.ColorHex, Color.white);
                Vector3 pos = new Vector3(label.X, SampleGroundY(label.X, label.Z) + 28f, label.Z);
                string relSuffix = label.IsPlayer ? "[PLAYER]" : ("[" + label.RelationToPlayer + "]");
                string text = label.Name + " (" + label.TileCount + "t) " + relSuffix;
                _territoryDraw.Label(pos, text, color);
            }

            // In BorderFrictionAndClaims mode, highlight claimable adjacent dry frontier tiles cleanly
            if (mapMode == CivisMapMode.BorderFrictionAndClaims && snapshot.ClaimableFrontierTiles.Count > 0)
            {
                Color claimCyan = new Color(0.22f, 0.74f, 0.97f);
                for (int i = 0; i < snapshot.ClaimableFrontierTiles.Count; i++)
                {
                    TileCoord tile = snapshot.ClaimableFrontierTiles[i];
                    Vec3 c = controller.Grid.TileToWorldCenter(tile);
                    Vector3 worldCenter = new Vector3(c.X, SampleGroundY(c.X, c.Z), c.Z);
                    if (!AiSettlementBuilder.IsDryLand(worldCenter))
                    {
                        continue;
                    }

                    _territoryDraw.Circle(worldCenter, 28f, claimCyan, 3.5f);
                    _territoryDraw.Label(worldCenter + Vector3.up * 10f, "CLAIM $25k", claimCyan);
                }
            }
        }

        /// <summary>
        /// Draws a lightweight native world-space cursor territory badge via SGModDraw.Label
        /// (never spams SGModAPI.Notify). Only redraws when hovered tile or cursor position changes.
        /// </summary>
        public void UpdateCursorHoverBadge(LivingWorldController controller, Vector3 hitPoint)
        {
            if (_disposed || _hoverDraw == null || controller == null || !controller.IsInitialized)
            {
                return;
            }

            TileCoord tile = controller.Grid.WorldToTile(new Vec3(hitPoint.x, hitPoint.y, hitPoint.z));
            Vector3 delta = hitPoint - _lastHoverPoint;
            if (_hasHoverState && tile.Equals(_lastHoverTile) && delta.sqrMagnitude < HoverMoveThresholdSq)
            {
                return;
            }

            string text = TerritoryOverlayBuilder.DescribeTileAt(
                controller.World,
                controller.Grid,
                hitPoint.x,
                hitPoint.z,
                LivingWorldController.PlayerPolityId,
                controller.SettlementStates);

            if (string.IsNullOrEmpty(text))
            {
                ClearHoverBadge();
                return;
            }

            uint ownerId = controller.GetTileOwner(tile);
            Color badgeColor = Color.white;
            if (ownerId == LivingWorldController.NeutralOwnerId)
            {
                badgeColor = new Color(0.75f, 0.92f, 1f);
            }
            else if (controller.World.Polities.TryGetValue(ownerId, out PolityState owner))
            {
                badgeColor = ParseColor(owner.ColorHex, Color.white);
            }

            _hoverDraw.Clear();
            _hoverDraw.Label(hitPoint + Vector3.up * 4f, text, badgeColor);

            _hasHoverState = true;
            _lastHoverTile = tile;
            _lastHoverPoint = hitPoint;
        }

        public void ClearHoverBadge()
        {
            if (!_disposed && _hoverDraw != null && _hasHoverState)
            {
                _hoverDraw.Clear();
                _hasHoverState = false;
            }
        }

        public void DrawCursorTilePreview(TileGrid grid, TileCoord tile, string modeCaption, Color color)
        {
            if (_disposed || _cursorDraw == null || grid == null)
            {
                return;
            }

            _cursorDraw.Clear();

            float half = grid.WorldSizeMeters * 0.5f;
            float ts = grid.TileSizeMeters;
            float xMin = -half + tile.X * ts;
            float xMax = xMin + ts;
            float zMin = -half + tile.Y * ts;
            float zMax = zMin + ts;

            Vector3 p0 = new Vector3(xMin, SampleGroundY(xMin, zMin) + 1f, zMin);
            Vector3 p1 = new Vector3(xMax, SampleGroundY(xMax, zMin) + 1f, zMin);
            Vector3 p2 = new Vector3(xMax, SampleGroundY(xMax, zMax) + 1f, zMax);
            Vector3 p3 = new Vector3(xMin, SampleGroundY(xMin, zMax) + 1f, zMax);

            _cursorDraw.Polyline(new[] { p0, p1, p2, p3 }, color, 6f, closed: true);

            Vec3 center = grid.TileToWorldCenter(tile);
            Vector3 labelPos = new Vector3(center.X, SampleGroundY(center.X, center.Z) + 18f, center.Z);
            _cursorDraw.Label(labelPos, modeCaption + " (" + tile.X + "," + tile.Y + ")", color);
        }

        public void ClearCursorPreview()
        {
            if (!_disposed && _cursorDraw != null)
            {
                _cursorDraw.Clear();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_territoryDraw != null)
            {
                try { _territoryDraw.Dispose(); } catch { }
                _territoryDraw = null;
            }

            if (_cursorDraw != null)
            {
                try { _cursorDraw.Dispose(); } catch { }
                _cursorDraw = null;
            }

            if (_hoverDraw != null)
            {
                try { _hoverDraw.Dispose(); } catch { }
                _hoverDraw = null;
            }

            if (_pulseDraw != null)
            {
                try { _pulseDraw.Dispose(); } catch { }
                _pulseDraw = null;
            }

            _pulses.Clear();
        }

        private static bool IsCameraZoomedIn()
        {
            Camera cam = Camera.main;
            if (cam == null)
            {
                return false;
            }

            Vector3 pos = cam.transform.position;
            float groundY = SampleGroundY(pos.x, pos.z) - GroundElevationOffset;
            return (pos.y - groundY) < 260f;
        }

        private static float SampleGroundY(float x, float z)
        {
            try
            {
                return SGModEdit.GroundHeight(new Vector3(x, 0f, z)) + GroundElevationOffset;
            }
            catch
            {
                return 42f;
            }
        }

        private static float ResolveSiteRingRadius(SiteType siteType)
        {
            switch (siteType)
            {
                case SiteType.MainHQ: return 58f;
                case SiteType.Airfield:
                case SiteType.NavalBase: return 44f;
                case SiteType.FOB:
                case SiteType.SupplyDepot:
                case SiteType.Fort:
                case SiteType.RaiderCamp: return 32f;
                default: return 26f;
            }
        }

        public static Color ParseColor(string colorHex, Color fallback)
        {
            if (!string.IsNullOrWhiteSpace(colorHex) && ColorUtility.TryParseHtmlString(colorHex, out Color parsed))
            {
                return parsed;
            }

            return fallback;
        }
    }
}
