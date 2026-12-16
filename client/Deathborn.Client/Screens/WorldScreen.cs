using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Deathborn.Client.Diagnostics;
using Deathborn.Client.Gameplay;
using Deathborn.Client.Maps;
using Deathborn.Client.Audio;
using Deathborn.Client.Net;
using Deathborn.Client.Platform;
using Deathborn.Client.Ui;
using Deathborn.Client.Rendering;

namespace Deathborn.Client.Screens;

public sealed class WorldScreen : IScreen, IDebugInfoScreen
{
    private readonly ScreenManager _screens;
    private readonly WorldBackgroundRenderer _bg = new();
    private readonly Dictionary<long, PlayerEntity> _players = new();
    private readonly Dictionary<long, WorldNpcEntity> _npcs = new();
    private readonly List<InteractableEntity> _interactables = [];
    private readonly List<IWorldEffect> _effects = [];
    private readonly Hotbar _hotbar = new();
    private readonly ChatSpotlightOverlay _chat = new();
    private readonly MinimapHud _minimap = new();
    private readonly GameWindowManager _windows = new();
    private readonly WorldMapOverlay _worldMap = new();
    private readonly DeathGhostOverlay _deathOverlay = new();
    private readonly ServerDisconnectOverlay _disconnectOverlay = new();
    private readonly BuffTracker _buffTracker = new();
    private readonly BuffBarOverlay _buffBar = new();
    private readonly PlayerStatusHud _statusHud = new();
    private readonly Dictionary<long, float> _hunterMarks = new();
    private readonly DragDropManager _dragDrop = new();
    private readonly PlayerInventory _inventory = new();
    private readonly PlayerSkills _skills = new();
    private readonly PlayerFriends _friends = new();
    private readonly PlayerContextMenuOverlay _playerContextMenu = new();
    private readonly List<PlayerCorpse> _corpses = [];
    private readonly Dictionary<long, PlayerEntity> _deathWatch = new();
    private GhostEntity? _ghost;
    private Vector2 _corpsePosition;
    private bool _ghostMode;
    private bool _ghostModePending;
    private bool _deathPrompt;
    private bool _disconnectMode;
    private readonly HashSet<long> _knownFriendRequests = [];
    private readonly ZoneBannerOverlay _zoneBanner = new();
    private readonly GameNotificationOverlay _notifications = new();
    private readonly WorldFeedbackOverlay _feedback = new();
    private readonly BossTrackerOverlay _bossTracker = new();
    private readonly BossHealthBarOverlay _bossHealthBar = new();
    private readonly HousingDecorateOverlay _housingDecorate = new();
    private readonly BuildingDoorTransition _doorTransition = new();
    private readonly FishingMinigameOverlay _fishing = new();
    private readonly List<HouseState> _houses = [];
    private HousePlotZone? _hoveredDoorHouse;
    private bool _housePlacing;
    private bool _housePlaceAwaitRelease;
    private Vector2 _housePlacePos;
    private bool _housePlaceValid;
    private string _housePlaceReason = "";
    private Vector2? _lastInteractWorldPos;
    private string? _currentZoneId;
    private bool _zonePresenceInitialized;
    private WorldEventState? _lastWorldEvent;

    private Vector2 _camera;
    private Vector2 _moveDir;
    private float _inputAccum;
    private string _status = "Connected. WASD to move. [G] friends. [F6] rain. Right-click players. Enter to chat. Space or click to attack. [E] to interact.";
    private string _interactPrompt = "";
    private InteractableEntity? _focused;
    private InteractableEntity? _hovered;
    private PlayerEntity? _hoveredPlayer;
    private KeyboardState _prevKb;
    private MouseState _prevMouse;
    private bool _wasWindowActive = true;
    private bool _wasUnderBush;
    private bool _wasMovingUnderBush;
    private float _bushRustleCooldown;
    private bool _debugHudVisible;
    private bool _localWasRunning;
    private int? _pendingHotbarDragIndex;
    private Point _hotbarDragStartMouse;
    private float _interiorFade;
    private long _interiorHouseId;
    private HousePlotZone? _cachedInteriorHouse;

    private string[] _debugLines = [];

    private readonly List<PlayerEntity> _exteriorPlayers = [];
    private readonly List<WorldNpcEntity> _exteriorNpcs = [];
    private readonly List<FarmAnimalState> _exteriorFarmAnimals = [];
    private readonly List<FoliageInstance> _visibleFoliage = [];
    private readonly List<Vector2> _entityPositionScratch = [];
    private int _farmHoverTx;
    private int _farmHoverTy;
    private bool _farmHoverOk;
    /// <summary>False when the hovered soil is past the reach used by the farm actions (faded highlight).</summary>
    private bool _farmHoverInRange;
    private int _fishHoverTx;
    private int _fishHoverTy;
    private bool _fishHoverOk;
    private int _fishCastTx;
    private int _fishCastTy;
    private bool _fishAwaitingResult;
    /// <summary>A server error this soon after casting means the cast itself was rejected.</summary>
    private const float FishStartErrorWindowSeconds = 1.5f;
    private float _fishStartErrorWindow;

    private enum ExteriorDrawableKind : byte { Foliage, Player, Npc, FarmAnimal, Cottage, Fence }

    private struct ExteriorDrawable
    {
        public float SortY;
        public ExteriorDrawableKind Kind;
        public int Index;
    }

    private readonly List<ExteriorDrawable> _exteriorDrawOrder = [];

    public WorldScreen(ScreenManager screens)
    {
        _screens = screens;
        _hotbar.SlotActivated += OnHotbarSlot;
        _hotbar.CooldownBlocked += OnHotbarCooldownBlocked;
        _chat.Submitted += OnChatSubmitted;
        _chat.TypingChanged += OnChatTypingChanged;
        _deathOverlay.NewLifeRequested += OnNewLifeRequested;
        _deathOverlay.SpectateRequested += OnSpectateRequested;
        _disconnectOverlay.ReturnToLoginRequested += OnReturnToLoginRequested;
        _playerContextMenu.ItemChosen += OnPlayerContextMenu;
    }

    public void OnEnter()
    {
        var net = _screens.Net;
        net.Snapshot += OnWorldSnapshot;
        net.NpcHit += OnNpcHit;
        net.WorldEvent += OnWorldEvent;
        net.BossSpawn += OnBossSpawn;
        net.BossDeath += OnBossDeath;
        net.BossAction += OnBossAction;
        net.HouseBuilt += OnHouseBuilt;
        net.HouseRemoved += OnHouseRemoved;
        net.HouseUpdated += OnHouseUpdated;
        net.InventoryUpdated += OnInventoryUpdated;
        net.FishResult += OnFishResult;
        net.CookResult += OnCookResult;
        net.SmithResult += OnSmithResult;
        net.WorldItemRemoved += OnWorldItemRemoved;
        net.WorldItemAdded += OnWorldItemAdded;
        net.ServerError += OnServerError;
        net.Disconnected += OnDisconnected;
        net.ProjectileSpawned += OnProjectileSpawned;
        net.SpellEffectSpawned += OnSpellEffectSpawned;
        net.PlayerAction += OnPlayerAction;
        net.ChatMessage += OnChatMessage;
        net.ChatTyping += OnChatTyping;
        net.PlayerHit += OnPlayerHit;
        net.PlayerHeal += OnPlayerHeal;
        net.PlayerBuff += OnPlayerBuff;
        net.PlayerDeath += OnPlayerDeath;
        net.YouDied += OnYouDied;
        net.SkillXpGain += OnSkillXpGain;
        net.FriendsUpdated += OnFriendsUpdated;
        net.PrivateMessage += OnPrivateMessage;
        net.GatherResult += OnGatherResult;
        net.NodeState += OnNodeState;

        if (net.LocalCharacterId >= 0 && !_players.ContainsKey(net.LocalCharacterId))
        {
            var localPlayer = new PlayerEntity
            {
                Id = net.LocalCharacterId,
                Name = net.SpawnName,
                Position = new Vector2(net.SpawnX, net.SpawnY),
                Target = new Vector2(net.SpawnX, net.SpawnY),
                IsLocal = true,
            };
            localPlayer.ApplyAppearance(net.SpawnRace, net.SpawnAppearance);
            _players[net.LocalCharacterId] = localPlayer;
        }

        _skills.ApplySnapshot(net.SpawnSkills, net.SpawnTotalXp);
        _inventory.ApplyFromServer(net.SpawnInventory);
        SyncLocalStatsFromSkills();
        ApplySpawnVitals();
        DeathbornGame.Instance.IsMouseVisible = false;

        WorldZones.Initialize(WorldMap.SwaroviaMainland);
        WorldZones.SetServerZones(_screens.Net.SpawnZones);
        WorldFoliage.Initialize(WorldMap.SwaroviaMainland);
        // Nodes link to generated trees, so foliage must exist first.
        LoadResourceNodes();
        LoadForgeStations();
        WorldClouds.Initialize(WorldMap.SwaroviaMainland);
        // A saved layout wins over defaults; tools are only auto-added for a brand new character.
        if (!HotbarLayoutStore.TryRestore(_screens.Net.LocalCharacterId, _hotbar, _inventory))
        {
            SeedHotbar();
            TryAssignFarmToolsHotbar();
        }
        RememberInventoryItems();
        _hotbarDirty = false;
        _hotbar.Changed -= OnHotbarChanged;
        _hotbar.Changed += OnHotbarChanged;
        TextField.ReleaseFocus();

        // Seed edge detection so keys held from character create / login (Enter) do not
        // fire as fresh presses and open chat on the first world frame.
        _prevKb = Keyboard.GetState();
        _prevMouse = Mouse.GetState();

        _windows.Character.Bind(
            () => _players.TryGetValue(net.LocalCharacterId, out var p) ? p.Stats : null,
            () => _players.TryGetValue(net.LocalCharacterId, out var p) ? p.Name : net.SpawnName,
            () => _skills);
        _windows.SpellBook.Bind(_dragDrop);
        _windows.SpellBook.AbilityClicked += OnSpellBookAbilityClicked;
        _windows.Inventory.Bind(_dragDrop, _inventory);
        _windows.Inventory.SlotClicked += OnInventorySlotClicked;
        _windows.Skills.Bind(() => _skills);
        _windows.Friends.Bind(
            _friends,
            () => _screens.Net.LocalCharacterId,
            (targetId, text) => _screens.Net.SendPm(targetId, text),
            (fromAccountId, accept) => _screens.Net.SendFriendRespond(fromAccountId, accept),
            friendAccountId => _screens.Net.SendFriendRemove(friendAccountId));
        _screens.SetOpenCharacterHandler(() => _windows.OpenCharacter());
        _screens.SetOpenSpellBookHandler(() => _windows.OpenSpellBook());
        _screens.SetOpenInventoryHandler(() => _windows.OpenInventory());
        _screens.SetOpenSkillsHandler(() => _windows.OpenSkills());
        _screens.SetBuildHouseHandler(BeginHousePlacement);
        _screens.SetDestroyHouseHandler(TryDestroyHouse);
        _screens.SetLogoutHandler(OnLogoutRequested);
        _screens.SetNewLifeHandler(OnNewLifeRequested);
        UpdateBuildHouseEnabled();
        _fishing.Caught += OnFishCaught;
        _fishing.Cancelled += OnFishingCancelled;
        _fishing.Escaped += OnFishEscaped;
        _fishing.BiteStarted += OnFishBite;
        _fishing.ReeledInEarly += OnFishReeledInEarly;

        MusicPlayer.PlayPlaylist(DeathbornGame.Instance.Content, GameMusic.Get(GameMusic.StartingArea));
    }

    public void OnExit()
    {
        SaveHotbarIfDirty(0f, force: true);
        _hotbar.Changed -= OnHotbarChanged;
        _doorTransition.Cancel();
        MusicPlayer.Stop();

        var net = _screens.Net;
        net.Snapshot -= OnWorldSnapshot;
        net.NpcHit -= OnNpcHit;
        net.WorldEvent -= OnWorldEvent;
        net.BossSpawn -= OnBossSpawn;
        net.BossDeath -= OnBossDeath;
        net.BossAction -= OnBossAction;
        net.HouseBuilt -= OnHouseBuilt;
        net.HouseRemoved -= OnHouseRemoved;
        net.HouseUpdated -= OnHouseUpdated;
        net.InventoryUpdated -= OnInventoryUpdated;
        net.FishResult -= OnFishResult;
        net.CookResult -= OnCookResult;
        net.SmithResult -= OnSmithResult;
        net.WorldItemRemoved -= OnWorldItemRemoved;
        net.WorldItemAdded -= OnWorldItemAdded;
        net.ServerError -= OnServerError;
        net.Disconnected -= OnDisconnected;
        net.ProjectileSpawned -= OnProjectileSpawned;
        net.SpellEffectSpawned -= OnSpellEffectSpawned;
        net.PlayerAction -= OnPlayerAction;
        net.ChatMessage -= OnChatMessage;
        net.ChatTyping -= OnChatTyping;
        net.PlayerHit -= OnPlayerHit;
        net.PlayerHeal -= OnPlayerHeal;
        net.PlayerBuff -= OnPlayerBuff;
        net.PlayerDeath -= OnPlayerDeath;
        net.YouDied -= OnYouDied;
        net.SkillXpGain -= OnSkillXpGain;
        net.FriendsUpdated -= OnFriendsUpdated;
        net.PrivateMessage -= OnPrivateMessage;
        net.GatherResult -= OnGatherResult;
        net.NodeState -= OnNodeState;
        _deathOverlay.NewLifeRequested -= OnNewLifeRequested;
        _deathOverlay.SpectateRequested -= OnSpectateRequested;
        _disconnectOverlay.ReturnToLoginRequested -= OnReturnToLoginRequested;
        _playerContextMenu.ItemChosen -= OnPlayerContextMenu;
        _fishing.Caught -= OnFishCaught;
        _fishing.Cancelled -= OnFishingCancelled;
        _fishing.Escaped -= OnFishEscaped;
        _fishing.BiteStarted -= OnFishBite;
        _fishing.ReeledInEarly -= OnFishReeledInEarly;
        _chat.Submitted -= OnChatSubmitted;
        _chat.TypingChanged -= OnChatTypingChanged;
        if (_chat.IsOpen) _chat.Close(submit: false);
        _hotbar.SlotActivated -= OnHotbarSlot;
        _hotbar.CooldownBlocked -= OnHotbarCooldownBlocked;
        _windows.SpellBook.AbilityClicked -= OnSpellBookAbilityClicked;
        _windows.Inventory.SlotClicked -= OnInventorySlotClicked;
        _screens.SetOpenCharacterHandler(null);
        _screens.SetBuildHouseHandler(null);
        _screens.SetDestroyHouseHandler(null);
        _screens.SetLogoutHandler(null);
        _screens.SetNewLifeHandler(null);
        _screens.SetDeathMenuMode(false);
        _windows.Character.Close();
        _worldMap.Close();
        _effects.Clear();
        _corpses.Clear();
        _deathWatch.Clear();
        _ghost = null;
        _ghostMode = false;
        _ghostModePending = false;
        _deathPrompt = false;
        _deathOverlay.Spectating = false;
        _disconnectMode = false;
        _localWasRunning = false;
        _interactables.Clear();
        _npcs.Clear();
        _feedback.Clear();
        _lastInteractWorldPos = null;
        _lastWorldEvent = null;
        DeathbornGame.Instance.IsMouseVisible = true;
    }

    public IReadOnlyList<string> DebugInfoLines => _debugLines;

    public bool HandleEscape()
    {
        if (_deathPrompt || _ghostMode)
            return false;

        if (_housePlacing)
        {
            CancelHousePlacement();
            return true;
        }

        if (_fishing.IsActive)
        {
            _fishing.Cancel();
            return true;
        }

        if (_playerContextMenu.IsOpen)
        {
            _playerContextMenu.Close();
            return true;
        }

        if (_worldMap.IsOpen)
        {
            _worldMap.Close();
            return true;
        }

        if (_chat.IsOpen)
        {
            _chat.Close(submit: false);
            return true;
        }
        return false;
    }

    public void Update(GameTime gameTime)
    {
        var dt = (float)gameTime.ElapsedGameTime.TotalSeconds;

        var kb = Keyboard.GetState();
        var mouse = Mouse.GetState();
        // Keyboard / HUD toggles: MonoGame IsActive is enough.
        // Mouse world clicks use HasGameplayInputFocus + cursor-over checks separately
        // (Win32 foreground can disagree with SDL's HWND and would break F12 if used here).
        var windowActive = DeathbornGame.Instance.IsActive;

        if (!windowActive)
        {
            _prevKb = kb;
            _prevMouse = mouse;
            _wasWindowActive = false;
        }
        else
        {
            if (!_wasWindowActive)
            {
                // Swallow input that refocuses the window.
                _prevMouse = mouse;
                _prevKb = kb;
            }
            _wasWindowActive = true;
        }

        if (windowActive && kb.IsKeyDown(Keys.F12) && !_prevKb.IsKeyDown(Keys.F12))
            _debugHudVisible = !_debugHudVisible;

        if (windowActive && kb.IsKeyDown(Keys.F11) && !_prevKb.IsKeyDown(Keys.F11))
            TiledMapPreview.Toggle();

        if (windowActive && InputKeys.EnterPressed(kb, _prevKb) && !_chat.IsOpen && !_windows.Friends.IsPmFocused)
            _chat.Open();

        _chat.Update(gameTime, kb, _prevKb);
        _windows.Friends.TickInput(gameTime, kb, _prevKb);

        if (_disconnectMode)
        {
            UpdateDisconnectMode(mouse.Position);
            _prevKb = kb;
            if (windowActive)
                _prevMouse = mouse;
            return;
        }

        SyncDeathMenuState();

        if (_ghostMode)
        {
            UpdateGhostMode(dt, kb, mouse, windowActive);
            _prevKb = kb;
            if (windowActive)
                _prevMouse = mouse;
            return;
        }

        var chatOpen = _chat.IsOpen;
        var menuOpen = _screens.EscMenuOpen;

        if (windowActive && !chatOpen && kb.IsKeyDown(Keys.M) && !_prevKb.IsKeyDown(Keys.M) && InteriorHouse() == null)
            _worldMap.Toggle();

        if (windowActive && !chatOpen && kb.IsKeyDown(Keys.F6) && !_prevKb.IsKeyDown(Keys.F6))
            WorldRain.Toggle();

        if (menuOpen && _worldMap.IsOpen)
            _worldMap.Close();

        var localEntity = FindLocalPlayer();
        var movementBlocked = localEntity is { BlocksMovement: true };
        var abilityBusy = localEntity is { IsBusy: true };
        var inputBlocked = chatOpen || menuOpen || movementBlocked || IsLocalDyingOrDead()
            || (_deathPrompt && !menuOpen) || _doorTransition.IsBusy;

        _buffTracker.Update(dt);
        SaveHotbarIfDirty(dt);
        _inventory.Update(dt);
        UpdateHunterMarks(dt);
        _zoneBanner.Update(dt);
        _notifications.Update(dt);
        WaterTiles.Update(dt);
        WorldFoliage.Update(dt);
        DevPerfLog.Mark("clouds");
        WorldClouds.Update(dt, WorldMap.SwaroviaMainland);
        WorldRain.Update(dt);
        DevPerfLog.Mark("zone");
        UpdateZonePresence(localEntity, dt);

        DevPerfLog.Mark("hud");
        var decorateActive = _housingDecorate.IsActive;
        var fishingActive = _fishing.IsActive;
        var blockGameplay = inputBlocked || decorateActive || fishingActive;
        var allowWindowShortcuts = windowActive && !chatOpen && !decorateActive && !fishingActive;
        var buffCapturesMouse = _buffBar.Update(mouse, _prevMouse, _buffTracker);
        var uiCapturesMouse = _windows.Update(mouse, _prevMouse, kb, _prevKb, allowWindowShortcuts) || buffCapturesMouse;
        var contextCapturesMouse = _playerContextMenu.Update(mouse, _prevMouse, blockGameplay || uiCapturesMouse);
        uiCapturesMouse |= contextCapturesMouse;

        UpdateHousing(localEntity, kb, _prevKb, mouse, blockGameplay, uiCapturesMouse);
        UpdateHousePlacement(localEntity, mouse, blockGameplay, uiCapturesMouse, windowActive);
        TryAutoDoorTransition(localEntity, blockGameplay);
        UpdateDoorTransition(dt, localEntity);
        _fishStartErrorWindow = MathF.Max(0f, _fishStartErrorWindow - dt);
        if (fishingActive)
            _fishing.Update(dt, kb, _prevKb, mouse, _prevMouse);
        UpdateFishingWorldCues(dt, localEntity);
        UpdateCatchShow(dt, localEntity);
        SyncLocalFishingPose(localEntity);

        DevPerfLog.Mark("move");
        _moveDir = blockGameplay ? Vector2.Zero : ReadMoveDir(kb);
        CancelHarvestOnInput(mouse, kb);
        var wantsRun = kb.IsKeyDown(Keys.LeftShift) || kb.IsKeyDown(Keys.RightShift);
        if (localEntity is { IsDead: false })
        {
            var wantsMove = _moveDir.LengthSquared() > 0.0001f;
            var canStartRun = localEntity.Stats.Stamina >= Config.MinStaminaToRun;
            var canKeepRun = localEntity.Stats.Stamina >= Config.MinStaminaToKeepRunning;
            localEntity.IsRunning = wantsRun && wantsMove && (_localWasRunning ? canKeepRun : canStartRun);
            _localWasRunning = localEntity.IsRunning;
            localEntity.InputDir = _moveDir;

            localEntity.Stats.TickRegen(dt, localEntity.IsRunning);
            if (localEntity.IsRunning)
            {
                localEntity.Stats.Stamina = MathF.Max(0f,
                    localEntity.Stats.Stamina - Config.RunStaminaDrainPerSecond * dt);
            }

            if (_moveDir.LengthSquared() > 0.0001f)
                localEntity.AimDir = _moveDir;
        }

        if (blockGameplay || IsLocalDyingOrDead())
        {
            if (_lastSentDir.LengthSquared() > 0.0001f || _lastSentRunning)
            {
                _lastSentDir = Vector2.Zero;
                _lastSentRunning = false;
                _screens.Net.SendInput(0, 0, false,
                    localEntity?.Stats.Stamina, localEntity?.Stats.Mana);
            }
        }
        else
        {
            var running = localEntity?.IsRunning == true;
            _inputAccum += dt;
            if (_inputAccum >= Config.InputSendInterval
                || Vector2.DistanceSquared(_moveDir, _lastSentDir) > 0.0001f
                || running != _lastSentRunning)
            {
                _inputAccum = 0;
                _lastSentDir = _moveDir;
                _lastSentRunning = running;
                _screens.Net.SendInput(_moveDir.X, _moveDir.Y, running,
                    localEntity?.Stats.Stamina, localEntity?.Stats.Mana);
            }
        }

        foreach (var p in _players.Values) p.Update(dt);
        foreach (var b in _npcs.Values) b.Update(dt);
        ProcessDeathWatch();

        if (localEntity is { IsDead: false })
        {
            localEntity.CheckLocalMeleeHits(_players, (targetId, damage, ability) =>
                ReportAbilityHit(localEntity.Id, targetId, damage, ability));
            localEntity.CheckLocalBossMeleeHits(_npcs, (targetId, damage, ability) =>
                ReportAbilityHitNpc(localEntity.Id, targetId, damage, ability));
            localEntity.CheckWhirlwindHits(_players, (targetId, damage, ability) =>
                ReportAbilityHit(localEntity.Id, targetId, damage, ability));
            localEntity.CheckWhirlwindBossHits(_npcs, (targetId, damage, ability) =>
                ReportAbilityHitNpc(localEntity.Id, targetId, damage, ability));
            localEntity.CheckDashHits(_players, (targetId, damage, ability) =>
                ReportAbilityHit(localEntity.Id, targetId, damage, ability));
            localEntity.CheckDashBossHits(_npcs, (targetId, damage, ability) =>
                ReportAbilityHitNpc(localEntity.Id, targetId, damage, ability));
        }

        if (localEntity is { IsDead: false } && InteriorHouse() == null && !_ghostMode)
            UpdateBushRustleSfx(localEntity, dt);

        UpdateProjectiles(dt);
        _feedback.Update(dt, _players, _npcs);
        _hotbar.Update(dt, kb, _prevKb, mouse, _prevMouse,
            acceptInput: !blockGameplay && !_dragDrop.IsDragging);

        if (_ghostMode && _ghost != null)
            _camera = _ghost.Position;
        else if (_deathPrompt)
            _camera = _corpsePosition;
        else if (localEntity != null)
        {
            if (localEntity.InsideHouseId > 0)
            {
                var house = InteriorHouse();
                _camera = house?.Center ?? localEntity.InteriorCenter ?? localEntity.Position;
            }
            else
                _camera = localEntity.Position;
        }

        UpdateInteriorFade(dt, localEntity);

        DevPerfLog.Mark("look");
        // Hover highlights only update while the cursor is over the game. Clear them every
        // frame first, or the last tile stays lit after the cursor leaves the game area.
        _farmHoverOk = false;
        _fishHoverOk = false;
        if (!blockGameplay && windowActive && !uiCapturesMouse && !_dragDrop.IsDragging)
        {
            UpdateInteractFocus(mouse.Position);
            UpdatePlayerHover(mouse.Position);
            UpdateFarmHover(mouse.Position);
            UpdateFishingHover(mouse.Position);
            UpdateInteractPrompt();

            if (!_housingDecorate.IsActive && !_housePlacing)
            {
                if (kb.IsKeyDown(Keys.E) && !_prevKb.IsKeyDown(Keys.E))
                    TryInteractNearest();

                if (kb.IsKeyDown(Keys.Space) && !_prevKb.IsKeyDown(Keys.Space))
                    TryUseSelectedHotbarSlot();

                if (DeathbornGame.Instance.IsWorldMouseClick(mouse, _prevMouse)
                    && !IsOverHotbar(mouse.Position))
                    HandleLeftClick(mouse.Position);

                if (windowActive
                    && DeathbornGame.Instance.IsMouseOverClient(mouse.Position)
                    && WindowInputFocus.IsPointerOverClient(
                        DeathbornGame.Instance.Window, GameViewport.Width, GameViewport.Height)
                    && mouse.RightButton == ButtonState.Pressed && _prevMouse.RightButton == ButtonState.Released
                    && !IsOverHotbar(mouse.Position) && !_playerContextMenu.IsOpen)
                    HandleRightClick(mouse.Position);
            }
        }
        else if (!blockGameplay && windowActive)
        {
            UpdatePlayerHover(mouse.Position);
        }
        else
        {
            _hoveredPlayer = null;
        }

        UpdateDragDrop(mouse, _prevMouse, uiCapturesMouse);

        if (_debugHudVisible)
        {
            _debugLines =
            [
                $"FPS: {DeathbornGame.Instance.Fps}",
                _status,
                "F12: collider debug ON (green solid, yellow ghost, red terrain)",
                TiledMapPreview.IsActive
                    ? $"F11: Tiled preview ON ({TiledMapPreview.ActiveMapId})"
                    : "F11: Tiled map preview",
                $"Pos: ({(int)_camera.X}, {(int)_camera.Y})  Input: ({_moveDir.X:+#0.0;-#0.0;+0.0}, {_moveDir.Y:+#0.0;-#0.0;+0.0})  {MovementLabel(localEntity)}",
                $"id={_screens.Net.LocalCharacterId}  players={_players.Count}  ws={(_screens.Net.WsConnected ? "open" : "closed")}",
            ];
        }
        else if (_debugLines.Length > 0)
        {
            _debugLines = [];
        }

        if (_deathPrompt && windowActive && !_screens.EscMenuOpen)
        {
            var clicked = mouse.LeftButton == ButtonState.Pressed && _prevMouse.LeftButton == ButtonState.Released;
            _deathOverlay.Update(mouse.Position, clicked);
        }

        _prevKb = kb;
        if (windowActive)
            _prevMouse = mouse;

        if (DevPerfLog.Enabled)
        {
            DevPerfLog.Note("players", _players.Count);
            DevPerfLog.Note("npcs", _npcs.Count);
            DevPerfLog.Note("fx", _effects.Count);
            DevPerfLog.Note("houses", _houses.Count);
            DevPerfLog.Note("cloudsN", WorldClouds.InstanceCount);
            DevPerfLog.NoteFlag("interior", InteriorHouse() != null);
            DevPerfLog.NoteFlag("esc", menuOpen);
        }
    }

