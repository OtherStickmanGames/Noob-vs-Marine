using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;

namespace GamePulse
{
    /// <summary>
    /// Lightweight, zero-dependency Unity analytics client for GamePulse.
    /// Supports batching, offline JSONL disk queue (non-WebGL) preserving full event properties,
    /// automatic session tracking, custom player identity merging (/v1/identify),
    /// deduplicated error/exception capture, FPS summary, and WebGL/IL2CPP builds.
    /// </summary>
    public sealed class GameAnalyticsClient : MonoBehaviour
    {
        private const string PlayerIdPrefKey = "GamePulse.PlayerId";
        private const string IdentifyLinePrefix = "@IDENTIFY:";
        private const int MaxBatchSize = 100;
        private const int MaxQueueSize = 2000;
        private const int MaxKeepaliveBytes = 48 * 1024;

        public static GameAnalyticsClient Instance { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticInstance()
        {
            Instance = null;
        }

        [Header("Server Configuration")]
        [SerializeField] private string endpointUrl = "";
        [SerializeField] private string apiKey = "";
        [SerializeField] private string appVersionOverride = "";

        [Header("Batching & Session")]
        [SerializeField] private int batchSize = 25;
        [SerializeField] private float flushIntervalSeconds = 10f;
        [SerializeField] private float sessionInactivityTimeoutSeconds = 1800f;
        [SerializeField] private bool autoTrackSessionEvents = true;

        [Header("Diagnostics (AI-Ready Telemetry)")]
        [SerializeField] private bool autoTrackErrors = true;
        [SerializeField] private int maxErrorsPerSession = 10;
        [SerializeField] private bool autoTrackPerformance = true;
        [SerializeField] private bool trackInEditor = true;

        public bool IsConfigured => _configured;
        public bool IsTrackingActive => _configured && !Application.isBatchMode && (!Application.isEditor || trackInEditor);

        private struct QueueItem
        {
            public int Seq;
            public bool IsIdentify;
            public string Json;
        }

        private readonly List<QueueItem> _queue = new List<QueueItem>(64);
        private readonly HashSet<string> _seenErrorSignatures = new HashSet<string>();
        private string _playerId;
        private string _sessionId;
        private float _lastActivityRealtime;
        private float _lastFlushRealtime;
        private float _sessionStartRealtime;
        private double _pausedAtRealtime = -1;
        private bool _isFlushing;
        private int _inFlightMaxSeq;
        private int _nextSeq = 1;
        private bool _configured;
        private bool _sessionEnded;
        private string _queueFilePath;

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern int GamePulse_SendKeepalive(string url, string json, int isIdentify, int seq);

        [DllImport("__Internal")]
        private static extern void GamePulse_SetUnloadPayload(string batchUrl, string batchJson, int batchMaxSeq, string identifyUrl, string identifyJson, int identifySeq);

        [DllImport("__Internal")]
        private static extern int GamePulse_ConsumeFlushedBatchSeq();

        [DllImport("__Internal")]
        private static extern int GamePulse_ConsumeFlushedIdentifySeq();

        [DllImport("__Internal")]
        private static extern int GamePulse_GetInFlightBatchSeq();

        [DllImport("__Internal")]
        private static extern int GamePulse_GetInFlightIdentifySeq();

        [DllImport("__Internal")]
        private static extern void GamePulse_ClearUnloadPayload();

        [DllImport("__Internal")]
        private static extern void GamePulse_ResetState();
#endif

        private int _perfFrameCount;
        private double _perfFrameTimeSum;
        private float _perfMinFps = float.MaxValue;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                enabled = false;
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);

#if UNITY_WEBGL && !UNITY_EDITOR
            GamePulse_ResetState();
#endif

            _playerId = GetOrCreatePlayerId();
            _queueFilePath = Path.Combine(Application.persistentDataPath, "gamepulse_queue.jsonl");
            LoadPersistedQueue();

            if (!Application.isBatchMode &&
                (!Application.isEditor || trackInEditor) &&
                !string.IsNullOrWhiteSpace(endpointUrl) &&
                !string.IsNullOrWhiteSpace(apiKey))
            {
                endpointUrl = endpointUrl.Trim().TrimEnd('/');
                apiKey = apiKey.Trim();
                _configured = true;
                StartNewSession(emitEvent: autoTrackSessionEvents);
            }
        }

        private void OnEnable()
        {
            Application.logMessageReceived += HandleUnityLog;
        }

