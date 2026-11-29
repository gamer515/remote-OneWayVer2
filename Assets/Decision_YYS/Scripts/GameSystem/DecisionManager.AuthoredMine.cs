using System;
using System.Collections;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static Constants;

public partial class DecisionManager
{
    private const string PetDelivery = "@pet";
    private const string BossEntry = "@boss";
    private const string BossChoices = "@boss-choices", BossStudy = "@boss-study";
    private const string BossEncounterPath = MineAuthoredStory.Prefix + "Boss";
    private bool IsMineBossEpisode => session?.ScenarioPath == "Chapter_1/Chapter_1_BossPreview";
    [SerializeField] private GameObject storyPetModel;
    private static readonly string[] AuthoredStats = { "힘", "속도", "지능", "매력" };
    private MineAuthoredProgress Authored => guideProgress.authoredMine;

    private bool AuthoredBossUnlocked() =>
        StoryPack.PackMainOrder.All(id => Authored.flags.Contains(id + ":delivered"));

    private bool MigrateMineCorridorCheckpoint(ref Vector3? savedPosition)
    {
        const int singleChunkLayoutVersion = 3;
        var terrain = envController.MineCollectorTerrain;
        int previousVersion = loadedProgress.mineCorridorLayoutVersion;
        if (terrain == null || terrain.Data.authoredMineSectionCount == 0 ||
            previousVersion >= singleChunkLayoutVersion) return false;

        bool originalLength = previousVersion == 0;
        float origin = terrain.Registry.GetChunkWorldPosition(0).z;
        if (savedPosition is Vector3 position)
        {
            position.z = CompactMineZ(terrain, position.z, originalLength);
            savedPosition = position;
        }
        var mineProgress = guideProgress.mineChapter;
        if (mineProgress.taxPatrolActive) MigratePatrol(mineProgress);
        if (mineProgress.collectorPatrols != null)
            foreach (var patrol in mineProgress.collectorPatrols) MigratePatrol(patrol);
        loadedProgress.mineCorridorLayoutVersion = singleChunkLayoutVersion;
        return true;

        void MigratePatrol(MineCollectorProgress patrol)
        {
            patrol.collectorZ = CompactMineZ(terrain, patrol.collectorZ, originalLength);
            if (patrol.collectorPositions != null)
                for (int i = 0; i < patrol.collectorPositions.Length; i++)
                    patrol.collectorPositions[i].z = CompactMineZ(terrain, patrol.collectorPositions[i].z, originalLength);
            patrol.collectorRouteStartZ = origin;
            patrol.collectorRouteEndZ = patrol.collectorEntryZ = terrain.EndZ;
            patrol.collectorChunkIndex = 0;
            patrol.collectorGlobalChunk = terrain.FirstChunk;
            if (!patrol.collectorPending && !patrol.collectorReturning)
            {
                int nextDoor = terrain.Data.places.Count(place =>
                    origin + place.position.z + place.storyLocationDepth.x < patrol.collectorZ) - 1;
                MineCollectorProcession.RebaseInspection(patrol, nextDoor);
            }
        }
    }