    private Vector2 _lastSentDir;
    private bool _lastSentRunning;

    private void UpdateBushRustleSfx(PlayerEntity local, float dt)
    {
        _bushRustleCooldown = MathF.Max(0f, _bushRustleCooldown - dt);
        var underBush = WorldFoliage.IsEntityUnderBush(local.Position);
        var moving = local.IsMoving;

        if (underBush && !_wasUnderBush)
        {
            if (moving)
            {
                SfxPlayer.PlayBushRustle();
                _bushRustleCooldown = local.IsRunning ? 0.42f : 0.58f;
            }
            else
            {
                SfxPlayer.PlayBushRustle(0.5f, GameSfx.BushRustleEnterMaxDuration);
                _bushRustleCooldown = 0.4f;
            }
        }
        else if (underBush && moving && _bushRustleCooldown <= 0f)
        {
            SfxPlayer.PlayBushRustle();
            _bushRustleCooldown = local.IsRunning ? 0.42f : 0.58f;
        }
        else if (underBush && !moving && _wasMovingUnderBush)
            SfxPlayer.StopBushRustle();
        else if (!underBush && _wasUnderBush)
            SfxPlayer.StopBushRustle();

        _wasUnderBush = underBush;
        _wasMovingUnderBush = underBush && moving;
    }

    public void Draw(GameTime gameTime)
    {
        var game = DeathbornGame.Instance;
        var sb = game.SpriteBatch;
        var font = game.Font;

        var visualZoom = GameViewport.WorldZoom;
        var exteriorTransformZoom = GameViewport.ExteriorTerrainZoom;
        var interiorHouse = InteriorHouse();

        sb.Begin(samplerState: SamplerState.PointClamp);

        if (interiorHouse != null)
            DrawInteriorWorld(sb, font, interiorHouse, visualZoom);
        else
        {
            DrawExteriorWorld(sb, font, game, gameTime, exteriorTransformZoom, visualZoom);
            WorldRain.Draw(sb);
        }

        if (TiledMapPreview.IsActive && interiorHouse == null)
            DrawTiledMapPreview(sb, game, gameTime, exteriorTransformZoom);

        if (_debugHudVisible)
        {
            var y = 12f;
            foreach (var line in _debugLines)
            {
                SpriteFontSafe.DrawOutlined(sb, font, line, new Vector2(12, y), Color.Yellow, Color.Black);
                y += font.LineSpacing;
            }
        }

        if (!string.IsNullOrEmpty(_interactPrompt))
        {
            var hotbarTop = GameViewport.Height - Hotbar.SlotHeight - 28;
            var promptY = hotbarTop - 14 - font.LineSpacing;
            SpriteFontSafe.DrawString(sb, font, _interactPrompt,
                new Vector2(GameViewport.Width / 2f - 200, promptY), new Color(220, 220, 180));
        }

        if (_housePlacing)
            DrawHousePlacementHud(sb, font);

        if (!_ghostMode)
        {
            _statusHud.Draw(sb, font, FindLocalPlayer(), _skills);
            _hotbar.Draw(sb, font, _inventory, _hotbar.SelectedIndex);
            if (!IsLocalDyingOrDead() && !_dragDrop.IsDragging)
                DrawHotbarTooltip(sb, font);
            if (!IsLocalDyingOrDead() && interiorHouse == null)
            {
                _buffBar.Draw(sb, font, _buffTracker);
                _minimap.Draw(sb, font, _camera, _screens.Net.LocalCharacterId, _players.Values, _npcs.Values,
                    LocalHomestead());
            }
            else if (!IsLocalDyingOrDead())
                _buffBar.Draw(sb, font, _buffTracker);
        }
        _windows.Draw(sb, font);
        _playerContextMenu.Draw(sb, font);

        if (!_ghostMode)
        {
            if (interiorHouse == null)
                _zoneBanner.Draw(sb, font);
            _housingDecorate.Draw(sb, font);
            _fishing.Draw(sb, font);
        }

        if (_dragDrop.IsDragging)
            _dragDrop.DrawGhost(sb, font, Mouse.GetState().Position);

        _feedback.DrawScreen(sb, font);
        _notifications.Draw(sb, font);

        if (interiorHouse != null && _interiorFade < 1f)
        {
            var alpha = (int)(255 * (1f - _interiorFade));
            DrawPrimitives.FillRect(sb, new Rectangle(0, 0, GameViewport.Width, GameViewport.Height), new Color(0, 0, 0, alpha));
        }

        sb.End();

        DrawChatOverlay(sb, font, visualZoom);
        if (interiorHouse == null)
            DrawWorldMapOverlay(sb, font);

        if (_ghostMode)
        {
            sb.Begin();
            _deathOverlay.Draw(sb, font);
            sb.End();
        }
        else if (_deathPrompt)
        {
            sb.Begin();
            _deathOverlay.Draw(sb, font);
            sb.End();
        }
        else if (_disconnectMode)
        {
            sb.Begin();
            _disconnectOverlay.Draw(sb, font);
            sb.End();
        }

        if (DevPerfLog.Enabled)
        {
            DevPerfLog.Note("foliage", _visibleFoliage.Count);
            if (TiledOverworldRenderer.LastRebuildReason is { } rebuild)
                DevPerfLog.Note("tileCache", rebuild);
        }
    }

    private void DrawExteriorWorld(
        SpriteBatch sb,
        SpriteFont font,
        DeathbornGame game,
        GameTime gameTime,
        float transformZoom,
        float visualZoom)
    {
        _bg.Draw(sb, game.GraphicsDevice, gameTime, _camera, ScreenCenter, transformZoom);
        HouseRenderer.Draw(sb, _camera, ScreenCenter, transformZoom, visualZoom, WorldZones.Houses);
        DrawFarmTileHover(sb, transformZoom);
        DrawFishingHover(sb, transformZoom, gameTime);
        DrawFishingLine(sb, transformZoom);

        foreach (var obj in _interactables)
            obj.Draw(sb, font, WorldToScreen(obj.Position), visualZoom);

        foreach (var effect in _effects.Where(e => e.DrawUnderEntities))
            effect.Draw(sb, WorldToScreen(effect.Position), visualZoom);

        foreach (var corpse in _corpses)
            corpse.Draw(sb, WorldToScreen(corpse.Position), visualZoom);

        DrawExteriorFoliageAndPlayers(sb, font, transformZoom, visualZoom, gameTime);
        if (_housePlacing)
            HouseRenderer.DrawPlacementGhost(
                sb, _housePlacePos, _camera, ScreenCenter, transformZoom, visualZoom, _housePlaceValid);

        WorldClouds.Draw(sb, WorldMap.SwaroviaMainland, _camera, ScreenCenter, transformZoom, visualZoom,
            CollectionsMarshal.AsSpan(_entityPositionScratch));

        foreach (var effect in _effects.Where(e => !e.DrawUnderEntities))
            effect.Draw(sb, WorldToScreen(effect.Position), visualZoom);

        _feedback.DrawWorld(sb, font, WorldToScreen, visualZoom, _players, _npcs);
        DrawCatchShow(sb, font, transformZoom);
        DrawFishingBiteMark(sb, font, visualZoom);
        DrawDoorEnterHint(sb, font, visualZoom, gameTime);

        if (_ghostMode && _ghost != null)
            _ghost.Draw(sb, WorldToScreen(_ghost.Position), visualZoom);

        if (_debugHudVisible)
        {
            var map = WorldMap.SwaroviaMainland;
            var debugTiles = new VisibleTileRegion();
            debugTiles.Begin(map, _camera, ScreenCenter, transformZoom, marginTiles: 3f);
            map.DrawDebugTerrainBorders(sb, debugTiles);
            WorldFoliage.DrawDebugColliders(sb, map, _camera, ScreenCenter, transformZoom);
            WorldFoliage.DrawDebugOcclusionZones(sb, map, _camera, ScreenCenter, transformZoom);
            WorldClouds.DrawDebugOcclusionZones(sb, map, _camera, ScreenCenter, transformZoom);
            HousingCollision.DrawDebugColliders(sb, WorldZones.Houses, _camera, ScreenCenter, transformZoom);
            if (FindLocalPlayer() is { InsideHouseId: <= 0 } local)
                WorldFoliage.DrawDebugPlayerCollider(
                    sb, local.Position, PlayerEntity.Radius, _camera, ScreenCenter, transformZoom);
        }

        if (!_ghostMode && !IsLocalDyingOrDead())
        {
            _bossTracker.Draw(sb, font, _camera, _npcs.Values.Where(n => n.IsBoss));
            _bossHealthBar.Draw(sb, font, _camera, _npcs.Values.Where(n => n.IsBoss));
        }
    }

    private void DrawTiledMapPreview(SpriteBatch sb, DeathbornGame game, GameTime gameTime, float zoom)
    {
        var map = TiledMapCatalog.TryGet(TiledMapPreview.ActiveMapId);
        var local = FindLocalPlayer();
        if (map == null || local == null)
            return;

        map.SetWorldAnchor(local.Position);
        map.Update(gameTime);

        sb.End();
        TiledMapPreview.Draw(sb, game.GraphicsDevice, map, _camera, zoom);
        sb.Begin(samplerState: SamplerState.PointClamp);
    }

    private void DrawInteriorWorld(SpriteBatch sb, SpriteFont font, HousePlotZone house, float zoom)
    {
        var local = FindLocalPlayer();
        var exitHighlight = local != null && HousingConstants.IsNearInteriorExit(local.Position, house.Center);
        HouseInteriorRenderer.Draw(sb, font, house, _camera, ScreenCenter, zoom, exitHighlight,
            house.DisplayName(_screens.Net.LocalCharacterId));

        DrawInteriorFurnitureAndPlayers(sb, font, house, zoom);

        foreach (var effect in _effects.Where(e => e.DrawUnderEntities))
            effect.Draw(sb, WorldToScreen(effect.Position), zoom);

        foreach (var effect in _effects.Where(e => !e.DrawUnderEntities))
            effect.Draw(sb, WorldToScreen(effect.Position), zoom);

        _feedback.DrawWorld(sb, font, WorldToScreen, zoom, _players, _npcs);
    }

    private void CollectExteriorEntities()
    {
        _exteriorPlayers.Clear();
        _exteriorNpcs.Clear();
        _exteriorFarmAnimals.Clear();
        foreach (var p in _players.Values)
        {
            if (p.InsideHouseId <= 0)
                _exteriorPlayers.Add(p);
        }

        foreach (var n in _npcs.Values)
            _exteriorNpcs.Add(n);

        foreach (var house in WorldZones.Houses)
        {
            foreach (var animal in house.Animals)
                _exteriorFarmAnimals.Add(animal);
        }

        // Cloud/foliage fade only for living local players — veil spectators pass through untouched.
        _entityPositionScratch.Clear();
        if (!_ghostMode && FindLocalPlayer() is { InsideHouseId: <= 0 } local)
            _entityPositionScratch.Add(local.Position);
    }

    private void DrawExteriorFoliageAndPlayers(
        SpriteBatch sb,
        SpriteFont font,
        float transformZoom,
        float visualZoom,
        GameTime gameTime)
    {
        CollectExteriorEntities();
        var localOcclusionPositions = CollectionsMarshal.AsSpan(_entityPositionScratch);
        _exteriorDrawOrder.Clear();
        var time = gameTime.TotalGameTime.TotalSeconds;

        WorldFoliage.GetVisible(WorldMap.SwaroviaMainland, _camera, ScreenCenter, transformZoom, _visibleFoliage);
        for (var i = 0; i < _visibleFoliage.Count; i++)
        {
            var foliage = _visibleFoliage[i];
            _exteriorDrawOrder.Add(new ExteriorDrawable
            {
                SortY = WorldFoliage.OcclusionDepthBottomY(foliage),
                Kind = ExteriorDrawableKind.Foliage,
                Index = i,
            });
        }

        for (var i = 0; i < _exteriorPlayers.Count; i++)
        {
            var player = _exteriorPlayers[i];
            _exteriorDrawOrder.Add(new ExteriorDrawable
            {
                SortY = player.SortY,
                Kind = ExteriorDrawableKind.Player,
                Index = i,
            });
        }

        for (var i = 0; i < _exteriorNpcs.Count; i++)
        {
            var npc = _exteriorNpcs[i];
            _exteriorDrawOrder.Add(new ExteriorDrawable
            {
                SortY = npc.SortY,
                Kind = ExteriorDrawableKind.Npc,
                Index = i,
            });
        }

        _exteriorHouses.Clear();
        _fenceCells.Clear();
        foreach (var house in WorldZones.Houses)
        {
            _exteriorDrawOrder.Add(new ExteriorDrawable
            {
                SortY = HouseRenderer.CottageSortY(house.Center),
                Kind = ExteriorDrawableKind.Cottage,
                Index = _exteriorHouses.Count,
            });
            _exteriorHouses.Add(house);

            var firstCell = _fenceCells.Count;
            FarmRpgFenceSprites.AppendCells(house.Center, _fenceCells);
            for (var c = firstCell; c < _fenceCells.Count; c++)
            {
                _exteriorDrawOrder.Add(new ExteriorDrawable
                {
                    SortY = _fenceCells[c].World.Y,
                    Kind = ExteriorDrawableKind.Fence,
                    Index = c,
                });
            }
        }

        for (var i = 0; i < _exteriorFarmAnimals.Count; i++)
        {
            var pos = FarmRenderer.AnimalWorldPos(_exteriorFarmAnimals[i], time);
            _exteriorDrawOrder.Add(new ExteriorDrawable
            {
                SortY = pos.Y,
                Kind = ExteriorDrawableKind.FarmAnimal,
                Index = i,
            });
        }

        _exteriorDrawOrder.Sort(static (a, b) => a.SortY.CompareTo(b.SortY));

        foreach (var entry in _exteriorDrawOrder)
        {
            switch (entry.Kind)
            {
                case ExteriorDrawableKind.Cottage:
                {
                    var house = _exteriorHouses[entry.Index];
                    var alpha = UpdateCottageFade(house, (float)gameTime.ElapsedGameTime.TotalSeconds);
                    HouseRenderer.DrawCottage(sb, house.Center, _camera, ScreenCenter, transformZoom, visualZoom, alpha);
                    break;
                }
                case ExteriorDrawableKind.Fence:
                    FarmRpgFenceSprites.DrawCell(sb, _fenceCells[entry.Index], _camera, ScreenCenter, transformZoom);
                    break;
                case ExteriorDrawableKind.Foliage:
                    WorldFoliage.DrawInstance(
                        sb, _visibleFoliage[entry.Index], _camera, ScreenCenter,
                        transformZoom, visualZoom, localOcclusionPositions);
                    break;
                case ExteriorDrawableKind.Player:
                {
                    var player = _exteriorPlayers[entry.Index];
                    var screenPos = WorldToScreen(player.Position);
                    if (player == _hoveredPlayer)
                        player.DrawHoverHighlight(sb, screenPos, visualZoom);
                    player.Draw(sb, font, screenPos, visualZoom);
                    if (_hunterMarks.ContainsKey(player.Id))
                        PlayerEntity.DrawHunterMark(sb, screenPos, visualZoom);
                    break;
                }
                case ExteriorDrawableKind.Npc:
                {
                    var npc = _exteriorNpcs[entry.Index];
                    npc.Draw(sb, font, WorldToScreen(npc.Position), visualZoom);
                    break;
                }
                case ExteriorDrawableKind.FarmAnimal:
                {
                    var animal = _exteriorFarmAnimals[entry.Index];
                    var pos = FarmRenderer.AnimalWorldPos(animal, time);
                    var facing = FarmRenderer.AnimalFacing(animal, time);
                    var moving = FarmRenderer.AnimalMoving(time, animal.Id);
                    var screen = WorldToScreen(pos);
                    FarmAnimalSprites.Draw(sb, animal.Type, screen, Color.White, visualZoom, facing, moving, (float)time);
                    if (animal.ProductReady)
                    {
                        var bob = (float)Math.Sin(time * 4.0) * 2f * visualZoom;
                        DrawPrimitives.FillCircle(sb, screen + new Vector2(0, -18 * visualZoom + bob), 2.4f * visualZoom, new Color(1f, 0.92f, 0.35f));
                    }
                    break;
                }
            }
        }
    }

    private readonly List<HousePlotZone> _exteriorHouses = [];
    private readonly List<FarmRpgFenceSprites.FenceCell> _fenceCells = [];
    private readonly Dictionary<long, float> _cottageAlpha = [];

    /// <summary>Opacity of a cottage while the local player stands behind it (like tree canopies).</summary>
    private const float CottageBehindAlpha = 0.45f;

    /// <summary>Eases the cottage toward see-through while the local player is hidden behind it.</summary>
    private float UpdateCottageFade(HousePlotZone house, float dt)
    {
        var target = LocalBehindCottage(house) ? CottageBehindAlpha : 1f;
        var alpha = _cottageAlpha.TryGetValue(house.Id, out var a) ? a : 1f;
        var step = dt * 4f;
        alpha = alpha < target ? MathF.Min(target, alpha + step) : MathF.Max(target, alpha - step);
        _cottageAlpha[house.Id] = alpha;
        return alpha;
    }

    private bool LocalBehindCottage(HousePlotZone house)
    {
        var local = FindLocalPlayer();
        if (local == null || local.InsideHouseId > 0 || _ghostMode) return false;
        if (local.SortY >= HouseRenderer.CottageSortY(house.Center)) return false;

        HousingConstants.CottageWorldBounds(house.Center, out var left, out var right, out var top, out var bottom);
        // Rough character sprite box above the feet.
        const float halfW = 8f;
        const float height = 30f;
        var feet = local.Position;
        return feet.X + halfW > left && feet.X - halfW < right
            && feet.Y > top && feet.Y - height < bottom;
    }

    /// <summary>
    /// Rugs lie flat under everything; standing furniture and players are depth-sorted by their
    /// feet so a player can walk behind a bookshelf or in front of the bed.
    /// </summary>
    private void DrawInteriorFurnitureAndPlayers(SpriteBatch sb, SpriteFont font, HousePlotZone house, float zoom)
    {
        var furniture = house.Furniture ?? [];
        foreach (var item in furniture)
        {
            if (item != null && FurnitureSprites.IsFloorPiece(item.Type))
                HouseRenderer.DrawFurnitureItem(sb, item, house.Center, _camera, ScreenCenter, zoom, 1f);
        }

        var ghost = DecorateGhost(house);
        if (ghost is { } floorGhost && FurnitureSprites.IsFloorPiece(floorGhost.Type))
            HouseRenderer.DrawFurniture(sb, floorGhost.Type, floorGhost.Position, _camera, ScreenCenter, zoom, floorGhost.Tint);

        _interiorDrawOrder.Clear();
        for (var i = 0; i < furniture.Count; i++)
        {
            var item = furniture[i];
            if (item == null || string.IsNullOrEmpty(item.Type) || FurnitureSprites.IsFloorPiece(item.Type)) continue;
            _interiorDrawOrder.Add((item.Position.Y, i, null));
        }
        foreach (var p in _players.Values)
        {
            if (p.InsideHouseId == house.Id)
                _interiorDrawOrder.Add((p.SortY, -1, p));
        }
        _interiorDrawOrder.Sort(static (a, b) => a.SortY.CompareTo(b.SortY));

        foreach (var (_, index, player) in _interiorDrawOrder)
        {
            if (player == null)
            {
                HouseRenderer.DrawFurnitureItem(sb, furniture[index], house.Center, _camera, ScreenCenter, zoom, 1f);
                continue;
            }
            var screenPos = WorldToScreen(player.Position);
            if (player == _hoveredPlayer)
                player.DrawHoverHighlight(sb, screenPos, zoom);
            player.Draw(sb, font, screenPos, zoom);
            if (_hunterMarks.ContainsKey(player.Id))
                PlayerEntity.DrawHunterMark(sb, screenPos, zoom);
        }

        if (ghost is { } standingGhost && !FurnitureSprites.IsFloorPiece(standingGhost.Type))
            HouseRenderer.DrawFurniture(sb, standingGhost.Type, standingGhost.Position, _camera, ScreenCenter, zoom, standingGhost.Tint);
    }

    private readonly List<(float SortY, int FurnitureIndex, PlayerEntity? Player)> _interiorDrawOrder = [];

    /// <summary>Decorate preview at the cursor: see-through, red where it cannot be placed.</summary>
    private (string Type, Vector2 Position, Color Tint)? DecorateGhost(HousePlotZone house)
    {
        if (!_housingDecorate.IsActive || house.Id != LocalHomestead()?.Id) return null;
        var world = HousingDecorateOverlay.Snap(ScreenToWorld(Mouse.GetState().Position));
        var type = _housingDecorate.SelectedType;
        var ok = CanPlaceFurnitureAt(house, world, type);
        return (type, world, ok ? Color.White * 0.65f : new Color(1f, 0.35f, 0.35f) * 0.6f);
    }

    private void DrawPlayers(SpriteBatch sb, SpriteFont font, float drawZoom, long? houseId)
    {
        IEnumerable<PlayerEntity> players = _players.Values;
        if (houseId is long hid)
            players = players.Where(p => p.InsideHouseId == hid);
        else
            players = players.Where(p => p.InsideHouseId <= 0);

        foreach (var p in players.OrderBy(p => p.SortY))
        {
            var screenPos = WorldToScreen(p.Position);
            if (p == _hoveredPlayer)
                p.DrawHoverHighlight(sb, screenPos, drawZoom);
            p.Draw(sb, font, screenPos, drawZoom);
            if (_hunterMarks.ContainsKey(p.Id))
                PlayerEntity.DrawHunterMark(sb, screenPos, drawZoom);
        }
    }

