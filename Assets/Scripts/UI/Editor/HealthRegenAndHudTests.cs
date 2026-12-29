using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;

namespace Legacy.UI.Tests
{
    public sealed class HealthRegenAndHudTests
    {
        GameObject actorGo;
        GameObject hudGo;
        HealthComponent health;
        HealthRegeneration regen;
        Character character;

        [TearDown]
        public void TearDown()
        {
            if (actorGo) Object.DestroyImmediate(actorGo);
            if (hudGo) Object.DestroyImmediate(hudGo);
        }

        void CreateActor(float maxHp = 100f)
        {
            actorGo = new GameObject("TestActor");
            health = actorGo.AddComponent<HealthComponent>();
            health.Init(maxHp);
            regen = actorGo.AddComponent<HealthRegeneration>();
            regen.Configure(4.5f, 15f, true);
            character = actorGo.AddComponent<Character>();
        }

        [Test]
        public void HealthComponent_TracksDamageAndHealWithoutResurrection()
        {
            CreateActor(100f);

            int damagedCalls = 0;
            int healedCalls = 0;
            float lastDamageDelta = 0f;
            health.Damaged += (_, delta, _) => { damagedCalls++; lastDamageDelta = delta; };
            health.Healed += (_, _) => healedCalls++;

            Assert.AreEqual(100f, health.Value);
            Assert.AreEqual(1f, health.NormalizedValue);
            Assert.IsTrue(float.IsNegativeInfinity(health.LastDamageTime));

            health.Value -= 35f;
            Assert.AreEqual(65f, health.Value);
            Assert.AreEqual(1, damagedCalls);
            Assert.AreEqual(0, healedCalls);
            Assert.AreEqual(35f, lastDamageDelta, 0.001f);
            Assert.IsFalse(float.IsNegativeInfinity(health.LastDamageTime));

            Assert.IsTrue(health.Heal(50f));
            Assert.AreEqual(100f, health.Value);
            Assert.AreEqual(1, healedCalls);

            health.Value = 0f;
            Assert.IsFalse(health.Heal(20f));
            Assert.AreEqual(0f, health.Value);
        }

        [Test]
        public void HealthRegeneration_WaitsForDelay_ResetsOnHit_AndPausesOnStunOrDeath()
        {
            CreateActor(100f);

            int regenStartedCount = 0;
            regen.RegenStarted += _ => regenStartedCount++;

            float t = Time.time;
            health.Value -= 40f; // 60 HP, LastDamageTime = Time.time

            regen.Step(0.1f, t + 2.0f);
            Assert.IsFalse(regen.IsRegenerating);
            Assert.AreEqual(0, regenStartedCount);
            Assert.AreEqual(60f, health.Value, 0.001f);
            Assert.AreEqual(2.5f, regen.SecondsUntilRegen, 0.05f);

            // Stun pauses regeneration even past the delay.
            character.IsStun = true;
            regen.Step(0.5f, t + 5.0f);
            Assert.IsTrue(regen.IsPaused);
            Assert.IsFalse(regen.IsRegenerating);
            Assert.AreEqual(0, regenStartedCount);
            Assert.AreEqual(60f, health.Value, 0.001f);

            // Step(0f) must not consume the rising-edge event before healing ticks.
            character.IsStun = false;
            regen.Step(0f, t + 5.5f);
            Assert.AreEqual(0, regenStartedCount);

            // Recovering from stun resumes healing at 15 HP/s and emits RegenStarted once.
            regen.Step(0.5f, t + 6.0f);
            regen.Step(0.5f, t + 6.5f);
            Assert.IsFalse(regen.IsPaused);
            Assert.IsTrue(regen.IsRegenerating);
            Assert.AreEqual(1, regenStartedCount);
            Assert.AreEqual(75f, health.Value, 0.001f);

            // Taking new damage resets the cooldown immediately and allows a second activation.
            health.Value -= 10f;
            float hitTime = health.LastDamageTime;
            regen.Step(0.1f, hitTime + 0.1f);
            Assert.IsFalse(regen.IsRegenerating);
            Assert.AreEqual(65f, health.Value, 0.001f);

            // Finish full heal and clamp at MaxValue.
            regen.Step(3.0f, hitTime + 7.5f);
            Assert.AreEqual(2, regenStartedCount);
            Assert.AreEqual(100f, health.Value, 0.001f);
            Assert.IsFalse(regen.IsRegenerating);
            Assert.AreEqual(1f, regen.DelayProgress, 0.001f);

            // Dead actors never regenerate.
            health.Value -= 50f;
            character.IsAnig = true;
            regen.Step(2.0f, hitTime + 20f);
            Assert.IsTrue(regen.IsPaused);
            Assert.IsFalse(regen.IsRegenerating);
            Assert.AreEqual(50f, health.Value, 0.001f);
        }