        private void OnDisable()
        {
            Application.logMessageReceived -= HandleUnityLog;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
        }

        /// <summary>
        /// Configures the analytics client at runtime and starts a session if not already active.
        /// Optionally pass customPlayerId (e.g. SteamID, Yandex Player ID, or account ID) immediately.
        /// </summary>
        public void Configure(string baseEndpointUrl, string gameApiKey, string appVersion = null, string customPlayerId = null)
        {
            if (string.IsNullOrWhiteSpace(baseEndpointUrl))
                throw new ArgumentException("Base endpoint URL is required.", nameof(baseEndpointUrl));
            if (string.IsNullOrWhiteSpace(gameApiKey))
                throw new ArgumentException("Game API key is required.", nameof(gameApiKey));

            endpointUrl = baseEndpointUrl.Trim().TrimEnd('/');
            apiKey = gameApiKey.Trim();
            if (!string.IsNullOrEmpty(appVersion))
                appVersionOverride = appVersion.Trim();

            if (!string.IsNullOrWhiteSpace(customPlayerId))
            {
                _playerId = customPlayerId.Trim();
                SavePlayerId(_playerId);
            }
            else if (string.IsNullOrEmpty(_playerId))
            {
                _playerId = GetOrCreatePlayerId();
            }

            _configured = true;

            if (string.IsNullOrEmpty(_sessionId))
            {
                StartNewSession(emitEvent: autoTrackSessionEvents);
            }
        }

        /// <summary>
        /// Returns the active player identifier currently attached to tracked events.
        /// </summary>
        public string GetPlayerId() => _playerId;

        /// <summary>
        /// Binds a permanent game/platform account ID (e.g. SteamID, Yandex ID, DB user ID).
        /// If an anonymous anon_* ID was active earlier, queues /v1/identify to merge past events seamlessly.
        /// </summary>
        public void SetPlayerId(string customPlayerId, bool mergeAnonymousSession = true)
        {
            if (string.IsNullOrWhiteSpace(customPlayerId))
                throw new ArgumentException("Custom playerId cannot be empty.", nameof(customPlayerId));

            string nextId = customPlayerId.Trim();
            if (string.Equals(_playerId, nextId, StringComparison.Ordinal))
                return;

            string prevId = _playerId;
            _playerId = nextId;
            SavePlayerId(_playerId);

            if (_configured && mergeAnonymousSession &&
                !string.IsNullOrEmpty(prevId) &&
                prevId.StartsWith("anon_", StringComparison.Ordinal))
            {
                var sb = new StringBuilder(128);
                sb.Append('{');
                AppendJsonStringField(sb, "previousPlayerId", prevId, false);
                AppendJsonStringField(sb, "playerId", nextId, true);
                sb.Append('}');
                EnqueueItem(isIdentify: true, json: sb.ToString());
            }
        }

        /// <summary>
        /// Clears any bound account ID on logout and generates a fresh anonymous install ID.
        /// </summary>
        public void ResetPlayerId(bool startNewSession = true)
        {
            _playerId = "anon_" + Guid.NewGuid().ToString("N");
            SavePlayerId(_playerId);
            if (startNewSession)
            {
                StartNewSession(emitEvent: autoTrackSessionEvents);
            }
        }

        /// <summary>
        /// Forces rotation to a new session identifier.
        /// </summary>
        public void StartNewSession(bool emitEvent = true)
        {
            _sessionId = Guid.NewGuid().ToString("N");
            _sessionEnded = false;
            _sessionStartRealtime = Time.realtimeSinceStartup;
            _lastActivityRealtime = _sessionStartRealtime;
            _seenErrorSignatures.Clear();
            ResetPerfCounters();

            if (emitEvent && _configured)
            {
                Track("session_start");
            }
        }

        /// <summary>
        /// Enqueues a custom gameplay event with optional properties.
        /// </summary>
        public void Track(string eventName, Dictionary<string, object> properties = null)
        {
            if (!_configured)
                throw new InvalidOperationException("GameAnalyticsClient.Configure() must be called before Track().");
            if (string.IsNullOrWhiteSpace(eventName))
                throw new ArgumentException("Event name cannot be empty.", nameof(eventName));

            if (string.IsNullOrEmpty(_sessionId) ||
                Time.realtimeSinceStartup - _lastActivityRealtime > sessionInactivityTimeoutSeconds)
            {
                _sessionId = Guid.NewGuid().ToString("N");
                _sessionStartRealtime = Time.realtimeSinceStartup;
                _seenErrorSignatures.Clear();
                ResetPerfCounters();
            }

            _sessionEnded = false;
            _lastActivityRealtime = Time.realtimeSinceStartup;

            string rawJson = SerializeSingleEvent(
                _playerId,
                _sessionId,
                eventName.Trim(),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                DetectPlatform(),
                string.IsNullOrEmpty(appVersionOverride) ? Application.version : appVersionOverride,
                properties
            );
            EnqueueItem(isIdentify: false, json: rawJson);
        }

