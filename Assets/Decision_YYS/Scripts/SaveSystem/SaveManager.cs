using UnityEngine;

using System.Linq;

public class SaveManager
{
    internal const string CoastEndingPhase = "coast-ending";
    private const int StartingAbilityCoinsPerType = 5;
    private const int MinimumStartingIntelligenceCoins = 5;
    private readonly ProfileData profile;
    private GameProgress cachedProgress;

    public int CurrentRun => profile.currentRun;

    // New runs already have a Progress file before the player reaches the journey.
    public bool HasJourneyCheckpoint =>
        HasSaveData("Progress") &&
        (LoadPlayerPosition().HasValue ||
         cachedProgress.chapterIndex > 0 || cachedProgress.episodeIndex > 0 || cachedProgress.storyIndex > 0 ||
         !string.IsNullOrEmpty(cachedProgress.interactionPhase) ||
         cachedProgress.finalBattlePending ||
         cachedProgress.guideProgress?.mineChapter?.initialized == true ||
         cachedProgress.guideProgress?.runIntroLinesSeen > 0);

    public SaveManager()
    {
        // 프로필의 현재 회차를 기준으로 진행도와 능력치의 저장 폴더를 고정합니다.
        profile = SaveIOService.Instance.LoadOrCreateProfile();
        var savedProgress = SaveIOService.Instance.LoadRunData<GameProgress>(CurrentRun, "Progress");
        cachedProgress = savedProgress ?? new GameProgress();
        bool newGame = savedProgress == null && !SaveIOService.Instance.RunDataExists(CurrentRun, "Stats");
        EnsureRunSeed(persist: !newGame);
        if (newGame)
        {
            var startingStats = SetStartingBalances(cachedProgress);
            SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
            SaveIOService.Instance.SaveRunData(CurrentRun, "Stats", startingStats);
        }
    }

    public int RunSeed => EnsureRunSeed();

    private int EnsureRunSeed(bool persist = true)
    {
        if (cachedProgress.runSeed != 0)
            return cachedProgress.runSeed;

        byte[] bytes = System.Guid.NewGuid().ToByteArray();
        cachedProgress.runSeed = System.Math.Max(1, System.BitConverter.ToInt32(bytes, 0) & int.MaxValue);
        if (persist) SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
        return cachedProgress.runSeed;
    }

    /// <summary>
    /// 현재 스토리 진행도를 저장합니다.
    /// </summary>
    /// <param name="chapterIndex">챕터 인덱스. 예: Initial, Chapter_1, Chapter_2</param>
    /// <param name="episodeIndex">챕터 내부 에피소드 인덱스.</param>
    /// <param name="storyIndex">에피소드 내부 지문 인덱스.</param>
    public void SaveProgress(int chapterIndex, int episodeIndex, int storyIndex)
    {
        SetChapterIndex(chapterIndex);
        cachedProgress.episodeIndex = episodeIndex;
        cachedProgress.storyIndex = storyIndex;

        SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
        Debug.Log($"[Save] Progress Saved: Ch {chapterIndex}, Ep {episodeIndex}, St {storyIndex}");
    }

    public void SaveStats(int[] statsArray)
    {
        if (cachedProgress.guideProgress?.committedStats != null)
        {
            cachedProgress.guideProgress.committedStats = (int[])statsArray.Clone();
            SaveIOService.Instance.SaveRunCheckpoint(CurrentRun, "Progress", cachedProgress);
        }
        PlayerStats stats = new PlayerStats
        {
            stats = statsArray
        };
        SaveIOService.Instance.SaveRunData(CurrentRun, "Stats", stats);
    }

    public void SaveProgressAndPlayerPosition(
        int chapterIndex,
        int episodeIndex,
        int storyIndex,
        Vector3 position,
        Quaternion rotation)
    {
        // 지문 인덱스와 목표 위치는 같은 체크포인트이므로 한 번의 파일 쓰기로 저장합니다.
        SetChapterIndex(chapterIndex);
        cachedProgress.episodeIndex = episodeIndex;
        cachedProgress.storyIndex = storyIndex;
        cachedProgress.currentPosition = new[] { position.x, position.y, position.z };
        cachedProgress.currentRotation = new[] { rotation.x, rotation.y, rotation.z, rotation.w };

        SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
        Debug.Log(
            $"[Save] Checkpoint Saved: Ch {chapterIndex}, Ep {episodeIndex}, " +
            $"St {storyIndex}, Z {position.z}");
    }

