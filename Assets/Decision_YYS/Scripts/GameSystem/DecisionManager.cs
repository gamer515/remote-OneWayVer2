using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using JourneyMapKit;
using static Constants;

/// <summary>
/// DecisionScene의 입력, 스토리, 이동, 저장 및 전환 흐름을 조율합니다.
/// 세부 계산과 Unity 표현은 각 전용 컨트롤러에 위임합니다.
/// </summary>
public partial class DecisionManager : MonoBehaviour
{
    private StoryState currentState;

    private DecisionSession session;
    private bool finalBattleRequested;
    private Action finalBattleTransition;
    private DecisionSaveService saveService;
    private ChapterFlowController chapterFlowController;
    private DecisionPresentationController presentationController;
    private GameProgress loadedProgress;
    private readonly SceneTransitionService sceneTransitionService = new SceneTransitionService();
    private DecisionRunCompletionService runCompletionService;
    private bool addedYellowInputFallback;
    private bool addedGearInputFallback;
    [SerializeField, HideInInspector] private AnimationClip guideKneelClip;
    private GuideProgress guideProgress;
    private List<StoryEventRecord> storyEvents;
    private int storyVisit;
    private bool restoringStoryCard;
    private OmnibusData currentOmnibus => session?.Omnibus;
    private int chapterIndex
    {
        get => session.ChapterIndex;
        set => session.ChapterIndex = value;
    }
    private int episodeIndex
    {
        get => session.EpisodeIndex;
        set => session.EpisodeIndex = value;
    }
    private int storyIndex
    {
        get => session.StoryIndex;
        set => session.StoryIndex = value;
    }
    private string currentScenarioPath
    {
        get => session.ScenarioPath;
        set => session.ScenarioPath = value;
    }
    private List<Dialogue> playedHistory => session.PlayedHistory;
    [Header("View & Control Settings")]
    [SerializeField] private JourneyBoardInput journeyBoardInput;
    [SerializeField] private UiController uiController;
    [SerializeField] private StoryRelayManager relayManager;
    [SerializeField] private EnvController envController;
    [SerializeField] private RoadViewCameraController roadViewCameraController;
    [SerializeField] private BettingButtonController bettingButtonController;
    [SerializeField] private CoinDropController coinDropController;
    [Tooltip("코인통 왼쪽부터 Blue, Red, Yellow, Teal 순서의 Journey 코인 프리팹입니다.")]
    [SerializeField] private GameObject[] journeyCoinPrefabs;
    [SerializeField] private Collider journeyCoinRamp;
    [SerializeField] private BoxCollider journeyStudyGrid;
    [SerializeField] private TutorialMiniGameController tutorialMiniGames;
    [SerializeField] private DuelMiniGameBridge duelMiniGame;
    private JourneyCoinSupplyController journeyCoinSupply;
    private BoxCollider StudyGrid => journeyStudyGrid;
    [Header("Player Movement")]
    [Tooltip("NPC와 대화할 때 플레이어가 실제로 걸어가서 멈추는 거리입니다.")]
    [SerializeField, Range(0.5f, 10f)] private float encounterStopDistance = 2f;
    private DecisionPlayerController playerController;

    [SerializeField] private StatContainer statContainer;

    private void Awake()
    {
        presentationController = new DecisionPresentationController(uiController);

        // 프리팹에 포함된 버튼 입력기를 자동으로 연결하되 Inspector 지정도 허용합니다.
        if (bettingButtonController == null)
            bettingButtonController = FindFirstObjectByType<BettingButtonController>();
        if (journeyBoardInput == null)
            journeyBoardInput = FindFirstObjectByType<JourneyBoardInput>();
        if (coinDropController == null)
            coinDropController = FindFirstObjectByType<CoinDropController>();
        if (tutorialMiniGames == null)
            tutorialMiniGames = FindFirstObjectByType<TutorialMiniGameController>();
        if (duelMiniGame == null)
            duelMiniGame = FindFirstObjectByType<DuelMiniGameBridge>();
    }

