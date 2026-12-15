using System;
using System.Collections.Generic;
using Wsii.Civis.Core;
using Wsii.Civis.Core.Air;
using Wsii.Civis.Core.Naval;

namespace Civis.Metropolis.CoreAdapter.Warfare
{
    /// <summary>
    /// Weapons Control Order (WCON) governing fire authorization per polity or per unit group.
    /// Unit-group overrides take precedence over polity-level defaults.
    /// </summary>
    public enum WeaponsControlOrder : byte
    {
        WeaponsFree = 0,
        WeaponsTight = 1,
        WeaponsHold = 2
    }

    /// <summary>
    /// 4-Tier Input Authority contract enforcing the Anti-X4 Guarantee:
    /// elevating a single unit to PlayerDirect or PlayerRts NEVER cancels or pauses
    /// sibling AI battalion orders running at AiDoctrine / CommanderOrder.
    /// </summary>
    public enum InputAuthorityTier : byte
    {
        AiDoctrine = 0,
        CommanderOrder = 1,
        PlayerRts = 2,
        PlayerDirect = 3
    }

    /// <summary>Per-unit control lease tracking authority tier and battalion membership.</summary>
    public sealed class UnitControlLease
    {
        public uint UnitId { get; set; }
        public uint BattalionId { get; set; }
        public InputAuthorityTier AuthorityTier { get; set; } = InputAuthorityTier.AiDoctrine;
        public InputAuthorityTier PreviousAuthorityTier { get; set; } = InputAuthorityTier.AiDoctrine;
        public bool DirectControlActive { get; set; }
        public long LastAuthorityChangeTick { get; set; }
    }

    /// <summary>One combined-arms order submitted to CombinedArmsBattlefield.</summary>
    public sealed class BattalionOrderRequest
    {
        public uint UnitId { get; set; }
        public Domain Domain { get; set; } = Domain.Land;
        public InputAuthorityTier IssuerTier { get; set; } = InputAuthorityTier.AiDoctrine;
        public bool TargetConfirmedHostile { get; set; } = true;
        public long CameraDistanceMeters { get; set; } = 150L;

        // Land payload
        public CombatCommand LandCommand { get; set; }

        // Air payload
        public AirCommand AirCommand { get; set; }
        public uint AirTargetPolityId { get; set; }

        // Naval payload
        public NavalCommand NavalCommand { get; set; }
        public uint NavalTargetPolityId { get; set; }
    }

    /// <summary>Detailed 13-zone RHA/ERA directional armor impact summary.</summary>
    public readonly struct CombinedArmsArmorImpactReport
    {
        public readonly uint DefenderUnitId;
        public readonly ArmorZone HitZone;
        public readonly bool Penetrated;
        public readonly bool EraConsumed;
        public readonly int DamageDealtBp;
        public readonly ArmorComponentKill ComponentKill;
        public readonly int RemainingHealthBp;
        public readonly bool VfxAccepted;

        public CombinedArmsArmorImpactReport(
            uint defenderUnitId,
            ArmorZone hitZone,
            bool penetrated,
            bool eraConsumed,
            int damageDealtBp,
            ArmorComponentKill componentKill,
            int remainingHealthBp,
            bool vfxAccepted)
        {
            DefenderUnitId = defenderUnitId;
            HitZone = hitZone;
            Penetrated = penetrated;
            EraConsumed = eraConsumed;
            DamageDealtBp = damageDealtBp;
            ComponentKill = componentKill;
            RemainingHealthBp = remainingHealthBp;
            VfxAccepted = vfxAccepted;
        }
    }

    /// <summary>Deterministic per-tick summary across Land, Air, Naval, WCON, Authority, VFX, and Urban Damage.</summary>
    public sealed class CombinedArmsTickSummary
    {
        public long Tick { get; set; }
        public CombatTickResult LandResult { get; set; }
        public AirTickResult AirResult { get; set; }
        public NavalTickResult NavalResult { get; set; }
        public int OrdersExecuted { get; set; }
        public int OrdersBlockedByWcon { get; set; }
        public int OrdersBlockedByRoe { get; set; }
        public int OrdersSuppressedByAuthority { get; set; }
        public int VfxActiveCount { get; set; }
        public int VfxExpiredThisTick { get; set; }
        public int PendingLotCollapses { get; set; }
    }

