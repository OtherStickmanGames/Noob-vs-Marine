using System;
using UnityEngine;

/// <summary>
/// Automatically regenerates health after the character goes without taking damage
/// for a configurable delay, pausing while dead or incapacitated (stunned / ragdoll / getting up).
/// </summary>
[DisallowMultipleComponent]
public sealed class HealthRegeneration : MonoBehaviour
{
    [Header("Regeneration")]
    [SerializeField, Min(0f)] float delayAfterDamage = 4.5f;
    [SerializeField, Min(0f)] float regenPerSecond = 15f;
    [SerializeField] bool pauseWhileStunned = true;

    HealthComponent health;
    Character character;
    bool regenAnnounced;

    public event Action<HealthRegeneration> RegenStarted;

    public float DelayAfterDamage => delayAfterDamage;
    public float RegenPerSecond => regenPerSecond;
    public bool IsPaused { get; private set; }
    public bool IsRegenerating { get; private set; }
    public float SecondsUntilRegen { get; private set; }
    public float DelayProgress { get; private set; }

    void Awake()
    {
        CacheComponents();
    }

    void OnEnable()
    {
        CacheComponents();
        Step(0f, Time.time);
    }

    void OnDisable()
    {
        IsPaused = false;
        IsRegenerating = false;
        regenAnnounced = false;
    }

    void Update()
    {
        Step(Time.deltaTime, Time.time);
    }

    public void Configure(float delaySeconds, float ratePerSecond, bool pauseOnStun = true)
    {
        delayAfterDamage = Mathf.Max(0f, delaySeconds);
        regenPerSecond = Mathf.Max(0f, ratePerSecond);
        pauseWhileStunned = pauseOnStun;
    }

    public void Step(float deltaTime, float now)
    {
        CacheComponents();
        if (!health || health.MaxValue <= 0f)
        {
            IsPaused = false;
            IsRegenerating = false;
            regenAnnounced = false;
            SecondsUntilRegen = 0f;
            DelayProgress = 0f;
            return;
        }

        if (health.Value <= 0f || (character != null && character.IsAnig))
        {
            IsPaused = true;
            IsRegenerating = false;
            regenAnnounced = false;
            SecondsUntilRegen = 0f;
            DelayProgress = 0f;
            return;
        }

        if (health.Value >= health.MaxValue)
        {
            IsPaused = false;
            IsRegenerating = false;
            regenAnnounced = false;
            SecondsUntilRegen = 0f;
            DelayProgress = 1f;
            return;
        }

        float elapsed = float.IsNegativeInfinity(health.LastDamageTime)
            ? delayAfterDamage
            : Mathf.Max(0f, now - health.LastDamageTime);
        float remaining = Mathf.Max(0f, delayAfterDamage - elapsed);

        SecondsUntilRegen = remaining;
        DelayProgress = delayAfterDamage > 0f ? Mathf.Clamp01(elapsed / delayAfterDamage) : 1f;

        bool stunned = pauseWhileStunned && character != null &&
                       (character.IsStun || character.IsRagdolled || character.IsGettingUp);
        if (stunned)
        {
            IsPaused = true;
            IsRegenerating = false;
            regenAnnounced = false;
            return;
        }

        IsPaused = false;
        if (remaining > 0f)
        {
            IsRegenerating = false;
            regenAnnounced = false;
            return;
        }

        if (regenPerSecond <= 0f)
        {
            IsRegenerating = false;
            regenAnnounced = false;
            return;
        }

        IsRegenerating = true;
        if (deltaTime > 0f)
        {
            if (!regenAnnounced)
            {
                regenAnnounced = true;
                RegenStarted?.Invoke(this);
            }

            health.Heal(regenPerSecond * deltaTime);
            if (health.Value >= health.MaxValue)
            {
                IsRegenerating = false;
                regenAnnounced = false;
                SecondsUntilRegen = 0f;
                DelayProgress = 1f;
            }
        }
    }

    void CacheComponents()
    {
        if (!health)
            health = GetComponent<HealthComponent>();
        if (!character)
            character = GetComponent<Character>();
    }
}