    public Vector3? LoadPlayerPosition()
    {
        float[] position = cachedProgress.currentPosition;
        if (position == null || position.Length < 3)
            return null;

        for (int i = 0; i < 3; i++)
        {
            if (float.IsNaN(position[i]) || float.IsInfinity(position[i]))
                return null;
        }

        return new Vector3(position[0], position[1], position[2]);
    }

    public Quaternion? LoadPlayerRotation()
    {
        float[] rotation = cachedProgress.currentRotation;
        if (rotation == null || rotation.Length < 4)
            return null;

        for (int i = 0; i < 4; i++)
        {
            if (float.IsNaN(rotation[i]) || float.IsInfinity(rotation[i]))
                return null;
        }

        Quaternion value = new Quaternion(rotation[0], rotation[1], rotation[2], rotation[3]);
        return Quaternion.Dot(value, value) > 0.0001f ? Quaternion.Normalize(value) : null;
    }

    public void ClearPlayerPosition()
    {
        cachedProgress.currentPosition = null;
        cachedProgress.currentRotation = null;
    }

    public void SaveEncounterProgress(
        int chapterIndex,
        int episodeIndex,
        Vector3 playerPosition,
        Quaternion playerRotation,
        string phase,
        string activePlaceId,
        int activeCardIndex,
        System.Collections.Generic.IEnumerable<string> resolvedPlaceIds,
        string activeStoryPath = null)
    {
        // 실제 플레이어 좌표와 배치물 진행도를 한 번에 기록합니다.
        SetChapterIndex(chapterIndex);
        cachedProgress.episodeIndex = episodeIndex;
        cachedProgress.currentPosition = new[] { playerPosition.x, playerPosition.y, playerPosition.z };
        cachedProgress.currentRotation = new[]
        {
            playerRotation.x, playerRotation.y, playerRotation.z, playerRotation.w
        };
        cachedProgress.interactionPhase = phase;
        cachedProgress.activePlaceId = activePlaceId;
        cachedProgress.activeCardIndex = activeCardIndex;
        cachedProgress.activeStoryPath = activeStoryPath;
        cachedProgress.resolvedPlaceIds = new System.Collections.Generic.List<string>(resolvedPlaceIds);
        SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
    }

    public int[] LoadRemainingCoins()
    {
        if (cachedProgress.remainingCoins == null || cachedProgress.remainingCoins.Length != 4)
            cachedProgress.remainingCoins = new[]
            {
                Constants.StartingCoinsPerType, Constants.StartingCoinsPerType,
                Constants.StartingCoinsPerType, Constants.StartingCoinsPerType
            };

        return (int[])cachedProgress.remainingCoins.Clone();
    }

    public void SaveRemainingCoins(int[] remainingCoins)
    {
        if (remainingCoins == null || remainingCoins.Length != 4)
            return;

        cachedProgress.remainingCoins = (int[])remainingCoins.Clone();
        SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
    }

    public System.Collections.Generic.List<string> LoadStoredItemIds()
    {
        return LoadInventoryState().storedItemIds;
    }

