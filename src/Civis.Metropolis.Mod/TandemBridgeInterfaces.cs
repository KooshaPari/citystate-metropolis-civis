using System;
using Civis.Metropolis.CoreAdapter;
using Civis.Metropolis.CoreAdapter.Economy;
using Civis.Metropolis.CoreAdapter.Warfare;
using UnityEngine;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Modular UI contract for the docked Civis toolbar surface.
    /// Allows Lane P4 to swap in native bottom-toolbar integration cleanly without touching bridges.
    /// </summary>
    public interface ICivisToolbarSurface : IDisposable
    {
        bool IsOpen { get; }
        void SetOpen(bool open);
        void Refresh();
    }

    /// <summary>
    /// Modular UI contract for the docked Polities / Diplomacy / Logistics &amp; Forces drawer.
    /// </summary>
    public interface ICivisDrawerSurface : IDisposable
    {
        bool IsOpen { get; }
        void Toggle();
        void SetOpen(bool open);
        void Refresh();
    }

    /// <summary>
    /// Modular facility placement &amp; visual rendering contract.
    /// Allows Lane P4 to swap in parcel-based military placement and fixed HDRP building models
    /// without rewriting TandemEconomyTrafficBridge or TandemWarfareBridge.
    /// </summary>
    public interface ITandemFacilityHost : IDisposable
    {
        GameCapabilityCatalog BaseCatalog { get; }
        GameCapabilityCatalog MergedCatalog { get; }
        HostCapabilityProfile HostProfile { get; }
        int RenderedFacilityCount { get; }
        void InitializeForCity(LivingWorldController controller);
        bool IsTileCoastal(TileGrid grid, TileCoord tile);
        bool RenderFacilityVisual(FacilityInstance facility, TileGrid grid, Color factionColor);
        bool TryPlacePlayerFacility(
            LivingWorldController controller,
            TandemEconomyTrafficBridge econBridge,
            string structureId,
            TileCoord tile,
            Vector3 hitPoint,
            out string message);
    }

    /// <summary>
    /// Optional plug-in site planner hook for autonomous AI facility placement
    /// (designed for direct Lane P4 integration with UrbanBasePlanner).
    /// </summary>
    public interface IAiFacilitySitePlanner
    {
        bool TrySelectFacilitySite(
            LivingWorldController controller,
            uint polityId,
            AiActionOrder order,
            out TileCoord selectedTile,
            out Vector3 worldPositionHint);
    }
}
