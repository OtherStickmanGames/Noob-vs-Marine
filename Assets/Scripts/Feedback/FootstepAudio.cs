using Legacy.Vehicles;
using UnityEngine;

/// <summary>
/// Pooled 3D spatial footstep and landing audio player with per-surface banks,
/// distance culling, voice reservation for the player, and zero per-step allocations.
/// </summary>
public sealed class FootstepAudio : MonoBehaviour
{
    const string SettingsResourcePath = "FootstepSettings";
    const int TotalVoices = 12;
    const int PlayerReservedVoices = 4;

    static FootstepAudio instance;
    static FootstepSettings cachedSettings;
    static bool settingsLookupDone;
    static bool shuttingDown;

    readonly AudioSource[] voices = new AudioSource[TotalVoices];
    readonly System.Random rng = new System.Random(1943);
    int nextPlayerSlot;
    int nextAiSlot = PlayerReservedVoices;
    Camera cachedCamera;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        instance = null;
        cachedSettings = null;
        settingsLookupDone = false;
        shuttingDown = false;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
    static void ResetShutdownFlag()
    {
        shuttingDown = false;
    }

    static FootstepSettings Settings
    {
        get
        {
            if (!settingsLookupDone)
            {
                cachedSettings = Resources.Load<FootstepSettings>(SettingsResourcePath);
                settingsLookupDone = true;
            }
            return cachedSettings;
        }
    }

    static FootstepAudio EnsureInstance()
    {
        if (shuttingDown || !Application.isPlaying)
            return null;

        if (instance != null)
            return instance;

        var go = new GameObject("FootstepAudioPool");
        instance = go.AddComponent<FootstepAudio>();
        return instance;
    }