    public InventoryState LoadInventoryState()
    {
        if (cachedProgress.inventoryStateVersion < 1)
        {
            var candidate = JsonUtility.FromJson<GameProgress>(JsonUtility.ToJson(cachedProgress));
            candidate.storedItemIds ??= new System.Collections.Generic.List<string>();
            candidate.worldInventoryItems ??= new System.Collections.Generic.List<WorldInventoryItemState>();
            // Older versions saved removal from the bag but no board item. Recover only recorded,
            // still-owned receipts; an actual return/consumption/loss offsets the receipt.
            var balances = new System.Collections.Generic.Dictionary<string, int>();
            foreach (var record in candidate.storyEvents ?? new System.Collections.Generic.List<StoryEventRecord>())
            {
                if (record == null || string.IsNullOrWhiteSpace(record.itemId) || record.quantity <= 0) continue;
                int sign = record.kind == "item_received" ? 1 :
                    record.kind == "item_returned" || record.kind == "item_consumed" || record.kind == "item_lost" ? -1 : 0;
                balances.TryGetValue(record.itemId, out int balance);
                balances[record.itemId] = balance + sign * record.quantity;
            }
            foreach (var pair in balances)
            {
                int owned = candidate.storedItemIds.FindAll(id => id == pair.Key).Count +
                    candidate.worldInventoryItems.FindAll(item => item != null && item.itemId == pair.Key).Count;
                for (int i = owned; i < pair.Value; i++) candidate.storedItemIds.Add(pair.Key);
            }
            candidate.inventoryStateVersion = 1;
            SaveIOService.Instance.SaveRunCheckpoint(CurrentRun, "Progress", candidate);
            cachedProgress.storedItemIds = candidate.storedItemIds;
            cachedProgress.worldInventoryItems = candidate.worldInventoryItems;
            cachedProgress.inventoryStateVersion = 1;
        }
        return JsonUtility.FromJson<InventoryState>(JsonUtility.ToJson(new InventoryState {
            storedItemIds = cachedProgress.storedItemIds,
            worldItems = cachedProgress.worldInventoryItems
        }));
    }

    public void SaveInventoryState(InventoryState state)
    {
        if (state == null) return;
        var candidate = JsonUtility.FromJson<GameProgress>(JsonUtility.ToJson(cachedProgress));
        var copy = JsonUtility.FromJson<InventoryState>(JsonUtility.ToJson(state));
        candidate.storedItemIds = copy.storedItemIds ?? new System.Collections.Generic.List<string>();
        candidate.worldInventoryItems = copy.worldItems ?? new System.Collections.Generic.List<WorldInventoryItemState>();
        candidate.inventoryStateVersion = 1;
        SaveIOService.Instance.SaveRunCheckpoint(CurrentRun, "Progress", candidate);
        cachedProgress.storedItemIds = candidate.storedItemIds;
        cachedProgress.worldInventoryItems = candidate.worldInventoryItems;
        cachedProgress.inventoryStateVersion = 1;
    }

    public void SaveStoredItemIds(System.Collections.Generic.IReadOnlyList<string> itemIds)
    {
        var state = LoadInventoryState();
        state.storedItemIds = itemIds == null
            ? new System.Collections.Generic.List<string>()
            : new System.Collections.Generic.List<string>(itemIds);
        SaveInventoryState(state);
    }

    public bool HasUnlock(string unlockId)
    {
        return !string.IsNullOrWhiteSpace(unlockId) &&
               cachedProgress.unlockedIds != null &&
               cachedProgress.unlockedIds.Contains(unlockId);
    }

    public bool HasAllUnlocks(System.Collections.Generic.IEnumerable<string> unlockIds)
    {
        if (unlockIds == null) return true;
        foreach (string unlockId in unlockIds)
            if (!string.IsNullOrWhiteSpace(unlockId) && !HasUnlock(unlockId)) return false;
        return true;
    }

    public void ApplyEncounterEffect(
        string effectId,
        System.Collections.Generic.IEnumerable<string> grantsUnlocks,
        string relationshipId,
        int relationshipDelta)
    {
        if (string.IsNullOrWhiteSpace(effectId)) return;
        cachedProgress.appliedEffectIds ??= new System.Collections.Generic.List<string>();
        if (cachedProgress.appliedEffectIds.Contains(effectId)) return;

        cachedProgress.unlockedIds ??= new System.Collections.Generic.List<string>();
        if (grantsUnlocks != null)
        {
            foreach (string unlockId in grantsUnlocks)
                if (!string.IsNullOrWhiteSpace(unlockId) &&
                    !cachedProgress.unlockedIds.Contains(unlockId))
                    cachedProgress.unlockedIds.Add(unlockId);
        }

        if (!string.IsNullOrWhiteSpace(relationshipId) && relationshipDelta != 0)
        {
            cachedProgress.relationships ??= new System.Collections.Generic.List<RelationshipValue>();
            RelationshipValue relationship = cachedProgress.relationships.Find(
                value => value != null && value.id == relationshipId);
            if (relationship == null)
            {
                relationship = new RelationshipValue { id = relationshipId };
                cachedProgress.relationships.Add(relationship);
            }
            relationship.value += relationshipDelta;
        }

        cachedProgress.appliedEffectIds.Add(effectId);
        SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
    }

