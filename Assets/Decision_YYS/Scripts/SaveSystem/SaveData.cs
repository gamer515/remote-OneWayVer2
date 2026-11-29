using System.Collections.Generic;

[System.Serializable]
public class ProfileData
{
    // 저장 형식이 바뀔 때 기존 세이브를 변환하기 위한 버전입니다.
    public int schemaVersion = 1;

    // 다음 단계에서 회차 전환 기능이 이 값을 변경합니다.
    public int currentRun = 1;
}

[System.Serializable]
public class GameProgress 
{
    // 같은 회차의 지형·오브젝트 랜덤 배치를 저장 복원할 때 재현하는 기준값입니다.
    public int runSeed;
    public int mineCorridorLayoutVersion;
    public int chapterIndex;
    public string chapterId;
    public int episodeIndex;
    public int storyIndex;
    public float[] currentPosition;
    // 플레이어가 마지막으로 바라보던 방향입니다. 기존 세이브에는 없을 수 있습니다.
    public float[] currentRotation;
    // Initial 배치물 진행도. 기존 storyIndex와 독립적으로 복원합니다.
    public string interactionPhase;
    // 분기 Story의 폴더. 비어 있으면 배치물의 기본 Story를 복원합니다.
    public string activeStoryPath;
    public string activePlaceId;
    public int activeCardIndex;
    public List<string> resolvedPlaceIds = new List<string>();
    // 이벤트 선택 결과로 열린 장소·아이템·이야기의 논리 ID입니다.
    public List<string> unlockedIds = new List<string>();
    public List<RelationshipValue> relationships = new List<RelationshipValue>();
    // 체크포인트 재진입 시 같은 선택 효과가 중복 적용되는 것을 방지합니다.
    public List<string> appliedEffectIds = new List<string>();
    // 현재 에피소드에서 각 능력치별로 남은 코인 재고입니다.
    public int[] remainingCoins =
    {
        Constants.StartingCoinsPerType, Constants.StartingCoinsPerType,
        Constants.StartingCoinsPerType, Constants.StartingCoinsPerType
    };
    // 가방에는 에셋 참조 대신 카탈로그의 itemId만 저장합니다.
    public List<string> storedItemIds = new List<string>();
    public int inventoryStateVersion;
    public List<WorldInventoryItemState> worldInventoryItems = new List<WorldInventoryItemState>();
    // 마지막 챕터까지 끝낸 회차인지 기록해 중단 세이브와 완료 기록을 구분합니다.
    public bool isCompleted;
    // Journey completion enters a battle within this run; only its outcome advances the profile.
    public bool finalBattlePending;
    public int finalBattleStage = 1;
    public string chapterBossId;
    public bool finalBattleWon;
    public List<string> defeatedTaxBossIds = new List<string>();
    public List<StoryInfluenceProfile> influenceHistory = new List<StoryInfluenceProfile>();
    public List<CompletedEpisodeRecord> pendingEpisodes = new List<CompletedEpisodeRecord>();
    public GuideProgress guideProgress = new GuideProgress();
    public List<StoryEventRecord> storyEvents = new List<StoryEventRecord>();
    public List<PlayedEncounterCardRecord> currentEncounterHistory = new List<PlayedEncounterCardRecord>();
    public int storyVisit;
    public string runEndReason;
}

[System.Serializable]
public sealed class WorldInventoryItemState
{
    public string instanceId, itemId;
    public UnityEngine.Vector3 localPosition;
    public UnityEngine.Quaternion localRotation;
}

[System.Serializable]
public sealed class InventoryState
{
    public List<string> storedItemIds = new List<string>();
    public List<WorldInventoryItemState> worldItems = new List<WorldInventoryItemState>();
    public List<string> OwnedItemIds()
    {
        var owned = new List<string>(storedItemIds ?? new List<string>());
        foreach (var item in worldItems ?? new List<WorldInventoryItemState>())
            if (item != null && !string.IsNullOrWhiteSpace(item.itemId)) owned.Add(item.itemId);
        return owned;
    }
}

[System.Serializable]
public class RelationshipValue
{
    public string id;
    public int value;
}

[System.Serializable]
public class PlayerStats
{
    public int[] stats;
}

public enum ContentGenerationStatus
{
    Pending,
    Generating,
    Ready,
    Failed,
    ReviewRequired
}

[System.Serializable]
public class GeneratedEpisodeStatus
{
    public string scenarioPath;
    // JSON을 직접 확인할 때 상태를 알아볼 수 있도록 enum 이름을 문자열로 저장합니다.
    public string status;
    public string errorMessage;
}

[System.Serializable]
public class GeneratedContentManifest
{
    public int sourceRun;
    public int targetRun;
    public List<GeneratedEpisodeStatus> episodes = new List<GeneratedEpisodeStatus>();
}