    internal static float CompactMineZ(EnvController.RegisteredTerrain terrain, float previousZ, bool originalLength = true)
    {
        float origin = terrain.Registry.GetChunkWorldPosition(0).z;
        float oldLength = (originalLength ? MineAuthoredStory.LegacyMineChunkLength : MineAuthoredStory.CompactMineChunkLength) *
            terrain.Data.authoredMineSectionCount;
        float localZ = previousZ - origin;
        if (localZ < 0f) return previousZ;
        if (localZ >= oldLength) return terrain.EndZ + localZ - oldLength;

        float oldAnchor = 0f, newAnchor = 0f;
        foreach (var place in terrain.Data.places)
        {
            float next = originalLength ? place.originalMineZ : place.previousMineZ;
            if (localZ <= next)
                return origin + Mathf.Lerp(newAnchor, place.position.z, Mathf.InverseLerp(oldAnchor, next, localZ));
            oldAnchor = next;
            newAnchor = place.position.z;
        }
        return origin + Mathf.Lerp(newAnchor, terrain.Data.chunkLength, Mathf.InverseLerp(oldAnchor, oldLength, localZ));
    }
    private bool PrepareAuthoredMineProgress()
    {
        var pack = envController.AuthoredMine;
        var chapter = session.Omnibus.chapters.ElementAtOrDefault(chapterIndex);
        int mineEpisode = chapter?.episodeIds?.FindIndex(id => chapter.chapterId + "/" + id == MineAuthoredStory.Episode) ?? -1;
        if (pack == null || mineEpisode < 0) return false;
        var previous = Authored;
        bool sameMode = previous == null || previous.shortStoryPack == pack.IsShort;
        if (!sameMode)
            foreach (var record in guideProgress.runHistory)
                if (record?.card is Dialogue card && !string.IsNullOrEmpty(card.authoredLinePath) &&
                    string.IsNullOrEmpty(card.authoredStoryPackMode))
                    card.authoredStoryPackMode = MineAuthoredStory.ModeId(previous.shortStoryPack);
        if (pack.IsShort)
        {
            pack.ShortLayoutSeed = previous?.shortStoryPack == true && previous.shortLayoutSeed > 0
                ? previous.shortLayoutSeed
                : session.RunSeed;
            if (previous?.shortStoryPack == true)
                previous.shortLayoutSeed = pack.ShortLayoutSeed.Value;
        }
        if (sameMode && previous?.contentVersion == MineAuthoredStory.PackVersion) return false;

        var delivered = sameMode && previous?.flags != null
            ? pack.PackMainOrder.Select(id => id + ":delivered").Where(previous.flags.Contains).ToList()
            : new System.Collections.Generic.List<string>();
        guideProgress.authoredMine = new MineAuthoredProgress
        {
            contentVersion = MineAuthoredStory.PackVersion,
            shortStoryPack = pack.IsShort,
            shortLayoutSeed = pack.ShortLayoutSeed ?? 0,
            flags = delivered,
            storyPackLastMainResolution = sameMode ? previous?.storyPackLastMainResolution : null
        };
        if (episodeIndex != mineEpisode && AuthoredBossUnlocked()) return false;

        episodeIndex = mineEpisode;
        loadedProgress.resolvedPlaceIds?.RemoveAll(id => !delivered.Contains(id + ":delivered"));
        loadedProgress.activePlaceId = loadedProgress.activeStoryPath = loadedProgress.interactionPhase = null;
        session.PlayedEncounterHistory.Clear();
        var mineProgress = guideProgress.mineChapter;
        mineProgress.collectorRouteVersion = 0;
        mineProgress.collectorRouteStartZ = mineProgress.collectorRouteEndZ = 0;
        mineProgress.taxPatrolActive = mineProgress.collectorReturning = false;
        mineProgress.taxInvoice = null;
        return true;
    }

    private void ShowAuthoredCard(string text, string speaker, string[] options, JToken line = null, string voiceNpcId = null)
    {
        uiController.SetDialogueClue(null, null);
        var previous = activeCards?.MainStory?.ElementAtOrDefault(activeCardIndex);
        bool redraw = line == null && previous?.text == text && previous?.speakerId == speaker;
        if (!redraw && roadsideActor != null && roadsideStep != RoadsideStep.None)
            voiceNpcId = roadsideEncounterId;
        var card = new Dialogue { text = text, speakerId = speaker, options = options, type = options == null ? "Next" : "Choice" };
        if (line?["played_line_path"] != null)
        {
            card.authoredLinePath = (string)line["played_line_path"];
            card.authoredNpcId = (string)line["played_npc_id"];
            card.authoredOriginalText = (string)line["original_text"];
            card.authoredStoryPackMode = MineAuthoredStory.ModeId(StoryPack.IsShort);
            RecordPlayedEncounterStory(card, activePlaceId, activeEncounterPath, Authored.storyPackLine);
        }
        activeCardIndex = 0;
        activeCards = new ScenarioData { MainStory = new System.Collections.Generic.List<Dialogue> { card } };
        currentState = StoryState.Transitioning;
        selectedGearIndex = options == null ? -1 : 0;
        journeyBoardInput?.SetChoiceCount(options?.Length ?? 0, selectedGearIndex);
        presentationController.ShowDialogue(card, redraw ? null : voiceNpcId);
        FrameActiveEncounter(false);
        currentState = options == null ? StoryState.ShowingStory : StoryState.WaitingForChoice;
        if (options != null) RenderEncounterOptions();
        SaveGuideCheckpoint();
        SaveEncounterState("card");
        SetYellowInputInteractable(true);
    }