    public void MarkEncounterCompleted(string placeId)
    {
        if (string.IsNullOrWhiteSpace(placeId)) return;
        ApplyEncounterEffect(
            $"{placeId}:completed",
            new[] { $"event:{placeId}" },
            null,
            0);
    }

    public System.Collections.Generic.List<NarrativeInteractionRule> ApplyNarrativeInteractions(StoryEventRecord choice)
    {
        var applied = new System.Collections.Generic.List<NarrativeInteractionRule>();
        var chapter = NarrativeInteractions.Chapter(choice?.chapterId);
        if (chapter == null) return applied;
        // Stage the exchange and its journal together; a failed write leaves the live state unchanged.
        var candidate = JsonUtility.FromJson<GameProgress>(JsonUtility.ToJson(cachedProgress));
        foreach (var rule in chapter.interactions ?? System.Array.Empty<NarrativeInteractionRule>())
            if (NarrativeInteractions.TryApply(candidate, rule, choice)) applied.Add(rule);
        if (applied.Count == 0) return applied;
        SaveIOService.Instance.SaveRunCheckpoint(CurrentRun, "Progress", candidate);
        cachedProgress.storedItemIds = candidate.storedItemIds;
        cachedProgress.worldInventoryItems = candidate.worldInventoryItems;
        cachedProgress.unlockedIds = candidate.unlockedIds;
        cachedProgress.appliedEffectIds = candidate.appliedEffectIds;
        // DecisionManager holds this list too; keep that reference so its next checkpoint cannot lose events.
        cachedProgress.storyEvents ??= new System.Collections.Generic.List<StoryEventRecord>();
        cachedProgress.storyEvents.Clear(); cachedProgress.storyEvents.AddRange(candidate.storyEvents);
        return applied;
    }

    public void RecordInfluenceProfile(StoryInfluenceProfile profile)
    {
        if (profile == null)
            return;

        if (cachedProgress.influenceHistory == null)
            cachedProgress.influenceHistory = new System.Collections.Generic.List<StoryInfluenceProfile>();

        cachedProgress.influenceHistory.RemoveAll(
            item => item != null && item.chapterIndex == profile.chapterIndex);
        cachedProgress.influenceHistory.Add(profile);
        SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
    }

    public void SaveCompletedEpisode(CompletedEpisodeRecord episode)
    {
        if (episode == null || string.IsNullOrWhiteSpace(episode.scenarioPath))
            return;

        if (cachedProgress.pendingEpisodes == null)
            cachedProgress.pendingEpisodes = new System.Collections.Generic.List<CompletedEpisodeRecord>();

        cachedProgress.pendingEpisodes.RemoveAll(
            item => item != null && item.scenarioPath == episode.scenarioPath);
        cachedProgress.pendingEpisodes.Add(episode);
        SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
    }

    public System.Collections.Generic.List<CompletedEpisodeRecord> LoadPendingEpisodes()
    {
        return cachedProgress.pendingEpisodes ??
            new System.Collections.Generic.List<CompletedEpisodeRecord>();
    }

    public void ClearPendingEpisodes()
    {
        cachedProgress.pendingEpisodes?.Clear();
        SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
    }

    public GameProgress LoadProgress()
    {
        return cachedProgress;
    }

    private void SetChapterIndex(int index)
    {
        var omnibus = SaveIOService.Instance.LoadResourceData<OmnibusData>("Omnibus_01");
        cachedProgress.chapterIndex = index;
        cachedProgress.chapterId = index >= 0 && index < omnibus.chapters.Count ? omnibus.chapters[index].chapterId : null;
    }

