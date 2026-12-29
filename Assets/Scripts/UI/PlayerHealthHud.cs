using LeTai.Asset.TranslucentImage;
using TMPro;
using UnityEngine;

/// <summary>
/// Animated uGUI HUD controller for the player's health bar and regeneration feedback.
/// Displays smooth health changes, delayed damage trail, hit flash and micro-shake,
/// regeneration cooldown strip, soft specular sheen sweep, critical health pulse, and full-heal flash.
/// </summary>
public sealed class PlayerHealthHud : MonoBehaviour
{
    public enum VisualState
    {
        Healthy,
        Damaged,
        Stunned,
        Regenerating,
        Critical,
        Dead
    }

    static readonly Color32 HealthyColor = new Color32(92, 238, 84, 255);
    static readonly Color32 MidColor = new Color32(255, 194, 62, 255);
    static readonly Color32 CriticalColor = new Color32(242, 72, 62, 255);
    static readonly Color32 RegenAccentColor = new Color32(138, 255, 122, 255);
    static readonly Color32 TrailDefaultColor = new Color32(255, 224, 146, 240);
    static readonly Color32 TrailHitColor = new Color32(255, 251, 222, 255);
    static readonly Color32 HealLeadColor = new Color32(182, 255, 168, 215);
    static readonly Color32 BorderRestColor = new Color32(255, 239, 168, 175);
    static readonly Color32 BorderDamageColor = new Color32(255, 86, 74, 240);
    static readonly Color32 BorderRegenColor = new Color32(126, 255, 114, 220);
    static readonly Color32 IconBgRestColor = new Color32(36, 33, 24, 224);
    static readonly Color32 StatusRestColor = new Color32(235, 227, 200, 255);
    static readonly Color32 StatusCriticalColor = new Color32(255, 110, 98, 255);
    static readonly Color32 StatusStunColor = new Color32(255, 202, 88, 255);
    static readonly Color32 CooldownColor = new Color32(255, 239, 168, 232);
    static readonly Color32 CooldownPausedColor = new Color32(255, 174, 62, 228);
    static readonly Color32 CooldownReadyColor = new Color32(100, 255, 90, 255);
    static readonly Color32 ValueRestColor = new Color32(255, 251, 222, 255);

    static Sprite softGlowSprite;
    static Texture2D softGlowTexture;

    [Header("Card & Framing")]
    [SerializeField] CanvasGroup canvasGroup;
    [SerializeField] RectTransform cardRect;
    [SerializeField] TranslucentImage glassBackground;
    [SerializeField] UnityEngine.UI.Image cardBorder;
    [SerializeField] UnityEngine.UI.Image glowAura;
    [SerializeField] UnityEngine.UI.Image accentStrip;

    [Header("Header")]
    [SerializeField] RectTransform iconRoot;
    [SerializeField] UnityEngine.UI.Image iconBg;
    [SerializeField] UnityEngine.UI.Image iconCrossV;
    [SerializeField] UnityEngine.UI.Image iconCrossH;
    [SerializeField] TMP_Text statusLabel;
    [SerializeField] TMP_Text healthValueText;
    [SerializeField] TMP_Text healthMaxText;

    [Header("Bars & FX")]
    [SerializeField] RectTransform trackRect;
    [SerializeField] RectTransform trailFillRect;
    [SerializeField] UnityEngine.UI.Image trailFillImage;
    [SerializeField] RectTransform healLeadRect;
    [SerializeField] UnityEngine.UI.Image healLeadImage;
    [SerializeField] RectTransform mainFillRect;
    [SerializeField] UnityEngine.UI.Image mainFillImage;
    [SerializeField] RectTransform tipGlowRect;
    [SerializeField] UnityEngine.UI.Image tipGlowImage;
    [SerializeField] RectTransform sheenRect;
    [SerializeField] UnityEngine.UI.Image sheenImage;
    [SerializeField] UnityEngine.UI.Image damageFlashOverlay;