        /// <summary>
        /// Tracks an onboarding/tutorial or multi-step flow progression with timing.
        /// </summary>
        public void TrackStep(
            string flowEventName,
            int stepIndex,
            string stepName,
            float elapsedSec = -1f,
            Dictionary<string, object> extra = null)
        {
            var props = extra != null ? new Dictionary<string, object>(extra) : new Dictionary<string, object>();
            props["step"] = stepIndex;
            props["step_name"] = stepName ?? string.Empty;
            if (elapsedSec >= 0f)
                props["elapsed_sec"] = Math.Round(elapsedSec, 2);
            Track(string.IsNullOrWhiteSpace(flowEventName) ? "tutorial_step" : flowEventName, props);
        }

        /// <summary>
        /// Tracks level/match completion or failure with duration, attempt number, and cause.
        /// </summary>
        public void TrackLevelEnd(
            string levelId,
            bool win,
            float durationSec,
            int attempt = 1,
            string reason = null,
            Dictionary<string, object> extra = null)
        {
            var props = extra != null ? new Dictionary<string, object>(extra) : new Dictionary<string, object>();
            props["level"] = levelId ?? string.Empty;
            props["duration_sec"] = Math.Round(Math.Max(0f, durationSec), 2);
            props["attempt"] = Math.Max(1, attempt);
            if (!string.IsNullOrEmpty(reason))
                props["reason"] = reason;
            Track(win ? "level_complete" : "level_fail", props);
        }

        /// <summary>
        /// Tracks blocked economy/UI actions (e.g. insufficient coins) to diagnose balance bottlenecks.
        /// </summary>
        public void TrackEconomyBlocked(string item, string reason, double balance, double cost)
        {
            Track("economy_blocked", new Dictionary<string, object>
            {
                { "item", item ?? string.Empty },
                { "reason", reason ?? string.Empty },
                { "balance", balance },
                { "cost", cost },
            });
        }

        /// <summary>
        /// Reports explicit scene load time and FPS metrics.
        /// </summary>
        public void TrackPerfMetric(string sceneName, float loadTimeMs, float avgFps, float minFps)
        {
            Track("perf_summary", new Dictionary<string, object>
            {
                { "scene", sceneName ?? string.Empty },
                { "load_ms", Math.Round(Math.Max(0f, loadTimeMs), 1) },
                { "avg_fps", Math.Round(Math.Max(0f, avgFps), 1) },
                { "min_fps", Math.Round(Math.Max(0f, minFps), 1) },
            });
        }

        /// <summary>
        /// Triggers an immediate flush of queued events.
        /// </summary>
        public void Flush()
        {
            if (_configured && !_isFlushing && _queue.Count > 0 && isActiveAndEnabled && gameObject.activeInHierarchy)
            {
                StartCoroutine(FlushRoutine());
            }
        }

        /// <summary>
        /// Emits session end and performance summary when a WebGL tab is hidden, and dispatches via sendBeacon.
        /// </summary>
        public void NotifyWebVisibilityChanged(bool visible)
        {
            if (!_configured) return;

            if (!visible)
            {
                _pausedAtRealtime = Time.realtimeSinceStartup;
                if (!_sessionEnded)
                {
                    EmitSessionEndAndPerf();
                    _sessionEnded = true;
                }
                if (!FlushViaBeacon())
                    Flush();
            }
            else
            {
                if (_pausedAtRealtime >= 0 &&
                    Time.realtimeSinceStartup - _pausedAtRealtime > sessionInactivityTimeoutSeconds)
                {
                    StartNewSession(emitEvent: autoTrackSessionEvents);
                }
                else
                {
                    _sessionEnded = false;
                }
                _pausedAtRealtime = -1;
            }
        }