    public void EnsureJourneyEntry(OmnibusData omnibus)
    {
        int first = omnibus.FirstPlayableChapterIndex;
        RepairUnstartedRunBalances(first, omnibus.chapters[first].chapterId);
        string id = cachedProgress.chapterId;
        if (string.IsNullOrWhiteSpace(id) && omnibus.legacyChapterIds != null &&
            cachedProgress.chapterIndex >= 0 && cachedProgress.chapterIndex < omnibus.legacyChapterIds.Length)
            id = omnibus.legacyChapterIds[cachedProgress.chapterIndex];
        int mapped = string.IsNullOrWhiteSpace(id) ? cachedProgress.chapterIndex :
            omnibus.chapters.FindIndex(chapter => chapter.chapterId == id);
        if (mapped >= first && mapped < omnibus.PlayableChapterCount)
        {
            if (cachedProgress.chapterIndex != mapped || cachedProgress.chapterId != omnibus.chapters[mapped].chapterId)
            {
                cachedProgress.chapterIndex = mapped;
                cachedProgress.chapterId = omnibus.chapters[mapped].chapterId;
                SaveIOService.Instance.SaveRunCheckpoint(CurrentRun, "Progress", cachedProgress);
            }
            return;
        }
        cachedProgress.chapterIndex = first;
        cachedProgress.chapterId = omnibus.chapters[first].chapterId;
        cachedProgress.episodeIndex = 0;
        cachedProgress.storyIndex = 0;
        cachedProgress.currentPosition = null;
        cachedProgress.currentRotation = null;
        cachedProgress.interactionPhase = null;
        cachedProgress.activePlaceId = null;
        cachedProgress.activeStoryPath = null;
        cachedProgress.activeCardIndex = 0;
        cachedProgress.resolvedPlaceIds.Clear();
        cachedProgress.currentEncounterHistory.Clear();
        cachedProgress.finalBattlePending = false;
        cachedProgress.chapterBossId = null;
        cachedProgress.isCompleted = false;
        cachedProgress.runEndReason = null;
        if (cachedProgress.guideProgress != null)
        {
            cachedProgress.guideProgress.activeDialogue = null;
            cachedProgress.guideProgress.allocating = false;
            cachedProgress.guideProgress.activeEffectId = null;
            cachedProgress.guideProgress.effectStage = 0;
        }
        SaveIOService.Instance.SaveRunCheckpoint(CurrentRun, "Progress", cachedProgress);
    }

    private void RepairUnstartedRunBalances(int firstChapterIndex, string firstChapterId)
    {
        // The old StartNextRun wrote empty Stats and left the original coin reserve untouched.
        // Once a playable checkpoint exists, even zero balances are authoritative.
        var progress = cachedProgress;
        var guide = progress.guideProgress;
        bool atEntry = string.IsNullOrEmpty(progress.chapterId) ? progress.chapterIndex == 0 :
            progress.chapterIndex == firstChapterIndex && progress.chapterId == firstChapterId;
        if (CurrentRun <= 1 || !atEntry || progress.isCompleted || progress.finalBattlePending ||
            progress.episodeIndex != 0 || progress.storyIndex != 0 || progress.storyVisit != 0 ||
            progress.activeCardIndex != 0 || !string.IsNullOrEmpty(progress.interactionPhase) ||
            !string.IsNullOrEmpty(progress.activePlaceId) || !string.IsNullOrEmpty(progress.activeStoryPath) ||
            !string.IsNullOrEmpty(progress.runEndReason) || progress.currentPosition is { Length: > 0 } ||
            progress.currentRotation is { Length: > 0 } || progress.storyEvents?.Count > 0 ||
            progress.resolvedPlaceIds?.Count > 0 || progress.appliedEffectIds?.Count > 0 ||
            progress.currentEncounterHistory?.Count > 0 || progress.pendingEpisodes?.Count > 0 ||
            guide?.committedStats is { Length: > 0 } || guide?.runHistory?.Count > 0 ||
            guide?.mineChapter?.initialized == true || guide?.authoredMine?.contentVersion > 0 || guide?.allocating == true ||
            progress.remainingCoins?.Length != 4 || !progress.remainingCoins.All(value => value == Constants.StartingCoinsPerType) ||
            !SaveIOService.Instance.RunDataExists(CurrentRun, "Stats"))
            return;

        var stats = SaveIOService.Instance.LoadRunData<PlayerStats>(CurrentRun, "Stats");
        if (stats == null || stats.stats is { Length: > 0 }) return;

        var startingStats = SetStartingBalances(progress, randomize: false);
        SaveIOService.Instance.SaveRunCheckpoint(CurrentRun, "Progress", progress);
        SaveIOService.Instance.SaveRunData(CurrentRun, "Stats", startingStats);
    }

