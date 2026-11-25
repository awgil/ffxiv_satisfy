using clib.Extensions;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace Satisfy;

public unsafe record class NPCInfo
{
    public int Index;
    public uint TurninId;
    public string Name;
    public int MaxDeliveries;
    public readonly int[] SupplyIndices;
    public uint AchievementId;
    public uint AchievementStart; // since we don't get any achievement updates while making deliveries, store state 'at the beginning of the week'
    public uint AchievementMax;
    public uint TerritoryId; // where turn-in npc is located (note: we assume crafting vendor is always is the same zone)
    public CraftTurnin? CraftData;

    public int Rank => SatisfactionSupplyManager.Instance()->SatisfactionRanks[Index];
    public int SatisfactionCur => SatisfactionSupplyManager.Instance()->Satisfaction[Index];
    public int SatisfactionMax => Service.LuminaRow<SatisfactionNpc>((uint)Index + 1)!.Value.SatisfactionNpcParams[Rank].SatisfactionRequired;
    public int UsedDeliveries => SatisfactionSupplyManager.Instance()->UsedAllowances[Index];

    public uint[] Requests { get { RefreshRequests(); return _requests; } }
    public bool[] IsBonusOverride { get { RefreshRequests(); return _isBonusOverride; } }
    public bool[] IsBonusEffective { get { RefreshRequests(); return _isBonusEffective; } }
    public uint[] EffectiveRequests { get { RefreshRequests(); return _effectiveRequests; } } // accounts for bonus override
    public uint[] Rewards { get { RefreshRequests(); return _rewards; } }
    public uint[] TurnInItems { get { RefreshRequests(); return _turnInItems; } }
    public GatherData? GatherData { get { RefreshRequests(); return _gatherData; } }
    public FishData? FishData { get { RefreshRequests(); return _fishData; } }

    private uint[] _requests = [];
    private readonly bool[] _isBonusOverride = [false, false, false];
    private readonly bool[] _isBonusEffective = [false, false, false];
    private readonly uint[] _effectiveRequests = [0, 0, 0];
    private readonly uint[] _rewards = [0, 0, 0];
    private readonly uint[] _turnInItems = [0, 0, 0];
    private GatherData? _gatherData;
    private FishData? _fishData;
    private (int Rank, uint Seed, int BonusRow)? _requestsKey;

    public NPCInfo(SatisfactionNpc Row)
    {
        Index = (int)(Row.RowId - 1);
        TurninId = Row.Npc.RowId;
        Name = Row.Npc.Value.Singular.ToString();
        MaxDeliveries = Row.DeliveriesPerWeek;
        SupplyIndices = [.. Row.SatisfactionNpcParams.Select(p => p.SupplyIndex)];
        TerritoryId = Row.Level.Value.Territory.RowId;
        AchievementId = Row.Achievement.RowId;
        CraftData = new((uint)SupplyIndices[1], TurninId, TerritoryId);
    }

    public uint SupplyIndex => (uint)SupplyIndices[Rank];
    public uint AchievementCur => Math.Min(AchievementStart + (uint)UsedDeliveries, AchievementMax);
    public bool IsUnlocked => Service.LuminaRow<SatisfactionNpc>((uint)Index + 1) is { QuestRequired.RowId: var questId } && QuestManager.IsQuestComplete(questId);

    public void InitHardcodedData(uint achievementId, uint territoryId)
    {
        AchievementId = achievementId;
        TerritoryId = territoryId;
        CraftData = new((uint)SupplyIndices[1], TurninId, TerritoryId);
    }

    public int RemainingTurnins(int requestIndex)
    {
        var res = MaxDeliveries - UsedDeliveries;
        if (SatisfactionMax > SatisfactionCur)
        {
            var reward = Service.LuminaRow<SatisfactionSupplyReward>(Rewards[requestIndex])!.Value.SatisfactionHigh;
            res = Math.Min(res, (int)Math.Ceiling((SatisfactionMax - SatisfactionCur) / (float)reward));
        }
        return res;
    }

    private void RefreshRequests()
    {
        var inst = SatisfactionSupplyManager.Instance();
        var rank = Rank;
        var bonusOverrideRow = inst->BonusGuaranteeRowId != 0xFF ? inst->BonusGuaranteeRowId : Calculations.CalculateBonusGuarantee();
        var key = (rank, inst->SupplySeed, bonusOverrideRow);
        if (_requestsKey == key)
            return;
        _requestsKey = key;

        var sheetIndex = (byte)(Index + 1);
        var bonusOverride = bonusOverrideRow >= 0 ? Service.LuminaRow<SatisfactionBonusGuarantee>((uint)bonusOverrideRow) : null;
        var supplyRows = Service.LuminaSheetSubrow<SatisfactionSupply>()!.GetRow(SupplyIndex);
        _requests = rank > 0 ? Calculations.CalculateRequestedItems(SupplyIndex, inst->SupplySeed) : [];
        Array.Fill(_isBonusOverride, false);
        if (rank == 5 && bonusOverride != null)
        {
            _isBonusOverride[0] = bonusOverride.Value.BonusDoH.Contains(sheetIndex);
            _isBonusOverride[1] = bonusOverride.Value.BonusDoL.Contains(sheetIndex);
            _isBonusOverride[2] = bonusOverride.Value.BonusFisher.Contains(sheetIndex);
        }
        for (int i = 0; i < _requests.Length; ++i)
        {
            _effectiveRequests[i] = _requests[i];
            var supply = supplyRows[(int)_requests[i]];
            if (_isBonusOverride[i] && !supply.IsBonus)
            {
                for (ushort j = 0; j < supplyRows.Count; ++j)
                {
                    var supplyOverride = supplyRows[j];
                    if (supplyOverride.Slot == supply.Slot && supplyOverride.IsBonus)
                    {
                        supply = supplyOverride;
                        _effectiveRequests[i] = j;
                        break;
                    }
                }
            }
            _isBonusEffective[i] = _isBonusOverride[i] || supply.IsBonus;
            _rewards[i] = supply.Reward.RowId;
            _turnInItems[i] = supply.Item.RowId;
        }

        if (_gatherData == null || _gatherData.GatherItemId != _turnInItems[1])
            _gatherData = new(_turnInItems[1]);

        if (_fishData == null || _fishData.FishItemId != _turnInItems[2])
            _fishData = new(_turnInItems[2]);
    }
}