    private void UpdateInteriorFade(float dt, PlayerEntity? local)
    {
        var insideId = _doorTransition.VisualInsideOverride
            ?? local?.InsideHouseId
            ?? 0;
        if (insideId != _interiorHouseId)
        {
            _interiorHouseId = insideId;
            _interiorFade = 0f;
            SyncHouseInteractables();
        }

        if (insideId > 0)
            _interiorFade = MathF.Min(1f, _interiorFade + dt * 6f);
    }

    private HousePlotZone? InteriorHouse()
    {
        var local = FindLocalPlayer();
        var overrideId = _doorTransition.VisualInsideOverride;
        long id;
        if (overrideId.HasValue)
            id = overrideId.Value;
        else if (local is { InsideHouseId: > 0 })
            id = local.InsideHouseId;
        else
        {
            _cachedInteriorHouse = null;
            return null;
        }

        if (id <= 0)
        {
            _cachedInteriorHouse = null;
            return null;
        }

        var house = WorldZones.Houses.FirstOrDefault(h => h.Id == id);
        if (house != null)
            _cachedInteriorHouse = house;
        return house ?? _cachedInteriorHouse;
    }

    private void UpdateDoorTransition(float dt, PlayerEntity? local)
    {
        _doorTransition.TickCooldown(dt);
        if (!_doorTransition.IsBusy) return;

        var serverInside = local?.InsideHouseId ?? 0;
        _doorTransition.Update(dt, serverInside, out var sendEnter, out var sendExit);
        if (_doorTransition.ConsumeTimeout())
            _status = "Could not go through the door. Walk up to it and try again.";

        if (sendEnter && _doorTransition.PendingBuildingId > 0)
            _screens.Net.SendHouseEnter(_doorTransition.PendingBuildingId);
        if (sendExit)
            _screens.Net.SendHouseExit();

        if (local != null && _doorTransition.ShouldFreezeFeet(serverInside) && _doorTransition.FrozenFeet is { } feet)
        {
            local.Position = feet;
            local.Target = feet;
        }
    }

    /// <summary>
    /// Walking south through the interior exit starts the same SFX transition as E/click. Entering the
    /// cottage is E or a click on the door only, so walking past the door never enters by accident.
    /// </summary>
    private void TryAutoDoorTransition(PlayerEntity? local, bool inputBlocked)
    {
        if (local == null || local.IsDead || inputBlocked || !_doorTransition.CanAutoStart)
            return;

        if (local.InsideHouseId > 0)
        {
            var house = InteriorHouse();
            if (house == null) return;
            if (!HousingConstants.IsNearInteriorExit(local.Position, house.Center)) return;
            // Leaving: moving south (positive Y), matching server tryAutoExitHouse.
            var dirY = local.InputDir.Y;
            if (dirY < 0.12f) return;
            if (_doorTransition.TryBeginExit(house.Id, local.Position))
                _status = "Leaving homestead...";
            return;
        }

    }

    private bool TryHouseDoorInteract(Vector2? worldPos = null)
    {
        var local = FindLocalPlayer();
        if (local == null) return false;
        if (_doorTransition.IsBusy) return true;

        var world = worldPos ?? _camera;

        if (local.InsideHouseId > 0)
        {
            var house = InteriorHouse();
            if (house == null) return false;
            if (!HousingConstants.IsNearInteriorExit(local.Position, house.Center)) return false;
            if (!_doorTransition.TryBeginExit(house.Id, local.Position)) return false;
            _status = "Leaving homestead...";
            return true;
        }

        // A click enters only from the door plate; E also works from the approach zone in front of it.
        var doorHouse = worldPos == null
            ? HousingConstants.FindDoorAt(WorldZones.Houses, world)
            : HousingConstants.FindDoorPlateAt(WorldZones.Houses, world);
        if (doorHouse == null) return false;
        var doorPos = HousingConstants.DoorWorldPosition(doorHouse.Center);
        if (HousingCollision.InDoorApproach(local.Position, doorHouse.Center))
        {
            // Standing in the doorway approach — allow enter without extra range check.
        }
        else if (Vector2.Distance(local.Position, doorPos) > Config.InteractRange)
            return false;

        if (!_doorTransition.TryBeginEnter(doorHouse.Id, local.Position)) return false;
        _status = $"Entering {doorHouse.DisplayName(_screens.Net.LocalCharacterId)}...";
        return true;
    }

    private void UpdateGhostMode(float dt, KeyboardState kb, MouseState mouse, bool windowActive)
    {
        // Keep the living world moving — veil is spectator-only, not a pause.
        _zoneBanner.Update(dt);
        _notifications.Update(dt);
        WaterTiles.Update(dt);
        WorldFoliage.Update(dt);
        WorldClouds.Update(dt, WorldMap.SwaroviaMainland);

        foreach (var p in _players.Values)
            p.Update(dt);
        foreach (var b in _npcs.Values)
            b.Update(dt);
        ProcessDeathWatch();
        UpdateProjectiles(dt);
        _feedback.Update(dt, _players, _npcs);
        _hotbar.Update(dt, kb, _prevKb, mouse, _prevMouse, acceptInput: false);

        if (_ghost == null) return;

        _ghost.MoveDir = windowActive ? ReadMoveDir(kb) : Vector2.Zero;
        _ghost.Update(dt);
        _camera = _ghost.Position;

        if (windowActive && !_screens.EscMenuOpen)
        {
            var clicked = mouse.LeftButton == ButtonState.Pressed && _prevMouse.LeftButton == ButtonState.Released;
            _deathOverlay.Update(mouse.Position, clicked);
        }
    }

    private PlayerEntity? FindLocalPlayer() =>
        _players.Values.FirstOrDefault(p => p.IsLocal);

    private bool IsLocalDyingOrDead()
    {
        var local = FindLocalPlayer();
        return local is { IsDead: true };
    }

    private bool IsLocalDeadForUi() => _deathPrompt || _ghostMode || IsLocalDyingOrDead();

    private void ProcessDeathWatch()
    {
        foreach (var id in _deathWatch.Keys.ToList())
        {
            if (!_deathWatch.TryGetValue(id, out var player) || !player.IsCorpse)
                continue;

            var corpsePos = player.IsLocal ? _corpsePosition : player.Position;
            _corpses.Add(new PlayerCorpse(corpsePos, player.MoveDir));

            var wasLocal = player.IsLocal;
            _players.Remove(id);
            _deathWatch.Remove(id);

            if (wasLocal && _ghostModePending)
            {
                _deathPrompt = true;
                _deathOverlay.Spectating = false;
            }
        }
    }

    private void SyncDeathMenuState()
    {
        var dead = _deathPrompt || _ghostMode;
        _screens.SetDeathMenuMode(dead);
        _deathOverlay.Spectating = _ghostMode;
    }

    private void OnSpectateRequested() => ActivateGhostMode();

    private void ActivateGhostMode()
    {
        if (_ghostMode) return;
        _ghostMode = true;
        _ghostModePending = false;
        _wasUnderBush = false;
        _wasMovingUnderBush = false;
        _deathPrompt = true;
        _ghost = new GhostEntity
        {
            Position = _corpsePosition + new Vector2(0, -GhostEntity.FloatHeight),
        };
        _effects.Clear();
        _status = "Your spirit drifts on the wind. WASD to wander — begin anew when ready.";
        _deathOverlay.Spectating = true;
        _chat.Close(submit: false);
        _worldMap.Close();
        _windows.Character.Close();
        SyncDeathMenuState();
    }

    private void BeginPlayerDeath(long playerId, Vector2 deathPos, Vector2 facing)
    {
        if (facing.LengthSquared() < 0.01f)
            facing = new Vector2(0, 1);

        if (_players.TryGetValue(playerId, out var player))
        {
            if (_deathWatch.ContainsKey(playerId))
            {
                if (player.IsLocal)
                    _corpsePosition = deathPos;
                return;
            }

            player.Position = deathPos;
            player.Target = deathPos;
            player.InputDir = Vector2.Zero;
            player.BeginDeath(facing);
            _deathWatch[playerId] = player;
            _feedback.SpawnDeath(playerId, player.Name, player.IsLocal);
            if (player.IsLocal)
                _corpsePosition = deathPos;
        }
        else
        {
            _corpses.Add(new PlayerCorpse(deathPos, facing));
        }
    }

    private void OnPlayerDeath(PlayerDeathData data)
    {
        var deathPos = new Vector2((float)data.X, (float)data.Y);
        var facing = new Vector2((float)data.DirX, (float)data.DirY);
        BeginPlayerDeath(data.PlayerId, deathPos, facing);
    }

    private void OnYouDied(YouDiedData data)
    {
        _corpsePosition = new Vector2((float)data.X, (float)data.Y);
        _deathOverlay.SetDeathInfo(data.Reason, data.Summary);
        _ghostModePending = true;
        _inventory.ApplyFromServer([]);
        UpdateBuildHouseEnabled();
        _housingDecorate.Deactivate();

        var facing = new Vector2((float)data.DirX, (float)data.DirY);
        var local = FindLocalPlayer();
        if (local != null)
        {
            if (!local.IsDead)
                BeginPlayerDeath(local.Id, _corpsePosition, facing);
            else if (!_deathWatch.ContainsKey(local.Id))
                _deathWatch[local.Id] = local;

            if (local.IsCorpse)
            {
                _deathPrompt = true;
                _deathOverlay.Spectating = false;
            }
        }
    }

    private void UpdateDragDrop(MouseState mouse, MouseState prevMouse, bool uiCapturesMouse)
    {
        if (_ghostMode) return;

        if (!_dragDrop.IsDragging && !uiCapturesMouse)
        {
            if (mouse.LeftButton == ButtonState.Pressed && prevMouse.LeftButton == ButtonState.Released)
            {
                if (Hotbar.TryGetSlotIndexAt(mouse.Position, out var idx))
                {
                    _pendingHotbarDragIndex = idx;
                    _hotbarDragStartMouse = mouse.Position;
                }
            }

            if (_pendingHotbarDragIndex is int pending && mouse.LeftButton == ButtonState.Pressed)
            {
                var dx = mouse.X - _hotbarDragStartMouse.X;
                var dy = mouse.Y - _hotbarDragStartMouse.Y;
                if (dx * dx + dy * dy > 36)
                {
                    var entry = _hotbar.Slots[pending].Entry!;
                    _dragDrop.BeginHotbar(entry, pending);
                    _pendingHotbarDragIndex = null;
                }
            }
        }

        if (mouse.LeftButton == ButtonState.Released && prevMouse.LeftButton == ButtonState.Pressed)
        {
            if (!_dragDrop.IsDragging && !IsLocalDyingOrDead() && _pendingHotbarDragIndex is int pending)
            {
                var dx = mouse.X - _hotbarDragStartMouse.X;
                var dy = mouse.Y - _hotbarDragStartMouse.Y;
                if (dx * dx + dy * dy <= 36
                    && Hotbar.TryGetSlotIndexAt(mouse.Position, out var idx) && idx == pending)
                    _hotbar.SelectSlot(pending);
            }
            _pendingHotbarDragIndex = null;
        }

        if (!_dragDrop.IsDragging) return;

        if (mouse.LeftButton != ButtonState.Released || prevMouse.LeftButton != ButtonState.Pressed)
            return;

        var payload = _dragDrop.Active!;
        if (_windows.Inventory.IsOpen && _windows.Inventory.TryGetSlotAt(mouse.Position, out var inventoryIdx))
        {
            if (payload.Kind == DragPayloadKind.Item && payload.SourceInventoryIndex >= 0)
            {
                if (payload.SourceInventoryIndex != inventoryIdx)
                {
                    _inventory.MoveSlot(payload.SourceInventoryIndex, inventoryIdx);
                    _screens.Net.SendInventoryMove(payload.SourceInventoryIndex, inventoryIdx);
                }
            }
        }
        else if (Hotbar.TryGetSlotIndexAt(mouse.Position, out var hotbarIdx))
        {
            var replaced = _hotbar.Slots[hotbarIdx].Entry;
            var newEntry = payload.Kind switch
            {
                DragPayloadKind.Ability => AbilityCatalog.ToHotbarEntry(payload.AbilityId!),
                DragPayloadKind.Item => ItemCatalog.ToHotbarEntry(payload.ItemId!, payload.SourceInventoryIndex),
                DragPayloadKind.Hotbar => payload.HotbarEntry,
                _ => null,
            };
            _hotbar.AssignSlot(hotbarIdx, newEntry);
            _hotbar.SelectSlot(hotbarIdx);

            if (payload.Kind == DragPayloadKind.Hotbar && payload.SourceHotbarIndex >= 0)
            {
                if (payload.SourceHotbarIndex == hotbarIdx)
                    _hotbar.AssignSlot(hotbarIdx, newEntry);
                else
                    _hotbar.AssignSlot(payload.SourceHotbarIndex, replaced);
            }

            _status = newEntry?.GetValueOrDefault("name") is string n
                ? $"Assigned {n} to hotbar slot {Hotbar.KeyLabels[hotbarIdx]}."
                : $"Hotbar slot {Hotbar.KeyLabels[hotbarIdx]} updated.";
        }
        else if (TryDropPayloadInWorld(payload, mouse.Position))
        {
            // dropped on ground
        }
        else if (payload.Kind == DragPayloadKind.Hotbar && payload.SourceHotbarIndex >= 0
                 && !Hotbar.TryGetSlotIndexAt(mouse.Position, out _)
                 && !_windows.IsPointOverOpenWindow(mouse.Position)
                 && !IsOverHotbar(mouse.Position))
        {
            _hotbar.AssignSlot(payload.SourceHotbarIndex, null);
            _status = "Removed ability from hotbar.";
        }

        _dragDrop.End();
    }

    private void DrawHotbarTooltip(SpriteBatch sb, SpriteFont font)
    {
        if (!Hotbar.TryGetSlotIndexAt(Mouse.GetState().Position, out var idx)) return;
        var entry = _hotbar.Slots[idx].Entry;
        if (entry == null) return;

        AbilityTooltipDraw.DrawHotbarEntry(sb, font, entry, Hotbar.GetSlotBounds(idx),
            new Point(GameViewport.Width, GameViewport.Height));
    }

    internal void DrawCustomCursor()
    {
        var sb = DeathbornGame.Instance.SpriteBatch;
        var mouse = Mouse.GetState().Position;
        var cursorKind = UiCursorKind.Normal;
        Rectangle? overlayRect = IsLocalDeadForUi() ? null : Hotbar.GetSlotBounds(_hotbar.SelectedIndex);

        if (_housePlacing)
        {
            cursorKind = _housePlaceValid ? UiCursorKind.Hover : UiCursorKind.Blocked;
            overlayRect = null;
        }
        else if (Hotbar.TryGetSlotIndexAt(mouse, out var hotbarIdx))
        {
            var entry = _hotbar.Slots[hotbarIdx].Entry;
            if (entry != null)
                cursorKind = IsEntryBlocked(entry, hotbarIdx, null) ? UiCursorKind.Blocked : UiCursorKind.Hover;
        }
        else if (_windows.Inventory.IsOpen && _windows.Inventory.TryGetSlotAt(mouse, out var invIdx, out var invRect))
        {
            overlayRect = invRect;
            var slot = _inventory.Slots[invIdx];
            if (!slot.IsEmpty && slot.ItemId != null)
            {
                var entry = ItemCatalog.ToHotbarEntry(slot.ItemId, invIdx);
                cursorKind = IsEntryBlocked(entry, null, invIdx) ? UiCursorKind.Blocked : UiCursorKind.Hover;
            }
        }
        else if (_hovered != null || _hoveredDoorHouse != null)
        {
            cursorKind = UiCursorKind.Hover;
        }

        sb.Begin(samplerState: SamplerState.PointClamp);
        if (overlayRect is { } rect && !_worldMap.IsOpen)
        {
            if (!(_windows.Inventory.IsOpen && _windows.Inventory.TryGetSlotAt(mouse, out _, out _))
                && FarmRpgInventoryUi.IsLoaded)
                FarmRpgInventoryUi.DrawHotbarSelection(sb, rect);
            else
                UiCursorTheme.DrawSlotOverlay(sb, rect);
        }
        // The tool or crop itself is the cursor over soil; the pointer shows everywhere else.
        var farmIcon = FarmCursorIcon(out var farmAlpha);
        if (farmIcon == null || !FarmIconAtlas.TryDrawAt(sb, farmIcon, new Vector2(mouse.X, mouse.Y), FarmCursorScale, farmAlpha))
            UiCursorTheme.DrawCursor(sb, mouse, cursorKind);
        sb.End();
    }

    /// <summary>
    /// Icon beside the pointer for the farm action under it: the crop to harvest, or the tool or seeds
    /// in hand. Faded when the soil is out of reach, so it reads as "not from here".
    /// </summary>
    private string? FarmCursorIcon(out float alpha)
    {
        alpha = _farmHoverInRange ? 1f : 0.4f;
        if (!_farmHoverOk)
        {
            alpha = 1f;
            return null;
        }
        if (FindFarmTile(_farmHoverTx, _farmHoverTy) is { Ready: true } tile)
            return tile.Crop;
        var itemId = SelectedHotbarItemId();
        return FarmCatalog.IsTool(itemId) || FarmCatalog.IsSeed(itemId) ? itemId : null;
    }

    /// <summary>Same 2x scale as the pointer, so the tool cursor takes the pointer's place.</summary>
    private const float FarmCursorScale = 2f;

    private bool IsEntryBlocked(Dictionary<string, object> entry, int? hotbarIndex, int? inventoryIndex)
    {
        if (hotbarIndex is int hi && _hotbar.Slots[hi].IsOnCooldown)
            return true;
        if (inventoryIndex is int ii && _inventory.Slots[ii].IsOnCooldown)
            return true;

        if (entry.GetValueOrDefault("fromInventory") is true && !HasLinkedInventoryItem(entry))
            return true;

        var id = entry.GetValueOrDefault(HotbarEntry.IdKey) as string;
        var info = id != null ? AbilityCatalog.Get(id) : null;
        var local = FindLocalPlayer();
        if (info != null && local != null && !AbilityResourceCosts.CanAfford(local.Stats, info))
            return true;

        return false;
    }

    private bool HasLinkedInventoryItem(Dictionary<string, object> entry)
    {
        if (entry.TryGetValue(HotbarEntry.InventorySlotKey, out var slotObj))
        {
            var slot = slotObj switch
            {
                int i => i,
                long l => (int)l,
                _ => -1,
            };
            if (slot >= 0)
                return _inventory.CountAt(slot) > 0;
        }

        var itemId = entry.GetValueOrDefault("itemId") as string
            ?? entry.GetValueOrDefault(HotbarEntry.IdKey) as string;
        return itemId != null && _inventory.CountOf(itemId) > 0;
    }

    private static bool IsOverHotbar(Point p)
    {
        Hotbar.GetBarLayout(out var x0, out var y);
        var totalW = 10 * Hotbar.SlotWidth + 9 * Hotbar.SlotGap;
        var bar = new Rectangle(x0 - Hotbar.BarPadding, y - Hotbar.BarPadding,
            totalW + Hotbar.BarPadding * 2, Hotbar.SlotHeight + Hotbar.BarPadding * 2);
        return bar.Contains(p);
    }

    private void OnNewLifeRequested() => _screens.Change(new CharacterCreateScreen(_screens));

    private void OnLogoutRequested() => _ = LogoutAsync();

    private void OnReturnToLoginRequested() => _ = ReturnToLoginAsync();

    private async Task LogoutAsync()
    {
        float? stamina = null;
        float? mana = null;
        if (_players.TryGetValue(_screens.Net.LocalCharacterId, out var local))
        {
            stamina = local.Stats.Stamina;
            mana = local.Stats.Mana;
        }
        await _screens.Net.LogoutWorldAsync(stamina, mana);
        _screens.Net.ClearWorldSession();
        _screens.Change(new LoginScreen(_screens));
    }

    private async Task ReturnToLoginAsync()
    {
        if (!_disconnectMode)
            return;
        _disconnectMode = false;
        await _screens.Net.DisconnectWorldAsync();
        _screens.Net.ClearWorldSession();
        _screens.Change(new LoginScreen(_screens));
    }

    private void UpdateDisconnectMode(Point mouse)
    {
        var clicked = Mouse.GetState().LeftButton == ButtonState.Pressed
            && _prevMouse.LeftButton == ButtonState.Released;
        _disconnectOverlay.Update(mouse, clicked);
    }

    private void DrawWorldMapOverlay(SpriteBatch sb, SpriteFont font)
    {
        if (!_worldMap.IsOpen) return;
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return;

        sb.Begin(samplerState: SamplerState.PointClamp);
        _worldMap.Draw(sb, font, DeathbornGame.Instance.FontSmall, local.Position, _npcs.Values, LocalHomestead());
        sb.End();
    }

    private void DrawChatOverlay(SpriteBatch sb, SpriteFont font, float zoom)
    {
        if (!_chat.IsOpen) return;
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return;

        var screenPos = WorldToScreen(local.Position);
        sb.Begin();
        _chat.Draw(sb, font, screenPos, zoom);
        sb.End();
    }

    private Vector2 ReadMoveDir(KeyboardState kb)
    {
        var dir = Vector2.Zero;
        if (kb.IsKeyDown(Keys.W) || kb.IsKeyDown(Keys.Up)) dir.Y -= 1;
        if (kb.IsKeyDown(Keys.S) || kb.IsKeyDown(Keys.Down)) dir.Y += 1;
        if (kb.IsKeyDown(Keys.A) || kb.IsKeyDown(Keys.Left)) dir.X -= 1;
        if (kb.IsKeyDown(Keys.D) || kb.IsKeyDown(Keys.Right)) dir.X += 1;
        if (dir.LengthSquared() > 0.0001f)
            return dir.LengthSquared() > 1 ? Vector2.Normalize(dir) : dir;

        var pad = GamePad.GetState(PlayerIndex.One);
        if (pad.IsConnected)
        {
            var stick = pad.ThumbSticks.Left;
            const float deadzone = 0.2f;
            if (stick.LengthSquared() > deadzone * deadzone)
                return Vector2.Normalize(new Vector2(stick.X, -stick.Y));
        }

        return Vector2.Zero;
    }

    private static string MovementLabel(PlayerEntity? local)
    {
        if (local == null || !local.IsMoving) return "idle";
        return local.IsRunning ? "running" : "walking";
    }

    private bool TryPayAbilityCost(string abilityId)
    {
        var local = FindLocalPlayer();
        if (local == null) return false;
        var info = AbilityCatalog.Get(abilityId);
        if (info == null) return true;
        if (AbilityResourceCosts.TrySpend(local.Stats, info, out var message))
            return true;
        _status = message;
        return false;
    }

    private Vector2 ScreenCenter => GameViewport.Center;

    private Vector2 WorldToScreen(Vector2 world)
    {
        if (FindLocalPlayer() is { InsideHouseId: > 0 })
            return ScreenCenter + (world - _camera) * GameViewport.WorldZoom;
        return (world - _camera) * GameViewport.ExteriorTerrainZoom + ScreenCenter;
    }

    private Vector2 ScreenToWorld(Point screen)
    {
        if (FindLocalPlayer() is { InsideHouseId: > 0 })
            return _camera + (new Vector2(screen.X, screen.Y) - ScreenCenter) / GameViewport.WorldZoom;
        return (new Vector2(screen.X, screen.Y) - ScreenCenter) / GameViewport.ExteriorTerrainZoom + _camera;
    }

    private void UpdateInteractFocus(Point mouseScreen)
    {
        var mouseWorld = ScreenToWorld(mouseScreen);
        // Crop tiles get the square mouse-hover highlight only: no proximity ring, no extra hover ring.
        var nearest = FindNearestInRange(_camera);
        if (nearest is { Kind: InteractableKind.FarmPlot })
            nearest = null;
        var underMouse = FindAtPoint(mouseWorld);
        if (underMouse is { Kind: InteractableKind.FarmPlot })
            underMouse = null;
        _hoveredDoorHouse = InteriorHouse() == null
            ? HousingConstants.FindDoorPlateAt(WorldZones.Houses, mouseWorld)
            : null;

        if (_focused != nearest)
        {
            if (_focused != null) _focused.Highlighted = false;
            _focused = nearest;
            if (_focused != null && _focused != _hovered) _focused.Highlighted = true;
        }

        if (_hovered != underMouse)
        {
            if (_hovered != null && _hovered != _focused) _hovered.Highlighted = false;
            _hovered = underMouse;
            if (_hovered != null) _hovered.Highlighted = true;
            else if (_focused != null) _focused.Highlighted = true;
        }
    }