    [Header("Regen Cooldown Strip")]
    [SerializeField] CanvasGroup regenStripGroup;
    [SerializeField] RectTransform regenStripRect;
    [SerializeField] RectTransform regenStripFillRect;
    [SerializeField] UnityEngine.UI.Image regenStripFillImage;

    [Header("Animation Tuning")]
    [SerializeField] float mainFillSpeed = 20f;
    [SerializeField] float trailHoldDuration = 0.34f;
    [SerializeField] float trailDecaySpeed = 2.6f;
    [SerializeField] float hitFlashDuration = 0.34f;
    [SerializeField] float hitShakeDuration = 0.26f;
    [SerializeField] float maxHitShakePixels = 7.5f;
    [SerializeField] float visibilityFadeSpeed = 9f;

    Character boundCharacter;
    HealthComponent boundHealth;
    HealthRegeneration boundRegen;
    GameManager subscribedGame;
    bool manualBinding;
    bool hideForMatchEnd;

    float targetNorm = 1f;
    float displayedNorm = 1f;
    float trailNorm = 1f;
    float healLeadNorm = 1f;
    float trailHoldRemaining;
    float hitFlashTimer;
    float hitFlashIntensity;
    float hitShakeTimer;
    float hitShakeAmplitude;
    float hitPunchScale;
    float fullHealWaveTimer;
    float regenSweepPhase;
    float pulseClock;
    float visibilityAlpha;
    float lastTrackWidth = -1f;
    float lastRegenWidth = -1f;
    float displayedNumberValue = 100f;
    int cachedHealthInt = -1;
    int cachedMaxInt = -1;
    VisualState cachedStatus = (VisualState)(-1);
    bool cachedRussian;

    public Character BoundCharacter => boundCharacter;
    public float DisplayedNormalized => displayedNorm;
    public float TrailNormalized => trailNorm;
    public float VisibilityAlpha => visibilityAlpha;
    public float DamageFlashRemaining => hitFlashTimer;
    public float FullHealWaveRemaining => fullHealWaveTimer;
    public VisualState CurrentState { get; private set; } = VisualState.Healthy;

    void Awake()
    {
        if (canvasGroup)
        {
            canvasGroup.blocksRaycasts = false;
            canvasGroup.interactable = false;
            canvasGroup.alpha = 0f;
        }

        if (glassBackground && !glassBackground.source)
        {
            var cam = Camera.main;
            if (cam)
                glassBackground.source = cam.GetComponent<TranslucentImageSource>();
        }

        EnsureSoftGlowSprites();

        visibilityAlpha = 0f;
        ApplyVisuals(0f);
    }

    void OnEnable()
    {
        EnsureSoftGlowSprites();
        SubscribeToGameManager();
        if (!manualBinding)
            TryAutoBindPlayer();
    }

    void OnDisable()
    {
        UnsubscribeFromGameManager();
        UnbindHealthEvents();
    }

    public void Bind(Character character)
    {
        manualBinding = character != null;
        AssignTarget(character);
    }

    public void ClearManualBind()
    {
        manualBinding = false;
        AssignTarget(null);
    }

    public void Step(float deltaTime)
    {
        if (!manualBinding)
        {
            SubscribeToGameManager();
            TryAutoBindPlayer();
        }

        bool shouldShow = ShouldDisplayHud();
        float targetAlpha = shouldShow ? 1f : 0f;
        visibilityAlpha = Mathf.MoveTowards(visibilityAlpha, targetAlpha, deltaTime * visibilityFadeSpeed);

        if (boundHealth != null)
            targetNorm = boundHealth.NormalizedValue;

        UpdateState(deltaTime);
        ApplyVisuals(deltaTime);
    }

    void LateUpdate()
    {
        Step(Time.unscaledDeltaTime);
    }