    private void OnEnable()
    {
        if (uiController != null) uiController.OnPlayerViewChanged += OnNpcPaymentViewChanged;
        if (uiController != null) uiController.OnPlayerViewChanged += OnTaxCollectionViewChanged;
        if (statContainer != null)
        {
            statContainer.OnTargetStatReached += HandleTargetStatReached;
        }

        if (journeyBoardInput != null)
        {
            EnsureJourneyInputBindings();
        }
        else if (bettingButtonController != null)
        {
            bettingButtonController.YellowPressed += HandleScreenClicked;
        }
    }

    private void OnDisable()
    {
        npcBoardPaymentCost = null;
        resumeNpcPaymentAfterTax = null;
        if (uiController != null) uiController.OnPlayerViewChanged -= OnNpcPaymentViewChanged;
        if (uiController != null) uiController.OnPlayerViewChanged -= OnTaxCollectionViewChanged;
        StopTaxCollection();
        StopNpcPaymentPresentation();
        StopNpcRewardPresentation();
        journeyCoinSupply?.ClearBoardPayment();
        StopChapterSky();
        RestoreGuideKneel();
        if (statContainer != null)
        {
            statContainer.OnTargetStatReached -= HandleTargetStatReached;
        }

        if (journeyBoardInput != null)
        {
            if (addedYellowInputFallback)
                journeyBoardInput.onYellowPressed.RemoveListener(OnJourneyYellowPressed);
            if (addedGearInputFallback)
                journeyBoardInput.onGearSelected.RemoveListener(OnJourneyGearSelected);
            addedYellowInputFallback = false;
            addedGearInputFallback = false;
        }
        else if (bettingButtonController != null)
        {
            bettingButtonController.YellowPressed -= HandleScreenClicked;
        }
    }

    private void Start()
    {
        if (GameManager.Instance.CurrentState != GameState.Main)
            return;

        if (GameManager.Instance.ResumeFinalBattle()) return;

        LocalStoryRuntimeService.TryResumePending();
        Initialize();
    }

    private void Update()
    {
        if (endTaxCollection != null)
        {
            journeyCoinSupply?.CancelCoinSelection();
            if (collectorCollectionView == null || !collectorCollectionView.isActiveAndEnabled)
                FinishTaxCollectionPresentation();
            return;
        }
        if (activeRunIntro != null) return;
        TickMineChapter();
        TickLearning();
        if (uiController?.IsReadingOpen == true)
        {
            journeyCoinSupply?.CancelCoinSelection();
            return;
        }
        if (uiController?.IsComboGuideInputBlocked == true)
            journeyCoinSupply?.CancelCoinSelection();
        if (uiController?.IsComboGuideInputBlocked != true)
        {
            if (journeyCoinSupply?.HasBoardPayment == true)
            {
                journeyCoinSupply.HandleBoardPaymentInput(FinishBoardPayment, CancelBoardPayment);
                return;
            }
            if (guideProgress?.allocating == true)
            {
                HandleGuideAllocationInput();
                return;
            }
            if (journeyCoinSupply?.CanStageCoins == true)
                journeyCoinSupply.HandleBoardPaymentInput(FinishBoardPayment, CancelBoardPayment);
            else if (currentState != StoryState.MovingToEncounter && currentState != StoryState.Transitioning &&
                currentState != StoryState.Duel && encounterFlow == null)
                journeyCoinSupply?.HandleInput();
        }

        // 이동 명령과 화면 표현은 분리하고, 실제 도착한 프레임에서 이야기 화면을 엽니다.
        if (TryOpenRoadsideEncounter()) return;
        if (encounterFlow != null && currentState == StoryState.MovingToEncounter && mine?.resting != true &&
            playerController != null && playerController.HasReachedTarget())
        {
            CompleteWalkStep();
            return;
        }

    }