    /// <summary>
    /// Host-neutral Combined-Arms Battlefield orchestrator bridging Wsii.Civis.Core's
    /// LandCombatSystem (13-zone HullArmorState + GroundDirectDriveController),
    /// AirCombatSystem (AirEngagementPolicy), NavalCombatSystem (WaterNavGrid),
    /// WCON fire-control, 4-Tier Input Authority (Anti-X4 Guarantee), VfxBudgetGovernor,
    /// and UrbanDamageTracker. Zero Unity references.
    /// </summary>
    public sealed class CombinedArmsBattlefield
    {
        private readonly CivisWorldState _world;
        private readonly GroundDirectDriveController _directDrive;
        private readonly Dictionary<uint, WeaponsControlOrder> _polityWcon =
            new Dictionary<uint, WeaponsControlOrder>();
        private readonly Dictionary<uint, WeaponsControlOrder> _unitWconOverrides =
            new Dictionary<uint, WeaponsControlOrder>();
        private readonly SortedDictionary<uint, UnitControlLease> _leases =
            new SortedDictionary<uint, UnitControlLease>();

        public CivisWorldState World { get { return _world; } }
        public LandCombatSystem Land { get { return _world.Combat; } }
        public AirCombatSystem Air { get { return _world.Air; } }
        public NavalCombatSystem Navy { get { return _world.Navy; } }
        public VfxBudgetGovernor VfxBudget { get; }
        public UrbanDamageTracker UrbanDamage { get; }
        public IReadOnlyDictionary<uint, UnitControlLease> ControlLeases { get { return _leases; } }

        public CombinedArmsBattlefield(
            CivisWorldState world,
            ITerrainHeightField terrain = null,
            IUrbanCoverSampler cover = null,
            WaterNavGrid waterGrid = null,
            ITerrainFlightAvoidance flightAvoidance = null,
            VfxBudgetGovernor vfxBudget = null,
            UrbanDamageTracker urbanDamage = null)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            ITerrainHeightField resolvedTerrain = terrain ?? new FlatTerrainHeightField();
            _directDrive = new GroundDirectDriveController(resolvedTerrain);

            if (_world.Combat == null)
            {
                _world.AttachCombat(resolvedTerrain, cover ?? new NoUrbanCoverSampler(), _world.Inventory);
            }

            if (_world.Air == null)
            {
                _world.AttachAir(flightAvoidance ?? new FlatFlightAvoidance());
            }

            if (_world.Navy == null)
            {
                _world.AttachNavy(waterGrid ?? WaterNavGrid.Default(), _world.Inventory);
            }

            VfxBudget = vfxBudget ?? new VfxBudgetGovernor();
            UrbanDamage = urbanDamage ?? new UrbanDamageTracker();
        }

        // --- WCON (Weapons Control Order) ---

        public void SetPolityWcon(uint polityId, WeaponsControlOrder order)
        {
            ValidateWcon(order);
            _polityWcon[polityId] = order;
        }

        public void SetUnitWcon(uint unitId, WeaponsControlOrder order)
        {
            ValidateWcon(order);
            _unitWconOverrides[unitId] = order;
        }

        public void ClearUnitWcon(uint unitId)
        {
            _unitWconOverrides.Remove(unitId);
        }

        public WeaponsControlOrder GetEffectiveWcon(uint unitId)
        {
            if (_unitWconOverrides.TryGetValue(unitId, out var unitOrder))
            {
                return unitOrder;
            }

            if (_world.Units.TryGetValue(unitId, out var group)
                && _polityWcon.TryGetValue(group.PolityId, out var polityOrder))
            {
                return polityOrder;
            }

            return WeaponsControlOrder.WeaponsFree;
        }

        // --- 4-Tier Input Authority & Anti-X4 Guarantee ---

        public void RegisterBattalion(uint battalionId, params uint[] unitIds)
        {
            if (battalionId == 0u)
            {
                throw new ArgumentOutOfRangeException(nameof(battalionId), "BattalionId must be non-zero.");
            }

            if (unitIds == null)
            {
                return;
            }

            for (int i = 0; i < unitIds.Length; i++)
            {
                AssignUnitToBattalion(unitIds[i], battalionId);
            }
        }

        public UnitControlLease AssignUnitToBattalion(uint unitId, uint battalionId)
        {
            UnitControlLease lease = GetOrCreateLease(unitId);
            lease.BattalionId = battalionId;
            return lease;
        }