    private static PlayerStats SetStartingBalances(GameProgress progress, bool randomize = true)
    {
        int[] balances = Enumerable.Repeat(StartingAbilityCoinsPerType, 4).ToArray();
        if (randomize)
        {
            const int minimum = 1, maximum = 10, total = 20, intelligenceIndex = 2;
            var random = new System.Random(progress.runSeed);
            // Rejecting other totals gives every valid four-ability allocation the same chance.
            do
            {
                for (int i = 0; i < balances.Length; i++)
                    balances[i] = random.Next(i == intelligenceIndex ? MinimumStartingIntelligenceCoins : minimum, maximum + 1);
            }
            while (balances.Sum() != total);
        }
        progress.remainingCoins = (int[])balances.Clone();
        progress.guideProgress ??= new GuideProgress();
        progress.guideProgress.committedStats = (int[])balances.Clone();
        return new PlayerStats { stats = balances };
    }

    public PlayerStats LoadStats()
    {
        if (cachedProgress.guideProgress?.committedStats?.Length == 4)
            return new PlayerStats { stats = (int[])cachedProgress.guideProgress.committedStats.Clone() };
        if (SaveIOService.Instance.RunDataExists(CurrentRun, "Stats"))
        {
            return SaveIOService.Instance.LoadRunData<PlayerStats>(CurrentRun, "Stats");
        }
        return null;
    }

    public void SaveStoryCheckpoint(GuideProgress guide, System.Collections.Generic.List<StoryEventRecord> events,
        System.Collections.Generic.List<PlayedEncounterCardRecord> history, int[] coins, int visit,
        string endReason = null)
    {
        cachedProgress.guideProgress = guide;
        cachedProgress.storyEvents = events;
        cachedProgress.currentEncounterHistory = new System.Collections.Generic.List<PlayedEncounterCardRecord>(history);
        cachedProgress.remainingCoins = (int[])coins.Clone();
        cachedProgress.storyVisit = visit;
        if (endReason != null) cachedProgress.runEndReason = endReason;
        SaveIOService.Instance.SaveRunCheckpoint(CurrentRun, "Progress", cachedProgress);
    }

    public bool HasSaveData(string key)
    {
        return SaveIOService.Instance.RunDataExists(CurrentRun, key);
    }

    /// <summary>
    /// 현재 회차를 완료 상태로 저장합니다. 여러 번 호출되어도 회차 번호는 증가하지 않습니다.
    /// </summary>
    public void CompleteCurrentRun()
    {
        if (cachedProgress.isCompleted)
            return;

        cachedProgress.isCompleted = true;
        SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
        Debug.Log($"[Save] {CurrentRun}회차 완료 상태 저장");
    }

    public void BeginFinalBattle(int stage, string chapterBossId = null)
    {
        if (cachedProgress.isCompleted) throw new System.InvalidOperationException("완료된 회차에서 새 전투를 시작할 수 없습니다.");
        cachedProgress.finalBattlePending = true;
        cachedProgress.finalBattleStage = System.Math.Max(1, stage);
        cachedProgress.chapterBossId = chapterBossId;
        cachedProgress.interactionPhase = "battle";
        SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
    }