    private void Initialize()
    {
        if (!ValidateDependencies())
        {
            enabled = false;
            return;
        }

        DecisionStartData startData = GameManager.Instance.StartGame();

        if (startData?.Session?.Omnibus?.chapters == null ||
            startData.SaveManager == null || startData.Player == null)
        {
            Debug.LogError("DecisionScene 초기 데이터 또는 플레이어를 준비하지 못했습니다.");
            enabled = false;
            return;
        }

        session = startData.Session;
        loadedProgress = startData.SaveManager.LoadProgress();
        newRunEntrance = chapterIndex == 0 && episodeIndex == 0 &&
            !startData.SavedPlayerPosition.HasValue && string.IsNullOrEmpty(loadedProgress.interactionPhase) &&
            loadedProgress.guideProgress?.mineChapter?.initialized != true;
        guideProgress = loadedProgress.guideProgress ?? new GuideProgress();
        guideProgress.completedEffects ??= new List<string>();
        guideProgress.runHistory ??= new List<PlayedEncounterCardRecord>();
        storyEvents = loadedProgress.storyEvents ?? new List<StoryEventRecord>();
        storyVisit = loadedProgress.storyVisit;
        if (loadedProgress.currentEncounterHistory != null)
            session.PlayedEncounterHistory.AddRange(loadedProgress.currentEncounterHistory);
        // Keep existing mine saves on the original layout so their player and patrol positions stay valid.
        var mineProgress = guideProgress.mineChapter ??= new MineChapterProgress();
        if (!mineProgress.initialized) mineProgress.variedRoomLayout = true;
        envController.SetContentRun(session.RunNumber, session.RunSeed, mineProgress.variedRoomLayout);
        bool startAuthoredMine = PrepareAuthoredMineProgress();
        if (!envController.TryValidateAllContent(session.Omnibus, out string contentError))
        {
            Debug.LogError($"전체 콘텐츠 검증 실패: {contentError}", this);
            enabled = false;
            return;
        }
        playerController = new DecisionPlayerController(startData.Player);
        saveService = new DecisionSaveService(startData.SaveManager);
        chapterFlowController = new ChapterFlowController(
            session,
            statContainer,
            relayManager,
            saveService);

        // 중간 챕터 저장에서 시작해도 각 지형의 월드 시작점이 항상 같도록 순서대로 등록합니다.
        if (!RegisterTerrainsThroughCurrentProgress() || !PreloadNextTerrain())
        {
            enabled = false;
            return;
        }

        // Recover invalid legacy/editor coordinates without restarting the story or clearing its history.
        Vector3 activeSegmentOrigin = envController.PlaceRegistry.GetChunkWorldPosition(0);
        Vector3 entryPosition = activeSegmentOrigin;
        entryPosition.z = Mathf.Min(entryPosition.z + 10f, envController.CurrentTerrainEndZ);
        // New journeys must start before the first authored encounter, even when its anchor is close to the entrance.
        foreach (var place in envController.TerrainData.places)
            if (!string.IsNullOrWhiteSpace(place.connectStoryCards))
                entryPosition.z = Mathf.Max(activeSegmentOrigin.z,
                    Mathf.Min(entryPosition.z, envController.PlaceRegistry.GetWorldPosition(place).z - encounterStopDistance));
        foreach (var facility in envController.FacilityMarkers)
            if (facility.IsShop && facility.Position.z >= activeSegmentOrigin.z && facility.Position.z < entryPosition.z + encounterStopDistance)
                entryPosition.z = Mathf.Max(activeSegmentOrigin.z, facility.Position.z - encounterStopDistance);
        Vector3? savedPosition = startAuthoredMine ? null : startData.SavedPlayerPosition;
        bool migratedMineLayout = MigrateMineCorridorCheckpoint(ref savedPosition);
        Vector3 startPosition = DecisionPlayerController.ResolveStartPosition(
            savedPosition, activeSegmentOrigin,
            envController.CurrentTerrainEndZ, entryPosition, out bool recoveredPosition,
            envController.NpcPlacement != null ? envController.NpcPlacement.LateralReach(envController.TerrainOrigin) + encounterStopDistance : 0.5f);
        playerController.Initialize(startPosition, startData.SavedPlayerRotation, envController.TerrainOrigin.x);
        if (recoveredPosition)
        {
            Debug.LogWarning($"[Player] 지형 밖 저장 위치 복구: {startData.SavedPlayerPosition} → {startPosition}. 이야기 진행은 유지합니다.", this);
        }
        if (recoveredPosition || migratedMineLayout && savedPosition.HasValue)
            saveService.SaveProgress(session, startPosition, playerController.CurrentRotation);

        // 실제 시작 위치가 적용된 후 스트리밍과 카메라에 Player를 연결합니다.
        envController.BindPlayer(startData.Player);

        // 새 게임/재회차는 기준 좌표에서 시작하고, 저장 복원은 플레이어 위치로 즉시 스냅합니다.
        bool useInitialCameraPosition =
            chapterIndex == 0 && !startData.SavedPlayerPosition.HasValue;
        roadViewCameraController.Initialize(
            startData.Player.transform,
            useInitialCameraPosition,
            envController);

        if (loadedProgress.interactionPhase == SaveManager.CoastEndingPhase)
        {
            currentState = StoryState.Transitioning;
            SetYellowInputInteractable(false);
            journeyBoardInput?.SetInputEnabled(false);
            bettingButtonController?.SetBettingInteractable(false);
            uiController.ShowWalkingView();
            StartCoroutine(ShowCoastEnding());
            return;
        }

        coinDropController.InitializeInventory(startData.RemainingCoins);
        var dispenser = FindFirstObjectByType<LearningDispenserView>();
        dispenser?.BindStudyGrid(StudyGrid);
        dispenser?.BindTaxScale(taxScaleView);
        taxScaleView?.BindCoinPrefabs(journeyCoinPrefabs);
        if (journeyBoardInput != null)
        {
            journeyCoinSupply = new JourneyCoinSupplyController(
                journeyBoardInput, journeyCoinPrefabs, coinDropController,
                saveService.SaveRemainingCoins);
            journeyCoinSupply.SetBoardGrid(StudyGrid);
            journeyCoinSupply.CoinRamp = journeyCoinRamp;
            journeyCoinSupply.DropRunner = this;
            if (dispenser != null)
            {
                journeyCoinSupply.WhiteBoard = dispenser.WhiteBoard;
                dispenser.BindCoinSupply(journeyCoinSupply);
                journeyCoinSupply.RefillSlot = dispenser.FindRefillSlot;
                journeyCoinSupply.RefillBooks = dispenser.TryRefillBooks;
            }
            if (!journeyCoinSupply.IsReady)
                Debug.LogError("Journey 코인통·경사로·코인 프리팹 참조를 확인하세요.", this);
            journeyCoinSupply.RefreshDisplay();
        }

        if (startData.PlayerStats?.stats != null)
            statContainer.SetStats(startData.PlayerStats.stats);
        else
            statContainer.ResetForEpisode();

        LoadCurrentEpisode();
    }