    private void ApplyAuthoredDelta(int[] delta, bool locationNpcReward = false)
    {
        int[] before = statContainer.stats;
        int[] stats = MineChapterSettings.ApplyDelta(before, delta);
        statContainer.SetStats(stats);
        guideProgress.committedStats = stats;
        SyncAbilityWallet();
        uiController?.ShowCoinGains(before, stats);
        if (locationNpcReward && pendingEncounter.HasValue && pendingEncounter.Value.PlaceId == activePlaceId)
            EnqueueNpcRewardPresentation(before, stats);
    }

    private void AddAuthoredFlags(System.Collections.Generic.IEnumerable<string> flags)
    {
        foreach (string flag in flags)
            if (!Authored.flags.Contains(flag)) Authored.flags.Add(flag);
    }

    private void FinishAuthoredEncounter()
    {
        uiController.SetDialogueClue(null, null);
        Authored.eventId = Authored.nodeId = null;
        FinishEncounterAndResume(showRevisit: false);
    }

    private IEnumerator DeliverAuthoredPet()
    {
        string packMessage = Authored.storyPackResolution != null ?
            (string)PackStory()["pet_on_complete"]?[Authored.storyPackResolution] : null;
        currentState = StoryState.Transitioning;
        SetYellowInputInteractable(false);
        presentationController.ExitChoice();
        presentationController.ShowWalkingView();
        presentationController.ShowPlayerViewControl();
        uiController.SetStoryHeading((string)PackStory()["title"]);
        string nextId = (string)StoryPack.PackPetRoute(Authored.eventId)?["to_story_id"];
        string recipient = nextId != null && StoryPack.PackMainOrder.Contains(nextId)
            ? StoryPack.PackName((string)StoryPack.PackIncoming(nextId)?["speaker_id"]) : null;
        uiController.SetStoryNotice(recipient != null ? $"메인 사건 종료 / {recipient}에게 펫 전언 전달 중" :
            "메인 사건 종료 / 펫 전언 전달 중");
        if (!string.IsNullOrEmpty(packMessage)) Debug.Log(packMessage, this);
        playerController.ResetNpcFraming();
        if (storyPetModel != null)
        {
            var actor = FindEncounterActor(activePlaceId, pendingEncounter?.DisplayName);
            Vector3 lane = playerController.CurrentPosition;
            Vector3 start = actor != null ? actor.position : lane + Vector3.right * 2f;
            start.x = Mathf.MoveTowards(start.x, lane.x, .75f);
            start.y = lane.y;
            Vector3 turn = new Vector3(lane.x, lane.y, start.z + 1.5f);
            Vector3 destination = turn + Vector3.forward * 12f;
            var model = Instantiate(storyPetModel, start, Quaternion.identity);
            model.transform.localScale *= .32f;
            float footOffset = -MineAuthoredStory.RenderedBounds(model).min.y * model.transform.lossyScale.y;
            model.transform.position = StoryPetGroundPose(start, footOffset, 0f);
            yield return MoveStoryPet(model.transform, start, turn, .65f, footOffset);
            yield return MoveStoryPet(model.transform, turn, destination, 1.8f, footOffset);
            Destroy(model);
        }
        Authored.storyPackLastMainResolution = Authored.storyPackResolution;
        AddAuthoredFlags(new[] { Authored.eventId + ":delivered" });
        Authored.storyPackFrame = Authored.storyPackLines = Authored.storyPackResolution = null;
        FinishAuthoredEncounter();
    }