    void EnsureSoftGlowSprites()
    {
        if (!sheenImage && !tipGlowImage)
            return;

        if (!softGlowSprite)
        {
            const int width = 64;
            softGlowTexture = new Texture2D(width, 1, TextureFormat.RGBA32, false)
            {
                name = "HealthBarSoftGlow",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            var pixels = new Color32[width];
            for (int i = 0; i < width; i++)
            {
                float u = i / (float)(width - 1);
                float bell = Mathf.Sin(u * Mathf.PI);
                float alpha = bell * bell;
                byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                pixels[i] = new Color32(255, 255, 255, a);
            }
            softGlowTexture.SetPixels32(pixels);
            softGlowTexture.Apply(false, true);
            softGlowSprite = Sprite.Create(
                softGlowTexture,
                new Rect(0f, 0f, width, 1f),
                new Vector2(0.5f, 0.5f),
                100f);
        }

        if (sheenImage)
        {
            sheenImage.sprite = softGlowSprite;
            sheenImage.type = UnityEngine.UI.Image.Type.Simple;
        }

        if (tipGlowImage)
        {
            tipGlowImage.sprite = softGlowSprite;
            tipGlowImage.type = UnityEngine.UI.Image.Type.Simple;
        }
    }

    bool ShouldDisplayHud()
    {
        if (!boundCharacter || !boundHealth)
            return false;

        if (!manualBinding)
        {
            var game = GameManager.Single;
            if (!game || game.GameComplete || hideForMatchEnd)
                return false;
            if (!game.player || game.player.Character != boundCharacter)
                return false;
        }

        return true;
    }

    void SubscribeToGameManager()
    {
        var game = GameManager.Single;
        if (subscribedGame == game || !game)
            return;

        UnsubscribeFromGameManager();
        subscribedGame = game;
        subscribedGame.onPlayerSpawned.AddListener(HandlePlayerSpawned);
        subscribedGame.onPlayerAnniged.AddListener(HandlePlayerDisappeared);
        subscribedGame.onPlayerTeamWin.AddListener(HandleMatchEnded);
        subscribedGame.onEnemyTeamWin.AddListener(HandleMatchEnded);
    }

    void UnsubscribeFromGameManager()
    {
        if (!subscribedGame)
            return;

        subscribedGame.onPlayerSpawned.RemoveListener(HandlePlayerSpawned);
        subscribedGame.onPlayerAnniged.RemoveListener(HandlePlayerDisappeared);
        subscribedGame.onPlayerTeamWin.RemoveListener(HandleMatchEnded);
        subscribedGame.onEnemyTeamWin.RemoveListener(HandleMatchEnded);
        subscribedGame = null;
    }

    void HandlePlayerSpawned(Player spawned)
    {
        if (manualBinding)
            return;

        hideForMatchEnd = false;
        AssignTarget(spawned ? spawned.Character : null);
    }

    void HandlePlayerDisappeared()
    {
        if (!manualBinding)
            hideForMatchEnd = true;
    }

    void HandleMatchEnded()
    {
        if (!manualBinding)
            hideForMatchEnd = true;
    }

    void TryAutoBindPlayer()
    {
        var game = GameManager.Single;
        Character live = game && game.player ? game.player.Character : null;
        if (live != boundCharacter)
            AssignTarget(live);
    }

    void AssignTarget(Character character)
    {
        if (boundCharacter == character && (!character || boundHealth))
            return;

        UnbindHealthEvents();
        boundCharacter = character;
        boundHealth = character ? character.GetComponent<HealthComponent>() : null;
        boundRegen = character ? character.GetComponent<HealthRegeneration>() : null;

        if (boundHealth)
        {
            boundHealth.Damaged += HandleDamaged;
            boundHealth.Healed += HandleHealed;
            boundHealth.valueChanged += HandleValueChanged;

            targetNorm = boundHealth.NormalizedValue;
            displayedNorm = targetNorm;
            trailNorm = targetNorm;
            healLeadNorm = targetNorm;
            displayedNumberValue = boundHealth.Value;
        }
        else
        {
            targetNorm = 0f;
            displayedNorm = 0f;
            trailNorm = 0f;
            healLeadNorm = 0f;
            displayedNumberValue = 0f;
        }

        trailHoldRemaining = 0f;
        hitFlashTimer = 0f;
        hitFlashIntensity = 0f;
        hitShakeTimer = 0f;
        hitShakeAmplitude = 0f;
        hitPunchScale = 0f;
        fullHealWaveTimer = 0f;
        regenSweepPhase = 0f;
        cachedHealthInt = -1;
        cachedMaxInt = -1;
        cachedStatus = (VisualState)(-1);
        hideForMatchEnd = false;
    }

    void UnbindHealthEvents()
    {
        if (boundHealth)
        {
            boundHealth.Damaged -= HandleDamaged;
            boundHealth.Healed -= HandleHealed;
            boundHealth.valueChanged -= HandleValueChanged;
        }

        boundHealth = null;
        boundRegen = null;
    }

    void HandleDamaged(HealthComponent health, float amount, Character damager)
    {
        float max = Mathf.Max(1f, health.MaxValue);
        float frac = Mathf.Clamp01(amount / max);
        targetNorm = health.NormalizedValue;

        if (trailNorm < displayedNorm)
            trailNorm = displayedNorm;
        trailHoldRemaining = trailHoldDuration;

        hitFlashTimer = hitFlashDuration;
        hitFlashIntensity = Mathf.Clamp01(0.5f + frac * 1.35f);
        hitShakeTimer = hitShakeDuration;
        hitShakeAmplitude = Mathf.Clamp(2.8f + frac * 14f, 2.8f, maxHitShakePixels);
        hitPunchScale = Mathf.Max(hitPunchScale, Mathf.Clamp(0.025f + frac * 0.08f, 0.025f, 0.075f));
        fullHealWaveTimer = 0f;
    }

    void HandleHealed(HealthComponent health, float amount)
    {
        float prevTarget = targetNorm;
        targetNorm = health.NormalizedValue;
        healLeadNorm = Mathf.Max(healLeadNorm, targetNorm);
        if (prevTarget < 0.999f && targetNorm >= 0.999f)
        {
            fullHealWaveTimer = 0.56f;
            hitPunchScale = Mathf.Max(hitPunchScale, 0.04f);
        }
    }

    void HandleValueChanged(HealthComponent health, Character damager)
    {
        targetNorm = health.NormalizedValue;
    }

    void UpdateState(float dt)
    {
        pulseClock += dt;

        if (dt > 0f)
        {
            float fillLerp = 1f - Mathf.Exp(-mainFillSpeed * dt);
            displayedNorm = Mathf.Lerp(displayedNorm, targetNorm, fillLerp);
            if (Mathf.Abs(displayedNorm - targetNorm) < 0.0005f)
                displayedNorm = targetNorm;

            if (trailNorm < displayedNorm)
            {
                trailNorm = displayedNorm;
                trailHoldRemaining = 0f;
            }
            else if (trailHoldRemaining > 0f)
            {
                trailHoldRemaining = Mathf.Max(0f, trailHoldRemaining - dt);
            }
            else if (trailNorm > displayedNorm)
            {
                trailNorm = Mathf.MoveTowards(trailNorm, displayedNorm,
                    Mathf.Max(0.16f, (trailNorm - displayedNorm) * trailDecaySpeed) * dt);
            }

            if (targetNorm > displayedNorm)
                healLeadNorm = Mathf.Lerp(healLeadNorm, Mathf.Min(1f, targetNorm + 0.018f), 1f - Mathf.Exp(-14f * dt));
            else
                healLeadNorm = displayedNorm;

            float targetNumber = boundHealth ? boundHealth.Value : 0f;
            float numSpeed = targetNumber < displayedNumberValue ? 28f : 18f;
            displayedNumberValue = Mathf.Lerp(displayedNumberValue, targetNumber, 1f - Mathf.Exp(-numSpeed * dt));
            if (Mathf.Abs(displayedNumberValue - targetNumber) < 0.25f)
                displayedNumberValue = targetNumber;

            if (hitFlashTimer > 0f)
                hitFlashTimer = Mathf.Max(0f, hitFlashTimer - dt);
            if (hitShakeTimer > 0f)
                hitShakeTimer = Mathf.Max(0f, hitShakeTimer - dt);
            if (hitPunchScale > 0f)
                hitPunchScale = Mathf.MoveTowards(hitPunchScale, 0f, dt * 0.26f);
            if (fullHealWaveTimer > 0f)
                fullHealWaveTimer = Mathf.Max(0f, fullHealWaveTimer - dt);
        }

        CurrentState = ResolveVisualState();
        bool activeSweep = CurrentState == VisualState.Regenerating || fullHealWaveTimer > 0f;
        if (activeSweep)
            regenSweepPhase = (regenSweepPhase + dt * (fullHealWaveTimer > 0f ? 1.85f : 0.9f)) % 1f;
        else
            regenSweepPhase = 0f;
    }

    VisualState ResolveVisualState()
    {
        if (!boundHealth || boundHealth.Value <= 0f || (boundCharacter && boundCharacter.IsAnig))
            return VisualState.Dead;

        if (boundRegen && boundRegen.IsRegenerating)
            return VisualState.Regenerating;

        if (boundHealth.NormalizedValue <= 0.25f)
            return VisualState.Critical;

        if (boundRegen && boundRegen.IsPaused && boundHealth.Value < boundHealth.MaxValue)
            return VisualState.Stunned;

        if (boundHealth.Value < boundHealth.MaxValue)
            return VisualState.Damaged;

        return VisualState.Healthy;
    }

    void ApplyVisuals(float dt)
    {
        if (canvasGroup)
            canvasGroup.alpha = visibilityAlpha;

        if (!cardRect)
            return;

        float enterOffsetY = (1f - visibilityAlpha) * -14f;
        Vector2 shake = Vector2.zero;
        if (hitShakeTimer > 0f && hitShakeDuration > 0f)
        {
            float t = hitShakeTimer / hitShakeDuration;
            float env = t * t;
            float phase = (hitShakeDuration - hitShakeTimer) * 58f;
            shake.x = Mathf.Sin(phase) * hitShakeAmplitude * env;
            shake.y = Mathf.Cos(phase * 1.37f) * (hitShakeAmplitude * 0.55f) * env;
        }
        cardRect.anchoredPosition = new Vector2(shake.x, enterOffsetY + shake.y);

        float scale = 1f + hitPunchScale;
        cardRect.localScale = new Vector3(scale, scale, 1f);

        float hitNorm = hitFlashDuration > 0f ? (hitFlashTimer / hitFlashDuration) * hitFlashIntensity : 0f;
        float critPulse = CurrentState == VisualState.Critical ? 0.5f + 0.5f * Mathf.Sin(pulseClock * 6.4f) : 0f;
        float regenPulse = CurrentState == VisualState.Regenerating ? 0.5f + 0.5f * Mathf.Sin(pulseClock * 4.6f) : 0f;
        float fullWave = fullHealWaveTimer > 0f ? Mathf.Sin((fullHealWaveTimer / 0.56f) * Mathf.PI) : 0f;

        Color barColor = EvaluateBarColor(displayedNorm);
        if (CurrentState == VisualState.Regenerating)
            barColor = Color.Lerp(barColor, RegenAccentColor, 0.58f + 0.28f * regenPulse);
        if (CurrentState == VisualState.Critical)
            barColor = Color.Lerp(barColor, Color.white, critPulse * 0.22f);
        if (hitNorm > 0f)
            barColor = Color.Lerp(barColor, Color.white, hitNorm * 0.55f);

        float trackWidth = UpdateTrackWidths();
        if (trackWidth > 0f)
        {
            SetFillBar(mainFillRect, mainFillImage, displayedNorm, trackWidth, barColor);
            SetFillBar(trailFillRect, trailFillImage, trailNorm, trackWidth,
                Color.Lerp(TrailDefaultColor, TrailHitColor, Mathf.Max(hitNorm, trailHoldRemaining > 0f ? 0.55f : 0f)));
            bool showLead = CurrentState == VisualState.Regenerating && healLeadNorm > displayedNorm + 0.002f;
            SetFillBar(healLeadRect, healLeadImage, showLead ? healLeadNorm : 0f, trackWidth, HealLeadColor);
        }

        if (tipGlowRect && tipGlowImage)
        {
            bool showTip = displayedNorm > 0.02f && displayedNorm < 0.995f;
            if (CurrentState == VisualState.Regenerating || hitNorm > 0.05f || fullWave > 0.05f)
                showTip = displayedNorm > 0.01f;
            tipGlowImage.enabled = showTip;
            if (showTip)
            {
                Color tipCol = CurrentState == VisualState.Regenerating ? RegenAccentColor : Color.white;
                tipCol.a = Mathf.Clamp01(0.45f + regenPulse * 0.35f + hitNorm * 0.5f + fullWave * 0.5f);
                tipGlowImage.color = tipCol;
            }
        }

        if (sheenRect && sheenImage && trackWidth > 0f)
        {
            bool showSheen = (CurrentState == VisualState.Regenerating || fullWave > 0.01f) && displayedNorm > 0.04f;
            sheenImage.enabled = showSheen;
            if (showSheen)
            {
                float sheenW = sheenRect.rect.width;
                float travel = displayedNorm * trackWidth + sheenW;
                float x = -sheenW + regenSweepPhase * travel;
                sheenRect.anchoredPosition = new Vector2(x, 0f);
                Color sheenCol = CurrentState == VisualState.Regenerating ? Color.Lerp(RegenAccentColor, Color.white, 0.55f) : Color.white;
                sheenCol.a = fullWave > 0.01f ? fullWave * 0.65f : 0.36f + 0.16f * regenPulse;
                sheenImage.color = sheenCol;
            }
        }

        if (damageFlashOverlay)
        {
            damageFlashOverlay.enabled = hitNorm > 0.01f;
            if (hitNorm > 0.01f)
                damageFlashOverlay.color = new Color(1f, 0.36f, 0.30f, hitNorm * 0.55f);
        }

        UpdateCardChrome(barColor, hitNorm, critPulse, regenPulse, fullWave);
        UpdateIconAndHeader(barColor, hitNorm, critPulse, regenPulse, fullWave);
        UpdateRegenCooldownStrip(dt, regenPulse);
    }

    float UpdateTrackWidths()
    {
        if (!trackRect)
            return 0f;

        float width = trackRect.rect.width;
        if (width <= 0f)
            return 0f;

        if (!Mathf.Approximately(width, lastTrackWidth))
        {
            lastTrackWidth = width;
            ResizeFillWidth(mainFillRect, width);
            ResizeFillWidth(trailFillRect, width);
            ResizeFillWidth(healLeadRect, width);
        }

        return width;
    }

    static void ResizeFillWidth(RectTransform fillRect, float width)
    {
        if (!fillRect)
            return;

        fillRect.anchorMin = new Vector2(0f, 0f);
        fillRect.anchorMax = new Vector2(0f, 1f);
        fillRect.pivot = new Vector2(0f, 0.5f);
        fillRect.sizeDelta = new Vector2(width, 0f);
    }

    static void SetFillBar(RectTransform fillRect, UnityEngine.UI.Image fillImg, float norm, float trackWidth, Color color)
    {
        if (!fillRect || !fillImg)
            return;

        float clamped = Mathf.Clamp01(norm);
        bool active = clamped > 0.002f;
        fillImg.enabled = active;
        if (!active)
            return;

        fillImg.color = color;
        fillRect.anchoredPosition = new Vector2((clamped - 1f) * trackWidth, 0f);
    }

    void UpdateCardChrome(Color barColor, float hitNorm, float critPulse, float regenPulse, float fullWave)
    {
        if (accentStrip)
        {
            Color accent = CurrentState == VisualState.Regenerating
                ? Color.Lerp(barColor, RegenAccentColor, 0.65f)
                : barColor;
            if (hitNorm > 0f)
                accent = Color.Lerp(accent, BorderDamageColor, hitNorm);
            accentStrip.color = accent;
        }

        if (cardBorder)
        {
            Color border = BorderRestColor;
            if (CurrentState == VisualState.Regenerating)
                border = Color.Lerp(BorderRestColor, BorderRegenColor, 0.45f + 0.45f * regenPulse);
            else if (CurrentState == VisualState.Critical)
                border = Color.Lerp(BorderRestColor, BorderDamageColor, 0.35f + 0.5f * critPulse);
            if (fullWave > 0f)
                border = Color.Lerp(border, BorderRegenColor, fullWave * 0.85f);
            if (hitNorm > 0f)
                border = Color.Lerp(border, BorderDamageColor, hitNorm);
            cardBorder.color = border;
        }

        if (glowAura)
        {
            Color aura = Color.clear;
            if (CurrentState == VisualState.Regenerating)
            {
                aura = RegenAccentColor;
                aura.a = 0.16f + 0.18f * regenPulse;
            }
            else if (CurrentState == VisualState.Critical)
            {
                aura = CriticalColor;
                aura.a = 0.12f + 0.24f * critPulse;
            }

            if (fullWave > 0f)
                aura = Color.Lerp(aura, new Color(RegenAccentColor.r / 255f, RegenAccentColor.g / 255f, RegenAccentColor.b / 255f, 0.44f), fullWave);

            if (hitNorm > 0f)
            {
                Color hitGlow = new Color(1f, 0.26f, 0.2f, hitNorm * 0.52f);
                aura = Color.Lerp(aura, hitGlow, hitNorm);
            }

            glowAura.enabled = aura.a > 0.008f;
            if (glowAura.enabled)
                glowAura.color = aura;
        }
    }

    void UpdateIconAndHeader(Color barColor, float hitNorm, float critPulse, float regenPulse, float fullWave)
    {
        if (iconRoot)
        {
            float beat = 1f;
            if (CurrentState == VisualState.Regenerating)
                beat += 0.16f * Mathf.Pow(regenPulse, 2f);
            else if (CurrentState == VisualState.Critical)
                beat += 0.13f * Mathf.Pow(critPulse, 3f);
            beat += hitNorm * 0.18f + fullWave * 0.14f;
            iconRoot.localScale = new Vector3(beat, beat, 1f);
        }

        Color crossColor = CurrentState == VisualState.Regenerating ? (Color)RegenAccentColor : barColor;
        if (hitNorm > 0f)
            crossColor = Color.Lerp(crossColor, Color.white, hitNorm * 0.7f);
        if (iconCrossV) iconCrossV.color = crossColor;
        if (iconCrossH) iconCrossH.color = crossColor;
        if (iconBg)
        {
            Color bg = IconBgRestColor;
            if (hitNorm > 0f)
                bg = Color.Lerp(bg, new Color(0.55f, 0.12f, 0.12f, 0.92f), hitNorm);
            else if (CurrentState == VisualState.Regenerating)
                bg = Color.Lerp(bg, new Color(0.08f, 0.34f, 0.28f, 0.92f), 0.35f + 0.35f * regenPulse);
            iconBg.color = bg;
        }

        bool russian = Language.Rus;
        if (statusLabel && (cachedStatus != CurrentState || cachedRussian != russian))
        {
            cachedStatus = CurrentState;
            cachedRussian = russian;
            statusLabel.text = CurrentState switch
            {
                VisualState.Regenerating => russian ? "ВОССТАНОВЛЕНИЕ" : "REGENERATING",
                VisualState.Stunned => russian ? "ОГЛУШЁН" : "STUNNED",
                VisualState.Critical => russian ? "КРИТИЧНО" : "CRITICAL",
                VisualState.Dead => russian ? "ВЫВЕДЕН ИЗ СТРОЯ" : "DOWN",
                _ => russian ? "ЗДОРОВЬЕ" : "HEALTH"
            };
        }

        if (statusLabel)
        {
            Color st = CurrentState switch
            {
                VisualState.Regenerating => Color.Lerp(RegenAccentColor, Color.white, 0.18f * regenPulse),
                VisualState.Stunned => StatusStunColor,
                VisualState.Critical => Color.Lerp(StatusCriticalColor, Color.white, critPulse * 0.25f),
                VisualState.Dead => StatusCriticalColor,
                _ => StatusRestColor
            };
            if (hitNorm > 0f)
                st = Color.Lerp(st, Color.white, hitNorm * 0.75f);
            statusLabel.color = st;
        }

        if (healthValueText)
        {
            int curInt = boundHealth && boundHealth.Value > 0f
                ? Mathf.Max(1, Mathf.RoundToInt(displayedNumberValue))
                : 0;
            if (curInt != cachedHealthInt)
            {
                cachedHealthInt = curInt;
                healthValueText.SetText("{0}", curInt);
            }

            Color numCol = ValueRestColor;
            if (CurrentState == VisualState.Critical)
                numCol = Color.Lerp(ValueRestColor, StatusCriticalColor, 0.35f + 0.4f * critPulse);
            else if (CurrentState == VisualState.Regenerating)
                numCol = Color.Lerp(ValueRestColor, RegenAccentColor, 0.35f + 0.25f * regenPulse);
            if (hitNorm > 0f)
                numCol = Color.Lerp(numCol, new Color(1f, 0.48f, 0.44f, 1f), hitNorm * 0.8f);
            healthValueText.color = numCol;
        }

        if (healthMaxText)
        {
            int maxInt = boundHealth ? Mathf.RoundToInt(boundHealth.MaxValue) : 100;
            if (maxInt != cachedMaxInt)
            {
                cachedMaxInt = maxInt;
                healthMaxText.SetText("/{0}", maxInt);
            }
        }
    }

    void UpdateRegenCooldownStrip(float dt, float regenPulse)
    {
        if (!regenStripGroup || !regenStripRect || !regenStripFillRect || !regenStripFillImage)
            return;

        bool damagedAlive = boundHealth != null && boundHealth.Value > 0f &&
                            boundHealth.Value < boundHealth.MaxValue &&
                            (!boundCharacter || !boundCharacter.IsAnig);
        float targetStripAlpha = damagedAlive ? 1f : 0f;
        regenStripGroup.alpha = dt > 0f
            ? Mathf.MoveTowards(regenStripGroup.alpha, targetStripAlpha, dt * 7f)
            : targetStripAlpha;

        if (regenStripGroup.alpha <= 0.01f)
            return;

        float width = regenStripRect.rect.width;
        if (width <= 0f)
            return;

        if (!Mathf.Approximately(width, lastRegenWidth))
        {
            lastRegenWidth = width;
            ResizeFillWidth(regenStripFillRect, width);
        }

        float progress = 0f;
        Color stripColor = CooldownColor;
        if (boundRegen)
        {
            progress = boundRegen.IsRegenerating ? 1f : boundRegen.DelayProgress;
            if (boundRegen.IsRegenerating)
                stripColor = Color.Lerp(CooldownReadyColor, Color.white, regenPulse * 0.32f);
            else if (boundRegen.IsPaused)
                stripColor = CooldownPausedColor;
        }

        SetFillBar(regenStripFillRect, regenStripFillImage, progress, width, stripColor);
    }

    static Color EvaluateBarColor(float norm)
    {
        if (norm >= 0.55f)
            return Color.Lerp(MidColor, HealthyColor, Mathf.InverseLerp(0.55f, 0.85f, norm));

        return Color.Lerp(CriticalColor, MidColor, Mathf.InverseLerp(0.18f, 0.55f, norm));
    }
}