    private IEnumerator ShowCoastEnding()
    {
        yield return new WaitForSecondsRealtime(5f);
        GameManager.Instance.CompleteCoastEnding();
    }

    private bool ValidateDependencies()
    {
        bool isValid = true;
        isValid &= ValidateReference(journeyBoardInput, nameof(journeyBoardInput));
        isValid &= ValidateReference(uiController, nameof(uiController));
        isValid &= ValidateReference(envController, nameof(envController));
        isValid &= ValidateReference(roadViewCameraController, nameof(roadViewCameraController));
        isValid &= ValidateReference(statContainer, nameof(statContainer));
        if (journeyBoardInput == null)
            isValid &= ValidateReference(bettingButtonController, nameof(bettingButtonController));
        isValid &= ValidateReference(coinDropController, nameof(coinDropController));

        return isValid;
    }

    public void OnJourneyYellowPressed()
    {
        if (!isActiveAndEnabled) return;
        HandleScreenClicked();
    }

    public void OnJourneyGearSelected(int selectedIndex)
    {
        if (!isActiveAndEnabled || uiController?.IsComboGuideInputBlocked == true) return;
        HandleEncounterGearSelection(selectedIndex);
    }

    private void EnsureJourneyInputBindings()
    {
        if (!HasPersistentListener(
                journeyBoardInput.onYellowPressed,
                nameof(OnJourneyYellowPressed)))
        {
            journeyBoardInput.onYellowPressed.AddListener(OnJourneyYellowPressed);
            addedYellowInputFallback = true;
            Debug.LogWarning(
                "JourneyBoardInput의 노란 버튼 Inspector 참조가 없어 런타임 방편책을 사용합니다.",
                this);
        }

        if (!HasPersistentListener(
                journeyBoardInput.onGearSelected,
                nameof(OnJourneyGearSelected)))
        {
            journeyBoardInput.onGearSelected.AddListener(OnJourneyGearSelected);
            addedGearInputFallback = true;
            Debug.LogWarning(
                "JourneyBoardInput의 기어 Inspector 참조가 없어 런타임 방편책을 사용합니다.",
                this);
        }
    }