    private static IEnumerator MoveStoryPet(Transform pet, Vector3 from, Vector3 to, float duration, float footOffset)
    {
        Vector3 heading = to - from;
        float length = heading.magnitude;
        if (heading.sqrMagnitude > .001f)
            pet.rotation = Quaternion.LookRotation(heading);
        for (float elapsed = 0f; elapsed < duration; elapsed += Time.deltaTime)
        {
            Vector3 point = Vector3.Lerp(from, to, elapsed / duration);
            float distance = length * elapsed / duration;
            pet.position = StoryPetGroundPose(point, footOffset, .04f * Mathf.Abs(Mathf.Sin(distance * 8f)));
            yield return null;
        }
        pet.position = StoryPetGroundPose(to, footOffset, 0f);
    }

    private static Vector3 StoryPetGroundPose(Vector3 point, float footOffset, float stride)
    {
        var probe = point + Vector3.up * .45f;
        if (Physics.Raycast(probe, Vector3.down, out var hit, 1.1f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) && hit.normal.y > .65f)
            point.y = hit.point.y;
        point.y += footOffset + stride;
        return point;
    }

    private void BeginAuthoredBossApproach()
    {
        var boss = envController.FindBossPreview();
        if (boss == null)
        {
            uiController.SetStoryNotice("보스 구역을 불러오는 중입니다. 잠시 후 다시 눌러 주세요.");
            return;
        }
        uiController.SetStoryNotice(null);
        Vector3 stop = boss.EncounterPosition;
        stop.y = playerController.CurrentPosition.y;
        if ((stop - playerController.CurrentPosition).sqrMagnitude <= .01f)
        {
            PresentAuthoredBoss();
            return;
        }

        pendingEncounter = null;
        currentState = StoryState.MovingToEncounter;
        walkingForwardJourney = true;
        SetYellowInputInteractable(false);
        presentationController.ShowWalkingView();
        playerController.MoveAlongPath(new[] { stop }, GetJourneySpeedMultiplier());
        SaveEncounterState("walking");
    }

    private void PresentAuthoredBoss()
    {
        var boss = envController.FindBossPreview();
        if (boss == null) return;
        activePlaceId = null;
        activeEncounterPath = BossEncounterPath;
        boss.FacePlayer(playerController.CurrentPosition);
        playerController.StopAndLookAt(boss.transform.position);
        if (Authored.nodeId == BossStudy)
        {
            PresentPackStudyPause();
            return;
        }

        playerController.FocusNpc(boss.transform, true);
        uiController.SetStoryNotice(null);
        uiController.SetStoryHeading("갱도 보스");
        if (Authored.nodeId == BossChoices)
            ShowAuthoredCard("준비가 됐다면 덤벼라.", "갱도 보스", new[] { "싸우기", "학습하기" }, voiceNpcId: "Chapter_1_Boss");
        else
        {
            Authored.nodeId = BossEntry;
            ShowAuthoredCard("여기까지 왔군. 내 앞을 지나가고 싶다면, 네 힘을 보여 봐라.", "갱도 보스", null,
                voiceNpcId: "Chapter_1_Boss");
        }
    }

    private void AdvanceAuthoredBoss()
    {
        if (finalBattleRequested) return;
        if (Authored.nodeId is BossEntry or BossStudy)
        {
            Authored.nodeId = BossChoices;
            PresentAuthoredBoss();
            return;
        }
        if (Authored.nodeId != BossChoices || currentState != StoryState.WaitingForChoice) return;
        if (selectedGearIndex == 1)
        {
            Authored.bossStudyStartCount = learningStation?.Progress?.successfulStudies ?? 0;
            Authored.nodeId = BossStudy;
            PresentAuthoredBoss();
            return;
        }
        if (selectedGearIndex != 0) return;
        currentState = StoryState.Transitioning;
        uiController.StopDialogueVoice();
        var chapter = currentOmnibus.chapters[chapterIndex];
        RelayCompletedEpisode();
        SaveEncounterState("battle");
        EnterFinalBattle("갱도 보스 구역 진입", chapter.bossStage, chapter.chapterId);
    }
}
