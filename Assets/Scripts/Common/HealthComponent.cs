using System;
using UnityEngine;

public class HealthComponent : MonoBehaviour
{
    [SerializeField] float maxHeath = 100;
    public float MaxValue => maxHeath;
    public float NormalizedValue => maxHeath > 0f ? Mathf.Clamp01(value / maxHeath) : 0f;
    public float LastDamageTime { get; private set; } = float.NegativeInfinity;
    public float LastHealTime { get; private set; } = float.NegativeInfinity;
    public float TimeSinceLastDamage => float.IsNegativeInfinity(LastDamageTime)
        ? float.PositiveInfinity
        : Mathf.Max(0f, Time.time - LastDamageTime);

    public Action<HealthComponent, Character> valueChanged;
    public event Action<HealthComponent, float, Character> Damaged;
    public event Action<HealthComponent, float> Healed;
    public Character LastDamager { get; set; }
    public CharacterDeathInfo LastDamageInfo { get; set; }

    [Space] [SerializeField]
    float value;

    bool initialized;

    private void Awake()
    {
        if (!initialized)
            ResetFull(notify: false);
    }

    private void Start()
    {
        if (!initialized)
            ResetFull(notify: true);
        else
            valueChanged?.Invoke(this, LastDamager);
    }

    public void Init(float maxHealth)
    {
        maxHeath = Mathf.Max(0f, maxHealth);
        ResetFull(notify: true);
    }

    public void ResetFull(bool notify = true)
    {
        value = Mathf.Max(0f, maxHeath);
        LastDamageTime = float.NegativeInfinity;
        LastHealTime = float.NegativeInfinity;
        LastDamager = null;
        LastDamageInfo = default;
        initialized = true;
        if (notify)
            valueChanged?.Invoke(this, LastDamager);
    }

    public bool Heal(float amount)
    {
        if (amount <= 0f || value <= 0f || maxHeath <= 0f || value >= maxHeath)
            return false;

        Value = value + amount;
        return true;
    }

    public float Value
    {
        get => value;
        set
        {
            float prev = this.value;
            float max = maxHeath > 0f ? maxHeath : float.MaxValue;
            float clamped = Mathf.Clamp(value, 0f, max);
            this.value = clamped;

            if (initialized && clamped < prev)
            {
                LastDamageTime = Time.time;
                Damaged?.Invoke(this, prev - clamped, LastDamager);
            }
            else if (initialized && clamped > prev)
            {
                LastHealTime = Time.time;
                if (clamped >= max)
                {
                    LastDamager = null;
                    LastDamageInfo = default;
                }
                Healed?.Invoke(this, clamped - prev);
            }

            valueChanged?.Invoke(this, LastDamager);
        }
    }
}
