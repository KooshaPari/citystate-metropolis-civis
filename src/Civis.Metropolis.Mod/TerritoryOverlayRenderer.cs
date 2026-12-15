using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Renders Civis Metropolis living-world territory borders, physical site rings/markers,
    /// and polity centroid labels using Citystate Metropolis's native SGModDraw API.
    /// Grounded dynamically to SGModEdit.GroundHeight(point) + 2f.
    /// </summary>
    public sealed class TerritoryOverlayRenderer : IDisposable
    {
        private const float GroundElevationOffset = 2f;
        private const float BorderLineWidthMeters = 8f;
        private const float SiteCircleWidthMeters = 4.5f;
        private const float BorderInsetMeters = 4f;

        private SGModDraw _territoryDraw;
        private SGModDraw _cursorDraw;
        private bool _dirty = true;
        private bool _disposed;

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
            _territoryDraw.visible = true;
            _cursorDraw.visible = true;
        }

        public void MarkDirty()
        {
            _dirty = true;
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
            bool shouldShow = controller.SandboxSettings == null || controller.SandboxSettings.OverlayVisible;
            _territoryDraw.visible = shouldShow;
            _territoryDraw.Clear();

            if (!shouldShow)
            {
                return;
            }

            TerritoryOverlaySnapshot snapshot = TerritoryOverlayBuilder.Build(
                controller.World,
                controller.Grid,
                LivingWorldController.PlayerPolityId,
                BorderInsetMeters);

            IReadOnlyList<BorderSegment> segments = snapshot.BorderSegments;
            for (int i = 0; i < segments.Count; i++)
            {
                BorderSegment seg = segments[i];
                Color color = ParseColor(seg.ColorHex, Color.cyan);
                Vector3 from = new Vector3(seg.X1, SampleGroundY(seg.X1, seg.Z1), seg.Z1);
                Vector3 to = new Vector3(seg.X2, SampleGroundY(seg.X2, seg.Z2), seg.Z2);
                _territoryDraw.Line(from, to, color, BorderLineWidthMeters);
            }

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