        /// <summary>
        /// Dispatches queued items via WebGL fetch(..., { keepalive: true, credentials: 'omit' })
        /// (with legacy sendBeacon fallback when keepalive is unavailable).
        /// Returns true if all pending items are handed off or already in flight.
        /// </summary>
        public bool FlushViaBeacon()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            ConsumeExternalBeaconFlushes();
            if (!_configured)
                return false;
            if (_queue.Count == 0)
                return true;

            int busyBatchSeq = Mathf.Max(GamePulse_GetInFlightBatchSeq(), GamePulse_ConsumeFlushedBatchSeq());
            int busyIdentifySeq = Mathf.Max(GamePulse_GetInFlightIdentifySeq(), GamePulse_ConsumeFlushedIdentifySeq());
            int totalBytesDispatched = 0;
            bool allHandled = true;
            int idx = 0;

            while (idx < _queue.Count)
            {
                if (_queue[idx].IsIdentify)
                {
                    int seq = _queue[idx].Seq;
                    string rawIdentify = _queue[idx].Json;
                    idx++;
                    if (seq <= busyIdentifySeq)
                        continue;

                    string body = BuildIdentifyPayloadWithApiKey(rawIdentify, apiKey);
                    int byteCount = Encoding.UTF8.GetByteCount(body);
                    if (totalBytesDispatched > 0 && totalBytesDispatched + byteCount > MaxKeepaliveBytes)
                    {
                        allHandled = false;
                        break;
                    }

                    if (GamePulse_SendKeepalive($"{endpointUrl}/v1/identify", body, 1, seq) != 1)
                    {
                        allHandled = false;
                        break;
                    }

                    busyIdentifySeq = seq;
                    totalBytesDispatched += byteCount;
                    continue;
                }

                int maxCount = Mathf.Clamp(batchSize, 1, MaxBatchSize);
                int startIdx = idx;
                int batchCount = 0;
                int batchBytes = 40 + apiKey.Length;
                while (idx < _queue.Count && batchCount < maxCount && !_queue[idx].IsIdentify)
                {
                    if (_queue[idx].Seq <= busyBatchSeq)
                    {
                        idx++;
                        if (batchCount == 0)
                            startIdx = idx;
                        else
                            break;
                        continue;
                    }

                    int itemBytes = Encoding.UTF8.GetByteCount(_queue[idx].Json) + 1;
                    if (batchCount > 0 && totalBytesDispatched + batchBytes + itemBytes > MaxKeepaliveBytes)
                        break;

                    batchBytes += itemBytes;
                    batchCount++;
                    idx++;
                }

                if (batchCount == 0)
                    continue;

                if (totalBytesDispatched > 0 && totalBytesDispatched + batchBytes > MaxKeepaliveBytes)
                {
                    allHandled = false;
                    break;
                }

                string batchBody = BuildBatchPayload(_queue, startIdx, batchCount, includeApiKey: true, apiKey: apiKey);
                int batchMaxSeq = _queue[startIdx + batchCount - 1].Seq;
                if (GamePulse_SendKeepalive($"{endpointUrl}/v1/events/batch", batchBody, 0, batchMaxSeq) != 1)
                {
                    allHandled = false;
                    break;
                }

                busyBatchSeq = batchMaxSeq;
                totalBytesDispatched += Encoding.UTF8.GetByteCount(batchBody);
            }