    void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
        for (int i = 0; i < TotalVoices; i++)
        {
            var voiceGo = new GameObject(i < PlayerReservedVoices ? "PlayerStepVoice" : "AiStepVoice");
            voiceGo.transform.SetParent(transform, false);
            var src = voiceGo.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = false;
            src.spatialBlend = 1f;
            src.spread = 0f;
            src.dopplerLevel = 0f;
            src.rolloffMode = AudioRolloffMode.Logarithmic;
            voices[i] = src;
        }
    }

    void OnDestroy()
    {
        if (instance == this)
            instance = null;
    }

    void OnApplicationQuit()
    {
        shuttingDown = true;
    }

    public static void PlayCharacterStep(
        AnimationEvent animationEvent,
        Component owner,
        Character character,
        CharacterController controller,
        bool grounded,
        LayerMask groundLayers,
        float volumeScale,
        float speedRatio,
        bool isPlayer,
        AudioClip[] fallbackClips,
        ref int lastClipToken,
        FootstepWeight weight = FootstepWeight.Auto)
    {
        if (!ShouldTriggerAnimationAudio(animationEvent, owner, character, controller))
            return;

        if (!grounded && (!controller || !controller.isGrounded))
            return;

        float strideGain = Mathf.Lerp(0.86f, 1.08f, Mathf.Clamp01(speedRatio));
        PlayInternal(
            owner.transform,
            character,
            controller,
            groundLayers,
            volumeScale * strideGain,
            isPlayer,
            isLanding: false,
            weight,
            fallbackClips,
            fallbackClip: null,
            ref lastClipToken);
    }

    public static void PlayCharacterLand(
        AnimationEvent animationEvent,
        Component owner,
        Character character,
        CharacterController controller,
        LayerMask groundLayers,
        float volumeScale,
        bool isPlayer,
        AudioClip fallbackClip,
        ref int lastClipToken,
        FootstepWeight weight = FootstepWeight.Auto)
    {
        if (!ShouldTriggerAnimationAudio(animationEvent, owner, character, controller))
            return;

        PlayInternal(
            owner.transform,
            character,
            controller,
            groundLayers,
            volumeScale,
            isPlayer,
            isLanding: true,
            weight,
            fallbackClips: null,
            fallbackClip,
            ref lastClipToken);
    }

    static bool ShouldTriggerAnimationAudio(
        AnimationEvent animationEvent,
        Component owner,
        Character character,
        CharacterController controller)
    {
        if (animationEvent.animatorClipInfo.weight <= 0.5f)
            return false;

        if (!owner || !owner.gameObject.activeInHierarchy)
            return false;

        if (Time.deltaTime <= 0f || AudioListener.pause || AudioListener.volume <= 0f || GameManager.IsGameplayInputBlocked)
            return false;

        if (controller != null && !controller.enabled)
            return false;

        if (character != null)
        {
            if (character.IsStun || character.IsAnig)
                return false;

            var seat = VehicleSeat.For(character);
            if (seat != null && seat.Seated)
                return false;
        }

        return true;
    }

    public static bool ResolveIsHeavy(FootstepWeight weight, Character character)
    {
        if (weight == FootstepWeight.Heavy)
            return true;
        if (weight == FootstepWeight.Light)
            return false;

        return character != null && character.team == Character.Team.One;
    }

    static void PlayInternal(
        Transform actorRoot,
        Character character,
        CharacterController controller,
        LayerMask groundLayers,
        float volumeScale,
        bool isPlayer,
        bool isLanding,
        FootstepWeight weight,
        AudioClip[] fallbackClips,
        AudioClip fallbackClip,
        ref int lastClipToken)
    {
        if (volumeScale <= 0.001f)
            return;

        var settings = Settings;
        var pool = EnsureInstance();
        if (settings != null && pool != null)
        {
            float maxDist = isPlayer ? settings.playerMaxDistance : settings.aiMaxDistance;
            Vector3 probePos = FootstepSurfaceDetector.GetFootPosition(actorRoot, controller);
            if (!pool.IsWithinListenerRange(probePos, maxDist, out float distance))
                return;

            bool isHeavy = ResolveIsHeavy(weight, character);
            FootstepSurface surface = FootstepSurfaceDetector.Detect(actorRoot, controller, groundLayers, out Vector3 contactPoint);
            var surfaceAudio = settings.ForSurface(surface);
            AudioClip[] clips = surfaceAudio.ResolveClips(isHeavy, isLanding);

            if (clips != null && clips.Length > 0)
            {
                AudioClip clip = pool.PickClip(clips, surface, isHeavy, isLanding, ref lastClipToken);
                if (!clip)
                    return;

                float baseVol = (isPlayer ? settings.playerVolume : settings.aiVolume)
                    * (isLanding ? surfaceAudio.landVolume : surfaceAudio.stepVolume)
                    * (isHeavy ? settings.heavyVolumeScale : 1f)
                    * volumeScale;
                float minDist = isPlayer ? settings.playerMinDistance : settings.aiMinDistance;
                float pitchScale = isHeavy ? settings.heavyPitchScale : 1f;
                pool.PlayOnPool(clip, contactPoint, baseVol, minDist, maxDist, distance, isPlayer,
                    settings.pitchJitter, settings.volumeJitter, isLanding, pitchScale);
                return;
            }
        }

        Vector3 fallbackPos = controller ? actorRoot.TransformPoint(controller.center) : actorRoot.position;
        if (isLanding)
        {
            if (fallbackClip)
                AudioSource.PlayClipAtPoint(fallbackClip, fallbackPos, Mathf.Clamp01(volumeScale));
            return;
        }

        if (fallbackClips != null && fallbackClips.Length > 0)
        {
            int idx = Random.Range(0, fallbackClips.Length);
            if (fallbackClips[idx])
                AudioSource.PlayClipAtPoint(fallbackClips[idx], fallbackPos, Mathf.Clamp01(volumeScale));
        }
    }

    Camera GetListenerCamera()
    {
        if (GameManager.Single != null && GameManager.Single.MainCamera != null)
            return GameManager.Single.MainCamera;

        if (!cachedCamera || !cachedCamera.isActiveAndEnabled)
            cachedCamera = Camera.main;

        return cachedCamera;
    }

    bool IsWithinListenerRange(Vector3 worldPos, float maxDist, out float distance)
    {
        Camera cam = GetListenerCamera();
        if (!cam)
        {
            distance = 0f;
            return true;
        }

        float sqr = (cam.transform.position - worldPos).sqrMagnitude;
        if (sqr >= maxDist * maxDist)
        {
            distance = maxDist;
            return false;
        }

        distance = Mathf.Sqrt(sqr);
        return true;
    }

    AudioClip PickClip(AudioClip[] clips, FootstepSurface surface, bool isHeavy, bool isLanding, ref int lastClipToken)
    {
        int count = clips.Length;
        int index = rng.Next(count);
        int categoryPrefix = (((int)surface) << 10) | (isHeavy ? 512 : 0) | (isLanding ? 256 : 0);
        if (count > 1 && (lastClipToken & ~255) == categoryPrefix && (lastClipToken & 255) == index)
            index = (index + 1 + rng.Next(count - 1)) % count;

        lastClipToken = categoryPrefix | (index & 255);
        return clips[index];
    }

    void PlayOnPool(
        AudioClip clip,
        Vector3 point,
        float volume,
        float minDistance,
        float maxDistance,
        float distance,
        bool isPlayer,
        float pitchJitter,
        float volumeJitter,
        bool isLanding,
        float weightPitchScale)
    {
        int slot = AcquireSlot(isPlayer);
        if (slot < 0)
            return;

        float t = maxDistance > 0.01f ? Mathf.Clamp01(distance / maxDistance) : 0f;
        float distFade = isPlayer ? 1f : Mathf.InverseLerp(maxDistance, maxDistance * 0.65f, distance);
        float volRand = 1f + ((float)rng.NextDouble() * 2f - 1f) * volumeJitter;
        float pitchRand = weightPitchScale * ((isLanding ? 0.98f : 1f) + ((float)rng.NextDouble() * 2f - 1f) * pitchJitter);

        AudioSource voice = voices[slot];
        voice.Stop();
        voice.transform.position = point;
        voice.clip = clip;
        voice.minDistance = minDistance;
        voice.maxDistance = maxDistance;
        voice.priority = isPlayer ? (isLanding ? 55 : 62) : Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(112f, 185f, t)), 112, 185);
        voice.volume = Mathf.Clamp01(volume * volRand * distFade);
        voice.pitch = Mathf.Clamp(pitchRand, 0.75f, 1.3f);
        voice.Play();
    }

    int AcquireSlot(bool isPlayer)
    {
        int start = isPlayer ? 0 : PlayerReservedVoices;
        int length = isPlayer ? PlayerReservedVoices : (TotalVoices - PlayerReservedVoices);

        for (int i = 0; i < length; i++)
        {
            int idx = start + (((isPlayer ? nextPlayerSlot : nextAiSlot - start) + i) % length);
            if (!voices[idx].isPlaying)
            {
                AdvanceCursor(isPlayer, idx, start, length);
                return idx;
            }
        }

        if (!isPlayer)
            return -1;

        int stolen = start + (nextPlayerSlot % length);
        nextPlayerSlot = (nextPlayerSlot + 1) % length;
        return stolen;
    }

    void AdvanceCursor(bool isPlayer, int usedIdx, int start, int length)
    {
        int next = ((usedIdx - start) + 1) % length;
        if (isPlayer)
            nextPlayerSlot = next;
        else
            nextAiSlot = start + next;
    }
}