        public InputAuthorityTier GetUnitAuthority(uint unitId)
        {
            return _leases.TryGetValue(unitId, out var lease)
                ? lease.AuthorityTier
                : InputAuthorityTier.AiDoctrine;
        }

        public void SetUnitAuthority(uint unitId, InputAuthorityTier tier, long tick)
        {
            ValidateAuthorityTier(tier);
            if (tick < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(tick), "Tick must be non-negative.");
            }

            UnitControlLease lease = GetOrCreateLease(unitId);
            lease.PreviousAuthorityTier = lease.AuthorityTier;
            lease.AuthorityTier = tier;
            lease.DirectControlActive = tier == InputAuthorityTier.PlayerDirect;
            lease.LastAuthorityChangeTick = tick;
        }

        /// <summary>
        /// Anti-X4 Guarantee: taking direct control of unitId elevates ONLY that single unit
        /// to PlayerDirect. Sibling units in the same battalion keep their existing AiDoctrine
        /// or CommanderOrder leases and orders completely untouched.
        /// </summary>
        public void TakeDirectControl(uint unitId, long tick)
        {
            if (tick < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(tick), "Tick must be non-negative.");
            }

            UnitControlLease lease = GetOrCreateLease(unitId);
            if (lease.AuthorityTier != InputAuthorityTier.PlayerDirect)
            {
                lease.PreviousAuthorityTier = lease.AuthorityTier;
            }

            lease.AuthorityTier = InputAuthorityTier.PlayerDirect;
            lease.DirectControlActive = true;
            lease.LastAuthorityChangeTick = tick;
        }

        /// <summary>
        /// Releases direct control of unitId, restoring its previous authority tier (default AiDoctrine)
        /// without affecting any sibling units in its battalion.
        /// </summary>
        public void ReleaseDirectControl(uint unitId, long tick)
        {
            if (tick < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(tick), "Tick must be non-negative.");
            }

            UnitControlLease lease = GetOrCreateLease(unitId);
            lease.AuthorityTier = lease.PreviousAuthorityTier == InputAuthorityTier.PlayerDirect
                ? InputAuthorityTier.AiDoctrine
                : lease.PreviousAuthorityTier;
            lease.DirectControlActive = false;
            lease.LastAuthorityChangeTick = tick;
        }

        public bool IsOrderAuthorizedForUnit(uint unitId, InputAuthorityTier issuerTier)
        {
            InputAuthorityTier current = GetUnitAuthority(unitId);
            return (byte)issuerTier >= (byte)current;
        }

        // --- Fire Authorization (WCON + Wsii.Civis.Core Diplomacy / AirEngagementPolicy ROE) ---

        public bool EvaluateFireAuthorization(
            uint attackerUnitId,
            uint targetPolityId,
            bool targetConfirmedHostile,
            long tick,
            out string reason)
        {
            if (!_world.Units.TryGetValue(attackerUnitId, out var attacker))
            {
                reason = "unknown_attacker";
                return false;
            }

            if (attacker.HealthBp <= 0)
            {
                reason = "attacker_destroyed";
                return false;
            }

            if (attacker.AmmoBp <= 0)
            {
                reason = "out_of_ammo";
                return false;
            }

            if (attacker.PolityId == targetPolityId)
            {
                reason = "friendly_fire_blocked";
                return false;
            }

            WeaponsControlOrder wcon = GetEffectiveWcon(attackerUnitId);
            if (wcon == WeaponsControlOrder.WeaponsHold)
            {
                reason = "wcon_hold";
                return false;
            }

            if (wcon == WeaponsControlOrder.WeaponsTight && !targetConfirmedHostile)
            {
                reason = "wcon_tight_unconfirmed_contact";
                return false;
            }

            if (attacker.Domain == Domain.Air)
            {
                AirRoeAction airRoe = AirEngagementPolicy.Decide(_world, attacker.PolityId, targetPolityId, tick);
                if (!AirEngagementPolicy.MayEngage(airRoe))
                {
                    reason = "air_roe_blocked:" + airRoe;
                    return false;
                }

                reason = "ok";
                return true;
            }

            if (!LandCombatSystem.IsWarActive(_world, attacker.PolityId, targetPolityId))
            {
                reason = "war_gate_blocked";
                return false;
            }

            reason = "ok";
            return true;
        }

        // --- 13-Zone Directional RHA/ERA Armor & Direct Drive Bridges ---

        /// <summary>
        /// Registers a land unit into Wsii.Civis.Core.LandCombatSystem safely (including 13-zone
        /// HullArmorState initialization for UnitClass.Armor without triggering upstream
        /// EnsureUnit/ConfigureArmor recursion).
        /// </summary>
        public CombatUnitState EnsureLandUnit(uint unitId)
        {
            if (!_world.Units.TryGetValue(unitId, out var group))
            {
                throw new CombatException("unknown_unit", "unknown unit " + unitId);
            }

            if (group.Domain != Domain.Land)
            {
                throw new CombatException("not_land", "unit " + unitId + " is not a land unit");
            }

            if (!Land.Units.TryGetValue(unitId, out var tech))
            {
                tech = CombatUnitState.FromGroup(group);
                if (group.Class == UnitClass.Armor)
                {
                    tech.Hull = HullArmorState.CreateStandard(
                        Land.Settings.ArmorRhaMm,
                        Land.Settings.ArmorEraPanels,
                        Land.Settings.ArmorEraKeMm,
                        Land.Settings.ArmorEraCeMm);
                    tech.HullConfigured = true;
                }

                Land.Units[unitId] = tech;
            }

            return tech;
        }

        /// <summary>
        /// Resolves a directional hit directly against Wsii.Civis.Core's 13-zone HullArmorState,
        /// updates canonical UnitGroupState health, and budgets impact VFX via VfxBudgetGovernor.
        /// </summary>
        public CombinedArmsArmorImpactReport ResolveDirectionalArmorHit(
            uint defenderUnitId,
            CombatPoint attackerPosition,
            ArmorDamageKind damageKind,
            int penetrationMm,
            int damageBp,
            long tick,
            long cameraDistanceMeters = 100L)
        {
            CombatUnitState defenderTech = EnsureLandUnit(defenderUnitId);
            if (!defenderTech.HullConfigured)
            {
                defenderTech.Hull = HullArmorState.CreateStandard(
                    Land.Settings.ArmorRhaMm,
                    Land.Settings.ArmorEraPanels,
                    Land.Settings.ArmorEraKeMm,
                    Land.Settings.ArmorEraCeMm);
                defenderTech.HullConfigured = true;
                Land.Units[defenderUnitId] = defenderTech;
            }

            int bearing = HullArmorState.BearingIndex(attackerPosition, defenderTech.Position);
            ArmorZone zone = HullArmorState.ZoneFromBearing(bearing - defenderTech.HeadingIndex);
            var shot = new ArmorShot(damageKind, zone, penetrationMm, damageBp);
            ArmorHitResult hit = defenderTech.Hull.ApplyShot(shot);
            Land.Units[defenderUnitId] = defenderTech;

            UnitGroupState group = _world.Units[defenderUnitId];
            group.HealthBp = ContractMath.Clamp(group.HealthBp - hit.DamageDealtBp, 0, CivisConstants.BasisPointsMax);
            if (group.HealthBp == 0)
            {
                group.ActiveSubEntities = 0;
            }

            VfxCategory vfxCat = hit.Penetrated || hit.EraConsumed
                ? VfxCategory.CriticalImpact
                : VfxCategory.Tracer;
            VfxBudgetDecision vfx = VfxBudget.TrySpawn(
                new VfxSpawnRequest(vfxCat, cameraDistanceMeters, 8, defenderUnitId,
                    defenderTech.Position.XCm, defenderTech.Position.YCm),
                tick);

            return new CombinedArmsArmorImpactReport(
                defenderUnitId,
                hit.Zone,
                hit.Penetrated,
                hit.EraConsumed,
                hit.DamageDealtBp,
                hit.ComponentKill,
                group.HealthBp,
                vfx.Accepted);
        }

        /// <summary>
        /// Steps a single land unit using Wsii.Civis.Core's zero-A* GroundDirectDriveController
        /// while enforcing 4-tier input authority.
        /// </summary>
        public DirectDriveResult StepDirectDrive(
            uint unitId,
            CombatPoint destination,
            long stepCm,
            InputAuthorityTier issuerTier,
            long tick)
        {
            if (tick < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(tick), "Tick must be non-negative.");
            }

            CombatUnitState tech = EnsureLandUnit(unitId);
            if (!IsOrderAuthorizedForUnit(unitId, issuerTier))
            {
                return new DirectDriveResult(tech.Position, tech.HeadingIndex, false, 0L, 0L);
            }

            DirectDriveResult step = _directDrive.Step(tech.Position, tech.HeadingIndex, destination, stepCm);
            tech.Position = step.Position;
            tech.Destination = step.Position;
            tech.HeadingIndex = step.HeadingIndex;
            Land.Units[unitId] = tech;

            if (_world.Units.TryGetValue(unitId, out var group))
            {
                group.Tile = new TileCoord(
                    (int)CombatMath.MulDiv(step.Position.XCm, 1L, CombatConstants.TileSizeCm),
                    (int)CombatMath.MulDiv(step.Position.YCm, 1L, CombatConstants.TileSizeCm));
            }

            return step;
        }

        /// <summary>
        /// Executes an artillery strike against an urban lot, enforcing input authority, WCON,
        /// diplomacy war gate, real ammo consumption, UrbanDamageTracker HP/collapse, and VFX budgeting.
        /// </summary>
        public bool TryExecuteArtilleryUrbanStrike(
            uint artilleryUnitId,
            int targetLotId,
            int damageBp,
            InputAuthorityTier issuerTier,
            bool targetConfirmedHostile,
            long tick,
            long cameraDistanceMeters,
            out LotDamageResult damageResult,
            out string reason)
        {
            damageResult = default;
            if (!IsOrderAuthorizedForUnit(artilleryUnitId, issuerTier))
            {
                reason = "suppressed_by_higher_authority";
                return false;
            }

            if (!UrbanDamage.TryGetLot(targetLotId, out var lot))
            {
                reason = "unknown_lot";
                return false;
            }

            if (!_world.Units.TryGetValue(artilleryUnitId, out var unit) || unit.Class != UnitClass.Artillery)
            {
                reason = "not_artillery";
                return false;
            }

            if (!EvaluateFireAuthorization(artilleryUnitId, lot.OwnerPolityId, targetConfirmedHostile, tick, out reason))
            {
                return false;
            }

            if (unit.AmmoBp < CombatConstants.ArtilleryConsumptionAmmoBp)
            {
                reason = "insufficient_ammo";
                return false;
            }

            unit.AmmoBp -= CombatConstants.ArtilleryConsumptionAmmoBp;
            damageResult = UrbanDamage.ApplyStructuralDamage(targetLotId, damageBp, tick, artilleryUnitId);

            CombatPoint lotPt = CombatPoint.FromTile(lot.Tile);
            VfxBudget.TrySpawn(
                new VfxSpawnRequest(VfxCategory.CriticalImpact, cameraDistanceMeters, 12,
                    artilleryUnitId, lotPt.XCm, lotPt.YCm),
                tick);

            reason = "ok";
            return true;
        }

        // --- Unified Combined-Arms Tick ---

        /// <summary>
        /// Advances LandCombatSystem, AirCombatSystem, NavalCombatSystem, and VfxBudgetGovernor
        /// in lockstep while enforcing 4-Tier Input Authority (Anti-X4 Guarantee) and WCON gates.
        /// </summary>
        public CombinedArmsTickSummary TickCombinedArms(
            long tick,
            IReadOnlyList<BattalionOrderRequest> orders = null,
            CombatPoint? camera = null,
            ICarrierDeck carrierDeck = null)
        {
            if (tick < 0L)
            {
                throw new ArgumentOutOfRangeException(nameof(tick), "Tick must be non-negative.");
            }

            var summary = new CombinedArmsTickSummary
            {
                Tick = tick,
                VfxExpiredThisTick = VfxBudget.Tick(tick)
            };

            var landCommands = new List<CombatCommand>();
            var airCommands = new List<AirCommand>();
            var navalCommands = new List<NavalCommand>();

            if (orders != null)
            {
                for (int i = 0; i < orders.Count; i++)
                {
                    BattalionOrderRequest req = orders[i];
                    if (req == null)
                    {
                        continue;
                    }

                    // 4-Tier Input Authority gate (Anti-X4: skips ONLY the elevated unit, never siblings!)
                    if (!IsOrderAuthorizedForUnit(req.UnitId, req.IssuerTier))
                    {
                        summary.OrdersSuppressedByAuthority++;
                        continue;
                    }

                    if (req.Domain == Domain.Land && req.LandCommand != null)
                    {
                        if (!FilterLandOrder(req, tick, summary))
                        {
                            continue;
                        }

                        req.LandCommand.Tick = tick;
                        EnsureLandUnit(req.LandCommand.UnitId);
                        if (req.LandCommand.Fire && req.LandCommand.TargetUnitId != 0u
                            && _world.Units.TryGetValue(req.LandCommand.TargetUnitId, out var tGroup)
                            && tGroup.Domain == Domain.Land)
                        {
                            EnsureLandUnit(req.LandCommand.TargetUnitId);
                        }
                        landCommands.Add(req.LandCommand);
                        summary.OrdersExecuted++;
                    }
                    else if (req.Domain == Domain.Air && req.AirCommand != null)
                    {
                        if (!FilterAirOrder(req, tick, summary))
                        {
                            continue;
                        }

                        req.AirCommand.Tick = tick;
                        airCommands.Add(req.AirCommand);
                        summary.OrdersExecuted++;
                    }
                    else if (req.Domain == Domain.Sea && req.NavalCommand != null)
                    {
                        if (!FilterNavalOrder(req, tick, summary))
                        {
                            continue;
                        }

                        req.NavalCommand.Tick = tick;
                        navalCommands.Add(req.NavalCommand);
                        summary.OrdersExecuted++;
                    }
                }
            }

            summary.LandResult = Land.Tick(tick, landCommands, camera);
            summary.AirResult = Air.Tick(tick, airCommands, carrierDeck);
            summary.NavalResult = Navy.Tick(tick, navalCommands);

            // Feed deterministic combat VFX events into VfxBudgetGovernor
            EmitTickVfx(summary, tick);

            summary.VfxActiveCount = VfxBudget.ActiveCount;
            summary.PendingLotCollapses = UrbanDamage.PendingCollapseEvents.Count;
            return summary;
        }

        private bool FilterLandOrder(BattalionOrderRequest req, long tick, CombinedArmsTickSummary summary)
        {
            CombatCommand cmd = req.LandCommand;
            if (!cmd.Fire && !cmd.Bombard)
            {
                return true;
            }

            uint targetPolityId = 0u;
            bool hasTargetPolity = false;
            if (cmd.Fire && cmd.TargetUnitId != 0u && _world.Units.TryGetValue(cmd.TargetUnitId, out var targetUnit))
            {
                targetPolityId = targetUnit.PolityId;
                hasTargetPolity = true;
            }
            else if (cmd.Bombard && cmd.TargetSiteId != 0u && _world.Sites.TryGetValue(cmd.TargetSiteId, out var site))
            {
                targetPolityId = site.OwnerPolityId;
                hasTargetPolity = true;
            }

            if (!hasTargetPolity)
            {
                return false;
            }

            if (!EvaluateFireAuthorization(req.UnitId, targetPolityId, req.TargetConfirmedHostile, tick, out string reason))
            {
                if (reason.StartsWith("wcon_", StringComparison.Ordinal))
                {
                    summary.OrdersBlockedByWcon++;
                }
                else
                {
                    summary.OrdersBlockedByRoe++;
                }

                return false;
            }

            return true;
        }

        private bool FilterAirOrder(BattalionOrderRequest req, long tick, CombinedArmsTickSummary summary)
        {
            AirCommand cmd = req.AirCommand;
            bool offensiveAir = cmd.Mission == UnitOrder.CAS
                || cmd.Mission == UnitOrder.SEAD
                || cmd.Mission == UnitOrder.Strike
                || cmd.Mission == UnitOrder.CAP;

            if (!offensiveAir)
            {
                return true;
            }

            uint targetPolity = req.AirTargetPolityId;
            if (targetPolity == 0u && cmd.TargetUnitId != 0u && _world.Units.TryGetValue(cmd.TargetUnitId, out var tu))
            {
                targetPolity = tu.PolityId;
            }
            else if (targetPolity == 0u && cmd.TargetSiteId != 0u && _world.Sites.TryGetValue(cmd.TargetSiteId, out var ts))
            {
                targetPolity = ts.OwnerPolityId;
            }

            if (targetPolity != 0u
                && !EvaluateFireAuthorization(req.UnitId, targetPolity, req.TargetConfirmedHostile, tick, out string reason))
            {
                if (reason.StartsWith("wcon_", StringComparison.Ordinal))
                {
                    summary.OrdersBlockedByWcon++;
                }
                else
                {
                    summary.OrdersBlockedByRoe++;
                }

                return false;
            }

            return true;
        }

        private bool FilterNavalOrder(BattalionOrderRequest req, long tick, CombinedArmsTickSummary summary)
        {
            NavalCommand cmd = req.NavalCommand;
            if (!cmd.Fire && !cmd.Ngfs && !cmd.Sam)
            {
                return true;
            }

            uint targetPolity = req.NavalTargetPolityId;
            if (targetPolity == 0u && cmd.TargetUnitId != 0u && _world.Units.TryGetValue(cmd.TargetUnitId, out var tu))
            {
                targetPolity = tu.PolityId;
            }
            else if (targetPolity == 0u && cmd.TargetSiteId != 0u && _world.Sites.TryGetValue(cmd.TargetSiteId, out var ts))
            {
                targetPolity = ts.OwnerPolityId;
            }

            if (targetPolity != 0u
                && !EvaluateFireAuthorization(req.UnitId, targetPolity, req.TargetConfirmedHostile, tick, out string reason))
            {
                if (reason.StartsWith("wcon_", StringComparison.Ordinal))
                {
                    summary.OrdersBlockedByWcon++;
                }
                else
                {
                    summary.OrdersBlockedByRoe++;
                }

                return false;
            }

            return true;
        }

        private void EmitTickVfx(CombinedArmsTickSummary summary, long tick)
        {
            if (summary.LandResult != null)
            {
                for (int i = 0; i < summary.LandResult.DirectShots; i++)
                {
                    VfxBudget.TrySpawn(new VfxSpawnRequest(VfxCategory.Tracer, 200L, 4), tick);
                }

                for (int i = 0; i < summary.LandResult.ArtilleryShots + summary.LandResult.CounterBatteryShots; i++)
                {
                    VfxBudget.TrySpawn(new VfxSpawnRequest(VfxCategory.CriticalImpact, 300L, 10), tick);
                }
            }

            if (summary.AirResult != null)
            {
                for (int i = 0; i < summary.AirResult.SamShots + summary.AirResult.CapIntercepts; i++)
                {
                    VfxBudget.TrySpawn(new VfxSpawnRequest(VfxCategory.AaIntercept, 500L, 8), tick);
                }

                for (int i = 0; i < summary.AirResult.CasStrikes + summary.AirResult.SiteStrikes; i++)
                {
                    VfxBudget.TrySpawn(new VfxSpawnRequest(VfxCategory.CriticalImpact, 400L, 10), tick);
                }
            }

            if (summary.NavalResult != null)
            {
                for (int i = 0; i < summary.NavalResult.NgfsShots + summary.NavalResult.GunShots; i++)
                {
                    VfxBudget.TrySpawn(new VfxSpawnRequest(VfxCategory.CriticalImpact, 600L, 10), tick);
                }

                for (int i = 0; i < summary.NavalResult.SamShots; i++)
                {
                    VfxBudget.TrySpawn(new VfxSpawnRequest(VfxCategory.AaIntercept, 600L, 8), tick);
                }
            }
        }

        private UnitControlLease GetOrCreateLease(uint unitId)
        {
            if (!_leases.TryGetValue(unitId, out var lease))
            {
                lease = new UnitControlLease { UnitId = unitId };
                _leases[unitId] = lease;
            }

            return lease;
        }

        private static void ValidateWcon(WeaponsControlOrder order)
        {
            if (order != WeaponsControlOrder.WeaponsFree
                && order != WeaponsControlOrder.WeaponsTight
                && order != WeaponsControlOrder.WeaponsHold)
            {
                throw new ArgumentOutOfRangeException(nameof(order), "Invalid WeaponsControlOrder: " + order);
            }
        }

        private static void ValidateAuthorityTier(InputAuthorityTier tier)
        {
            if (tier != InputAuthorityTier.AiDoctrine
                && tier != InputAuthorityTier.CommanderOrder
                && tier != InputAuthorityTier.PlayerRts
                && tier != InputAuthorityTier.PlayerDirect)
            {
                throw new ArgumentOutOfRangeException(nameof(tier), "Invalid InputAuthorityTier: " + tier);
            }
        }
    }
}