    private void UpdateInteractPrompt()
    {
        var local = FindLocalPlayer();
        if (local is { InsideHouseId: > 0 })
        {
            var house = InteriorHouse();
            if (house != null && HousingConstants.IsNearInteriorExit(local.Position, house.Center))
                _interactPrompt = "Walk into the door to exit  (or [E])";
            else
                _interactPrompt = "Walk to the bottom door to leave";
            return;
        }

        var atDoor = HousingConstants.FindDoorAt(WorldZones.Houses, _camera);
        if (atDoor != null)
        {
            _interactPrompt = $"[E] Enter {atDoor.DisplayName(_screens.Net.LocalCharacterId)}  (or click the door)";
            return;
        }

        if (_hoveredDoorHouse != null
            && Vector2.Distance(_camera, HousingConstants.DoorWorldPosition(_hoveredDoorHouse.Center)) <= Config.InteractRange)
        {
            _interactPrompt = $"Click to enter {_hoveredDoorHouse.DisplayName(_screens.Net.LocalCharacterId)}";
            return;
        }

        if (_focused != null)
            _interactPrompt = $"[E] Interact with {_focused.DisplayName}  (or click)";
        else if (_farmHoverOk)
            _interactPrompt = FarmHoverPrompt();
        else if (local != null && NearestReadyCrop(local.Position) is { } ready)
            _interactPrompt = $"[E] Harvest {FarmCatalog.Crop(ready.Crop)?.Name ?? ready.Crop}  (or click)";
        else if (_fishHoverOk)
            _interactPrompt = "[Click] Cast your line";
        else if (_hovered != null)
        {
            _interactPrompt = _hovered.IsInRange(_camera)
                ? $"Click to interact with {_hovered.DisplayName}"
                : $"Too far - move closer to {_hovered.DisplayName}";
        }
        else _interactPrompt = "";
    }

    private InteractableEntity? FindAtPoint(Vector2 worldPos)
    {
        InteractableEntity? best = null;
        var bestDist = float.MaxValue;
        foreach (var obj in _interactables)
        {
            if (!obj.IsNearPoint(worldPos)) continue;
            var d = Vector2.DistanceSquared(obj.Position, worldPos);
            if (d < bestDist) { bestDist = d; best = obj; }
        }
        return best;
    }

    private PlayerEntity? FindPlayerAtPoint(Vector2 worldPos)
    {
        var pickRadius = PlayerEntity.Radius * 1.5f;
        PlayerEntity? best = null;
        var bestDist = float.MaxValue;
        var interiorId = InteriorHouse()?.Id;
        foreach (var p in _players.Values)
        {
            if (p.IsLocal || p.IsDead) continue;
            if (interiorId is long hid)
            {
                if (p.InsideHouseId != hid) continue;
            }
            else if (p.InsideHouseId > 0)
            {
                continue;
            }
            var d = Vector2.DistanceSquared(p.Position, worldPos);
            if (d > pickRadius * pickRadius) continue;
            if (d < bestDist)
            {
                bestDist = d;
                best = p;
            }
        }
        return best;
    }

    private void UpdatePlayerHover(Point mouseScreen)
    {
        _hoveredPlayer = FindPlayerAtPoint(ScreenToWorld(mouseScreen));
    }

    private void HandleRightClick(Point mouseScreen)
    {
        var player = FindPlayerAtPoint(ScreenToWorld(mouseScreen));
        if (player == null) return;

        var canAdd = !_friends.IsFriendCharacter(player.Id) && !_friends.HasPendingOutCharacter(player.Id);
        _playerContextMenu.Open(mouseScreen, player.Id, player.Name, canAdd, canWhisper: true);
    }

    private void OnPlayerContextMenu(PlayerContextAction action, long characterId, string name)
    {
        switch (action)
        {
            case PlayerContextAction.AddFriend:
                _screens.Net.SendFriendAdd(characterId);
                _status = $"Friend request sent to {name}.";
                _notifications.Push("Friend Request Sent", name, NotificationKind.Info);
                break;
            case PlayerContextAction.Whisper:
                _windows.Friends.OpenWhisper(characterId, name);
                break;
        }
    }

    private void OnFriendsUpdated(FriendsData data)
    {
        foreach (var entry in data.Friends)
        {
            if (entry.PendingIn && _knownFriendRequests.Add(entry.CharacterId))
                _notifications.Push("Friend Request", $"{entry.Name} wants to be friends.", NotificationKind.Info);
            if (!entry.PendingIn)
                _knownFriendRequests.Remove(entry.CharacterId);
        }
        _friends.Apply(data);
    }

    private void OnPrivateMessage(PmData data)
    {
        _friends.AddMessage(data, _screens.Net.LocalCharacterId);
        if (!data.Outgoing)
        {
            _status = $"Whisper from {data.FromName}: {data.Text}";
            _notifications.Push($"Whisper from {data.FromName}", data.Text, NotificationKind.Quest, duration: 6f);
            if (!_windows.Friends.IsOpen)
                _windows.Friends.OpenWhisper(data.FromCharacterId, data.FromName);
        }
    }

    private InteractableEntity? FindNearestInRange(Vector2 from)
    {
        InteractableEntity? best = null;
        var bestDist = float.MaxValue;
        foreach (var obj in _interactables)
        {
            if (!obj.IsInRange(from)) continue;
            var d = Vector2.DistanceSquared(obj.Position, from);
            if (d < bestDist) { bestDist = d; best = obj; }
        }
        return best;
    }

    private void TryInteractNearest()
    {
        CancelHarvestPickup();
        if (TryHouseDoorInteract()) return;
        if (TryHarvestNearbyCrop()) return;
        var target = FindNearestInRange(_camera);
        if (target == null) { _status = "Nothing in range to interact with."; return; }
        PerformInteract(target);
    }

    private void HandleLeftClick(Point mouseScreen)
    {
        CancelHarvestPickup();
        var world = ScreenToWorld(mouseScreen);
        if (TryHouseDoorInteract(world)) return;
        if (TryFarmAtWorld(world, fromClick: true)) return;
        if (TryFishAtWorld(world)) return;
        if (TryCookAtWorld(world)) return;
        var target = FindAtPoint(world);
        if (target != null && target.IsInRange(_camera))
            PerformInteract(target);
        else
            TryUseSelectedHotbarSlot();
    }

    private void TryUseSelectedHotbarSlot()
    {
        CancelHarvestPickup();
        if (_ghostMode || IsLocalDyingOrDead()) return;

        var idx = _hotbar.SelectedIndex;
        var slot = _hotbar.Slots[idx];
        if (slot.Entry == null) return;

        if (slot.IsOnCooldown)
        {
            OnHotbarCooldownBlocked(idx, slot.CooldownRemaining);
            return;
        }

        slot.Flash = true;
        TryUseEntry(idx, slot.Entry);
    }

    private bool TryMeleeAttackInternal(Vector2 aimDir)
    {
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return false;
        if (!local.StartAttack(aimDir)) return false;
        SfxPlayer.PlaySwordSwing();
        _screens.Net.SendPlayerAction(PlayerActions.MeleeAttack, aimDir.X, aimDir.Y);
        return true;
    }

    /// <summary>Facing/attack direction from movement keys, stick, or last held direction.</summary>
    private Vector2 GetInputAimDirection()
    {
        if (_moveDir.LengthSquared() > 0.0001f)
            return Vector2.Normalize(_moveDir);

        if (_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)
            && local.AimDir.LengthSquared() > 0.01f)
            return Vector2.Normalize(local.AimDir);