            SyncWebUnloadPayload();
            return allHandled;
#else
            return false;
#endif
        }

        private void EnqueueItem(bool isIdentify, string json)
        {
            ConsumeExternalBeaconFlushes();
            if (_queue.Count >= MaxQueueSize)
            {
                int evictIdx = 0;
                if (_isFlushing && _inFlightMaxSeq > 0)
                {
                    for (int i = 0; i < _queue.Count; i++)
                    {
                        if (_queue[i].Seq > _inFlightMaxSeq)
                        {
                            evictIdx = i;
                            break;
                        }
                    }
                }
                _queue.RemoveAt(evictIdx);
            }
            _queue.Add(new QueueItem { Seq = _nextSeq++, IsIdentify = isIdentify, Json = json });
            SyncWebUnloadPayload();

            if (_queue.Count >= Mathf.Clamp(batchSize, 1, MaxBatchSize) &&
                !_isFlushing &&
                isActiveAndEnabled &&
                gameObject.activeInHierarchy)
            {
                StartCoroutine(FlushRoutine());
            }
        }

        private void Update()
        {
            if (!_configured) return;

            if (autoTrackPerformance)
            {
                float dt = Time.unscaledDeltaTime;
                if (dt > 0.0005f && dt < 1.0f)
                {
                    _perfFrameCount++;
                    _perfFrameTimeSum += dt;
                    float fps = 1.0f / dt;
                    if (fps < _perfMinFps) _perfMinFps = fps;
                }
            }

            if (!_isFlushing && _queue.Count > 0 &&
                Time.realtimeSinceStartup - _lastFlushRealtime >= Mathf.Max(2f, flushIntervalSeconds))
            {
                StartCoroutine(FlushRoutine());
            }
        }

        private void HandleUnityLog(string condition, string stackTrace, LogType type)
        {
            if (!_configured || !autoTrackErrors) return;
            if (type != LogType.Exception && type != LogType.Error) return;
            if (string.IsNullOrEmpty(condition) || condition.StartsWith("[GamePulse]", StringComparison.Ordinal)) return;
            if (_seenErrorSignatures.Count >= Mathf.Max(1, maxErrorsPerSession)) return;

            string firstLine = string.Empty;
            if (!string.IsNullOrEmpty(stackTrace))
            {
                int nl = stackTrace.IndexOf('\n');
                firstLine = (nl >= 0 ? stackTrace.Substring(0, nl) : stackTrace).Trim();
                if (firstLine.Length > 180) firstLine = firstLine.Substring(0, 180);
            }

            string msg = condition.Trim();
            if (msg.Length > 200) msg = msg.Substring(0, 200);
            string sig = msg + "|" + firstLine;

            if (!_seenErrorSignatures.Add(sig)) return;

            string sceneName = string.Empty;
            try
            {
                sceneName = SceneManager.GetActiveScene().name;
            }
            catch
            {
                // Ignore if called outside valid scene state.
            }

            Track("client_error", new Dictionary<string, object>
            {
                { "type", type.ToString() },
                { "message", msg },
                { "stack_head", firstLine },
                { "scene", sceneName },
            });
        }

        private void EmitSessionEndAndPerf()
        {
            if (autoTrackPerformance && _perfFrameCount >= 30 && _perfFrameTimeSum > 0.01)
            {
                double avgFps = _perfFrameCount / _perfFrameTimeSum;
                double durSec = Math.Max(0, Time.realtimeSinceStartup - _sessionStartRealtime);
                Track("perf_summary", new Dictionary<string, object>
                {
                    { "avg_fps", Math.Round(avgFps, 1) },
                    { "min_fps", Math.Round(_perfMinFps < 1000f ? _perfMinFps : avgFps, 1) },
                    { "duration_sec", Math.Round(durSec, 1) },
                });
                ResetPerfCounters();
            }

            if (autoTrackSessionEvents)
            {
                Track("session_end");
            }
        }

        private void ResetPerfCounters()
        {
            _perfFrameCount = 0;
            _perfFrameTimeSum = 0;
            _perfMinFps = float.MaxValue;
        }

        private void OnApplicationPause(bool paused)
        {
            if (!_configured) return;

            if (paused)
            {
                _pausedAtRealtime = Time.realtimeSinceStartup;
                if (!_sessionEnded)
                {
                    EmitSessionEndAndPerf();
                    _sessionEnded = true;
                }
                PersistQueue();
                Flush();
            }
            else
            {
                if (_pausedAtRealtime >= 0 &&
                    Time.realtimeSinceStartup - _pausedAtRealtime > sessionInactivityTimeoutSeconds)
                {
                    StartNewSession(emitEvent: autoTrackSessionEvents);
                }
                else
                {
                    _sessionEnded = false;
                }
                _pausedAtRealtime = -1;
            }
        }

        private void OnApplicationQuit()
        {
            if (!_configured) return;
            if (!_sessionEnded)
            {
                EmitSessionEndAndPerf();
                _sessionEnded = true;
            }
            PersistQueue();
            FlushViaBeacon();
        }

        private IEnumerator FlushRoutine()
        {
            ConsumeExternalBeaconFlushes();
            if (_isFlushing || _queue.Count == 0) yield break;
            _isFlushing = true;
            _lastFlushRealtime = Time.realtimeSinceStartup;

            while (_queue.Count > 0)
            {
                ConsumeExternalBeaconFlushes();
                if (_queue.Count == 0) break;

#if UNITY_WEBGL && !UNITY_EDITOR
                int blockedSeq = _queue[0].IsIdentify
                    ? GamePulse_GetInFlightIdentifySeq()
                    : GamePulse_GetInFlightBatchSeq();
                if (_queue[0].Seq <= blockedSeq)
                    break;
#endif

                if (_queue[0].IsIdentify)
                {
                    int targetSeq = _queue[0].Seq;
                    _inFlightMaxSeq = targetSeq;
                    byte[] idBytes = Encoding.UTF8.GetBytes(_queue[0].Json);
                    using (var req = new UnityWebRequest($"{endpointUrl}/v1/identify", UnityWebRequest.kHttpVerbPOST))
                    {
                        req.uploadHandler = new UploadHandlerRaw(idBytes);
                        req.downloadHandler = new DownloadHandlerBuffer();
                        req.SetRequestHeader("Content-Type", "application/json");
                        req.SetRequestHeader("X-API-Key", apiKey);
                        req.timeout = 10;

                        yield return req.SendWebRequest();

                        bool ok = req.result == UnityWebRequest.Result.Success ||
                                  (req.responseCode >= 200 && req.responseCode < 300);

                        if (ok || (req.responseCode >= 400 && req.responseCode < 500))
                        {
                            RemoveQueuedUpToSeq(targetSeq);
                            _inFlightMaxSeq = 0;
                            PersistQueue();
                            SyncWebUnloadPayload();
                        }
                        else
                        {
                            _inFlightMaxSeq = 0;
                            PersistQueue();
                            SyncWebUnloadPayload();
                            break;
                        }
                    }
                    continue;
                }

                int maxCount = Mathf.Clamp(batchSize, 1, MaxBatchSize);
                int count = 0;
                while (count < _queue.Count && count < maxCount && !_queue[count].IsIdentify)
                {
                    count++;
                }

                int batchMaxSeq = _queue[count - 1].Seq;
                _inFlightMaxSeq = batchMaxSeq;
                byte[] bodyBytes = Encoding.UTF8.GetBytes(BuildBatchPayload(_queue, 0, count, includeApiKey: false, apiKey: null));

                using (var req = new UnityWebRequest($"{endpointUrl}/v1/events/batch", UnityWebRequest.kHttpVerbPOST))
                {
                    req.uploadHandler = new UploadHandlerRaw(bodyBytes);
                    req.downloadHandler = new DownloadHandlerBuffer();
                    req.SetRequestHeader("Content-Type", "application/json");
                    req.SetRequestHeader("X-API-Key", apiKey);
                    req.timeout = 10;

                    yield return req.SendWebRequest();

                    bool success = req.result == UnityWebRequest.Result.Success ||
                                   (req.responseCode >= 200 && req.responseCode < 300);

                    if (success)
                    {
                        RemoveQueuedUpToSeq(batchMaxSeq);
                        _inFlightMaxSeq = 0;
                        PersistQueue();
                        SyncWebUnloadPayload();
                    }
                    else if (req.responseCode >= 400 && req.responseCode < 500)
                    {
                        Debug.LogWarning($"[GamePulse] Rejected batch ({req.responseCode}): {req.downloadHandler.text}");
                        RemoveQueuedUpToSeq(batchMaxSeq);
                        _inFlightMaxSeq = 0;
                        PersistQueue();
                        SyncWebUnloadPayload();
                    }
                    else
                    {
                        _inFlightMaxSeq = 0;
                        PersistQueue();
                        SyncWebUnloadPayload();
                        break;
                    }
                }
            }

            _inFlightMaxSeq = 0;
            _isFlushing = false;
        }

        private void RemoveQueuedUpToSeq(int maxSeq)
        {
            int removeCount = 0;
            while (removeCount < _queue.Count && _queue[removeCount].Seq <= maxSeq)
                removeCount++;
            if (removeCount > 0)
                _queue.RemoveRange(0, removeCount);
        }

        private void ConsumeExternalBeaconFlushes()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            int flushedBatchSeq = GamePulse_ConsumeFlushedBatchSeq();
            int flushedIdentifySeq = GamePulse_ConsumeFlushedIdentifySeq();
            if (flushedBatchSeq <= 0 && flushedIdentifySeq <= 0)
                return;

            for (int i = _queue.Count - 1; i >= 0; i--)
            {
                var item = _queue[i];
                if (item.IsIdentify ? item.Seq <= flushedIdentifySeq : item.Seq <= flushedBatchSeq)
                {
                    _queue.RemoveAt(i);
                }
            }