        [Test]
        public void PlayerPrefabsHaveRegen_AndBotPrefabsDoNot()
        {
            var marine = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Player Marine Variant.prefab");
            var noob = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Player Noob Variant.prefab");
            var aiMarine = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/AI Space Marine Base  Variant.prefab");
            var aiNoob = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/AI Noob Base.prefab");

            Assert.IsNotNull(marine);
            Assert.IsNotNull(noob);
            Assert.IsNotNull(marine.GetComponent<HealthRegeneration>());
            Assert.IsNotNull(noob.GetComponent<HealthRegeneration>());
            Assert.IsNull(aiMarine.GetComponent<HealthRegeneration>());
            Assert.IsNull(aiNoob.GetComponent<HealthRegeneration>());
        }

        [Test]
        public void PlayerHealthHud_TracksDamageTrailFlashAndRegenStates()
        {
            CreateActor(100f);

            hudGo = new GameObject("HudRoot", typeof(RectTransform), typeof(CanvasGroup), typeof(PlayerHealthHud));
            var hud = hudGo.GetComponent<PlayerHealthHud>();
            var group = hudGo.GetComponent<CanvasGroup>();
            var card = new GameObject("Card", typeof(RectTransform));
            card.transform.SetParent(hudGo.transform, false);
            var valGo = new GameObject("Val", typeof(RectTransform), typeof(TextMeshProUGUI));
            valGo.transform.SetParent(card.transform, false);
            var statusGo = new GameObject("Status", typeof(RectTransform), typeof(TextMeshProUGUI));
            statusGo.transform.SetParent(card.transform, false);

            var so = new SerializedObject(hud);
            so.FindProperty("canvasGroup").objectReferenceValue = group;
            so.FindProperty("cardRect").objectReferenceValue = card.GetComponent<RectTransform>();
            so.FindProperty("healthValueText").objectReferenceValue = valGo.GetComponent<TextMeshProUGUI>();
            so.FindProperty("statusLabel").objectReferenceValue = statusGo.GetComponent<TextMeshProUGUI>();
            so.ApplyModifiedPropertiesWithoutUndo();

            hud.Bind(character);
            for (int i = 0; i < 10; i++) hud.Step(0.05f);
            Assert.Greater(hud.VisibilityAlpha, 0.9f);
            Assert.AreEqual(PlayerHealthHud.VisualState.Healthy, hud.CurrentState);
            Assert.AreEqual("100", valGo.GetComponent<TextMeshProUGUI>().text);

            // Damage triggers flash + trail lag.
            health.Value -= 80f; // down to 20 HP -> Critical
            hud.Step(0.05f);
            Assert.Greater(hud.DamageFlashRemaining, 0f);
            Assert.Greater(hud.TrailNormalized, hud.DisplayedNormalized);
            Assert.AreEqual(PlayerHealthHud.VisualState.Critical, hud.CurrentState);

            // Waiting for trail decay catches up after the hold window.
            for (int i = 0; i < 40; i++) hud.Step(0.05f);
            Assert.AreEqual(0.2f, hud.DisplayedNormalized, 0.02f);
            Assert.AreEqual(0.2f, hud.TrailNormalized, 0.02f);

            // Stunned state overrides while alive & hurt if not regenerating yet.
            health.Init(100f);
            health.Value -= 30f; // 70 HP (Damaged, not Critical)
            character.IsStun = true;
            regen.Step(0.01f, Time.time);
            hud.Step(0.05f);
            Assert.AreEqual(PlayerHealthHud.VisualState.Stunned, hud.CurrentState);

            // Regenerating & full-heal wave.
            character.IsStun = false;
            float baseT = health.LastDamageTime;
            regen.Step(0.5f, baseT + 5.0f);
            hud.Step(0.05f);
            Assert.AreEqual(PlayerHealthHud.VisualState.Regenerating, hud.CurrentState);

            regen.Step(3.0f, baseT + 8.0f);
            hud.Step(0.02f);
            Assert.AreEqual(1f, health.NormalizedValue, 0.001f);
            Assert.Greater(hud.FullHealWaveRemaining, 0f);
            Assert.AreEqual(PlayerHealthHud.VisualState.Healthy, hud.CurrentState);
        }
    }
}
