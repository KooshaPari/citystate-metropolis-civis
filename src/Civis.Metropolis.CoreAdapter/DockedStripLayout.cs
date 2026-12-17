using System;

namespace Civis.Metropolis.CoreAdapter
{
    /// <summary>
    /// Computed bottom-anchored rect geometry for the docked Civis toolbar strip
    /// in bottom-origin canvas space (anchorMin = anchorMax = pivot = (0.5, 0)).
    /// </summary>
    public readonly struct DockedStripRect
    {
        public readonly float BottomY;
        public readonly float Height;
        public readonly float TopY;
        public readonly float ClosedY;
        public readonly float EffectiveObstacleTopY;
        public readonly bool ModToolBarInBottomZone;

        public DockedStripRect(
            float bottomY,
            float height,
            float closedY,
            float effectiveObstacleTopY,
            bool modToolBarInBottomZone)
        {
            BottomY = bottomY;
            Height = height;
            TopY = bottomY + height;
            ClosedY = closedY;
            EffectiveObstacleTopY = effectiveObstacleTopY;
            ModToolBarInBottomZone = modToolBarInBottomZone;
        }
    }

    /// <summary>
    /// Host-neutral layout calculator for the bottom-center docked Civis strip.
    /// Zero Unity references; guarantees zero overlap with vanilla/Modern UI bottom bars
    /// and zero bottom-screen clipping even when Mod Toolbar relocates modToolBar to the top corner.
    /// </summary>
    public static class DockedStripLayout
    {
        public const float ReferenceCanvasHeight = 2160f;
        public const float DefaultStripHeight = 176f;
        public const float DefaultMinFloorY = 420f;
        public const float DefaultClearanceGap = 28f;
        public const float DefaultTopScreenMargin = 24f;
        public const float DefaultClosedExtraMargin = 80f;

        /// <summary>
        /// Computes safe bottom-anchored coordinates for the docked Civis strip.
        /// All vertical inputs are expressed in container local coordinates measured upward from
        /// the bottom edge of SGModUIResources._.parent (0 = bottom edge of screen).
        /// </summary>
        public static DockedStripRect ComputeDockedStripRect(
            float canvasHeight,
            float stripHeight,
            float lowerBarTopY,
            float modToolBarBottomY,
            float modToolBarTopY,
            bool modToolBarActive,
            float minFloorY = DefaultMinFloorY,
            float clearanceGap = DefaultClearanceGap)
        {
            if (float.IsNaN(canvasHeight) || float.IsInfinity(canvasHeight) || canvasHeight <= 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(canvasHeight), "canvasHeight must be positive and finite.");
            }

            if (float.IsNaN(stripHeight) || float.IsInfinity(stripHeight) || stripHeight <= 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(stripHeight), "stripHeight must be positive and finite.");
            }

            if (stripHeight >= canvasHeight - DefaultTopScreenMargin)
            {
                throw new ArgumentOutOfRangeException(nameof(stripHeight), "stripHeight must fit cleanly within canvasHeight.");
            }

            if (float.IsNaN(clearanceGap) || float.IsInfinity(clearanceGap) || clearanceGap < 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(clearanceGap), "clearanceGap must be non-negative and finite.");
            }

            if (float.IsNaN(minFloorY) || float.IsInfinity(minFloorY) || minFloorY < 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(minFloorY), "minFloorY must be non-negative and finite.");
            }

            // Scale floor down gracefully only on compact non-4K canvases; preserve exact 420f floor on 2160p reference canvas.
            float scaledFloor = canvasHeight >= 1400f
                ? minFloorY
                : Math.Min(minFloorY, canvasHeight * (minFloorY / ReferenceCanvasHeight));

            // Only treat lowerBarTopY as a bottom obstacle if it genuinely sits in the lower half of the canvas.
            float obstacleTopY = 0f;
            if (!float.IsNaN(lowerBarTopY)
                && !float.IsInfinity(lowerBarTopY)
                && lowerBarTopY > 0f
                && lowerBarTopY < canvasHeight * 0.50f)
            {
                obstacleTopY = lowerBarTopY;
            }

            // Only treat modToolBar as a bottom obstacle when it actually resides in the lower zone of the screen.
            // Mods like Mod Toolbar Organizer move modToolBar to the top-right corner (anchor (1,1), bottomY ~ 1868);
            // ignoring top-docked modToolBar prevents both negative-Y clipping and pushing the strip off the top edge.
            bool modBarInBottomZone = modToolBarActive
                && !float.IsNaN(modToolBarBottomY)
                && !float.IsInfinity(modToolBarBottomY)
                && !float.IsNaN(modToolBarTopY)
                && !float.IsInfinity(modToolBarTopY)
                && modToolBarTopY > 0f
                && modToolBarTopY >= modToolBarBottomY
                && modToolBarBottomY < canvasHeight * 0.40f
                && modToolBarTopY < canvasHeight * 0.50f;

            if (modBarInBottomZone && modToolBarTopY > obstacleTopY)
            {
                obstacleTopY = modToolBarTopY;
            }

            float desiredBottomY = Math.Max(scaledFloor, obstacleTopY + clearanceGap);
            float maxBottomY = Math.Max(1f, canvasHeight - stripHeight - DefaultTopScreenMargin);
            float finalBottomY = Math.Min(desiredBottomY, maxBottomY);
            if (finalBottomY < 1f)
            {
                finalBottomY = 1f;
            }

            float closedY = -(stripHeight + DefaultClosedExtraMargin);
            return new DockedStripRect(finalBottomY, stripHeight, closedY, obstacleTopY, modBarInBottomZone);
        }
    }
}