#endif
        }

        private static string BuildBatchPayload(List<QueueItem> items, int startIndex, int count, bool includeApiKey, string apiKey)
        {
            var sb = new StringBuilder(count * 160 + 64);
            sb.Append('{');
            if (includeApiKey && !string.IsNullOrEmpty(apiKey))
            {
                AppendJsonStringField(sb, "apiKey", apiKey, false);
                sb.Append(",\"events\":[");
            }
            else
            {
                sb.Append("\"events\":[");
            }
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(items[startIndex + i].Json);
            }
            sb.Append("]}");
            return sb.ToString();
        }

        private static string BuildIdentifyPayloadWithApiKey(string identifyJson, string apiKey)
        {
            if (string.IsNullOrEmpty(identifyJson) || !identifyJson.StartsWith("{", StringComparison.Ordinal))
                return identifyJson;

            var sb = new StringBuilder(identifyJson.Length + 64);
            sb.Append('{');
            AppendJsonStringField(sb, "apiKey", apiKey, false);
            sb.Append(',');
            sb.Append(identifyJson, 1, identifyJson.Length - 1);
            return sb.ToString();
        }

        private void SyncWebUnloadPayload()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (!_configured)
                return;

            ConsumeExternalBeaconFlushes();

            if (_queue.Count == 0)
            {
                GamePulse_ClearUnloadPayload();
                return;
            }

            int skipBatchSeq = Mathf.Max(GamePulse_GetInFlightBatchSeq(), GamePulse_ConsumeFlushedBatchSeq());
            int skipIdentifySeq = Mathf.Max(GamePulse_GetInFlightIdentifySeq(), GamePulse_ConsumeFlushedIdentifySeq());

            int maxBatch = Mathf.Clamp(batchSize, 1, MaxBatchSize);
            int eventCount = 0;
            int batchMaxSeq = 0;
            int batchBytes = 40 + apiKey.Length;
            bool batchFull = false;
            var eventItems = new List<QueueItem>(Mathf.Min(_queue.Count, maxBatch));
            string firstIdentify = string.Empty;
            int identifySeq = 0;

            for (int i = 0; i < _queue.Count; i++)
            {
                var item = _queue[i];
                if (item.IsIdentify)
                {
                    if (string.IsNullOrEmpty(firstIdentify) && item.Seq > skipIdentifySeq)
                    {
                        firstIdentify = BuildIdentifyPayloadWithApiKey(item.Json, apiKey);
                        identifySeq = item.Seq;
                    }
                }
                else if (!batchFull && item.Seq > skipBatchSeq && eventCount < maxBatch)
                {
                    int itemBytes = Encoding.UTF8.GetByteCount(item.Json) + 1;
                    if (eventCount > 0 && batchBytes + itemBytes > MaxKeepaliveBytes)
                    {
                        batchFull = true;
                        continue;
                    }

                    eventItems.Add(item);
                    batchBytes += itemBytes;
                    batchMaxSeq = item.Seq;
                    eventCount++;
                }
            }

            string batchJson = eventCount > 0
                ? BuildBatchPayload(eventItems, 0, eventCount, includeApiKey: true, apiKey: apiKey)
                : string.Empty;

            if (string.IsNullOrEmpty(batchJson) && string.IsNullOrEmpty(firstIdentify))
            {
                GamePulse_ClearUnloadPayload();
                return;
            }

            GamePulse_SetUnloadPayload(
                $"{endpointUrl}/v1/events/batch",
                batchJson,
                batchMaxSeq,
                $"{endpointUrl}/v1/identify",
                firstIdentify,
                identifySeq);