    private bool HasPersistentListener(UnityEngine.Events.UnityEventBase unityEvent, string methodName)
    {
        for (int i = 0; i < unityEvent.GetPersistentEventCount(); i++)
        {
            if (unityEvent.GetPersistentTarget(i) == this &&
                unityEvent.GetPersistentMethodName(i) == methodName &&
                unityEvent.GetPersistentListenerState(i) !=
                    UnityEngine.Events.UnityEventCallState.Off)
                return true;
        }

        return false;
    }

private void SetYellowInputInteractable(bool interactable)
    {
        if (journeyBoardInput != null)
            journeyBoardInput.SetYellowInteractable(interactable);
        else
            bettingButtonController?.SetYellowInteractable(interactable);
    }

    private void ResetGearSelection()
    {
        journeyBoardInput?.ResetSelection();
    }

    private bool RegisterTerrainsThroughCurrentProgress()
    {
        if (currentOmnibus?.chapters == null) return false;

        int lastChapterIndex = Mathf.Min(chapterIndex, currentOmnibus.PlayableChapterCount - 1);
        for (int currentChapterIndex = currentOmnibus.FirstPlayableChapterIndex;
             currentChapterIndex <= lastChapterIndex;
             currentChapterIndex++)
        {
            var chapter = currentOmnibus.chapters[currentChapterIndex];
            if (chapter?.episodeIds == null) return false;

            int episodeCount = currentChapterIndex < chapterIndex
                ? chapter.episodeIds.Count
                : Mathf.Min(episodeIndex + 1, chapter.episodeIds.Count);

            for (int currentEpisodeIndex = 0;
                 currentEpisodeIndex < episodeCount;
                 currentEpisodeIndex++)
            {
                if (!envController.RegisterTerrain(
                    chapter.chapterId,
                    chapter.episodeIds[currentEpisodeIndex]))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private bool PreloadNextTerrain()
    {
        var chapter = currentOmnibus.chapters[chapterIndex];
        return episodeIndex + 1 >= chapter.episodeIds.Count ||
            envController.PreloadTerrain(chapter.chapterId, chapter.episodeIds[episodeIndex + 1]);
    }

    private bool ValidateReference(UnityEngine.Object reference, string fieldName)
    {
        if (reference != null)
            return true;

        Debug.LogError($"DecisionManager 필수 참조 누락: {fieldName}", this);
        return false;
    }

    private void LoadCurrentEpisode()
    {
        // 진행 상한까지 플레이한 경우도 현재 테스트 회차의 정상 종료로 처리합니다.
        if (currentOmnibus != null && currentOmnibus.IsProgressionLimited &&
            chapterIndex >= currentOmnibus.PlayableChapterCount)
        {
            EnterFinalBattle($"{currentOmnibus.lastPlayableChapterId}까지 진행 완료");
            return;
        }

        if (currentOmnibus?.chapters == null ||
            chapterIndex < 0 || chapterIndex >= currentOmnibus.chapters.Count)
        {
            EnterFinalBattle("마지막 에피소드 완료");
            return;
        }

        var mainStory = currentOmnibus.chapters[chapterIndex];

        if (mainStory?.episodeIds == null || mainStory.episodeIds.Count == 0)
        {
            Debug.LogError($"챕터 {chapterIndex}에 에피소드가 없습니다.");
            currentState = StoryState.Transitioning;
            return;
        }

        if (episodeIndex < 0)
            episodeIndex = 0;

        if (episodeIndex >= mainStory.episodeIds.Count)
        {
            CompleteChapter();
            return;
        }

        if (string.IsNullOrWhiteSpace(mainStory.chapterId) ||
            string.IsNullOrWhiteSpace(mainStory.episodeIds[episodeIndex]))
        {
            Debug.LogError($"챕터 {chapterIndex}, 에피소드 {episodeIndex}의 경로가 비어 있습니다.");
            currentState = StoryState.Transitioning;
            return;
        }

        // 스탯의 내부 인덱스는 유지하면서 현재 챕터의 네 덕목 이름만 UI에 반영합니다.
        statContainer.SetChapterStatNames(mainStory.chapterId);
        coinDropController.SetChapterMaterials(mainStory.chapterId);

        // 새 지형은 기존 지형을 지우지 않고 마지막 전역 청크 뒤에 이어 붙입니다.
        if (!envController.RegisterTerrain(
            mainStory.chapterId,
            mainStory.episodeIds[episodeIndex]))
        {
            currentState = StoryState.Transitioning;
            return;
        }

        currentScenarioPath = mainStory.chapterId + "/" + mainStory.episodeIds[episodeIndex];
        MainMenuSoundManager.Instance?.SetDecisionChapter(mainStory.chapterId);
        PreloadNextTerrain();
        InitializeMineChapter();
        InitializeLearning();
        StartEncounterEpisode();
    }

    private void PrepareRunTransition(string reason)
    {
        if (session != null && saveService != null)
        {
            SaveGuideCheckpoint(reason);
        }
        currentState = StoryState.Transitioning;
        encounterFlow = null;
        SetYellowInputInteractable(false);
        presentationController?.ExitChoice();
        bettingButtonController?.SetBettingInteractable(false);
        journeyBoardInput?.SetInputEnabled(false);
    }

    private void EnterFinalBattle(string reason, int stage = 1, string chapterBossId = null)
    {
        if (finalBattleRequested) return;
        finalBattleRequested = true;
        PrepareRunTransition(reason);
        Debug.Log($"[Story] {session?.RunNumber ?? 1}회차 {reason}. 3D 보스 전투로 이동합니다.", this);
        (finalBattleTransition ?? (() => GameManager.Instance.EnterFinalBattle(stage, chapterBossId)))();
    }

    private void FinishRunAndReturnToMainMenu(string reason)
    {
        PrepareRunTransition(reason);
        if (runCompletionService == null)
            runCompletionService = new DecisionRunCompletionService(
                () => {
                    saveService?.CompleteCurrentRun();
                    try { LocalStoryDialogueQueue.FinalizeRun(SaveIOService.Instance,session.RunNumber); }
                    catch(Exception e) { LocalStoryLog.Write(LocalStoryLogStage.Failed,"회차 종료 감정 저장: "+e.Message,this); }
                },
                () => GameManager.Instance.PrepareNextPlaythrough(),
                () => sceneTransitionService.LoadMainMenuScene());
        Debug.Log($"[Story] {session?.RunNumber ?? 1}회차 {reason}. " +
            "설정된 시작 챕터에서 다음 회차를 준비하고 메인 메뉴로 이동합니다.", this);
        runCompletionService.Complete();
    }

    private void HandleTargetStatReached()
    {
        if (currentState == StoryState.Transitioning || currentState == StoryState.Duel || statContainer == null)
            return;

        // Initial은 성향을 소개하는 구간이므로 임계치 검사 결과를 남기지 않습니다.
        if (chapterIndex == 0) return;

        // Decision 흐름을 먼저 완성하기 위해 전투 전환은 잠시 비활성화하고 로그만 남깁니다.
        Debug.Log(
            $"[DecisionManager] 능력치 임계치 도달. 전투 전환은 현재 비활성화 상태입니다. " +
            $"현재 수치: [{string.Join(", ", statContainer.stats)}]",
            this);
    }

    private void CompleteChapter()
    {
        if (chapterFlowController.CompleteChapter(
            playerController.TargetPosition,
            playerController.CurrentRotation))
            LoadCurrentEpisode();
    }

    private void RecordPlayedStory(Dialogue dialogue)
    {
        if (dialogue == null)
            return;

        if (playedHistory.Count == 0 || playedHistory[playedHistory.Count - 1] != dialogue)
            playedHistory.Add(dialogue);
    }

    private void RecordPlayedEncounterStory(
        Dialogue dialogue,
        string placeId,
        string encounterPath,
        int cardIndex)
    {
        RecordPlayedStory(dialogue);
        if (dialogue == null || string.IsNullOrWhiteSpace(encounterPath))
            return;

        List<PlayedEncounterCardRecord> history = session.PlayedEncounterHistory;
        if (history.Count > 0)
        {
            PlayedEncounterCardRecord last = history[history.Count - 1];
            if (last != null && last.encounterPath == encounterPath && last.placeId == placeId &&
                last.cardIndex == cardIndex && last.card?.authoredLinePath == dialogue.authoredLinePath)
                return;
        }

        var record = new PlayedEncounterCardRecord
        {
            placeId = placeId,
            encounterPath = encounterPath,
            cardIndex = cardIndex,
            card = dialogue
        };
        history.Add(record);
        guideProgress?.runHistory.Add(record);
    }

    private void HandleScreenClicked()
    {
        if (uiController != null && (uiController.IsReadingOpen || uiController.IsComboGuideInputBlocked)) return;
        if (activeRunIntro != null)
        {
            AdvanceRunIntro();
            return;
        }
        HandleEncounterYellowPressed();
    }

    private void RelayCompletedEpisode()
    {
        CompletedEpisodeRecord completedEpisode = new CompletedEpisodeRecord
        {
            scenarioPath = currentScenarioPath,
            storyHistory = new List<Dialogue>(session.PlayedHistory),
            encounterHistory = new List<PlayedEncounterCardRecord>(session.PlayedEncounterHistory),
            finalStats = statContainer.stats,
            remainingCoins = coinDropController.RemainingCoins
        };
        session.CompletedEpisodes.Add(completedEpisode);
        saveService.SaveCompletedEpisode(completedEpisode);

        // 최종 성향은 챕터 종료 시 확정하며, 여기서는 에피소드별 작은 기록만 보관합니다.
        session.PlayedHistory.Clear();
        session.PlayedEncounterHistory.Clear();
    }

    private void FinishCurrentEpisode()
    {
        RelayCompletedEpisode();
        ResetEpisodeResources();
        saveService.SaveCheckpoint(
            session, statContainer.stats,
            playerController.CurrentPosition, playerController.CurrentRotation);
        saveService.SaveRemainingCoins(coinDropController.RemainingCoins);
        LoadCurrentEpisode();
    }

    private void ResetEpisodeResources()
    {
        // 로키에게 배분한 능력과 사용한 체력 코인은 다음 에피소드에서도 유지합니다.
        if (guideProgress?.committedStats == null)
        {
            statContainer.ResetForEpisode();
            coinDropController.ResetInventory();
        }
        journeyCoinSupply?.ResetBoard();
        ResetGearSelection();
        Debug.Log(
            $"[DecisionManager] 새 에피소드 자원 초기화 - " +
            $"능력치 [{string.Join(", ", statContainer.stats)}], " +
            $"코인 [{string.Join(", ", coinDropController.RemainingCoins)}]",
            this);
    }

}