        return new Vector2(0, 1);
    }

    /// <summary>Cardinal aim for 4-dir melee animations.</summary>
    private Vector2 GetAimDirection() => PlayerEntity.CardinalFacing(GetInputAimDirection());

    private bool CastProjectileSpell(string abilityId, ProjectileDefinition def, ProjectileStyle style, float castLock, string status)
    {
        if (!TryPayAbilityCost(abilityId)) return false;
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return false;
        if (local.IsBusy) return false;

        var dir = GetAimDirection();
        local.StartAbilityLock(castLock);
        local.MoveDir = dir;

        var origin = local.GetProjectileSpawnPoint(dir);
        AddSpellProjectile(origin, dir, local.Id, def, style);
        _screens.Net.SendCastSpell(def.Id, dir.X, dir.Y);
        _status = status;
        return true;
    }

    private bool CastFireball(ProjectileDefinition? definition = null)
    {
        var ok = CastProjectileSpell(
            "fireball",
            definition ?? ProjectileDefinitions.Fireball,
            ProjectileStyle.Fire,
            Config.FireballCastLockDuration,
            "You cast Fireball.");
        if (ok) SfxPlayer.PlayFireball();
        return ok;
    }

    private bool CastIceShard()
    {
        var ok = CastProjectileSpell(
            "ice_shard",
            ProjectileDefinitions.IceShard,
            ProjectileStyle.Ice,
            Config.IceShardCastLockDuration,
            "You cast Ice Shard.");
        if (ok) SfxPlayer.PlayIceShard();
        return ok;
    }

    private bool CastPoisonBolt()
    {
        var ok = CastProjectileSpell(
            "poison_bolt",
            ProjectileDefinitions.PoisonBolt,
            ProjectileStyle.Poison,
            Config.PoisonBoltCastLockDuration,
            "You cast Poison Bolt.");
        if (ok) SfxPlayer.PlayIceShard();
        return ok;
    }

    private void AddSpellProjectile(
        Vector2 origin,
        Vector2 dir,
        long ownerId,
        ProjectileDefinition def,
        ProjectileStyle style)
    {
        var proj = SpellProjectile.Spawn(origin, dir, ownerId, def, style);
        if (style == ProjectileStyle.Fire)
            proj.OnImpact = SfxPlayer.PlayFireballImpact;
        _effects.Add(proj);
    }

    private bool CastArcBolt()
    {
        if (!TryPayAbilityCost("arc_bolt")) return false;
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return false;
        if (local.IsBusy) return false;

        var dir = GetInputAimDirection();
        local.StartAbilityLock(Config.ArcBoltCastLockDuration);
        local.MoveDir = PlayerEntity.CardinalFacing(dir);

        var target = FindArcBoltTarget(local.Position, dir, local.Id);
        if (target != null)
        {
            _effects.Add(new ArcBoltEffect(local.Position, target.Value.Position, local.Id));
            ReportAbilityHit(local.Id, target.Value.Id, Config.ArcBoltDamage, "arc_bolt");
        }
        else
        {
            var end = local.Position + dir * Config.ArcBoltRange;
            _effects.Add(new ArcBoltEffect(local.Position, end, local.Id));
        }

        _screens.Net.SendCastSpell("arc_bolt", dir.X, dir.Y);
        _status = target != null ? "Arc Bolt strikes!" : "Arc Bolt fizzles.";
        return true;
    }

    private bool CastBloodBolt()
    {
        if (!TryPayAbilityCost("blood_bolt")) return false;
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return false;
        if (local.IsBusy) return false;

        var dir = GetInputAimDirection();
        local.StartAbilityLock(Config.BloodBoltCastLockDuration);
        local.MoveDir = PlayerEntity.CardinalFacing(dir);

        var target = FindArcBoltTarget(local.Position, dir, local.Id);
        if (target != null)
        {
            _effects.Add(new ArcBoltEffect(local.Position, target.Value.Position, local.Id, "blood_bolt"));
            ReportAbilityHit(local.Id, target.Value.Id, Config.BloodBoltDamage, "blood_bolt");
        }
        else
        {
            var end = local.Position + dir * Config.ArcBoltRange;
            _effects.Add(new ArcBoltEffect(local.Position, end, local.Id, "blood_bolt"));
        }

        _screens.Net.SendCastSpell("blood_bolt", dir.X, dir.Y);
        _status = target != null ? "Blood Bolt tears through your foe!" : "Blood Bolt fizzles.";
        return true;
    }

    private bool CastPoisonCloud()
    {
        if (!TryPayAbilityCost("poison_cloud")) return false;
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return false;
        if (local.IsBusy) return false;

        var dir = GetInputAimDirection();
        local.StartAbilityLock(Config.PoisonCloudCastLockDuration);
        local.MoveDir = PlayerEntity.CardinalFacing(dir);

        _effects.Add(new PoisonCloudEffect(local.Position, local.Id));
        _screens.Net.SendCastSpell("poison_cloud", dir.X, dir.Y);
        _status = "You release a Poison Cloud.";
        return true;
    }

    private bool UseBandage()
    {
        if (!TryPayAbilityCost("bandage")) return false;
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return false;
        if (local.IsBandaging) return false;

        _screens.Net.SendAbilityUse("bandage");
        local.StartAbilityLock(0.55f);
        local.StartBandageHoT();
        _status = "Bandage applied — healing over time.";
        return true;
    }

    private bool CastShieldBash()
    {
        if (!TryPayAbilityCost("shield_bash")) return false;
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return false;
        var dir = GetAimDirection();
        if (!local.StartMeleeAbility(MeleeAbilityDefinitions.ShieldBash, dir)) return false;
        _screens.Net.SendCastSpell("shield_bash", dir.X, dir.Y);
        _status = "Shield Bash!";
        return true;
    }

    private bool CastWhirlwind()
    {
        if (!TryPayAbilityCost("whirlwind")) return false;
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return false;
        var dir = GetAimDirection();
        if (!local.StartWhirlwind()) return false;
        _effects.Add(new WhirlwindEffect(local.Position, local.Id, Config.WhirlwindDuration));
        _screens.Net.SendCastSpell("whirlwind", dir.X, dir.Y);
        _status = "Whirlwind!";
        return true;
    }

    private bool CastWarriorDash()
    {
        if (!TryPayAbilityCost("warrior_dash")) return false;
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return false;
        var dir = GetInputAimDirection();
        var start = local.Position;
        if (!local.StartDash(dir, Config.WarriorDashDistance, Config.WarriorDashDuration)) return false;
        _effects.Add(new DashTrailEffect(start, dir, local.Id, Config.WarriorDashDuration));
        _screens.Net.SendCastSpell("warrior_dash", dir.X, dir.Y, start.X, start.Y);
        _status = "Charge!";
        return true;
    }

    private bool UseBattleShout()
    {
        if (!TryPayAbilityCost("battle_shout")) return false;
        _screens.Net.SendAbilityUse("battle_shout");
        _status = "Battle Shout — damage increased!";
        return true;
    }

    private bool UseIronSkin()
    {
        if (!TryPayAbilityCost("iron_skin")) return false;
        _screens.Net.SendAbilityUse("iron_skin");
        _status = "Iron Skin — damage reduced!";
        return true;
    }

    private bool CastHunterMark()
    {
        if (!TryPayAbilityCost("hunter_mark")) return false;
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return false;
        var dir = GetInputAimDirection();
        local.StartAbilityLock(0.3f);
        local.MoveDir = PlayerEntity.CardinalFacing(dir);
        _screens.Net.SendCastSpell("hunter_mark", dir.X, dir.Y);
        _status = "Hunter's Mark cast.";
        return true;
    }

    private bool UseSecondWind()
    {
        if (!TryPayAbilityCost("second_wind")) return false;
        _screens.Net.SendAbilityUse("second_wind");
        _status = "Second Wind — recovering health.";
        return true;
    }

    private void UpdateHunterMarks(float dt)
    {
        foreach (var id in _hunterMarks.Keys.ToList())
        {
            _hunterMarks[id] -= dt;
            if (_hunterMarks[id] <= 0f)
                _hunterMarks.Remove(id);
        }
    }

    private void OnPlayerBuff(PlayerBuffData data)
    {
        if (data.Duration <= 0)
        {
            if (data.BuffId == "hunter_mark" && data.MarkTargetId > 0)
                _hunterMarks.Remove(data.MarkTargetId);
            if (data.PlayerId == _screens.Net.LocalCharacterId)
                _buffTracker.Remove(data.BuffId);
            return;
        }

        var remaining = data.Remaining > 0 ? data.Remaining : data.Duration;
        var duration = data.Duration >= remaining ? data.Duration : remaining;

        if (data.BuffId == "hunter_mark" && data.MarkTargetId > 0)
            _hunterMarks[data.MarkTargetId] = (float)remaining;

        if (data.PlayerId != _screens.Net.LocalCharacterId) return;

        _buffTracker.Apply(data.BuffId, (float)remaining, (float)duration, data.MarkTargetId);
        // Skip cast SFX / status toast when restoring a paused buff after login.
        var isFresh = remaining >= duration - 0.5;
        if (!isFresh) return;
        if (data.BuffId == "battle_shout")
            SfxPlayer.PlayBattleShout();
        else if (data.BuffId == "iron_skin")
            SfxPlayer.PlayHolySpell();
        var (name, desc, _) = BuffCatalog.Describe(data.BuffId);
        _status = $"{name}: {desc}";
    }

    private (long Id, Vector2 Position)? FindArcBoltTarget(Vector2 origin, Vector2 facing, long selfId)
    {
        (long Id, Vector2 Position)? best = null;
        var bestDist = Config.ArcBoltRange * Config.ArcBoltRange;

        void Consider(long id, Vector2 pos)
        {
            var to = pos - origin;
            var distSq = to.LengthSquared();
            if (distSq > bestDist || distSq < 1f) return;
            if (Vector2.Dot(Vector2.Normalize(to), facing) < 0.35f) return;
            bestDist = distSq;
            best = (id, pos);
        }

        foreach (var (id, player) in _players)
        {
            if (id == selfId || player.IsDead) continue;
            Consider(id, player.Position);
        }

        foreach (var (id, npc) in _npcs)
        {
            if (!npc.IsAttackable) continue;
            NpcHitboxes.GetWorldAabb(npc, NpcHitboxes.HitTestAnchor(npc), out var center, out _, out _);
            Consider(id, center);
        }

        return best;
    }

    private void OnProjectileSpawned(ProjectileSpawnData data)
    {
        if (data.OwnerId == _screens.Net.LocalCharacterId) return;

        var dir = new Vector2((float)data.DirX, (float)data.DirY);
        var origin = new Vector2((float)data.X, (float)data.Y);
        var spellId = data.SpellId ?? "fireball";
        if (spellId == "ice_shard")
        {
            AddSpellProjectile(origin, dir, data.OwnerId, ProjectileDefinitions.IceShard, ProjectileStyle.Ice);
            SfxPlayer.PlayIceShard();
        }
        else if (spellId == "poison_bolt")
        {
            AddSpellProjectile(origin, dir, data.OwnerId, ProjectileDefinitions.PoisonBolt, ProjectileStyle.Poison);
            SfxPlayer.PlayIceShard();
        }
        else
        {
            AddSpellProjectile(origin, dir, data.OwnerId, ProjectileDefinitions.Fireball, ProjectileStyle.Fire);
            SfxPlayer.PlayFireball();
        }
    }

    private void OnSpellEffectSpawned(SpellEffectSpawnData data)
    {
        if (data.SpellId != "poison_cloud") return;
        if (data.OwnerId == _screens.Net.LocalCharacterId) return;
        _effects.Add(new PoisonCloudEffect(new Vector2((float)data.X, (float)data.Y), data.OwnerId));
    }

    private void OnPlayerAction(PlayerActionData data)
    {
        if (!_players.TryGetValue(data.PlayerId, out var player)) return;

        var isLocal = data.PlayerId == _screens.Net.LocalCharacterId;
        if (isLocal && data.Action == PlayerActions.MeleeAttack && player.IsBusy)
            return;
        if (isLocal && data.Action is PlayerActions.WarriorDash or PlayerActions.Whirlwind)
            return;

        var dir = new Vector2((float)data.DirX, (float)data.DirY);
        if (dir.LengthSquared() < 0.01f)
            dir = player.FacingDir;
        else
            dir = Vector2.Normalize(dir);

        player.PlayAction(data.Action, dir, data.TargetId);

        if (data.PlayerId == _screens.Net.LocalCharacterId) return;

        switch (data.Action)
        {
            case PlayerActions.CastArcBolt:
            case PlayerActions.CastBloodBolt:
                if (_players.TryGetValue(data.PlayerId, out var caster))
                {
                    var abilityId = data.Action == PlayerActions.CastBloodBolt ? "blood_bolt" : "arc_bolt";
                    var target = FindArcBoltTarget(caster.Position, dir, caster.Id);
                    var end = target?.Position ?? caster.Position + dir * Config.ArcBoltRange;
                    _effects.Add(new ArcBoltEffect(caster.Position, end, data.PlayerId, abilityId));
                }
                break;
            case PlayerActions.UseBandage:
                player.StartBandageHoT();
                break;
            case PlayerActions.Whirlwind:
                _effects.Add(new WhirlwindEffect(player.Position, player.Id, Config.WhirlwindDuration));
                break;
            case PlayerActions.WarriorDash:
                _effects.Add(new DashTrailEffect(player.Position, dir, player.Id, Config.WarriorDashDuration));
                break;
        }
    }

    private void OnChatSubmitted(string text)
    {
        if (_players.TryGetValue(_screens.Net.LocalCharacterId, out var local))
            local.ShowChatMessage(text);
        _screens.Net.SendChatMessage(text);
    }

    private void OnChatTypingChanged(bool typing)
    {
        if (_players.TryGetValue(_screens.Net.LocalCharacterId, out var local))
            local.IsTyping = typing;
        _screens.Net.SendChatTyping(typing);
    }

    private void OnChatMessage(ChatMessageData data)
    {
        if (!_players.TryGetValue(data.PlayerId, out var player)) return;
        player.ShowChatMessage(data.Text);
    }

    private void OnChatTyping(ChatTypingData data)
    {
        if (data.PlayerId == _screens.Net.LocalCharacterId) return;
        if (!_players.TryGetValue(data.PlayerId, out var player)) return;
        player.IsTyping = data.Typing;
    }

    private void UpdateProjectiles(float dt)
    {
        var localId = _screens.Net.LocalCharacterId;
        foreach (var effect in _effects)
        {
            var ownerId = effect.OwnerId;
            effect.Update(dt, _players, _npcs, _interactables, ownerId == localId,
                (targetId, damage) => ReportAbilityHit(ownerId, targetId, damage, effect.AbilityId),
                (npcId, damage) => ReportAbilityHitNpc(ownerId, npcId, damage, effect.AbilityId));
        }

        ResolveProjectileClashes();
        _effects.RemoveAll(e => !e.Alive);
    }

    private void ReportAbilityHitNpc(long attackerId, long targetNpcId, int damage, string ability)
    {
        if (damage <= 0 || targetNpcId >= 0) return;
        if (!_npcs.ContainsKey(targetNpcId)) return;
        if (attackerId == _screens.Net.LocalCharacterId)
            _screens.Net.SendAbilityHitNpc(targetNpcId, damage, ability);
    }

    private void ReportAbilityHit(long attackerId, long targetId, int damage, string ability)
    {
        if (damage <= 0) return;
        if (targetId < 0)
        {
            ReportAbilityHitNpc(attackerId, targetId, damage, ability);
            return;
        }
        if (!_players.TryGetValue(attackerId, out var attacker)) return;
        if (!_players.TryGetValue(targetId, out var target)) return;
        if (!WorldZones.AllowPvP(attacker.Position, target.Position))
        {
            if (attackerId == _screens.Net.LocalCharacterId)
                _status = WorldZones.WorldBossEventActive
                    ? "PvP disabled during world boss event."
                    : "Cannot attack here — safe zone.";
            return;
        }

        if (attackerId == _screens.Net.LocalCharacterId)
            _screens.Net.SendAbilityHit(targetId, damage, ability);
    }

    /// <summary>A new zone must hold this long before it counts, so walking a border does not flicker.</summary>
    private const float ZoneSettleSeconds = 0.8f;
    /// <summary>The same zone is not announced again within this window.</summary>
    private const float ZoneRepeatCooldownSeconds = 45f;

    private string? _pendingZoneId;
    private float _pendingZoneSeconds;
    private float _zoneClock;
    private readonly Dictionary<string, float> _zoneAnnouncedAt = new();

    private void UpdateZonePresence(PlayerEntity? local, float dt)
    {
        _zoneClock += dt;
        if (local == null || local.IsDead || _ghostMode) return;

        var localId = _screens.Net.LocalCharacterId;
        var town = WorldZones.ZoneAt(local.Position);
        var house = town == null ? WorldZones.HouseAt(local.Position) : null;

        string id;
        string name;
        bool safe;

        if (town != null)
        {
            id = town.Id;
            name = town.Name;
            safe = town.Safe;
        }
        else if (house != null)
        {
            id = house.ZoneId;
            name = house.DisplayName(localId);
            safe = true;
        }
        else
        {
            id = WorldZones.WildernessId;
            name = "The Wilderness";
            safe = false;
        }

        if (!_zonePresenceInitialized)
        {
            _zonePresenceInitialized = true;
            _currentZoneId = id;
            _zoneBanner.SetPersistentZone(name, safe);
            if (safe)
                AnnounceZone(id, name, safe, wasSafe: true);
            return;
        }

        if (id == _currentZoneId)
        {
            _pendingZoneId = null;
            return;
        }

        if (id != _pendingZoneId)
        {
            _pendingZoneId = id;
            _pendingZoneSeconds = 0f;
            return;
        }

        _pendingZoneSeconds += dt;
        if (_pendingZoneSeconds < ZoneSettleSeconds) return;

        var wasSafe = _currentZoneId != WorldZones.WildernessId;
        _currentZoneId = id;
        _pendingZoneId = null;
        _zoneBanner.SetPersistentZone(name, safe);
        _status = safe ? $"Entered {name}. PvP is off." : "Left the safe zone. PvP is on.";
        AnnounceZone(id, name, safe, wasSafe);
    }

    /// <summary>Shows the entry banner unless this zone was announced recently.</summary>
    private void AnnounceZone(string id, string name, bool safe, bool wasSafe)
    {
        if (_zoneAnnouncedAt.TryGetValue(id, out var at) && _zoneClock - at < ZoneRepeatCooldownSeconds)
            return;
        _zoneAnnouncedAt[id] = _zoneClock;

        if (safe)
            _zoneBanner.ShowEnter(name, "PvP disabled - safe haven");
        else if (wasSafe)
            _zoneBanner.ShowEnter("The Wilderness", "PvP enabled - watch your back", wilderness: true);
    }

    private void OnSkillXpGain(SkillXpGainData data)
    {
        var name = SkillDefinitions.DisplayName(data.SkillId);
        var isLocal = data.PlayerId == _screens.Net.LocalCharacterId;
        var isCombat = data.SkillId is "attack" or "strength" or "defense" or "hitpoints";
        Vector2? xpPos = isLocal && !isCombat ? _lastInteractWorldPos : null;

        if (isLocal)
        {
            _skills.ApplyGain(data.SkillId, data.Xp, data.TotalXp);
            if (data.HpMax > 0 && _players.TryGetValue(data.PlayerId, out var local))
                local.SyncStats((float)data.Hp, (float)data.HpMax);
            SyncLocalStatsFromSkills();
        }

        _feedback.SpawnSkillXp(data.PlayerId, name, data.Amount, data.LeveledUp, data.Level, xpPos);
        if (data.LeveledUp && isLocal)
        {
            _feedback.SpawnLocalLevelUpBanner(name, data.Level);
            _notifications.Push("Level Up!", $"{name} is now level {data.Level}.", NotificationKind.Success, duration: 5f);
        }

        if (isLocal)
            _status = data.LeveledUp
                ? $"{name} level up! Now level {data.Level}."
                : $"+{data.Amount} {name} XP.";
    }

    private void SyncLocalStatsFromSkills()
    {
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return;
        local.Stats.Level = _skills.TotalLevel;
        var hpLevel = _skills.Level("hitpoints");
        var expectedMax = SkillDefinitions.HitpointsMax(hpLevel);
        if (local.Stats.HpMax < expectedMax)
        {
            local.Stats.HpMax = expectedMax;
            local.Stats.Hp = MathF.Min(local.Stats.Hp, local.Stats.HpMax);
        }
        local.Stats.ExpPercent = _skills.TotalXp > 0
            ? MathF.Min(100f, _skills.TotalXp / 1000f)
            : 0f;
    }

    private void ApplySpawnVitals()
    {
        if (!_players.TryGetValue(_screens.Net.LocalCharacterId, out var local)) return;
        var net = _screens.Net;
        if (net.SpawnHpMax > 0)
        {
            local.Stats.HpMax = MathF.Max(local.Stats.HpMax, net.SpawnHpMax);
            local.Stats.Hp = Math.Clamp(net.SpawnHp, 0f, local.Stats.HpMax);
        }
        local.Stats.Stamina = Math.Clamp(net.SpawnStamina, 0f, local.Stats.StaminaMax);
        local.Stats.Mana = Math.Clamp(net.SpawnMana, 0f, local.Stats.ManaMax);
    }

    private void OnPlayerHit(PlayerHitData data)
    {
        if (!_players.TryGetValue(data.TargetId, out var target)) return;
        if (data.HpMax > 0)
            target.SyncStats((float)data.Hp, (float)data.HpMax);
        target.ApplyHit(data.Damage);

        if (data.Damage > 0)
            _feedback.SpawnDamage(data.TargetId, data.Damage);
        else
            _feedback.SpawnMiss(data.TargetId);

        if (data.AttackerId < 0
            && data.Ability == "lightning_bolt"
            && _npcs.TryGetValue(data.AttackerId, out var boss))
        {
            _effects.Add(new ArcBoltEffect(boss.Position, target.Position, data.AttackerId, "lightning_bolt"));
        }
    }

    private void PlayHealSound(string ability, long playerId)
    {
        if (playerId != _screens.Net.LocalCharacterId) return;

        switch (ability)
        {
            case "second_wind":
                SfxPlayer.PlayHolySpell();
                break;
            case "bandage":
            case "health_potion":
                SfxPlayer.PlayHeal();
                break;
        }
    }

    private void OnPlayerHeal(PlayerHealData data)
    {
        if (!_players.TryGetValue(data.PlayerId, out var player)) return;
        if (data.HpMax > 0)
            player.SyncStats((float)data.Hp, (float)data.HpMax);

        _feedback.SpawnHeal(data.PlayerId, data.Amount);
        PlayHealSound(data.Ability, data.PlayerId);

        if (data.PlayerId == _screens.Net.LocalCharacterId)
            _status = data.Ability switch
            {
                "bandage" => $"+{data.Amount} HP from bandage ({(int)data.Hp}/{(int)data.HpMax}).",
                "second_wind" => $"+{data.Amount} HP from Second Wind ({(int)data.Hp}/{(int)data.HpMax}).",
                _ => $"+{data.Amount} HP ({(int)data.Hp}/{(int)data.HpMax}).",
            };
    }

    private void ResolveProjectileClashes()
    {
        for (var i = 0; i < _effects.Count; i++)
        {
            var a = _effects[i];
            if (!a.CanClash) continue;

            for (var j = i + 1; j < _effects.Count; j++)
            {
                var b = _effects[j];
                if (!b.CanClash) continue;

                var hit = a.HitRadius + b.HitRadius;
                if (Vector2.DistanceSquared(a.Position, b.Position) > hit * hit) continue;

                a.CancelByClash();
                b.CancelByClash();
            }
        }
    }

    private void PerformInteract(InteractableEntity target)
    {
        _lastInteractWorldPos = target.Position;
        if (target.Kind == InteractableKind.GroundItem && target.DropId > 0)
        {
            _screens.Net.SendPickupItem(target.DropId);
            _status = target.InteractMessage();
            return;
        }

        if (target.Kind == InteractableKind.Fishing)
        {
            if (TryFishAtWorld(target.Position))
            {
                _status = $"Casting at {target.DisplayName}...";
                return;
            }
            _fishing.Start(target.Id, target.DisplayName, _skills.Level("fishing"));
            _status = $"Casting at {target.DisplayName}...";
            return;
        }

        if (target.Kind == InteractableKind.FarmPlot)
        {
            TryFarmInteractable(target);
            return;
        }

        if (target.Kind == InteractableKind.FarmAnimal)
        {
            TryFarmInteractable(target);
            return;
        }

        if (target.Kind == InteractableKind.CookingFire)
        {
            TryCookAtStation(target);
            return;
        }

        if (target.Kind is InteractableKind.Furnace or InteractableKind.Anvil)
        {
            TrySmithAtStation(target);
            return;
        }

        if (target.NodeId > 0)
        {
            var mining = target.Kind == InteractableKind.Rock;
            _status = mining
                ? $"You mine the {target.DisplayName.ToLowerInvariant()}..."
                : $"You chop the {target.DisplayName.ToLowerInvariant()}...";
            if (FindLocalPlayer() is { } swinger)
            {
                var toward = target.Position - swinger.Position;
                swinger.StartToolSwing(
                    toward.LengthSquared() > 0.01f ? toward : swinger.FacingDir,
                    mining ? Rendering.Characters.CharacterClip.Mine : Rendering.Characters.CharacterClip.Chop);
            }
            _screens.Net.SendGather(target.NodeId);
            return;
        }

        _status = target.InteractMessage();
        _screens.Net.SendInteract(target.Id);
    }

    /// <summary>Known resource nodes by server id. Depletion state is kept here as node_state arrives.</summary>
    private readonly Dictionary<long, ResourceNodeState> _resourceNodes = new();

    /// <summary>
    /// Server reach for gathering is <c>PickupRange + 16</c> (64 px) from the node. Stay a little
    /// inside it, so the prompt never offers a gather the server then refuses as too far.
    /// </summary>
    private const float GatherInteractRange = 60f;

    private void LoadResourceNodes()
    {
        _resourceNodes.Clear();
        _interactables.RemoveAll(i => i.NodeId > 0);
        foreach (var node in _screens.Net.SpawnNodes)
        {
            _resourceNodes[node.Id] = node;
            if (!node.Depleted)
                AddResourceNodeInteractable(node);
        }
        WorldFoliage.ApplyResourceNodes(_screens.Net.SpawnNodes);
    }

    private void AddResourceNodeInteractable(ResourceNodeState node)
    {
        var position = new Vector2((float)node.X, (float)node.Y);
        var interactable = node.Kind switch
        {
            "tree" => new InteractableEntity { DisplayName = "Tree", Kind = InteractableKind.Tree },
            "rock_copper" => new InteractableEntity { DisplayName = "Copper Rock", Kind = InteractableKind.Rock },
            "rock_iron" => new InteractableEntity { DisplayName = "Iron Rock", Kind = InteractableKind.Rock },
            _ => null,
        };
        if (interactable == null) return;

        interactable.Id = $"node:{node.Id}";
        interactable.NodeId = node.Id;
        interactable.Position = position;
        interactable.Invisible = true;
        interactable.InteractRange = GatherInteractRange;
        if (interactable.Kind == InteractableKind.Rock)
        {
            // The anchor is the rock's base; clicks land on its body, about 8 px up.
            interactable.PickOffset = new Vector2(0, -8f);
            interactable.PickRadius = node.Large ? 15f : 12f;
        }
        _interactables.Add(interactable);
    }

    private void OnNodeState(NodeStateData data)
    {
        WorldFoliage.SetNodeDepleted(data.Id, data.Depleted);
        if (!_resourceNodes.TryGetValue(data.Id, out var node))
            return;
        node.Depleted = data.Depleted;
        _interactables.RemoveAll(i => i.NodeId == data.Id);
        if (!data.Depleted)
            AddResourceNodeInteractable(node);
    }

    private void OnGatherResult(GatherResultData data)
    {
        var itemName = ItemCatalog.Get(data.ItemId)?.Name ?? data.ItemId;
        _status = $"You gather {itemName}.";
        _notifications.Push("Gathered", $"+{data.Count} {itemName}", NotificationKind.Info);
    }

    private void OnFishCaught(string spotId)
    {
        _screens.Net.SendFishAction("catch", _fishCastTx, _fishCastTy);
        _fishAwaitingResult = true;
        _status = "You set the hook...";
    }

    /// <summary>A fish bites: "!" over the player and a startled little hop.</summary>
    private void OnFishBite()
    {
        _fishHopTimer = FishHopSeconds;
        _status = "Something is biting! Click to hook it!";
    }

    /// <summary>Clicked before anything bit: the line comes back empty.</summary>
    private void OnFishReeledInEarly()
    {
        _screens.Net.SendFishAction("cancel", _fishCastTx, _fishCastTy);
        _fishAwaitingResult = false;
        _status = "You reel in an empty line.";
    }

    private const float FishHopSeconds = 0.38f;
    private float _fishHopTimer;

    /// <summary>Bite hop height (sprite px) and the fishing prompt shown under the hotbar.</summary>
    private void UpdateFishingWorldCues(float dt, PlayerEntity? local)
    {
        if (_fishHopTimer > 0f)
            _fishHopTimer = MathF.Max(0f, _fishHopTimer - dt);
        if (local != null)
            local.HopHeight = _fishHopTimer > 0f ? MathF.Sin((1f - _fishHopTimer / FishHopSeconds) * MathF.PI) * 6f : 0f;

        if (_fishing.IsWaiting)
            _interactPrompt = "Waiting for a bite...  [Click] reel in  |  [Esc] stop";
        else if (_fishing.IsBiting)
            _interactPrompt = "[Click] Hook it!";
    }

    /// <summary>Bobber in the water, the line from the rod tip, ripples and bite splashes.</summary>
    private void DrawFishingLine(SpriteBatch sb, float positionZoom)
    {
        if (!(_fishing.IsWaiting || _fishing.IsBiting || _fishing.IsReeling)) return;
        var local = FindLocalPlayer();
        if (local == null || local.InsideHouseId > 0) return;

        var t = (float)(Environment.TickCount64 / 1000.0);
        var water = FarmCatalog.TileCenter(_fishCastTx, _fishCastTy);
        var bobberScreen = WorldToScreen(water);
        var bobScale = MathF.Max(0.6f, positionZoom * 0.28f);

        var under = false;
        if (_fishing.IsWaiting)
        {
            bobberScreen.Y += MathF.Sin(t * 2.6f) * 1.2f * bobScale;
            if (_fishing.PhaseTime < 0.3f)
            {
                // Still flying from the rod tip to the water.
                var k = _fishing.PhaseTime / 0.3f;
                var from = WorldToScreen(local.Position + local.FishingRodTipOffset());
                bobberScreen = Vector2.Lerp(from, bobberScreen, k) - new Vector2(0, MathF.Sin(k * MathF.PI) * 14f * bobScale);
            }
        }
        else if (_fishing.IsBiting)
        {
            // Yanked under in short tugs.
            var tug = MathF.Sin(t * 26f);
            under = tug > 0.2f;
            bobberScreen.Y += (under ? 3f : 0f) * bobScale;
            bobberScreen.X += MathF.Sin(t * 41f) * 1.2f * bobScale;
        }
        else
        {
            bobberScreen += new Vector2(MathF.Sin(t * 17f) * 2f, MathF.Cos(t * 13f) * 1.4f) * bobScale;
        }

        // Ripples.
        var landed = !_fishing.IsWaiting || _fishing.PhaseTime >= 0.3f;
        if (landed)
        {
            var rings = _fishing.IsBiting ? 3 : 2;
            var speed = _fishing.IsWaiting ? 0.6f : 1.6f;
            for (var i = 0; i < rings; i++)
            {
                var phase = (t * speed + i / (float)rings) % 1f;
                var r = (4f + phase * (_fishing.IsWaiting ? 9f : 16f)) * bobScale;
                DrawPrimitives.DrawEllipseOutline(sb, bobberScreen + new Vector2(0, 3f * bobScale), r, r * 0.42f,
                    new Color(220, 245, 255) * (0.8f * (1f - phase)), 24, MathF.Max(1f, bobScale * 0.8f));
            }
        }

        // Line from the rod tip with a little sag.
        var tip = WorldToScreen(local.Position + local.FishingRodTipOffset());
        var sag = _fishing.IsReeling || _fishing.IsBiting ? 2f : 10f;
        var mid = (tip + bobberScreen) * 0.5f + new Vector2(0, sag * bobScale);
        var lineColor = new Color(245, 245, 235) * 0.85f;
        var thickness = MathF.Max(1f, bobScale * 0.45f);
        DrawPrimitives.DrawLine(sb, tip, mid, lineColor, thickness);
        DrawPrimitives.DrawLine(sb, mid, bobberScreen, lineColor, thickness);

        if (_fishing.IsBiting || _fishing.IsReeling)
        {
            // Splash droplets thrown up around the bobber.
            for (var i = 0; i < 6; i++)
            {
                var phase = (t * 2.2f + i / 6f) % 1f;
                var angle = -MathF.PI * (0.15f + 0.7f * ((i * 0.37f) % 1f));
                var dist = phase * 12f * bobScale;
                var drop = bobberScreen + new Vector2(MathF.Cos(angle) * dist, MathF.Sin(angle) * dist + phase * phase * 10f * bobScale);
                DrawPrimitives.FillCircle(sb, drop, MathF.Max(1f, bobScale * 0.9f * (1f - phase)), new Color(225, 245, 255) * (1f - phase), 8);
            }
        }

        Ui.FishingMinigameOverlay.DrawBobber(sb, bobberScreen, bobScale * 0.55f, under ? 0.45f : 1f);
    }

    /// <summary>
    /// Bobbing [E] keycap above the door when the mouse is over it or the player stands where E enters.
    /// Faded when the door is out of reach, like the farming hover.
    /// </summary>
    private void DrawDoorEnterHint(SpriteBatch sb, SpriteFont font, float visualZoom, GameTime gameTime)
    {
        if (_doorTransition.IsBusy) return;
        var local = FindLocalPlayer();
        if (local == null || local.IsDead || local.InsideHouseId > 0) return;
        var zoneHouse = HousingConstants.FindDoorAt(WorldZones.Houses, local.Position);
        var house = zoneHouse ?? _hoveredDoorHouse;
        if (house == null) return;
        var inReach = zoneHouse != null
            || Vector2.Distance(local.Position, HousingConstants.DoorWorldPosition(house.Center)) <= Config.InteractRange;
        var alpha = inReach ? 1f : 0.35f;

        // Sized in sprite pixels like the "!" bubble so the two read as one UI.
        var artToScreen = Rendering.Characters.CharacterAnimationCatalog.GetDrawScale(
            Rendering.Characters.CharacterAnimationCatalog.FarmRpg) * visualZoom;
        HousingConstants.DoorHitBounds(house.Center, out _, out _, out var doorTop, out _);
        var doorX = HousingConstants.DoorWorldPosition(house.Center).X;
        var bob = MathF.Sin((float)gameTime.TotalGameTime.TotalSeconds * 4f) * 1.5f;

        var size = 10f * artToScreen;
        var anchor = WorldToScreen(new Vector2(doorX, doorTop));
        var center = new Vector2(anchor.X, anchor.Y - size * 0.9f + bob * artToScreen);
        var rect = new Rectangle((int)(center.X - size / 2f), (int)(center.Y - size / 2f), (int)size, (int)size);
        var rim = Math.Max(1, (int)artToScreen);
        var ink = new Color(54, 40, 34) * alpha;
        DrawPrimitives.FillRect(sb, rect, ink);
        DrawPrimitives.FillRect(sb, new Rectangle(rect.X + rim, rect.Y + rim, Math.Max(1, rect.Width - 2 * rim), Math.Max(1, rect.Height - 3 * rim)), new Color(248, 240, 216) * alpha);
        DrawPrimitives.FillRect(sb, new Rectangle(rect.X + rim, rect.Bottom - 2 * rim, Math.Max(1, rect.Width - 2 * rim), rim), new Color(196, 176, 140) * alpha);

        var letter = font.MeasureString("E");
        var letterScale = size * 0.6f / Math.Max(1f, letter.Y);
        sb.DrawString(font, "E", center - new Vector2(0, rim * 0.5f), ink, 0f, letter * 0.5f, letterScale, SpriteEffects.None, 0f);
    }

    /// <summary>"!" bubble over the player's head while a fish bites (drawn above everything).</summary>
    private void DrawFishingBiteMark(SpriteBatch sb, SpriteFont font, float visualZoom)
    {
        if (!_fishing.IsBiting) return;
        var local = FindLocalPlayer();
        if (local == null) return;

        // Farm RPG "!" speech bubble with its tail just above the head. Positions are in sprite
        // pixels so it stays above the character at any zoom and follows the bite hop.
        var artToScreen = Rendering.Characters.CharacterAnimationCatalog.GetDrawScale(
            Rendering.Characters.CharacterAnimationCatalog.FarmRpg) * visualZoom;
        const float headTopArtPx = 21f;
        var pop = MathF.Min(1f, _fishing.PhaseTime / 0.12f);
        var bounce = MathF.Sin(_fishing.PhaseTime * 9f) * 1f;
        var tailTip = WorldToScreen(local.Position)
            - new Vector2(0, (headTopArtPx + local.HopHeight + 1f + bounce) * artToScreen);
        var bubbleScale = artToScreen * (0.55f + 0.45f * pop);
        if (!EmoteSprites.TryDraw(sb, EmoteSprites.Exclamation, tailTip, bubbleScale, Color.White))
        {
            var fallback = font.MeasureString("!");
            sb.DrawString(font, "!", tailTip - new Vector2(fallback.X * 0.5f, fallback.Y), new Color(196, 52, 40));
        }

        // Countdown above the bubble so a missed bite never feels random.
        var bubbleH = EmoteSprites.Exclamation.Height * bubbleScale;
        var barW = (int)(EmoteSprites.Exclamation.Width * bubbleScale * 1.2f);
        var barH = Math.Max(3, (int)(artToScreen * 1.5f));
        var bar = new Rectangle((int)tailTip.X - barW / 2, (int)(tailTip.Y - bubbleH) - barH - 3, barW, barH);
        DrawPrimitives.FillRect(sb, bar, new Color(54, 40, 34) * 0.8f);
        DrawPrimitives.FillRect(sb, new Rectangle(bar.X, bar.Y, (int)(bar.Width * _fishing.BiteTimeLeft01), bar.Height), new Color(244, 196, 72));
    }

    /// <summary>Missed bite or lost fight: end the cast on the server so others stop seeing the pose.</summary>
    private void OnFishEscaped()
    {
        _screens.Net.SendFishAction("cancel", _fishCastTx, _fishCastTy);
        _fishAwaitingResult = false;
        _status = "The fish got away.";
    }

    private void OnFishingCancelled()
    {
        _screens.Net.SendFishAction("cancel", _fishCastTx, _fishCastTy);
        _fishAwaitingResult = false;
        var local = FindLocalPlayer();
        if (local != null)
        {
            local.IsFishing = false;
            local.FishingReeling = false;
        }
        _status = "Fishing cancelled.";
    }

    private void OnFishResult(FishResultData data)
    {
        _fishAwaitingResult = false;
        var local = FindLocalPlayer();
        if (local != null)
        {
            local.IsFishing = false;
            local.FishingReeling = false;
        }
        var bait = data.BaitUsed ? " (used bait)" : "";
        _status = $"You caught a {data.Name}! {FormatFishWeight(data.WeightKg)}{bait}";

        // The fish leaps out of the water at the bobber and arcs over to the player.
        FishIconAtlas.TryGet(data.ItemId, out var icon);
        _catchShow = new CatchShow
        {
            Name = string.IsNullOrEmpty(data.Name) ? data.ItemId : data.Name,
            WeightKg = data.WeightKg,
            Icon = icon,
            From = FarmCatalog.TileCenter(_fishCastTx, _fishCastTy),
        };
    }

    // ---- Catch reveal: fish flies out to the player, who holds it up with its name and weight.

    private sealed class CatchShow
    {
        public string Title = "Caught!";
        public string Name = "";
        public double WeightKg;
        public Texture2D? Icon;
        public Vector2 From;
        public float Time;
        public bool Landed;
        /// <summary>When the item reached the hold pose (0 for a harvest, which has no flight).</summary>
        public float LandedAt;
        public float HoldSeconds = CatchHoldSeconds;
        /// <summary>A harvest pickup, which a click, E or Space can cut short.</summary>
        public bool Harvest;
    }

    private const float CatchFlySeconds = 0.7f;
    private const float CatchHoldSeconds = 2.6f;
    private const float HarvestHoldSeconds = 0.8f;
    private CatchShow? _catchShow;

    /// <summary>
    /// Walking, a new key press (hotbar, sword, E) or a new mouse click ends a harvest pickup
    /// before the input does its own action, so the action is not held up by the pose.
    /// </summary>
    private void CancelHarvestOnInput(MouseState mouse, KeyboardState kb)
    {
        if (_catchShow is not { Harvest: true }) return;
        var newKey = kb.GetPressedKeys().Any(k => !_prevKb.IsKeyDown(k));
        var newClick = mouse.LeftButton == ButtonState.Pressed && _prevMouse.LeftButton == ButtonState.Released
            || mouse.RightButton == ButtonState.Pressed && _prevMouse.RightButton == ButtonState.Released;
        if (_moveDir.LengthSquared() > 0.0001f || newKey || newClick)
            CancelHarvestPickup();
    }

    /// <summary>A click, E or Space ends a harvest pickup at once; the key or click still does its own action.</summary>
    private void CancelHarvestPickup()
    {
        if (_catchShow is not { Harvest: true }) return;
        _catchShow = null;
        FindLocalPlayer()?.StopHoldUp();
    }

    private static string FormatFishWeight(double kg) =>
        kg <= 0 ? ""
        : kg < 1 ? $"{Math.Round(kg * 1000):0} g".Replace(',', '.')
        : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{kg:0.00} kg");

    /// <summary>Where the fish sits while held overhead, relative to the feet.</summary>
    private static readonly Vector2 HeldFishOffset = new(0, -27f);

    private void UpdateCatchShow(float dt, PlayerEntity? local)
    {
        if (_catchShow is not { } show) return;
        if (local == null || local.IsDead || local.InsideHouseId > 0)
        {
            _catchShow = null;
            return;
        }

        show.Time += dt;
        if (!show.Landed && show.Time >= CatchFlySeconds)
        {
            show.Landed = true;
            show.LandedAt = show.Time;
            local.StartHoldUp(show.HoldSeconds);
            SfxPlayer.PlayFishingCatch();
            var weight = FormatFishWeight(show.WeightKg);
            _notifications.Push(show.Title, weight.Length > 0 ? $"{show.Name} - {weight}" : show.Name, NotificationKind.Success);
        }

        // Done when the pose ends (or the player walks off early).
        if (show.Landed && (show.Time >= show.LandedAt + show.HoldSeconds || !local.IsHoldingUp))
            _catchShow = null;
    }

    private void DrawCatchShow(SpriteBatch sb, SpriteFont font, float positionZoom)
    {
        if (_catchShow is not { } show) return;
        var local = FindLocalPlayer();
        if (local == null) return;

        var held = local.Position + HeldFishOffset;
        Vector2 world;
        float spin;
        if (!show.Landed)
        {
            // Half an ellipse from the water to over the player's head.
            var k = Math.Clamp(show.Time / CatchFlySeconds, 0f, 1f);
            var mid = (show.From + held) * 0.5f;
            var height = 22f + Vector2.Distance(show.From, held) * 0.35f;
            world = mid + (show.From - mid) * MathF.Cos(k * MathF.PI) + new Vector2(0, -height * MathF.Sin(k * MathF.PI));
            spin = k * MathF.Tau * 1.5f;

            // Water thrown up where it left.
            if (show.Time < 0.35f)
            {
                var from = WorldToScreen(show.From);
                for (var i = 0; i < 7; i++)
                {
                    var phase = show.Time / 0.35f;
                    var angle = -MathF.PI * (0.1f + 0.8f * i / 6f);
                    var dist = phase * 9f * positionZoom * 0.5f;
                    var drop = from + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * dist + new Vector2(0, phase * phase * 6f * positionZoom * 0.5f);
                    DrawPrimitives.FillCircle(sb, drop, MathF.Max(1f, positionZoom * 0.45f * (1f - phase)), new Color(225, 245, 255) * (1f - phase), 8);
                }
            }
        }
        else
        {
            world = held + new Vector2(0, MathF.Sin(show.Time * 5f) * 1.2f);
            spin = 0f;
        }

        var screen = WorldToScreen(world);
        // Pops in when it reaches the hold pose.
        var pop = MathF.Min(1f, (show.Time - show.LandedAt) / 0.15f);
        var size = 20f * positionZoom * 0.5f * (show.Landed ? 0.6f + 0.4f * pop : 1f);
        if (show.Landed)
        {
            // Soft sparkle ring behind the trophy.
            for (var i = 0; i < 6; i++)
            {
                var a = i / 6f * MathF.Tau + show.Time * 2.5f;
                var r = size * (0.85f + 0.08f * MathF.Sin(show.Time * 8f + i));
                DrawPrimitives.FillCircle(sb, screen + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r,
                    MathF.Max(1.5f, size * 0.07f), new Color(255, 226, 120), 8);
            }
        }
        if (show.Icon != null)
        {
            var origin = new Vector2(show.Icon.Width * 0.5f, show.Icon.Height * 0.5f);
            sb.Draw(show.Icon, screen, null, Color.White, spin, origin, size / MathF.Max(1, show.Icon.Width), SpriteEffects.None, 0f);
        }
        else
        {
            DrawPrimitives.FillCircle(sb, screen, size * 0.35f, new Color(236, 150, 70), 16);
        }

        if (!show.Landed) return;

        // Name and weight above the fish.
        var weight = FormatFishWeight(show.WeightKg);
        var label = SpriteFontSafe.Filter(weight.Length > 0 ? $"{show.Name}  {weight}" : show.Name);
        const float textScale = 0.8f;
        var textSize = SpriteFontSafe.MeasureString(font, label) * textScale;
        var plate = new Rectangle(
            (int)(screen.X - textSize.X * 0.5f - 12),
            (int)(screen.Y - size * 0.75f - textSize.Y - 14 - (1f - pop) * 6),
            (int)textSize.X + 24,
            (int)textSize.Y + 10);
        FarmRpgUi.DrawCompactPanel(sb, plate, 0.96f * pop);
        SpriteFontSafe.DrawString(sb, font, label,
            new Vector2(plate.X + 12, plate.Y + 5), FarmRpgUi.Ink * pop, 0f, Vector2.Zero, textScale, SpriteEffects.None, 0f);
    }

    // --- Town forge -------------------------------------------------------------------------

    /// <summary>Server reach is 48 px from the station's base; stay just inside it.</summary>
    private const float ForgeInteractRange = 44f;

    private static readonly (string Bar, string Name, int Bars, int Level)[] ForgeRecipes =
    [
        // Best first. Keep in sync with forgeRecipes in server/internal/game/forge.go.
        ("iron_bar", "Iron Sword", 3, 20),
        ("copper_bar", "Copper Sword", 2, 1),
    ];

    private static readonly (string Ore, int Level)[] SmeltableOres =
    [
        ("iron_ore", 15),
        ("copper_ore", 1),
    ];

    private void LoadForgeStations()
    {
        _interactables.RemoveAll(i => i.Kind is InteractableKind.Furnace or InteractableKind.Anvil);
        WorldFoliage.ApplyStations(_screens.Net.SpawnStations);
        foreach (var station in _screens.Net.SpawnStations)
        {
            var furnace = station.Kind == "furnace";
            if (!furnace && station.Kind != "anvil") continue;
            _interactables.Add(new InteractableEntity
            {
                Id = $"station:{station.Kind}",
                DisplayName = furnace ? "Furnace" : "Anvil",
                Kind = furnace ? InteractableKind.Furnace : InteractableKind.Anvil,
                Position = new Vector2((float)station.X, (float)station.Y),
                PickOffset = new Vector2(0, furnace ? -14f : -8f),
                PickRadius = furnace ? 14f : 11f,
                InteractRange = ForgeInteractRange,
                Invisible = true,
            });
        }
    }

    /// <summary>
    /// Smelt or forge with the selected item, or else with the best thing in the bag the
    /// player can use, so ore and bars need not be on the hotbar.
    /// </summary>
    private void TrySmithAtStation(InteractableEntity target)
    {
        var local = FindLocalPlayer();
        if (local == null || local.IsDead) return;
        var furnace = target.Kind == InteractableKind.Furnace;
        var station = furnace ? "furnace" : "anvil";
        var smithing = _skills.Level("smithing");

        var selected = SelectedHotbarItemId();
        string? itemId = null;
        if (furnace)
        {
            if (SmeltableOres.Any(o => o.Ore == selected))
                itemId = selected;
            else
                itemId = SmeltableOres.FirstOrDefault(o => smithing >= o.Level && _inventory.CountOf(o.Ore) > 0).Ore;
            if (itemId == null)
            {
                _status = "You need ore to smelt. Mine copper or iron rocks first.";
                return;
            }
        }
        else
        {
            if (ForgeRecipes.Any(r => r.Bar == selected))
                itemId = selected;
            else
                itemId = ForgeRecipes.FirstOrDefault(r => smithing >= r.Level && _inventory.CountOf(r.Bar) >= r.Bars).Bar;
            if (itemId == null)
            {
                _status = "You need 2 copper bars (or 3 iron bars at smithing 20) to forge a sword.";
                return;
            }
        }

        var toward = target.Position - local.Position;
        local.StartToolSwing(
            toward.LengthSquared() > 0.01f ? toward : local.FacingDir,
            furnace ? Rendering.Characters.CharacterClip.Plant : Rendering.Characters.CharacterClip.Mine);
        var slot = itemId == selected ? SelectedHotbarInventorySlot() : -1;
        _screens.Net.SendSmithAction(station, itemId, slot);
        _status = furnace ? "You feed the furnace..." : "You hammer at the anvil...";
    }

    private void OnSmithResult(SmithResultData data)
    {
        var name = string.IsNullOrEmpty(data.Name) ? data.ItemId : data.Name;
        if (data.Station == "anvil")
        {
            _status = $"You forge a {name}.";
            _notifications.Push("Forged", name, NotificationKind.Success);
            SfxPlayer.PlaySwordSwing();
        }
        else
        {
            _status = $"You smelt a {name}.";
            _notifications.Push("Smelted", $"+1 {name}", NotificationKind.Info);
        }
    }

    private void OnCookResult(CookResultData data)
    {
        var name = string.IsNullOrEmpty(data.Name) ? data.ItemId : data.Name;
        _status = $"You cooked {name}.";
        _notifications.Push("Cooking", $"You made {name}.", NotificationKind.Success);
    }

    private void TryCookAtStation(InteractableEntity target)
    {
        var itemId = SelectedHotbarItemId();
        if (string.IsNullOrEmpty(itemId) || !CookCatalog.IsIngredient(itemId))
        {
            _status = "Select food or ore on the hotbar, then use the kitchen or fireplace.";
            return;
        }
        var local = FindLocalPlayer();
        if (local == null || local.IsDead) return;
        if (Vector2.Distance(local.Position, target.Position) > CookCatalog.ActionRange)
        {
            _status = "Stand next to the kitchen or fireplace.";
            return;
        }
        SendCookAction(itemId, SelectedHotbarInventorySlot());
    }

    private bool TryCookIngredient(Dictionary<string, object> entry)
    {
        var itemId = entry.GetValueOrDefault("itemId") as string
            ?? entry.GetValueOrDefault(HotbarEntry.IdKey) as string;
        if (!CookCatalog.IsIngredient(itemId)) return false;
        if (entry.GetValueOrDefault("fromInventory") is true && !HasLinkedInventoryItem(entry))
        {
            _status = "You no longer have that ingredient.";
            return false;
        }

        var local = FindLocalPlayer();
        if (local == null || local.IsDead) return false;
        if (InteriorHouse() == null)
        {
            _status = "Cook inside the homestead kitchen.";
            return false;
        }

        var station = FindNearestCookingStation(local.Position);
        if (station == null || Vector2.Distance(local.Position, station.Position) > CookCatalog.ActionRange)
        {
            _status = "Stand next to the kitchen or fireplace.";
            return false;
        }

        var slot = -1;
        if (entry.TryGetValue(HotbarEntry.InventorySlotKey, out var slotObj))
        {
            slot = slotObj switch
            {
                int i => i,
                long l => (int)l,
                _ => -1,
            };
        }
        SendCookAction(itemId!, slot);
        return true;
    }

    private bool TryCookAtWorld(Vector2 world)
    {
        var itemId = SelectedHotbarItemId();
        if (string.IsNullOrEmpty(itemId) || !CookCatalog.IsIngredient(itemId)) return false;
        var house = InteriorHouse();
        if (house == null) return false;
        var local = FindLocalPlayer();
        if (local == null || local.IsDead) return true;

        FurnitureItemState? station = null;
        var best = float.MaxValue;
        foreach (var piece in house.Furniture)
        {
            if (!CookCatalog.IsCookingStation(piece.Type)) continue;
            var d = Vector2.DistanceSquared(piece.Position, world);
            if (d < best)
            {
                best = d;
                station = piece;
            }
        }
        if (station == null || MathF.Sqrt(best) > 22f) return false;
        if (Vector2.Distance(local.Position, station.Position) > CookCatalog.ActionRange)
        {
            _status = "Stand next to the kitchen or fireplace.";
            return true;
        }
        SendCookAction(itemId, SelectedHotbarInventorySlot());
        return true;
    }

    private FurnitureItemState? FindNearestCookingStation(Vector2 from)
    {
        var house = InteriorHouse();
        if (house == null) return null;
        FurnitureItemState? best = null;
        var bestDist = float.MaxValue;
        foreach (var piece in house.Furniture)
        {
            if (!CookCatalog.IsCookingStation(piece.Type)) continue;
            var d = Vector2.DistanceSquared(piece.Position, from);
            if (d < bestDist)
            {
                bestDist = d;
                best = piece;
            }
        }
        return best;
    }

    private void SendCookAction(string itemId, int slot)
    {
        _screens.Net.SendCookAction(itemId, slot);
        PlayLocalFarmSwing();
        var recipe = CookCatalog.RecipeFor(itemId);
        _status = recipe != null ? $"You cook {recipe.Name}..." : "You cook...";
    }

    private bool UseFoodFromEntry(Dictionary<string, object> entry, string itemId)
    {
        if (string.IsNullOrEmpty(itemId)) return false;
        if (entry.GetValueOrDefault("fromInventory") is true && !HasLinkedInventoryItem(entry))
        {
            _status = "You don't have that meal in your inventory.";
            return false;
        }

        var local = FindLocalPlayer();
        if (local == null || local.IsDead) return false;
        var info = ItemCatalog.Get(itemId);
        if (info == null) return false;

        var parts = new List<string>();
        if (info.Heal is int heal and > 0)
        {
            local.Stats.Hp = MathF.Min(local.Stats.HpMax, local.Stats.Hp + heal);
            _feedback.SpawnHeal(local.Id, heal);
            SfxPlayer.PlayHeal();
            parts.Add($"+{heal} HP");
        }
        if (info.StaminaRestore is float stamina and > 0f)
        {
            local.Stats.Stamina = MathF.Min(local.Stats.StaminaMax, local.Stats.Stamina + stamina);
            parts.Add($"+{stamina:0} stamina");
        }
        if (parts.Count == 0) return false;

        if (entry.GetValueOrDefault("fromInventory") is true)
        {
            if (entry.TryGetValue(HotbarEntry.InventorySlotKey, out var slotObj))
            {
                var slotIdx = slotObj switch
                {
                    int i => i,
                    long l => (int)l,
                    _ => -1,
                };
                if (slotIdx >= 0)
                    _inventory.ConsumeAt(slotIdx);
                else
                    _inventory.Consume(itemId);
            }
            else
                _inventory.Consume(itemId);
        }

        _status = $"{info.Name}: {string.Join(", ", parts)}.";
        return true;
    }

    private void OnWorldSnapshot(SnapshotData snap)
    {
        OnSnapshotPlayers(snap.Players);

        if (snap.WorldEvent != null)
            ApplyWorldEvent(snap.WorldEvent);

        if (snap.Houses != null)
        {
            _houses.Clear();
            _houses.AddRange(snap.Houses);
            ApplyHouseList();
        }

        if (snap.WorldItems != null)
            SyncWorldItemInteractables(snap.WorldItems);

        var seen = new HashSet<long>();
        foreach (var s in snap.Npcs ?? [])
        {
            seen.Add(s.Id);
            var pos = new Vector2((float)s.X, (float)s.Y);
            if (!_npcs.TryGetValue(s.Id, out var b))
            {
                b = new WorldNpcEntity { Id = s.Id, Position = pos };
                _npcs[s.Id] = b;
            }
            b.Sync(s);
            b.SetTarget(pos);
        }

        foreach (var id in _npcs.Keys.Where(id => !seen.Contains(id)).ToList())
            _npcs.Remove(id);
    }

    private void OnNpcHit(NpcHitData data)
    {
        if (!_npcs.TryGetValue(data.TargetNpcId, out var boss)) return;
        boss.Hp = (float)data.Hp;
        boss.HpMax = (float)data.HpMax;
        boss.PlayDamageFlash();
        _feedback.SpawnBossDamage(data.TargetNpcId, data.Damage);
    }

    private void OnWorldEvent(WorldEventData data)
    {
        WorldZones.WorldBossEventActive = data.Active && data.PvPOff;
        ApplyWorldEvent(new WorldEventState
        {
            Active = data.Active,
            Name = data.Name,
            PvPOff = data.PvPOff,
            BossCount = data.BossCount,
        });
    }

    private void ApplyWorldEvent(WorldEventState data)
    {
        WorldZones.WorldBossEventActive = data.Active && data.PvPOff;
        var prev = _lastWorldEvent;
        _lastWorldEvent = new WorldEventState
        {
            Active = data.Active,
            PvPOff = data.PvPOff,
            Name = data.Name,
            BossCount = data.BossCount,
        };

        if (prev != null && prev.Active == data.Active && prev.PvPOff == data.PvPOff)
            return;

        if (data.Active)
        {
            _zoneBanner.ShowEnter(data.Name ?? "World Boss Event", "PvP disabled - unite to defeat the threat!", boss: true);
            _notifications.Push(data.Name ?? "World Boss Event", "PvP is off - unite to defeat the threat!", NotificationKind.Quest);
            _status = "World boss event! PvP is off. Find the boss on your map.";
        }
        else if (prev is { Active: true, PvPOff: true })
        {
            _zoneBanner.ShowEnter("Threat Subsided", "PvP rules return to normal");
            _notifications.Push("Threat Subsided", "PvP rules return to normal.", NotificationKind.Info);
        }
    }

    private void OnBossSpawn(BossSpawnData data)
    {
        var pos = new Vector2((float)data.X, (float)data.Y);
        if (!_npcs.TryGetValue(data.NpcId, out var boss))
        {
            boss = new WorldNpcEntity { Id = data.NpcId, Position = pos };
            _npcs[data.NpcId] = boss;
        }
        boss.DefId = data.DefId;
        boss.Name = data.Name;
        boss.SetTarget(pos);
        _zoneBanner.ShowEnter(data.Name, "World boss spawned - check your map!", boss: true);
        _notifications.Push(data.Name, "Spawned in the wilderness!", NotificationKind.Danger);
        _status = $"{data.Name} has spawned in the wilderness!";
    }

    private void OnBossDeath(BossDeathData data)
    {
        _npcs.Remove(data.NpcId);
        _zoneBanner.ShowEnter($"{data.Name} defeated!", "The world boss event may end soon.", boss: true);
        _notifications.Push($"{data.Name} Defeated!", "The threat may end soon.", NotificationKind.Success);
        _status = $"{data.Name} has been defeated!";
    }

    private void OnBossAction(BossActionData data)
    {
        if (!_npcs.TryGetValue(data.NpcId, out var boss)) return;
        boss.Action = data.Action;
        boss.AbilityFlash = 0.5f;
    }

    private void OnHouseBuilt(HouseBuiltData data)
    {
        UpsertHouse(data.House);
        var title = data.House.OwnerId == _screens.Net.LocalCharacterId
            ? "Your Homestead"
            : $"{data.House.OwnerName}'s Homestead";
        _zoneBanner.ShowEnter(title, "Safe haven established — fenced yard, PvP off.");
        if (data.House.OwnerId == _screens.Net.LocalCharacterId)
        {
            _housePlacing = false;
            _notifications.Push("Homestead Built", "Farm the south yard, then cook eggs, crops, and fish at the kitchen pot in the east room.", NotificationKind.Success);
            _status = "Homestead built! Till the yard, then cook at the kitchen pot inside.";
        }
    }

    private void OnHouseRemoved(HouseRemovedData data)
    {
        _houses.RemoveAll(h => h.Id == data.HouseId);
        ApplyHouseList();
        if (data.OwnerId == _screens.Net.LocalCharacterId)
        {
            _housingDecorate.Deactivate();
            CancelHousePlacement("The homestead was abandoned and removed.");
            _status = "The homestead was abandoned and removed.";
        }
    }

    private void OnHouseUpdated(HouseUpdatedData data)
    {
        var previous = _houses.FirstOrDefault(h => h.Id == data.House.Id);
        UpsertHouse(data.House);
        if (previous != null) RevealHarvests(previous, data.House);
    }

    private void OnInventoryUpdated(InventoryData data)
    {
        _inventory.ApplyFromServer(data.Items);
        RefreshHotbarInventoryLinks();
        // Only tools picked up just now go to an empty slot; one the player removed stays removed.
        foreach (var tool in AutoHotbarTools)
        {
            if (!_knownInventoryItems.Contains(tool) && _inventory.HasItem(tool))
                TryAssignItemToEmptyHotbar(tool);
        }
        RememberInventoryItems();
        UpdateBuildHouseEnabled();
    }

    private void RefreshHotbarInventoryLinks()
    {
        for (var i = 0; i < _hotbar.Slots.Length; i++)
        {
            var entry = _hotbar.Slots[i].Entry;
            if (entry?.GetValueOrDefault("fromInventory") is not true) continue;

            if (entry.TryGetValue(HotbarEntry.InventorySlotKey, out var slotObj))
            {
                var slot = slotObj switch
                {
                    int idx => idx,
                    long l => (int)l,
                    _ => -1,
                };
                var itemId = entry.GetValueOrDefault("itemId") as string
                    ?? entry.GetValueOrDefault(HotbarEntry.IdKey) as string;
                if (slot >= 0 && slot < PlayerInventory.SlotCount
                    && !_inventory.Slots[slot].IsEmpty && _inventory.Slots[slot].ItemId == itemId)
                    continue;

                // The item moved to another bag slot: follow it instead of emptying the hotbar slot.
                var moved = itemId != null ? _inventory.FindSlot(itemId) : -1;
                if (moved >= 0 && itemId != null && ItemCatalog.Get(itemId) != null)
                    _hotbar.AssignSlot(i, ItemCatalog.ToHotbarEntry(itemId, moved));
                else
                    _hotbar.AssignSlot(i, null);
            }
        }
    }

    private void OnWorldItemRemoved(WorldItemRemovedData data)
    {
        _interactables.RemoveAll(i => i.DropId == data.DropId);
    }

    private void OnWorldItemAdded(WorldItemDropState drop) => AddWorldItemInteractable(drop);

    private void AddWorldItemInteractable(WorldItemDropState drop)
    {
        _interactables.RemoveAll(i => i.DropId == drop.Id);
        var info = ItemCatalog.Get(drop.ItemId);
        var name = drop.ItemId == "house_key" ? "Homestead Key" : info?.Name ?? drop.ItemId;
        _interactables.Add(new InteractableEntity
        {
            Id = $"world_item_{drop.Id}",
            DropId = drop.Id,
            ItemId = drop.ItemId,
            DisplayName = drop.Count > 1 ? $"{name} x{drop.Count}" : name,
            Position = new Vector2((float)drop.X, (float)drop.Y),
            Kind = InteractableKind.GroundItem,
            Tint = drop.ItemId == "house_key"
                ? new Color(0.92f, 0.78f, 0.28f)
                : new Color(0.72f, 0.58f, 0.42f),
            PickRadius = 18f,
        });
    }

    private bool TryDropPayloadInWorld(DragPayload payload, Point mouseScreen)
    {
        if (IsLocalDyingOrDead()) return false;
        if (_windows.IsPointOverOpenWindow(mouseScreen) || IsOverHotbar(mouseScreen)) return false;

        var slot = ResolveDropInventorySlot(payload);
        if (slot < 0) return false;

        var local = FindLocalPlayer();
        if (local == null) return false;

        var world = ScreenToWorld(mouseScreen);
        world = ClampDropPosition(local.Position, world);

        _screens.Net.SendDropItem(slot, world.X, world.Y);

        if (payload.Kind == DragPayloadKind.Hotbar && payload.SourceHotbarIndex >= 0)
            _hotbar.AssignSlot(payload.SourceHotbarIndex, null);

        var name = payload.DisplayName ?? "Item";
        _status = $"Dropped {name}.";
        return true;
    }

    private static int ResolveDropInventorySlot(DragPayload payload) => payload.Kind switch
    {
        DragPayloadKind.Item when payload.SourceInventoryIndex >= 0 => payload.SourceInventoryIndex,
        DragPayloadKind.Hotbar => InventorySlotFromHotbarEntry(payload.HotbarEntry),
        _ => -1,
    };

    private static int InventorySlotFromHotbarEntry(Dictionary<string, object>? entry)
    {
        if (entry?.GetValueOrDefault("fromInventory") is not true) return -1;
        if (!entry.TryGetValue(HotbarEntry.InventorySlotKey, out var slotObj)) return -1;
        return slotObj switch
        {
            int idx => idx,
            long l => (int)l,
            _ => -1,
        };
    }

    private static Vector2 ClampDropPosition(Vector2 playerPos, Vector2 target)
    {
        const float dropRange = 96f;
        var offset = target - playerPos;
        if (offset.LengthSquared() <= dropRange * dropRange) return target;
        return playerPos + new Vector2(8f, 10f);
    }

    private void OnServerError(string message)
    {
        _status = message;
        // A refused harvest gives no other feedback, so say why in a notification.
        if (_harvestPendingUntil > Environment.TickCount64 / 1000.0)
        {
            _harvestPendingUntil = 0;
            _notifications.Push("Harvest refused", SpriteFontSafe.Filter(message), NotificationKind.Warning);
        }
        // Only fishing errors end the minigame: a rejected cast (just after starting) or a
        // rejected catch. Unrelated errors (rate limits, farming, doors) must not cancel a fight.
        var fishingError = _fishStartErrorWindow > 0f || _fishAwaitingResult;
        if (!fishingError) return;
        if (_fishing.IsActive)
            _fishing.Dismiss();
        if (!_fishAwaitingResult && FindLocalPlayer() is not { IsFishing: true }) return;
        _fishAwaitingResult = false;
        var local = FindLocalPlayer();
        if (local == null) return;
        local.IsFishing = false;
        local.FishingReeling = false;
    }

    private HousePlotZone? LocalHomestead() =>
        WorldZones.HomesteadFor(_screens.Net.LocalCharacterId, _inventory.HouseKeyId());

    private bool LocalHasHomestead() => LocalHomestead() != null;

    private void UpdateBuildHouseEnabled()
    {
        var has = LocalHasHomestead();
        _screens.SetBuildHouseEnabled(!has);
        _screens.SetDestroyHouseEnabled(has);
    }

    private void UpsertHouse(HouseState house)
    {
        _houses.RemoveAll(h => h.Id == house.Id);
        _houses.Add(house);
        ApplyHouseList();
    }

    private void ApplyHouseList()
    {
        WorldZones.SyncHouses(_houses);
        RefreshPlayerInteriorCenters();
        SyncHouseInteractables();
        UpdateBuildHouseEnabled();
    }

    private void RefreshPlayerInteriorCenters()
    {
        foreach (var p in _players.Values)
        {
            if (p.InsideHouseId <= 0)
            {
                p.InteriorCenter = null;
                continue;
            }

            var house = WorldZones.HouseById(p.InsideHouseId);
            if (house != null)
                p.InteriorCenter = house.Center;
        }
    }

    private void SyncWorldItemInteractables(List<WorldItemDropState> drops)
    {
        _interactables.RemoveAll(i => i.Kind == InteractableKind.GroundItem);

        foreach (var drop in drops)
            AddWorldItemInteractable(drop);
    }

    private void SyncHouseInteractables()
    {
        _interactables.RemoveAll(i =>
            i.Id.StartsWith("house_", StringComparison.Ordinal)
            && (i.Kind is InteractableKind.FarmPlot or InteractableKind.FarmAnimal or InteractableKind.CookingFire
                || i.Id.Contains("_crop_", StringComparison.Ordinal)
                || i.Id.Contains("_tile_", StringComparison.Ordinal)
                || i.Id.Contains("_animal_", StringComparison.Ordinal)
                || i.Id.Contains("_cook_", StringComparison.Ordinal)));

        foreach (var house in WorldZones.Houses)
        {
            foreach (var tile in house.Crops)
            {
                var crop = FarmCatalog.Crop(tile.Crop);
                var name = string.IsNullOrEmpty(tile.Crop)
                    ? (tile.Watered ? "Watered soil" : "Tilled soil")
                    : tile.Ready
                        ? $"Ready {crop?.Name ?? tile.Crop}"
                        : $"{crop?.Name ?? tile.Crop} (stage {tile.Stage + 1})";
                _interactables.Add(new InteractableEntity
                {
                    Id = FarmCatalog.CropInteractId(house.Id, tile.Tx, tile.Ty),
                    DisplayName = name,
                    Position = FarmCatalog.TileCenter(tile.Tx, tile.Ty),
                    Kind = InteractableKind.FarmPlot,
                    PickRadius = 11f,
                    InteractRange = FarmCatalog.ActionRange + 8f,
                });
            }

            foreach (var animal in house.Animals)
            {
                var info = FarmCatalog.Animal(animal.Type);
                var name = animal.ProductReady && info is { ProductName: not "" }
                    ? $"{info.Name} — {info.ProductName} ready"
                    : info?.Name ?? animal.Type;
                _interactables.Add(new InteractableEntity
                {
                    Id = FarmCatalog.AnimalInteractId(house.Id, animal.Id),
                    DisplayName = name,
                    Position = new Vector2((float)animal.X, (float)animal.Y),
                    Kind = InteractableKind.FarmAnimal,
                    PickRadius = 16f,
                    InteractRange = FarmCatalog.ActionRange + 8f,
                });
            }
        }

        var inside = InteriorHouse();
        if (inside == null) return;
        for (var i = 0; i < inside.Furniture.Count; i++)
        {
            var piece = inside.Furniture[i];
            if (!CookCatalog.IsCookingStation(piece.Type)) continue;
            _interactables.Add(new InteractableEntity
            {
                Id = $"house_{inside.Id}_cook_{i}",
                DisplayName = piece.Type == "kitchen" ? "Kitchen pot" : "Hearth",
                Position = piece.Position,
                Kind = InteractableKind.CookingFire,
                PickRadius = 22f,
                InteractRange = CookCatalog.ActionRange + 8f,
            });
        }
    }

    private void BeginHousePlacement()
    {
        if (LocalHasHomestead())
        {
            _status = "You already have a homestead or carry its key.";
            return;
        }

        var local = FindLocalPlayer();
        if (local == null || local.IsDead) return;
        if (local.InsideHouseId > 0 || _doorTransition.VisualInsideOverride is > 0)
        {
            _status = "Exit the house before placing a homestead.";
            return;
        }

        _housingDecorate.Deactivate();
        _housePlacing = true;
        _housePlaceAwaitRelease = true;
        _housePlacePos = SnapHousePlacePos(local.Position);
        _housePlaceValid = HousePlacement.IsValid(_housePlacePos, local.Position, _players, _npcs, out _housePlaceReason);
        _status = "Homestead placement - green plot = ok. Left-click to build, right-click/Esc cancel.";
    }

    private void CancelHousePlacement(string? status = null)
    {
        if (!_housePlacing) return;
        _housePlacing = false;
        _housePlaceAwaitRelease = false;
        _housePlaceValid = false;
        _housePlaceReason = "";
        _status = status ?? "House placement cancelled.";
    }

    private void UpdateHousePlacement(
        PlayerEntity? local,
        MouseState mouse,
        bool inputBlocked,
        bool uiCapturesMouse,
        bool windowActive)
    {
        if (!_housePlacing) return;

        if (local == null || local.IsDead || LocalHasHomestead())
        {
            CancelHousePlacement("House placement cancelled.");
            return;
        }

        if (_housePlaceAwaitRelease)
        {
            if (mouse.LeftButton == ButtonState.Released)
                _housePlaceAwaitRelease = false;
        }

        if (windowActive && DeathbornGame.Instance.IsMouseOverClient(mouse.Position))
            _housePlacePos = SnapHousePlacePos(ScreenToWorld(mouse.Position));

        _housePlaceValid = HousePlacement.IsValid(_housePlacePos, local.Position, _players, _npcs, out _housePlaceReason);

        // Movement stays free while placing; only clicks need a clear mouse.
        if (uiCapturesMouse || !windowActive) return;
        if (_screens.EscMenuOpen) return;

        if (mouse.RightButton == ButtonState.Pressed && _prevMouse.RightButton == ButtonState.Released
            && !IsOverHotbar(mouse.Position))
        {
            CancelHousePlacement();
            return;
        }

        if (_housePlaceAwaitRelease) return;
        if (inputBlocked) return;
        if (!DeathbornGame.Instance.IsWorldMouseClick(mouse, _prevMouse) || IsOverHotbar(mouse.Position))
            return;

        if (!_housePlaceValid)
        {
            _status = string.IsNullOrEmpty(_housePlaceReason)
                ? "Cannot place house here."
                : _housePlaceReason;
            return;
        }

        _screens.Net.SendBuildHouse(_housePlacePos.X, _housePlacePos.Y);
        CancelHousePlacement("Building homestead...");
    }

    private static Vector2 SnapHousePlacePos(Vector2 world)
    {
        var map = WorldMap.SwaroviaMainland;
        if (map == null) return world;
        var tile = map.TileSize;
        return new Vector2(
            MathF.Floor(world.X / tile) * tile + tile * 0.5f,
            MathF.Floor(world.Y / tile) * tile + tile * 0.5f);
    }

    private void DrawHousePlacementHud(SpriteBatch sb, SpriteFont font)
    {
        var line = _housePlaceValid
            ? "Homestead placement - green: click to build"
            : (string.IsNullOrEmpty(_housePlaceReason)
                ? "Homestead placement - red: cannot build here"
                : $"Homestead placement - {_housePlaceReason}");
        var size = SpriteFontSafe.MeasureString(font, line);
        var pos = new Vector2((GameViewport.Width - size.X) * 0.5f, 18f);
        var color = _housePlaceValid ? new Color(120, 220, 140) : new Color(240, 120, 110);
        SpriteFontSafe.DrawOutlined(sb, font, line, pos, color, Color.Black);
    }

    private void TryDestroyHouse()
    {
        if (!LocalHasHomestead())
        {
            _status = "You do not have a homestead to destroy.";
            return;
        }

        CancelHousePlacement();
        _housingDecorate.Deactivate();
        _screens.Net.SendDestroyHouse();
        _status = "Destroying homestead...";
    }

    private void UpdateHousing(
        PlayerEntity? local,
        KeyboardState kb,
        KeyboardState prevKb,
        MouseState mouse,
        bool inputBlocked,
        bool uiCapturesMouse)
    {
        if (local is { IsDead: false })
        {
            // Interior coordinates overlap the yard, so check the player is really inside their own house.
            var ownHouse = LocalHomestead();
            var insideOwn = ownHouse != null && local.InsideHouseId == ownHouse.Id;
            if (insideOwn && kb.IsKeyDown(Keys.H) && !prevKb.IsKeyDown(Keys.H))
            {
                _housingDecorate.Toggle();
                _status = _housingDecorate.IsActive
                    ? "Decorate mode - pick a piece, left click to place, right click to remove."
                    : "Decorate mode off.";
            }
            if (!insideOwn && _housingDecorate.IsActive)
                _housingDecorate.Deactivate();
        }

        if (!_housingDecorate.IsActive) return;

        _housingDecorate.Update(kb, prevKb, mouse, _prevMouse, inputBlocked);

        var blocked = inputBlocked || uiCapturesMouse;
        if (_housingDecorate.TryConsumePlaceClick(mouse, _prevMouse, blocked))
        {
            var world = HousingDecorateOverlay.Snap(ScreenToWorld(mouse.Position));
            _screens.Net.SendPlaceFurniture(_housingDecorate.SelectedType, world.X, world.Y);
            _status = $"Placing {FurnitureSprites.DisplayName(_housingDecorate.SelectedType)}...";
        }
        else if (_housingDecorate.TryConsumeRemoveClick(mouse, _prevMouse, blocked))
        {
            var world = ScreenToWorld(mouse.Position);
            if (FindFurnitureAt(world) is { } item)
            {
                _screens.Net.SendRemoveFurniture(item.Position.X, item.Position.Y);
                _status = $"Removed {FurnitureSprites.DisplayName(item.Type)}.";
            }
        }
    }

    /// <summary>Your furniture piece whose sprite is under the cursor (or whose anchor is closest).</summary>
    private FurnitureItemState? FindFurnitureAt(Vector2 world)
    {
        var house = LocalHomestead();
        if (house?.Furniture == null) return null;
        FurnitureItemState? best = null;
        var bestD = float.MaxValue;
        foreach (var item in house.Furniture)
        {
            if (item == null || string.IsNullOrEmpty(item.Type)) continue;
            var size = FurnitureSprites.Size(item.Type);
            var top = FurnitureSprites.IsFloorPiece(item.Type) ? item.Position.Y - size.Y * 0.5f : item.Position.Y - size.Y;
            var bottom = FurnitureSprites.IsFloorPiece(item.Type) ? item.Position.Y + size.Y * 0.5f : item.Position.Y;
            var inside = world.X >= item.Position.X - size.X * 0.5f && world.X <= item.Position.X + size.X * 0.5f
                && world.Y >= top && world.Y <= bottom;
            if (!inside) continue;
            var d = Vector2.DistanceSquared(world, item.Position);
            // Prefer standing pieces over a rug underneath them.
            if (FurnitureSprites.IsFloorPiece(item.Type)) d += 1e6f;
            if (d < bestD)
            {
                bestD = d;
                best = item;
            }
        }
        return best;
    }

    /// <summary>True when the decorate preview could be placed here (server CanPlaceFurniture rules).</summary>
    private static bool CanPlaceFurnitureAt(HousePlotZone house, Vector2 world, string type)
    {
        if (!HousingConstants.InHouseInterior(world, house.Center)) return false;
        foreach (var f in house.Furniture)
        {
            if (f.Type == "rug" || type == "rug") continue;
            if (Vector2.Distance(f.Position, world) < 14f) return false;
        }
        return house.Furniture.Count < 40;
    }

    private void OnSnapshotPlayers(List<PlayerState> players)
    {
        var seen = new HashSet<long>();
        foreach (var s in players)
        {
            seen.Add(s.Id);
            var pos = new Vector2((float)s.X, (float)s.Y);
            if (!_players.TryGetValue(s.Id, out var p))
            {
                p = PlayerEntity.FromState(s, s.Id == _screens.Net.LocalCharacterId);
                _players[s.Id] = p;
            }
            else if (!_deathWatch.ContainsKey(s.Id))
            {
                var houseChanged = p.InsideHouseId != s.InsideHouseId;
                if (houseChanged)
                {
                    var wasInside = p.InsideHouseId > 0;
                    var nowInside = s.InsideHouseId > 0;
                    p.InsideHouseId = s.InsideHouseId;
                    p.InteriorCenter = s.InsideHouseId > 0
                        ? WorldZones.HouseById(s.InsideHouseId)?.Center ?? p.InteriorCenter
                        : null;
                    // Hold feet at the door while the open SFX plays so the view does not pop early.
                    if (p.IsLocal && _doorTransition.ShouldFreezeFeet(s.InsideHouseId)
                        && _doorTransition.FrozenFeet is { } frozen)
                    {
                        p.Position = frozen;
                        p.Target = frozen;
                    }
                    else
                    {
                        p.Position = pos;
                        p.Target = pos;
                    }
                    if (s.InsideHouseId > 0)
                        p.MoveDir = new Vector2(0, -1); // face into the room from the south door
                    else if (p.InputDir.LengthSquared() > 0.0001f)
                        p.MoveDir = PlayerEntity.CardinalFacing(p.InputDir);

                    // Server enter/exit can beat the client transition — still play door cues.
                    if (p.IsLocal && !_doorTransition.IsBusy && wasInside != nowInside)
                        _doorTransition.PlayCatchUpSfx(entered: nowInside);
                }
                else
                {
                    if (p.IsLocal && p.IsPostDashSettling)
                    {
                        // Keep local charge end; only refresh Target for soft reconcile after settle.
                        // Hard Position=server snap bounced the player back when distances mismatched.
                        p.Target = pos;
                    }
                    else if (!(p.IsLocal && p.IsDashing))
                    {
                        if (p.IsLocal && _doorTransition.ShouldFreezeFeet(s.InsideHouseId)
                            && _doorTransition.FrozenFeet is { } frozen)
                        {
                            p.Position = frozen;
                            p.Target = frozen;
                        }
                        else
                            p.SetTarget(pos);
                    }
                    p.InsideHouseId = s.InsideHouseId;
                    if (s.InsideHouseId > 0)
                    {
                        var house = WorldZones.HouseById(s.InsideHouseId);
                        if (house != null)
                            p.InteriorCenter = house.Center;
                    }
                    else
                        p.InteriorCenter = null;
                }
            }

            p.HeadCosmetic = string.IsNullOrEmpty(s.HeadCosmetic) ? null : s.HeadCosmetic;
            p.ApplyAppearance(s.Race, s.Appearance);

            if (s.HpMax > 0 && !_deathWatch.ContainsKey(s.Id))
                p.SyncStats((float)s.Hp, (float)s.HpMax);
        }

        foreach (var id in _players.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            if (_deathWatch.ContainsKey(id))
                continue;
            _players.Remove(id);
        }
    }

    private void OnDisconnected()
    {
        if (_disconnectMode || _ghostMode)
            return;
        _disconnectMode = true;
        _buffTracker.Clear();
        _hunterMarks.Clear();
        var msg = _screens.Net.DisconnectMessage;
        if (string.IsNullOrWhiteSpace(msg))
            msg = "Connection to the server was lost.";
        _disconnectOverlay.SetMessage(msg);
        _status = msg;
        _notifications.Push("Server disconnected", msg, NotificationKind.Danger);
    }

    private bool EquipCosmeticFromEntry(Dictionary<string, object> entry)
    {
        if (entry.TryGetValue(HotbarEntry.InventorySlotKey, out var slotObj))
        {
            var slot = slotObj switch
            {
                int idx => idx,
                long l => (int)l,
                _ => -1,
            };
            if (slot >= 0)
            {
                EquipCosmeticFromSlot(slot);
                return true;
            }
        }
        _status = "Cannot equip cosmetic.";
        return false;
    }

    private void EquipCosmeticFromSlot(int slotIndex)
    {
        if (_ghostMode || IsLocalDyingOrDead()) return;
        if (slotIndex < 0 || slotIndex >= PlayerInventory.SlotCount) return;
        var slot = _inventory.Slots[slotIndex];
        if (slot.IsEmpty || slot.ItemId == null || !ItemCatalog.IsCosmetic(slot.ItemId))
        {
            _status = "That item is not wearable.";
            return;
        }

        var local = FindLocalPlayer();
        var wasEquipped = local?.HeadCosmetic == slot.ItemId;
        _screens.Net.SendEquipCosmetic(slotIndex);
        if (local != null)
            local.HeadCosmetic = wasEquipped ? null : slot.ItemId;
        _status = wasEquipped
            ? $"Removed {ItemCatalog.Get(slot.ItemId)?.Name ?? slot.ItemId}."
            : $"Wearing {ItemCatalog.Get(slot.ItemId)?.Name ?? slot.ItemId}.";
    }

    private void OnInventorySlotClicked(int slotIndex)
    {
        if (_ghostMode || IsLocalDyingOrDead()) return;
        var slot = _inventory.Slots[slotIndex];
        if (slot.IsEmpty || slot.ItemId == null) return;
        if (slot.IsOnCooldown)
        {
            var name = ItemCatalog.Get(slot.ItemId)?.Name ?? slot.ItemId;
            _status = $"{name} is on cooldown ({MathF.Ceiling(slot.CooldownRemaining):0}s).";
            return;
        }
        if (slot.ItemId == "house_key")
        {
            _status = "The homestead key is not a consumable.";
            return;
        }
        if (ItemCatalog.IsCosmetic(slot.ItemId))
        {
            EquipCosmeticFromSlot(slotIndex);
            return;
        }
        TryUseEntry(null, ItemCatalog.ToHotbarEntry(slot.ItemId, slotIndex));
    }

    private void OnSpellBookAbilityClicked(string abilityId)
    {
        if (_ghostMode || IsLocalDyingOrDead()) return;
        TryUseEntry(null, AbilityCatalog.ToHotbarEntry(abilityId));
    }

    private void OnHotbarSlot(int index, Dictionary<string, object>? entry) =>
        TryUseEntry(index, entry);

    private void TryUseEntry(int? hotbarIndex, Dictionary<string, object>? entry)
    {
        var key = hotbarIndex is int hi ? Hotbar.KeyLabels[hi] : null;
        if (entry == null)
        {
            if (key != null)
                _status = $"Hotbar slot {key} is empty.";
            return;
        }

        var id = entry.GetValueOrDefault(HotbarEntry.IdKey) as string;
        if (hotbarIndex == null && id != null)
        {
            var cdSlot = FindHotbarSlotForAbility(id, entry);
            if (cdSlot >= 0 && _hotbar.Slots[cdSlot].IsOnCooldown)
            {
                OnHotbarCooldownBlocked(cdSlot, _hotbar.Slots[cdSlot].CooldownRemaining);
                return;
            }
        }

        var cooldown = HotbarEntry.GetCooldown(entry);
        var used = false;

        if (id == "fireball")
        {
            var projectileId = entry.GetValueOrDefault("projectileId") as string;
            var def = projectileId != null ? ProjectileDefinitions.Get(projectileId) : ProjectileDefinitions.Fireball;
            used = CastFireball(def);
        }
        else if (id == "ice_shard")
            used = CastIceShard();
        else if (id == "poison_bolt")
            used = CastPoisonBolt();
        else if (id == "arc_bolt")
            used = CastArcBolt();
        else if (id == "blood_bolt")
            used = CastBloodBolt();
        else if (id == "poison_cloud")
            used = CastPoisonCloud();
        else if (id == "bandage")
            used = entry.GetValueOrDefault("fromInventory") is true
                ? UseConsumableFromEntry(entry, "bandage")
                : UseBandage();
        else if (id == "shield_bash")
            used = CastShieldBash();
        else if (id == "whirlwind")
            used = CastWhirlwind();
        else if (id == "warrior_dash")
            used = CastWarriorDash();
        else if (id == "battle_shout")
            used = UseBattleShout();
        else if (id == "iron_skin")
            used = UseIronSkin();
        else if (id == "hunter_mark")
            used = CastHunterMark();
        else if (id == "second_wind")
            used = UseSecondWind();
        else if (id is "farm_sword" or "copper_sword" or "iron_sword" or "slash")
        {
            if (entry.GetValueOrDefault("fromInventory") is true && !HasLinkedInventoryItem(entry))
            {
                _status = "You no longer have that weapon.";
                return;
            }
            used = TryMeleeAttackInternal(GetAimDirection());
        }
        else if (FarmCatalog.IsFarmHotbarItem(id) || FarmCatalog.IsFarmHotbarItem(entry.GetValueOrDefault("itemId") as string))
        {
            used = TryFarmSelectedTool();
        }
        else if (FishCatalog.IsRod(id) || FishCatalog.IsRod(entry.GetValueOrDefault("itemId") as string))
        {
            used = TryFishSelectedRod();
        }
        else if (CookCatalog.IsMeal(id) || CookCatalog.IsMeal(entry.GetValueOrDefault("itemId") as string))
        {
            used = UseFoodFromEntry(entry, id ?? entry.GetValueOrDefault("itemId") as string ?? "");
        }
        else if (CookCatalog.IsIngredient(id) || CookCatalog.IsIngredient(entry.GetValueOrDefault("itemId") as string))
        {
            used = TryCookIngredient(entry);
        }
        else if (id == "health_potion")
            used = UseHealthPotion(entry);
        else if (id == "mana_potion")
            used = UseManaPotion(entry);
        else if (id == "stamina_potion")
            used = UseStaminaPotion(entry);
        else if (id == "antidote")
            used = UseAntidote(entry);
        else if (entry.GetValueOrDefault("kind") as string == "cosmetic")
            used = EquipCosmeticFromEntry(entry);
        else
        {
            _status = key != null
                ? $"Used slot {key}: {entry.GetValueOrDefault("name")} ({entry.GetValueOrDefault("kind")})"
                : $"Used {entry.GetValueOrDefault("name")}.";
            used = true;
        }

        if (used && cooldown > 0f)
        {
            var cdSlot = hotbarIndex ?? FindHotbarSlotForAbility(id!, entry);
            if (cdSlot >= 0)
                _hotbar.StartCooldown(cdSlot, cooldown);

            if (entry.GetValueOrDefault("fromInventory") is true
                && entry.TryGetValue(HotbarEntry.InventorySlotKey, out var slotObj))
            {
                var slotIndex = slotObj switch
                {
                    int i => i,
                    long l => (int)l,
                    _ => -1,
                };
                if (slotIndex >= 0)
                    _inventory.StartCooldownAt(slotIndex, cooldown);
            }
        }
    }

    private int FindHotbarSlotForAbility(string abilityId, Dictionary<string, object> entry)
    {
        if (entry.TryGetValue(HotbarEntry.InventorySlotKey, out var slotObj))
        {
            var invSlot = slotObj switch
            {
                int i => i,
                long l => (int)l,
                _ => -1,
            };
            if (invSlot >= 0)
            {
                for (var i = 0; i < _hotbar.Slots.Length; i++)
                {
                    var e = _hotbar.Slots[i].Entry;
                    if (e == null) continue;
                    if (e.TryGetValue(HotbarEntry.InventorySlotKey, out var s) && s.Equals(slotObj))
                        return i;
                }
            }
        }

        for (var i = 0; i < _hotbar.Slots.Length; i++)
        {
            if (_hotbar.Slots[i].Entry?.GetValueOrDefault(HotbarEntry.IdKey) as string == abilityId)
                return i;
        }
        return -1;
    }

    private void OnHotbarCooldownBlocked(int index, float remaining)
    {
        var entry = _hotbar.Slots[index].Entry;
        var name = entry?.GetValueOrDefault("name") ?? Hotbar.KeyLabels[index];
        _status = $"{name} is on cooldown ({MathF.Ceiling(remaining):0}s).";
    }

    private bool UseConsumableFromEntry(Dictionary<string, object> entry, string itemId)
    {
        if (entry.GetValueOrDefault("fromInventory") is true && !_inventory.HasItem(itemId))
        {
            _status = "You don't have that item in your inventory.";
            return false;
        }

        var used = itemId switch
        {
            "bandage" => UseBandage(),
            "health_potion" => UseHealthPotionLocal(),
            "mana_potion" => UseManaPotionLocal(),
            "stamina_potion" => UseStaminaPotionLocal(),
            "antidote" => UseAntidoteLocal(),
            _ => false,
        };

        if (used && entry.GetValueOrDefault("fromInventory") is true)
        {
            if (entry.TryGetValue(HotbarEntry.InventorySlotKey, out var slotObj))
            {
                var slotIdx = slotObj switch
                {
                    int i => i,
                    long l => (int)l,
                    _ => -1,
                };
                if (slotIdx >= 0)
                    _inventory.ConsumeAt(slotIdx);
                else
                    _inventory.Consume(itemId);
            }
            else
                _inventory.Consume(itemId);
        }
        return used;
    }

    private bool UseHealthPotion(Dictionary<string, object> entry) =>
        entry.GetValueOrDefault("fromInventory") is true
            ? UseConsumableFromEntry(entry, "health_potion")
            : UseHealthPotionLocal();

    private bool UseManaPotion(Dictionary<string, object> entry) =>
        entry.GetValueOrDefault("fromInventory") is true
            ? UseConsumableFromEntry(entry, "mana_potion")
            : UseManaPotionLocal();

    private bool UseStaminaPotion(Dictionary<string, object> entry) =>
        entry.GetValueOrDefault("fromInventory") is true
            ? UseConsumableFromEntry(entry, "stamina_potion")
            : UseStaminaPotionLocal();

    private bool UseAntidote(Dictionary<string, object> entry) =>
        entry.GetValueOrDefault("fromInventory") is true
            ? UseConsumableFromEntry(entry, "antidote")
            : UseAntidoteLocal();

    private bool UseHealthPotionLocal()
    {
        var local = FindLocalPlayer();
        if (local == null) return false;
        var info = ItemCatalog.Get("health_potion")!;
        var heal = info.Heal!.Value;
        local.Stats.Hp = MathF.Min(local.Stats.HpMax, local.Stats.Hp + heal);
        _feedback.SpawnHeal(local.Id, heal);
        SfxPlayer.PlayHeal();
        _status = $"+{heal} HP from Health Potion.";
        return true;
    }

    private bool UseManaPotionLocal()
    {
        var local = FindLocalPlayer();
        if (local == null) return false;
        var info = ItemCatalog.Get("mana_potion")!;
        local.Stats.Mana = MathF.Min(local.Stats.ManaMax, local.Stats.Mana + info.ManaRestore!.Value);
        _status = $"+{info.ManaRestore:0} mana from Mana Potion.";
        return true;
    }

    private bool UseStaminaPotionLocal()
    {
        var local = FindLocalPlayer();
        if (local == null) return false;
        var info = ItemCatalog.Get("stamina_potion")!;
        local.Stats.Stamina = MathF.Min(local.Stats.StaminaMax, local.Stats.Stamina + info.StaminaRestore!.Value);
        _status = $"+{info.StaminaRestore:0} stamina from Stamina Potion.";
        return true;
    }

    private bool UseAntidoteLocal()
    {
        _status = "Antidote used — toxins cleared.";
        return true;
    }

    private void SeedHotbar()
    {
        var defaults = new[]
        {
            "shield_bash", "whirlwind", "warrior_dash", "fireball", "ice_shard",
            "battle_shout", "iron_skin", "hunter_mark", "bandage", "second_wind",
        };

        if (TryAssignDefaultSwordHotbar())
        {
            _hotbar.SelectSlot(0);
            for (var i = 1; i < defaults.Length; i++)
                _hotbar.AssignSlot(i, AbilityCatalog.ToHotbarEntry(defaults[i]));
        }
        else
        {
            for (var i = 0; i < defaults.Length; i++)
                _hotbar.AssignSlot(i, AbilityCatalog.ToHotbarEntry(defaults[i]));
        }
    }

    private bool TryAssignDefaultSwordHotbar()
    {
        for (var i = 0; i < PlayerInventory.SlotCount; i++)
        {
            if (_inventory.Slots[i].ItemId != "farm_sword") continue;
            _hotbar.AssignSlot(0, ItemCatalog.ToHotbarEntry("farm_sword", i));
            return true;
        }
        return false;
    }

    private string? SelectedHotbarItemId()
    {
        var entry = _hotbar.Slots[_hotbar.SelectedIndex].Entry;
        if (entry == null) return null;
        if (entry.GetValueOrDefault("itemId") is string itemId && itemId.Length > 0)
            return itemId;
        return entry.GetValueOrDefault(HotbarEntry.IdKey) as string;
    }

    private int SelectedHotbarInventorySlot()
    {
        var entry = _hotbar.Slots[_hotbar.SelectedIndex].Entry;
        if (entry == null) return -1;
        if (!entry.TryGetValue(HotbarEntry.InventorySlotKey, out var slotObj))
            return -1;
        return slotObj switch
        {
            int i => i,
            long l => (int)l,
            _ => -1,
        };
    }

    private void UpdateFarmHover(Point mouseScreen)
    {
        _farmHoverOk = false;
        if (InteriorHouse() != null) return;
        var itemId = SelectedHotbarItemId();
        var house = LocalHomestead();
        if (house == null) return;
        var world = ScreenToWorld(mouseScreen);
        var crop = ReadyCropUnder(world);
        var tx = crop?.Tx ?? FarmCatalog.WorldTileX(world.X);
        var ty = crop?.Ty ?? FarmCatalog.WorldTileY(world.Y);
        var center = FarmCatalog.TileCenter(tx, ty);
        if (!HousingConstants.TileInsideFence(tx, ty, house.Center)) return;
        if (HousingCollision.OverlapsHouseWall(center, house.Center)) return;
        // With no farm tool or seed in hand, only a ready crop is worth hovering (to harvest it).
        if (!FarmCatalog.IsTool(itemId) && !FarmCatalog.IsSeed(itemId) && FindFarmTile(tx, ty) is not { Ready: true })
            return;
        var local = FindLocalPlayer();
        _farmHoverInRange = local != null && Vector2.Distance(local.Position, center) <= FarmCatalog.ActionRange;
        _farmHoverTx = tx;
        _farmHoverTy = ty;
        _farmHoverOk = true;
    }

    private string FarmHoverPrompt()
    {
        var itemId = SelectedHotbarItemId();
        var tile = FindFarmTile(_farmHoverTx, _farmHoverTy);
        var status = tile != null ? CropStatus(tile) : "";
        string With(string action) => status.Length > 0 ? $"{action}  |  {status}" : action;

        if (tile is { Ready: true }) return With("[Click or E] Harvest");
        if (itemId == "hoe")
        {
            if (tile == null) return "[Click] Till soil";
            return status.Length > 0 ? status : "Soil is tilled - plant some seeds";
        }
        if (itemId == "watering_can")
        {
            if (tile == null) return "Till soil first";
            if (tile.Watered && string.IsNullOrEmpty(tile.Crop)) return "Soil is already wet";
            return With("[Click] Water");
        }
        if (FarmCatalog.IsSeed(itemId))
        {
            if (tile == null) return "Till soil before planting";
            if (!string.IsNullOrEmpty(tile.Crop)) return status;
            return $"[Click] Plant {ItemCatalog.Get(itemId ?? "")?.Name ?? "seeds"}";
        }
        return status;
    }

    /// <summary>"Parsnip 2/5 - needs water" style line for a tilled tile ("" when nothing is planted).</summary>
    private static string CropStatus(FarmCropState tile)
    {
        if (string.IsNullOrEmpty(tile.Crop))
            return tile.Watered ? "Wet soil" : "Dry soil";
        var name = FarmCatalog.Crop(tile.Crop)?.Name ?? tile.Crop;
        if (tile.Ready) return $"{name} - ready to harvest!";
        var step = $"{name} {tile.Stage + 1}/{tile.MaxStage + 1}";
        if (tile.Wilted) return $"{step} - wilted, water it!";
        if (tile.Thirsty) return $"{step} - needs water";
        return $"{step} - growing {(int)Math.Round(tile.Growth * 100)}%";
    }

    /// <summary>Harvests a ready crop within reach, then holds the produce up like a caught fish.</summary>
    private bool TryHarvestCrop(FarmCropState tile)
    {
        var local = FindLocalPlayer();
        if (local == null || local.IsDead || local.InsideHouseId > 0) return false;
        if (Vector2.Distance(local.Position, FarmCatalog.TileCenter(tile.Tx, tile.Ty)) > FarmCatalog.ActionRange)
        {
            _status = "Move closer to that crop.";
            return true;
        }

        // One request per crop until the server answers. The reveal waits for the house update that
        // shows the crop gone (OnHouseUpdated), so a refused or repeated click shows nothing.
        var now = Environment.TickCount64 / 1000.0;
        if (_harvestPendingTile == (tile.Tx, tile.Ty) && now < _harvestPendingUntil) return true;
        _harvestPendingTile = (tile.Tx, tile.Ty);
        _harvestPendingUntil = now + HarvestPendingSeconds;
        SendFarmAction("harvest", tile.Tx, tile.Ty);
        return true;
    }

    private (int Tx, int Ty) _harvestPendingTile;
    private double _harvestPendingUntil;
    private const double HarvestPendingSeconds = 1.0;

    /// <summary>Holds the harvested produce up above the player, like a caught fish but without the flight.</summary>
    private void StartHarvestReveal(FarmCropState tile)
    {
        var local = FindLocalPlayer();
        if (local == null) return;
        var crop = FarmCatalog.Crop(tile.Crop);
        var name = crop?.Name ?? tile.Crop;
        FarmIconAtlas.TryGet(tile.Crop, out var icon);
        _catchShow = new CatchShow
        {
            Title = "Harvested!",
            Name = name,
            Icon = icon,
            Landed = true,
            Harvest = true,
            HoldSeconds = HarvestHoldSeconds,
        };
        local.StartHoldUp(HarvestHoldSeconds);
        SfxPlayer.PlayFarmHarvest();
        SfxPlayer.PlayFishingCatch();
        _notifications.Push("Harvested!", name, NotificationKind.Success);
        _status = $"You harvest the {name.ToLowerInvariant()}.";
    }

    /// <summary>A crop that was ready and no longer is has been harvested (crops only leave the ready state that way).</summary>
    private void RevealHarvests(HouseState previous, HouseState updated)
    {
        _harvestPendingUntil = 0;
        if (updated.OwnerId != _screens.Net.LocalCharacterId) return;
        // The server omits an empty crop list, so either side can arrive as null.
        if (previous.Crops == null) return;
        var updatedCrops = updated.Crops ?? [];
        foreach (var before in previous.Crops)
        {
            if (!before.Ready) continue;
            var after = updatedCrops.FirstOrDefault(c => c.Tx == before.Tx && c.Ty == before.Ty);
            if (after is { Ready: true }) continue;
            StartHarvestReveal(before);
            return;
        }
    }

    /// <summary>E harvests the nearest ready crop in reach before other interactables.</summary>
    private bool TryHarvestNearbyCrop()
    {
        var local = FindLocalPlayer();
        if (local == null || local.InsideHouseId > 0) return false;
        var ready = NearestReadyCrop(local.Position);
        return ready != null && TryHarvestCrop(ready);
    }

    /// <summary>
    /// The ready crop under the cursor. Crops are drawn growing up from their tile, so the tile below
    /// the cursor counts too: otherwise clicking the top of a crop waters the empty soil above it.
    /// </summary>
    private FarmCropState? ReadyCropUnder(Vector2 world)
    {
        var tx = FarmCatalog.WorldTileX(world.X);
        var ty = FarmCatalog.WorldTileY(world.Y);
        var here = FindFarmTile(tx, ty);
        if (here is { Ready: true }) return here;
        var below = FindFarmTile(tx, ty + 1);
        return below is { Ready: true } ? below : null;
    }

    private FarmCropState? NearestReadyCrop(Vector2 from)
    {
        var house = LocalHomestead();
        if (house == null) return null;
        FarmCropState? best = null;
        var bestDist = FarmCatalog.ActionRange;
        foreach (var tile in house.Crops)
        {
            if (!tile.Ready) continue;
            var d = Vector2.Distance(from, FarmCatalog.TileCenter(tile.Tx, tile.Ty));
            if (d > bestDist) continue;
            bestDist = d;
            best = tile;
        }
        return best;
    }

    private FarmCropState? FindFarmTile(int tx, int ty)
    {
        foreach (var house in WorldZones.Houses)
        foreach (var tile in house.Crops)
            if (tile.Tx == tx && tile.Ty == ty)
                return tile;
        return null;
    }

    private void DrawFarmTileHover(SpriteBatch sb, float zoom)
    {
        if (!_farmHoverOk) return;
        // Faded when out of reach: the action would say "Move closer", so the hover looks unavailable.
        var reach = _farmHoverInRange ? 1f : 0.35f;
        FarmRenderer.DrawTileHighlight(
            sb, _farmHoverTx, _farmHoverTy, _camera, ScreenCenter, zoom,
            new Color(1f, 0.95f, 0.4f, 0.07f) * reach, new Color(1f, 0.92f, 0.4f, 0.45f) * reach);
    }

    private bool TryFarmSelectedTool()
    {
        var local = FindLocalPlayer();
        if (local == null || local.InsideHouseId > 0) return false;
        var dir = GetAimDirection();
        var target = local.Position + dir * FarmCatalog.TileSize;
        return TryFarmAtWorld(target, fromClick: false);
    }

    private bool TryFarmAtWorld(Vector2 world, bool fromClick)
    {
        var itemId = SelectedHotbarItemId();
        var farmItem = FarmCatalog.IsFarmHotbarItem(itemId);
        // A ready crop is harvested by a click with any item in hand (the bucket, a sword, nothing).
        if (ReadyCropUnder(world) is { } ready) return TryHarvestCrop(ready);
        if (!farmItem) return false;

        var local = FindLocalPlayer();
        if (local == null || local.IsDead) return true;
        if (local.InsideHouseId > 0)
        {
            _status = "Farm outside, in the homestead yard.";
            return true;
        }

        var house = LocalHomestead();
        if (house == null)
        {
            _status = "Build a homestead to farm.";
            return true;
        }

        var slot = SelectedHotbarInventorySlot();
        if (FarmCatalog.IsAnimalItem(itemId))
        {
            SendFarmAction("place_animal", 0, 0, itemId, slot);
            _status = $"You settle a {ItemCatalog.Get(itemId ?? "")?.Name ?? itemId} into the yard.";
            PlayLocalFarmSwing();
            return true;
        }
        if (FarmCatalog.IsFeed(itemId))
        {
            SendFarmAction("feed", 0, 0, itemId, slot);
            _status = "You toss out some feed.";
            PlayLocalFarmSwing();
            return true;
        }

        var tx = FarmCatalog.WorldTileX(world.X);
        var ty = FarmCatalog.WorldTileY(world.Y);
        var center = FarmCatalog.TileCenter(tx, ty);
        if (Vector2.Distance(local.Position, center) > FarmCatalog.ActionRange)
        {
            _status = "Move closer to that soil.";
            return true;
        }

        if (itemId == "hoe")
        {
            SendFarmAction("till", tx, ty);
            _status = "You till the soil.";
            SfxPlayer.PlayFarmTill();
            PlayLocalFarmSwing();
            return true;
        }
        if (itemId == "watering_can")
        {
            SendFarmAction("water", tx, ty);
            _status = "You water the soil.";
            PlayLocalFarmSwing();
            PlayWateringFeedback(tx, ty);
            return true;
        }
        if (FarmCatalog.IsSeed(itemId))
        {
            SendFarmAction("plant", tx, ty, itemId, slot);
            _status = $"You plant {ItemCatalog.Get(itemId ?? "")?.Name ?? "seeds"}.";
            SfxPlayer.PlayFarmSeedPlant();
            PlayLocalFarmSwing();
            return true;
        }
        return true;
    }

    private void TryFarmInteractable(InteractableEntity target)
    {
        var itemId = SelectedHotbarItemId();
        if (target.Kind == InteractableKind.FarmAnimal)
        {
            if (!FarmCatalog.TryParseAnimalInteract(target.Id, out _, out var animalId))
                return;
            if (FarmCatalog.IsFeed(itemId))
            {
                SendFarmAction("feed", 0, 0, itemId, SelectedHotbarInventorySlot(), animalId);
                _status = "You toss out some feed.";
            }
            else if (target.DisplayName.Contains("ready", StringComparison.OrdinalIgnoreCase))
            {
                SendFarmAction("collect", animalId: animalId);
                _status = $"You collect from {target.DisplayName}.";
            }
            else
            {
                SendFarmAction("pet", animalId: animalId);
                _status = $"You pet the {target.DisplayName}.";
            }
            PlayLocalFarmSwing();
            return;
        }

        if (!FarmCatalog.TryParseCropInteract(target.Id, out _, out var tx, out var ty))
            return;
        var tile = FindFarmTile(tx, ty);
        if (tile is { Ready: true })
        {
            TryHarvestCrop(tile);
            return;
        }
        if (itemId == "watering_can")
        {
            SendFarmAction("water", tx, ty);
            _status = "You water the soil.";
            PlayWateringFeedback(tx, ty);
        }
        else if (FarmCatalog.IsSeed(itemId))
        {
            SendFarmAction("plant", tx, ty, itemId, SelectedHotbarInventorySlot());
            _status = $"You plant {ItemCatalog.Get(itemId ?? "")?.Name ?? "seeds"}.";
            SfxPlayer.PlayFarmSeedPlant();
        }
        else if (itemId == "hoe")
        {
            SendFarmAction("till", tx, ty);
            _status = "You till the soil.";
            SfxPlayer.PlayFarmTill();
        }
        else
        {
            _status = target.InteractMessage();
        }
        PlayLocalFarmSwing();
    }

    private void SendFarmAction(string action, int tileX = 0, int tileY = 0, string? itemId = null, int slot = -1, long animalId = 0)
    {
        _screens.Net.SendFarmAction(action, tileX, tileY, itemId, slot, animalId);
    }

    /// <summary>Droplets on the tile and a soft splash while the server confirms the watering.</summary>
    private static void PlayWateringFeedback(int tx, int ty)
    {
        FarmRenderer.AddWaterSplash(FarmCatalog.TileCenter(tx, ty));
        SfxPlayer.PlayWatering();
    }

    private void PlayLocalFarmSwing()
    {
        var local = FindLocalPlayer();
        if (local == null) return;
        // Tool animation for the item in hand; never the sword swing (that also runs melee hits).
        var clip = SelectedHotbarItemId() switch
        {
            "hoe" => Rendering.Characters.CharacterClip.Hoe,
            "watering_can" => Rendering.Characters.CharacterClip.Water,
            _ => Rendering.Characters.CharacterClip.Plant,
        };
        local.StartToolSwing(GetAimDirection(), clip);
    }

    private void SyncLocalFishingPose(PlayerEntity? local)
    {
        if (local == null) return;
        var fishing = _fishing.IsActive || _fishAwaitingResult;
        local.IsFishing = fishing;
        local.FishingReeling = _fishing.IsReeling;
        if (!fishing) return;
        var center = FarmCatalog.TileCenter(_fishCastTx, _fishCastTy);
        var dir = center - local.Position;
        if (dir.LengthSquared() > 0.01f)
            local.MoveDir = PlayerEntity.CardinalFacing(dir);
    }

    /// <summary>Rod in hand and facing water: show the cast prompt (no tile highlight; casting aims by facing).</summary>
    private void UpdateFishingHover(Point mouseScreen)
    {
        _fishHoverOk = false;
        if (InteriorHouse() != null || _fishing.IsActive) return;
        if (!FishCatalog.IsRod(SelectedHotbarItemId())) return;
        var local = FindLocalPlayer();
        if (local == null || local.IsDead) return;
        if (FindCastTile(local) is not { } tile) return;
        (_fishHoverTx, _fishHoverTy) = tile;
        _fishHoverOk = true;
    }

    private void DrawFishingHover(SpriteBatch sb, float zoom, GameTime gameTime)
    {
        // The bobber, line and ripples are drawn by DrawFishingLine; casting needs no tile highlight.
    }

    /// <summary>
    /// Where a cast in the facing direction lands: the farthest water tile straight ahead that is
    /// still in casting range (server validateFishingCast), so the bobber goes out into the water.
    /// </summary>
    private (int Tx, int Ty)? FindCastTile(PlayerEntity local)
    {
        var dir = GetAimDirection();
        var stepX = Math.Sign(MathF.Round(dir.X));
        var stepY = Math.Sign(MathF.Round(dir.Y));
        if (stepX == 0 && stepY == 0) return null;
        var ptx = FarmCatalog.WorldTileX(local.Position.X);
        var pty = FarmCatalog.WorldTileY(local.Position.Y);
        (int, int)? best = null;
        for (var step = 1; step <= FishCatalog.MaxChebyshev; step++)
        {
            var tx = ptx + stepX * step;
            var ty = pty + stepY * step;
            if (CanFishTile(local, tx, ty))
                best = (tx, ty);
        }
        return best;
    }

    private bool TryFishSelectedRod() => TryFishAtWorld(Vector2.Zero);

    /// <summary>Casts in the facing direction; <paramref name="world"/> (the click point) is not used for aiming.</summary>
    private bool TryFishAtWorld(Vector2 world)
    {
        if (_fishing.IsActive) return true;
        if (!FishCatalog.IsRod(SelectedHotbarItemId())) return false;
        var local = FindLocalPlayer();
        if (local == null || local.IsDead) return true;
        if (local.InsideHouseId > 0)
        {
            _status = "Fish from the shore, not indoors.";
            return true;
        }

        if (FindCastTile(local) is not { } cast)
        {
            _status = "Face the water from the shore to cast.";
            return true;
        }
        var (tx, ty) = cast;

        _fishCastTx = tx;
        _fishCastTy = ty;
        var map = WorldMap.SwaroviaMainland;
        var preview = FishCatalog.PreviewFish(map.IsSea(tx, ty), _skills.Level("fishing"));
        FishIconAtlas.TryGet(preview?.Id, out var icon);
        _screens.Net.SendFishAction("start", tx, ty);
        _fishing.Start($"water_{tx}_{ty}", map.IsSea(tx, ty) ? "the sea" : "the lake", _skills.Level("fishing"), icon);
        _fishStartErrorWindow = FishStartErrorWindowSeconds;
        _status = "You cast a line.";
        SyncLocalFishingPose(local);
        return true;
    }

    private static bool CanFishTile(PlayerEntity local, int tx, int ty)
    {
        var map = WorldMap.SwaroviaMainland;
        if (!map.IsWater(tx, ty)) return false;
        var ptx = FarmCatalog.WorldTileX(local.Position.X);
        var pty = FarmCatalog.WorldTileY(local.Position.Y);
        if (!map.IsLand(ptx, pty)) return false;
        if (Math.Abs(tx - ptx) > FishCatalog.MaxChebyshev || Math.Abs(ty - pty) > FishCatalog.MaxChebyshev)
            return false;
        var center = FarmCatalog.TileCenter(tx, ty);
        return Vector2.Distance(local.Position, center) <= FishCatalog.ActionRange;
    }

    private static readonly string[] AutoHotbarTools = ["hoe", "watering_can", "fishing_rod"];
    private readonly HashSet<string> _knownInventoryItems = new(StringComparer.Ordinal);
    private bool _hotbarDirty;
    private float _hotbarSaveDelay;

    private void TryAssignFarmToolsHotbar()
    {
        foreach (var tool in AutoHotbarTools)
            TryAssignItemToEmptyHotbar(tool);
    }

    private void RememberInventoryItems()
    {
        _knownInventoryItems.Clear();
        for (var i = 0; i < PlayerInventory.SlotCount; i++)
        {
            if (_inventory.Slots[i].ItemId is { Length: > 0 } itemId && !_inventory.Slots[i].IsEmpty)
                _knownInventoryItems.Add(itemId);
        }
    }

    private void OnHotbarChanged() => _hotbarDirty = true;

    /// <summary>Writes the hotbar layout shortly after it changes (batches drag/scroll bursts).</summary>
    private void SaveHotbarIfDirty(float dt, bool force = false)
    {
        if (!_hotbarDirty) return;
        _hotbarSaveDelay -= dt;
        if (!force && _hotbarSaveDelay > 0f) return;
        _hotbarDirty = false;
        _hotbarSaveDelay = 0.5f;
        HotbarLayoutStore.Save(_screens.Net.LocalCharacterId, _hotbar);
    }

    private void TryAssignItemToEmptyHotbar(string itemId)
    {
        for (var i = 0; i < _hotbar.Slots.Length; i++)
        {
            var entry = _hotbar.Slots[i].Entry;
            if (entry?.GetValueOrDefault("itemId") as string == itemId
                || entry?.GetValueOrDefault(HotbarEntry.IdKey) as string == itemId)
                return;
        }
        var invSlot = -1;
        for (var i = 0; i < PlayerInventory.SlotCount; i++)
        {
            if (_inventory.Slots[i].ItemId == itemId)
            {
                invSlot = i;
                break;
            }
        }
        if (invSlot < 0) return;
        for (var i = 0; i < _hotbar.Slots.Length; i++)
        {
            if (_hotbar.Slots[i].Entry != null) continue;
            _hotbar.AssignSlot(i, ItemCatalog.ToHotbarEntry(itemId, invSlot));
            return;
        }
    }
}