#endif
        }

        private static string GetOrCreatePlayerId()
        {
            string existing = PlayerPrefs.GetString(PlayerIdPrefKey, string.Empty);
            if (!string.IsNullOrEmpty(existing))
                return existing;

            string created = "anon_" + Guid.NewGuid().ToString("N");
            SavePlayerId(created);
            return created;
        }

        private static void SavePlayerId(string id)
        {
            PlayerPrefs.SetString(PlayerIdPrefKey, id);
            PlayerPrefs.Save();
        }

        private static string DetectPlatform()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return "WebGL";
#elif UNITY_ANDROID && !UNITY_EDITOR
            return "Android";
#elif UNITY_IOS && !UNITY_EDITOR
            return "iOS";
#elif UNITY_STANDALONE_WIN
            return "Windows";
#elif UNITY_STANDALONE_OSX
            return "macOS";
#elif UNITY_STANDALONE_LINUX
            return "Linux";
#else
            return Application.platform.ToString();
#endif
        }

        private void PersistQueue()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            try
            {
                if (_queue.Count == 0)
                {
                    if (File.Exists(_queueFilePath))
                        File.Delete(_queueFilePath);
                    return;
                }

                var lines = new List<string>(_queue.Count);
                for (int i = 0; i < _queue.Count; i++)
                {
                    lines.Add(_queue[i].IsIdentify ? IdentifyLinePrefix + _queue[i].Json : _queue[i].Json);
                }
                File.WriteAllLines(_queueFilePath, lines, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[GamePulse] Failed to persist queue: {ex.Message}");
            }
#endif
        }

        private void LoadPersistedQueue()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            try
            {
                if (!File.Exists(_queueFilePath)) return;
                string[] lines = File.ReadAllLines(_queueFilePath, Encoding.UTF8);
                foreach (string line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    string trimmed = line.Trim();

                    if (trimmed.StartsWith(IdentifyLinePrefix, StringComparison.Ordinal))
                    {
                        string payload = trimmed.Substring(IdentifyLinePrefix.Length).Trim();
                        if (payload.StartsWith("{", StringComparison.Ordinal) &&
                            payload.EndsWith("}", StringComparison.Ordinal))
                        {
                            if (_queue.Count >= MaxQueueSize) _queue.RemoveAt(0);
                            _queue.Add(new QueueItem { Seq = _nextSeq++, IsIdentify = true, Json = payload });
                        }
                        continue;
                    }

                    if (!trimmed.StartsWith("{", StringComparison.Ordinal) ||
                        !trimmed.EndsWith("}", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    if (_queue.Count >= MaxQueueSize) _queue.RemoveAt(0);
                    _queue.Add(new QueueItem { Seq = _nextSeq++, IsIdentify = false, Json = trimmed });
                }
            }
            catch
            {
                // Ignore corrupt offline cache file.
            }
#endif
        }

        private static string SerializeSingleEvent(
            string playerId,
            string sessionId,
            string eventName,
            long timestampMs,
            string platform,
            string appVersion,
            Dictionary<string, object> props)
        {
            var sb = new StringBuilder(160);
            sb.Append('{');
            AppendJsonStringField(sb, "playerId", playerId, false);
            if (!string.IsNullOrEmpty(sessionId))
                AppendJsonStringField(sb, "sessionId", sessionId, true);
            AppendJsonStringField(sb, "event", eventName, true);
            sb.Append(",\"ts\":").Append(timestampMs.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(platform))
                AppendJsonStringField(sb, "platform", platform, true);
            if (!string.IsNullOrEmpty(appVersion))
                AppendJsonStringField(sb, "appVersion", appVersion, true);
            if (props != null && props.Count > 0)
            {
                sb.Append(",\"props\":");
                AppendJsonValue(sb, props);
            }
            sb.Append('}');
            return sb.ToString();
        }

        private static void AppendJsonStringField(StringBuilder sb, string key, string value, bool leadingComma)
        {
            if (leadingComma) sb.Append(',');
            AppendEscapedString(sb, key);
            sb.Append(':');
            AppendEscapedString(sb, value);
        }

        private static void AppendEscapedString(StringBuilder sb, string str)
        {
            sb.Append('"');
            if (!string.IsNullOrEmpty(str))
            {
                for (int i = 0; i < str.Length; i++)
                {
                    char c = str[i];
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < ' ')
                                sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:x4}", (int)c);
                            else
                                sb.Append(c);
                            break;
                    }
                }
            }
            sb.Append('"');
        }

        private static void AppendJsonValue(StringBuilder sb, object value)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }
            if (value is string s)
            {
                AppendEscapedString(sb, s);
                return;
            }
            if (value is bool b)
            {
                sb.Append(b ? "true" : "false");
                return;
            }
            if (value is int || value is long || value is short || value is byte ||
                value is uint || value is ulong || value is ushort || value is sbyte)
            {
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }
            if (value is float f)
            {
                sb.Append(float.IsNaN(f) || float.IsInfinity(f) ? "0" : f.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (value is double d)
            {
                sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "0" : d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (value is decimal dec)
            {
                sb.Append(dec.ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is IDictionary dict)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry entry in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    AppendEscapedString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? "");
                    sb.Append(':');
                    AppendJsonValue(sb, entry.Value);
                }
                sb.Append('}');
                return;
            }
            if (value is IEnumerable enumerable)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in enumerable)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    AppendJsonValue(sb, item);
                }
                sb.Append(']');
                return;
            }
            AppendEscapedString(sb, Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
        }
    }
}
