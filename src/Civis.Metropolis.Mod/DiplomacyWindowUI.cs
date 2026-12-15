using System;
using System.Collections.Generic;
using Civis.Metropolis.CoreAdapter;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Wsii.Civis.Core;

namespace Civis.Metropolis.Mod
{
    /// <summary>
    /// Renders the Bilateral Diplomacy scroll list inside the native SGModUIResources window.
    /// Displays every non-player polity's diplomatic state, tile/site count, border friction,
    /// standing, and quick bilateral treaty/war controls.
    /// </summary>
    public sealed class DiplomacyWindowUI
    {
        private readonly RectTransform _listContent;
        private readonly float _rowWidth;
        private readonly Action<string> _onActionCompleted;

        public DiplomacyWindowUI(RectTransform listContent, float rowWidth, Action<string> onActionCompleted)
        {
            _listContent = listContent;
            _rowWidth = rowWidth;
            _onActionCompleted = onActionCompleted;
        }

        public void Rebuild(LivingWorldController controller)
        {
            if (_listContent == null)
            {
                return;
            }

            ClearChildren(_listContent);

            SGModUIResources kit = SGModUIResources._;
            if (kit == null || controller == null || !controller.IsInitialized)
            {
                return;
            }

            CivisWorldState world = controller.World;
            uint playerId = LivingWorldController.PlayerPolityId;
            if (!world.Polities.ContainsKey(playerId))
            {
                return;
            }

            int shown = 0;
            foreach (PolityState polity in world.Polities.Values)
            {
                if (polity.PolityId == playerId)
                {
                    continue;
                }

                shown++;
                uint targetId = polity.PolityId;
                DiplomaticRelationState rel = world.GetOrCreateRelation(playerId, targetId);
                int siteCount = controller.CountSitesForPolity(targetId);

                RectTransform row = SGModUIResources.AddRow(_listContent, 118f);
                kit.CreatePanel(row, 0f, 0f, _rowWidth, 112f, main: false);

                string summary = string.Format(
                    "{0} (#{1})  |  State: {2}  |  Tiles: {3}  Sites: {4}  |  Standing: {5}  Friction: {6}",
                    polity.Name,
                    polity.PolityId,
                    rel.State,
                    polity.OwnedTiles.Count,
                    siteCount,
                    rel.Standing,
                    rel.BorderTensionMilli);

                kit.CreateLabel(row, summary, 14f, 6f, _rowWidth - 28f, 44f, fontSize: 24f, alignment: TextAlignmentOptions.Left, wrap: false);

                float btnY = 54f;
                float btnH = 48f;
                float gap = 10f;
                float btnW = Math.Max(180f, (_rowWidth - 28f - (gap * 3f)) * 0.25f);
                float x = 14f;

                kit.CreateButton(row, "Trade Pact", x, btnY, btnW, btnH, () =>
                {
                    controller.SignTreaty(playerId, targetId, TreatyType.Trade);
                    _onActionCompleted?.Invoke("Signed Trade Pact with " + polity.Name);
                }, fontSize: 22f);
                x += btnW + gap;

                kit.CreateButton(row, "Non-Aggression", x, btnY, btnW, btnH, () =>
                {
                    controller.SignTreaty(playerId, targetId, TreatyType.NonAggression);
                    _onActionCompleted?.Invoke("Signed Non-Aggression Pact with " + polity.Name);
                }, fontSize: 22f);
                x += btnW + gap;

                kit.CreateButton(row, "Force Peace", x, btnY, btnW, btnH, () =>
                {
                    controller.ForcePeace(playerId, targetId);
                    _onActionCompleted?.Invoke("Forced Peace with " + polity.Name);
                }, fontSize: 22f);
                x += btnW + gap;

                kit.CreateButton(row, "Declare War", x, btnY, btnW, btnH, () =>
                {
                    controller.WhisperOfWar(playerId, targetId);
                    _onActionCompleted?.Invoke("Declared War on " + polity.Name);
                }, fontSize: 22f);
            }

            if (shown == 0)
            {
                RectTransform emptyRow = SGModUIResources.AddRow(_listContent, 64f);
                kit.CreateLabel(
                    emptyRow,
                    "No neighboring polities yet. Use Spawn Polity HQ or Spawn Raider Camp above.",
                    14f, 10f, _rowWidth - 28f, 44f,
                    fontSize: 24f);
            }
        }

        private static void ClearChildren(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                UnityEngine.Object.Destroy(parent.GetChild(i).gameObject);
            }
        }
    }
}