    public bool TryContinueAfterChapterBoss(OmnibusData omnibus, bool showCoastEnding = false)
    {
        if (!cachedProgress.finalBattlePending || cachedProgress.isCompleted ||
            string.IsNullOrEmpty(cachedProgress.chapterBossId) || omnibus?.chapters == null) return false;
        int completed = omnibus.chapters.FindIndex(chapter => chapter.chapterId == cachedProgress.chapterBossId);
        if (completed < 0 || cachedProgress.chapterId != cachedProgress.chapterBossId ||
            completed + 1 >= omnibus.PlayableChapterCount) return false;

        var next = JsonUtility.FromJson<GameProgress>(JsonUtility.ToJson(cachedProgress));
        AddDefeatedTaxBoss(next, cachedProgress.chapterBossId);
        next.chapterIndex = completed + 1;
        next.chapterId = omnibus.chapters[next.chapterIndex].chapterId;
        next.episodeIndex = 0;
        next.storyIndex = 0;
        next.finalBattlePending = false;
        next.finalBattleWon = true;
        next.chapterBossId = null;
        next.runEndReason = null;
        next.interactionPhase = showCoastEnding && next.chapterId == "Chapter_Coast" ? CoastEndingPhase : null;
        if (next.interactionPhase == CoastEndingPhase)
        {
            next.currentPosition = null;
            next.currentRotation = null;
        }
        next.activeStoryPath = null;
        next.activePlaceId = null;
        next.activeCardIndex = 0;
        next.resolvedPlaceIds.Clear();
        next.currentEncounterHistory.Clear();
        next.pendingEpisodes.Clear();
        SaveIOService.Instance.SaveRunCheckpoint(CurrentRun, "Progress", next);
        cachedProgress = next;
        return true;
    }

    public void RecordFinalBattleOutcome(bool won)
    {
        if (!cachedProgress.finalBattlePending) throw new System.InvalidOperationException("진행 중인 최종 전투가 없습니다.");
        cachedProgress.finalBattleWon = won;
        if (won) AddDefeatedTaxBoss(cachedProgress, cachedProgress.chapterBossId);
        cachedProgress.runEndReason = won ? "3D 전투 보스 처치" : "3D 전투에서 사망";
        SaveIOService.Instance.SaveRunData(CurrentRun, "Progress", cachedProgress);
    }

    public bool RecordTaxBossDefeat(string bossId)
    {
        var next = JsonUtility.FromJson<GameProgress>(JsonUtility.ToJson(cachedProgress));
        if (!AddDefeatedTaxBoss(next, bossId)) return false;
        SaveIOService.Instance.SaveRunCheckpoint(CurrentRun, "Progress", next);
        cachedProgress.defeatedTaxBossIds = next.defeatedTaxBossIds;
        return true;
    }

    private static bool AddDefeatedTaxBoss(GameProgress progress, string bossId)
    {
        if (string.IsNullOrWhiteSpace(bossId)) return false;
        progress.defeatedTaxBossIds ??= new System.Collections.Generic.List<string>();
        if (progress.defeatedTaxBossIds.Contains(bossId)) return false;
        progress.defeatedTaxBossIds.Add(bossId);
        return true;
    }

    /// <summary>
    /// 기존 회차를 보존하고 다음 회차의 빈 진행도를 만든 뒤 활성 회차를 변경합니다.
    /// 실제 씬 재시작은 이 메서드를 호출하는 화면 흐름에서 담당합니다.
    /// </summary>
    public int StartNextRun()
    {
        // Death restarts the journey, while owned items and discoveries survive.
        // Load first so legacy outside-item recovery is completed before copying ownership.
        InventoryState inventory = LoadInventoryState();
        CompleteCurrentRun();

        int nextRun = CurrentRun + 1;
        GameProgress nextProgress = new GameProgress
        {
            storedItemIds = inventory.storedItemIds,
            worldInventoryItems = inventory.worldItems,
            inventoryStateVersion = 1,
            unlockedIds = (cachedProgress.unlockedIds ?? new System.Collections.Generic.List<string>()).FindAll(id=>
                !string.IsNullOrEmpty(id) && !id.StartsWith("event:",System.StringComparison.Ordinal)),
            runSeed = System.Math.Max(
                1,
                System.BitConverter.ToInt32(System.Guid.NewGuid().ToByteArray(), 0) & int.MaxValue)
        };

        // 다음 회차 파일을 먼저 만든 뒤 Profile을 갱신하여 불완전한 회차를 가리키지 않게 합니다.
        var startingStats = SetStartingBalances(nextProgress);
        SaveIOService.Instance.SaveRunData(nextRun, "Progress", nextProgress);
        SaveIOService.Instance.SaveRunData(nextRun, "Stats", startingStats);
        profile.currentRun = nextRun;
        SaveIOService.Instance.SaveProfile(profile);
        cachedProgress = nextProgress;

        Debug.Log($"[Save] {nextRun}회차 저장 데이터 생성 및 활성화 완료");
        return nextRun;
    }
}
