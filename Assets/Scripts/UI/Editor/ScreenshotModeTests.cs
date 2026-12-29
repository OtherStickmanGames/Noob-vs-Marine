using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Cinemachine;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Legacy.UI.Tests
{
    public sealed class ScreenshotModeTests
    {
        readonly List<UnityEngine.Object> createdObjects = new List<UnityEngine.Object>();
        string tempScreenshotDir;
        float savedTimeScale;
        bool savedAudioPause;
        CursorLockMode savedLockState;
        bool savedCursorVisible;

        [SetUp]
        public void SetUp()
        {
            savedTimeScale = Time.timeScale;
            savedAudioPause = AudioListener.pause;
            savedLockState = Cursor.lockState;
            savedCursorVisible = Cursor.visible;
            Time.timeScale = 1f;
            AudioListener.pause = false;
            ResetGameManagerStatics();
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = createdObjects.Count - 1; i >= 0; i--)
            {
                if (createdObjects[i])
                    UnityEngine.Object.DestroyImmediate(createdObjects[i]);
            }
            createdObjects.Clear();

            ResetGameManagerStatics();
            Time.timeScale = savedTimeScale;
            AudioListener.pause = savedAudioPause;
            Cursor.lockState = savedLockState;
            Cursor.visible = savedCursorVisible;

            if (!string.IsNullOrEmpty(tempScreenshotDir) && Directory.Exists(tempScreenshotDir))
            {
                Directory.Delete(tempScreenshotDir, true);
                tempScreenshotDir = null;
            }
        }

        static void ResetGameManagerStatics()
        {
            var reset = typeof(GameManager).GetMethod("ResetStaticState", BindingFlags.Static | BindingFlags.NonPublic);
            reset?.Invoke(null, null);
        }

        T CreateObject<T>(string name) where T : Component
        {
            var go = new GameObject(name);
            createdObjects.Add(go);
            return go.AddComponent<T>();
        }

        [Test]
        public void FreeFlyCamera_FliesAndRotatesSmoothly_WhenTimeScaleIsZero()
        {
            var camGo = new GameObject("TestCamera");
            createdObjects.Add(camGo);
            camGo.AddComponent<Camera>();
            var freeFly = camGo.AddComponent<FreeFlyCamera>();
            freeFly.CaptureAnchor();

            Time.timeScale = 0f;
            Vector3 startPos = camGo.transform.position;

            // Movement and rotation must advance using unscaled time even while paused.
            for (int i = 0; i < 10; i++)
            {
                freeFly.Step(0.02f, new Vector3(0f, 0f, 1f), boost: false, Vector2.zero, 0f, resetPressed: false);
            }
            float forwardDelta = camGo.transform.position.z - startPos.z;
            Assert.Greater(forwardDelta, 0.5f, "Camera must fly forward while Time.timeScale == 0");

            // Diagonal input (1, 0, 1) must be normalized so speed matches straight flight.
            camGo.transform.position = Vector3.zero;
            freeFly.CaptureAnchor();
            for (int i = 0; i < 20; i++)
            {
                freeFly.Step(0.02f, new Vector3(1f, 0f, 1f), boost: false, Vector2.zero, 0f, resetPressed: false);
            }
            float diagDistance = camGo.transform.position.magnitude;
            camGo.transform.position = Vector3.zero;
            freeFly.CaptureAnchor();
            for (int i = 0; i < 20; i++)
            {
                freeFly.Step(0.02f, new Vector3(0f, 0f, 1f), boost: false, Vector2.zero, 0f, resetPressed: false);
            }
            float straightDistance = camGo.transform.position.magnitude;
            Assert.AreEqual(straightDistance, diagDistance, 0.05f, "Diagonal movement must be normalized");

            // Extreme vertical mouse deltas must clamp cleanly to [-89, 89] without gimbal flip.
            freeFly.Step(0.02f, Vector3.zero, boost: false, new Vector2(0f, -500f), 0f, resetPressed: false);
            float pitchDown = Mathf.DeltaAngle(0f, camGo.transform.eulerAngles.x);
            Assert.AreEqual(89f, pitchDown, 0.01f);

            freeFly.Step(0.02f, Vector3.zero, boost: false, new Vector2(0f, 1000f), 0f, resetPressed: false);
            float pitchUp = Mathf.DeltaAngle(0f, camGo.transform.eulerAngles.x);
            Assert.AreEqual(-89f, pitchUp, 0.01f);

            // Boost must fly faster than base speed.
            camGo.transform.rotation = Quaternion.identity;
            camGo.transform.position = Vector3.zero;
            freeFly.CaptureAnchor();
            for (int i = 0; i < 10; i++)
            {
                freeFly.Step(0.02f, Vector3.forward, boost: true, Vector2.zero, 0f, resetPressed: false);
            }
            Assert.Greater(camGo.transform.position.z, forwardDelta * 2f);

            // Releasing keys smoothly decays velocity down to zero.
            for (int i = 0; i < 120; i++)
            {
                freeFly.Step(0.02f, Vector3.zero, boost: false, Vector2.zero, 0f, resetPressed: false);
            }
            Assert.AreEqual(0f, freeFly.CurrentVelocity.magnitude, 0.001f);

            // Pressing reset returns to captured anchor pose and resets speed multiplier.
            freeFly.SpeedScale = 3f;
            freeFly.Step(0.02f, Vector3.zero, boost: false, Vector2.zero, 0f, resetPressed: true);
            Assert.AreEqual(Vector3.zero, camGo.transform.position);
            Assert.AreEqual(1f, freeFly.SpeedScale, 0.001f);
        }

        [Test]
        public void FreeFlyCamera_AdjustsSpeedScaleWithMouseWheel_AndClampsBounds()
        {
            var camGo = new GameObject("WheelCamera");
            createdObjects.Add(camGo);
            camGo.AddComponent<Camera>();
            var freeFly = camGo.AddComponent<FreeFlyCamera>();

            Assert.AreEqual(1f, freeFly.SpeedScale, 0.001f);
            freeFly.Step(0.02f, Vector3.zero, false, Vector2.zero, scrollDelta: 2f, resetPressed: false);
            Assert.Greater(freeFly.SpeedScale, 1.3f);

            freeFly.Step(0.02f, Vector3.zero, false, Vector2.zero, scrollDelta: 100f, resetPressed: false);
            Assert.AreEqual(8f, freeFly.SpeedScale, 0.001f);

            freeFly.Step(0.02f, Vector3.zero, false, Vector2.zero, scrollDelta: -200f, resetPressed: false);
            Assert.AreEqual(0.05f, freeFly.SpeedScale, 0.001f);

            freeFly.Step(0.02f, Vector3.zero, false, Vector2.zero, scrollDelta: 0f, resetPressed: false, resetSpeedPressed: true);
            Assert.AreEqual(1f, freeFly.SpeedScale, 0.001f);
        }

        [Test]
        public void GameManager_FreeFlyPauseAndSettings_CoordinateTimeAudioCameraAndHud()
        {
            var camGo = new GameObject("MainCam");
            createdObjects.Add(camGo);
            var cam = camGo.AddComponent<Camera>();
            var brain = camGo.AddComponent<CinemachineBrain>();
            var freeFly = camGo.AddComponent<FreeFlyCamera>();
            freeFly.enabled = false;

            var gm = CreateObject<GameManager>("GameManager");
            gm.BindScreenshotCameras(cam, brain, freeFly);
            GameManager.SetCursorVisible(true);

            int hudEvents = 0;
            bool lastHudHidden = false;
            GameManager.OnHudVisibilityChanged += hidden =>
            {
                hudEvents++;
                lastHudHidden = hidden;
            };

            // 1. Entering FreeFly hides HUD immediately, disables Cinemachine, locks cursor, keeps time running.
            gm.SetFreeFlyActive(true);
            Assert.IsTrue(GameManager.IsFreeFlyActive);
            Assert.IsFalse(GameManager.IsFreeFlyPaused);
            Assert.IsTrue(GameManager.IsFreeFlyHudHidden);
            Assert.IsTrue(GameManager.ShouldHideHud);
            Assert.IsTrue(GameManager.IsPlayerInputBlocked);
            Assert.IsFalse(GameManager.IsGameplayInputBlocked);
            Assert.AreEqual(1f, Time.timeScale, 0.001f);
            Assert.IsFalse(AudioListener.pause);
            Assert.IsTrue(freeFly.enabled);
            Assert.IsFalse(brain.enabled);
            Assert.AreEqual(1, hudEvents);
            Assert.IsTrue(lastHudHidden);
            Assert.AreEqual(CursorLockMode.Locked, Cursor.lockState);

            // 2. Pausing inside FreeFly freezes time & audio while keeping FreeFlyCamera enabled!
            gm.SetFreeFlyPaused(true);
            Assert.IsTrue(GameManager.IsFreeFlyPaused);
            Assert.IsTrue(GameManager.IsGameplayInputBlocked);
            Assert.IsTrue(GameManager.IsPlayerInputBlocked);
            Assert.AreEqual(0f, Time.timeScale, 0.001f);
            Assert.IsTrue(AudioListener.pause);
            Assert.IsTrue(freeFly.enabled);

            // 3. Opening Settings menu reveals HUD, unlocks cursor, disables camera spin, preserves timeScale == 0.
            gm.SetSettingsMenuOpen(true);
            Assert.IsFalse(GameManager.ShouldHideHud);
            Assert.IsFalse(lastHudHidden);
            Assert.IsFalse(freeFly.enabled);
            Assert.IsFalse(brain.enabled);
            Assert.AreEqual(CursorLockMode.None, Cursor.lockState);
            Assert.AreEqual(0f, Time.timeScale, 0.001f);

            // 4. Closing Settings menu keeps FreeFly pause intact!
            gm.SetSettingsMenuOpen(false);
            Assert.AreEqual(0f, Time.timeScale, 0.001f);
            Assert.IsTrue(AudioListener.pause);
            Assert.IsTrue(freeFly.enabled);
            Assert.IsTrue(GameManager.ShouldHideHud);
            Assert.IsTrue(lastHudHidden);
            Assert.AreEqual(CursorLockMode.Locked, Cursor.lockState);

            // 5. Toggling HUD with Tab brings HUD back without exiting FreeFly or unpausing.
            gm.SetFreeFlyHudHidden(false);
            Assert.IsFalse(GameManager.IsFreeFlyHudHidden);
            Assert.IsFalse(GameManager.ShouldHideHud);
            Assert.IsFalse(lastHudHidden);
            Assert.IsTrue(GameManager.IsFreeFlyPaused);
            Assert.AreEqual(0f, Time.timeScale, 0.001f);

            // 6. Exiting FreeFly while paused unpauses world, restores audio, re-enables Cinemachine, restores cursor.
            gm.SetFreeFlyActive(false);
            Assert.IsFalse(GameManager.IsFreeFlyActive);
            Assert.IsFalse(GameManager.IsFreeFlyPaused);
            Assert.AreEqual(1f, Time.timeScale, 0.001f);
            Assert.IsFalse(AudioListener.pause);
            Assert.IsFalse(freeFly.enabled);
            Assert.IsTrue(brain.enabled);
            Assert.AreEqual(CursorLockMode.None, Cursor.lockState);
            Assert.IsTrue(Cursor.visible);
        }

        [Test]
        public void ScreenshotModeController_HidesOnlyActiveOverlayCanvases_AndHudShowsStatus()
        {
            var overlayGo = new GameObject("UI", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(global::UI));
            createdObjects.Add(overlayGo);
            var overlayCanvas = overlayGo.GetComponent<Canvas>();
            overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            overlayGo.GetComponent<CanvasScaler>().uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            overlayGo.GetComponent<CanvasScaler>().referenceResolution = new Vector2(1920f, 1080f);

            var existingGroupCanvas = CreateObject<Canvas>("ExistingGroupCanvas");
            existingGroupCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var existingGroup = existingGroupCanvas.gameObject.AddComponent<CanvasGroup>();
            existingGroup.alpha = 0.75f;
            existingGroup.blocksRaycasts = true;
            existingGroup.interactable = false;

            var disabledOverlay = CreateObject<Canvas>("DisabledOverlay");
            disabledOverlay.renderMode = RenderMode.ScreenSpaceOverlay;
            disabledOverlay.enabled = false;

            var worldCanvas = CreateObject<Canvas>("WorldCanvas");
            worldCanvas.renderMode = RenderMode.WorldSpace;
            worldCanvas.enabled = true;

            var camGo = new GameObject("Cam");
            createdObjects.Add(camGo);
            var cam = camGo.AddComponent<Camera>();
            var freeFly = camGo.AddComponent<FreeFlyCamera>();
            freeFly.enabled = false;

            var gm = CreateObject<GameManager>("GameManager");
            gm.BindScreenshotCameras(cam, null, freeFly);
            var controller = gm.gameObject.AddComponent<ScreenshotModeController>();

            // When HUD hidden on entry, active overlay canvases are hidden via CanvasGroup (canvas stays enabled),
            // world canvas stays visible, and disabled overlay stays untouched.
            controller.ApplyHiddenCanvases(true);
            Assert.IsTrue(overlayCanvas.enabled);
            var addedGroup = overlayGo.GetComponent<CanvasGroup>();
            Assert.IsNotNull(addedGroup);
            Assert.AreEqual(0f, addedGroup.alpha, 0.001f);
            Assert.IsFalse(addedGroup.blocksRaycasts);
            Assert.AreEqual(0f, existingGroup.alpha, 0.001f);
            Assert.IsFalse(existingGroup.blocksRaycasts);
            Assert.IsFalse(disabledOverlay.enabled);
            Assert.IsNull(disabledOverlay.GetComponent<CanvasGroup>());
            Assert.IsNull(worldCanvas.GetComponent<CanvasGroup>());
            Assert.IsTrue(worldCanvas.enabled);

            // When restored, CanvasGroup properties return to exact originals and temporary CanvasGroup is removed.
            controller.ApplyHiddenCanvases(false);
            Assert.IsTrue(overlayCanvas.enabled);
            Assert.IsNull(overlayGo.GetComponent<CanvasGroup>());
            Assert.AreEqual(0.75f, existingGroup.alpha, 0.001f);
            Assert.IsTrue(existingGroup.blocksRaycasts);
            Assert.IsFalse(existingGroup.interactable);
            Assert.IsFalse(disabledOverlay.enabled);
            Assert.IsTrue(worldCanvas.enabled);

            // Enable FreeFly and unhide HUD -> ScreenshotModeHud card appears with non-zero layout bounds.
            gm.SetFreeFlyActive(true);
            gm.SetFreeFlyHudHidden(false);
            controller.ApplyHiddenCanvases(false);

            var hud = overlayGo.GetComponentInChildren<ScreenshotModeHud>(true);
            Assert.IsNotNull(hud);
            hud.RefreshImmediate();
            Canvas.ForceUpdateCanvases();

            Assert.IsTrue(hud.IsCardVisible);
            Assert.Greater(hud.CardRect.rect.width, 100f);
            Assert.Greater(hud.CardRect.rect.height, 30f);

            var stateText = hud.CardRect.Find("Header/StatePill/StateLabel").GetComponent<TMP_Text>().text;
            Assert.IsTrue(stateText == "ИДЁТ ИГРА" || stateText == "LIVE");

            gm.SetFreeFlyPaused(true);
            hud.RefreshImmediate();
            stateText = hud.CardRect.Find("Header/StatePill/StateLabel").GetComponent<TMP_Text>().text;
            Assert.IsTrue(stateText == "ПАУЗА" || stateText == "PAUSED");

            hud.ShowSavedNotification("Screenshot_test.png");
            hud.RefreshImmediate();
            var toast = hud.CardRect.Find("Toast").gameObject;
            Assert.IsTrue(toast.activeSelf);
        }

        [Test]
        public void ScreenshotModeController_BuildUniqueScreenshotPath_NeverOverwritesExistingFiles()
        {
            tempScreenshotDir = Path.Combine(Path.GetTempPath(), "LegacyScreenshotTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempScreenshotDir);

            var ts = new DateTime(2026, 12, 29, 21, 30, 0, 123);
            int seq = 0;

            string first = ScreenshotModeController.BuildUniqueScreenshotPath(tempScreenshotDir, ts, ref seq);
            File.WriteAllBytes(first, new byte[] { 1, 2, 3 });

            string second = ScreenshotModeController.BuildUniqueScreenshotPath(tempScreenshotDir, ts, ref seq);
            Assert.AreNotEqual(first, second);
            Assert.IsFalse(File.Exists(second));
        }
    }
}
