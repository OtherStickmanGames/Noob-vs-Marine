mergeInto(LibraryManager.library,
{
    $GamePulseTransport: {
        ensureState: function () {
            if (typeof window === 'undefined')
                return null;

            if (!window.__gamePulseState) {
                var createChannel = function () {
                    return {
                        url: '',
                        json: '',
                        seq: 0,
                        inFlightSeq: 0,
                        flushedSeq: 0
                    };
                };

                var state = {
                    batch: createChannel(),
                    identify: createChannel(),
                    listenersAttached: false,
                    keepaliveSupported: null
                };

                var supportsKeepaliveFetch = function () {
                    if (state.keepaliveSupported !== null)
                        return state.keepaliveSupported;
                    try {
                        state.keepaliveSupported =
                            typeof fetch === 'function' &&
                            typeof Request === 'function' &&
                            ('keepalive' in new Request(''));
                    } catch (e) {
                        state.keepaliveSupported = false;
                    }
                    return state.keepaliveSupported;
                };

                var dispatchPost = function (url, json, onComplete) {
                    if (!url || !json)
                        return false;

                    if (supportsKeepaliveFetch()) {
                        try {
                            // credentials: 'omit' avoids requiring Access-Control-Allow-Credentials
                            // when cross-origin preflights run under itch/Yandex iframe origins.
                            fetch(url, {
                                method: 'POST',
                                headers: { 'Content-Type': 'application/json' },
                                body: json,
                                keepalive: true,
                                credentials: 'omit'
                            }).then(function (res) {
                                var accepted = Boolean(
                                    res && (res.ok || (res.status >= 400 && res.status < 500 && res.status !== 429))
                                );
                                onComplete(accepted);
                            }, function () {
                                onComplete(false);
                            });
                            return true;
                        } catch (err) {
                            return false;
                        }
                    }

                    try {
                        if (typeof navigator === 'undefined' || typeof navigator.sendBeacon !== 'function')
                            return false;
                        var ok = navigator.sendBeacon(url, new Blob([json], { type: 'application/json' }));
                        if (ok)
                            onComplete(true);
                        return ok;
                    } catch (err) {
                        return false;
                    }
                };

                var flushChannel = function (ch) {
                    if (!ch || !ch.url || !ch.json || ch.seq <= 0)
                        return false;
                    if (ch.seq <= ch.inFlightSeq || ch.seq <= ch.flushedSeq)
                        return false;

                    var targetUrl = ch.url;
                    var payload = ch.json;
                    var targetSeq = ch.seq;
                    ch.inFlightSeq = targetSeq;
                    ch.json = '';

                    var started = dispatchPost(targetUrl, payload, function (accepted) {
                        if (ch.inFlightSeq === targetSeq)
                            ch.inFlightSeq = 0;

                        if (accepted) {
                            if (targetSeq > ch.flushedSeq)
                                ch.flushedSeq = targetSeq;
                            return;
                        }

                        if (!ch.json && ch.seq <= targetSeq) {
                            ch.url = targetUrl;
                            ch.json = payload;
                            ch.seq = targetSeq;
                        }
                    });

                    if (!started) {
                        if (ch.inFlightSeq === targetSeq)
                            ch.inFlightSeq = 0;
                        if (!ch.json && ch.seq <= targetSeq) {
                            ch.url = targetUrl;
                            ch.json = payload;
                            ch.seq = targetSeq;
                        }
                        return false;
                    }
                    return true;
                };

                state.dispatchChannel = function (ch, url, json, seq) {
                    if (!ch || !url || !json || seq <= 0)
                        return 0;
                    if (seq <= ch.inFlightSeq || seq <= ch.flushedSeq)
                        return 1;

                    ch.url = url;
                    ch.json = json;
                    ch.seq = seq;
                    return flushChannel(ch) ? 1 : 0;
                };

                state.flushPending = function () {
                    flushChannel(state.identify);
                    flushChannel(state.batch);
                };

                window.__gamePulseState = state;
            }

            if (!window.__gamePulseState.listenersAttached) {
                window.addEventListener('pagehide', window.__gamePulseState.flushPending);
                if (typeof document !== 'undefined') {
                    document.addEventListener('visibilitychange', function () {
                        if (document.visibilityState === 'hidden')
                            window.__gamePulseState.flushPending();
                    });
                }
                window.__gamePulseState.listenersAttached = true;
            }

            return window.__gamePulseState;
        }
    },

    GamePulse_SendKeepalive__deps: ['$GamePulseTransport'],
    GamePulse_SendKeepalive: function (urlPtr, jsonPtr, isIdentify, seq) {
        try {
            var st = GamePulseTransport.ensureState();
            if (!st)
                return 0;
            var url = UTF8ToString(urlPtr);
            var json = UTF8ToString(jsonPtr);
            var ch = isIdentify ? st.identify : st.batch;
            return st.dispatchChannel(ch, url, json, seq);
        } catch (e) {
            return 0;
        }
    },

    GamePulse_SetUnloadPayload__deps: ['$GamePulseTransport'],
    GamePulse_SetUnloadPayload: function (batchUrlPtr, batchJsonPtr, batchMaxSeq, identifyUrlPtr, identifyJsonPtr, identifySeq) {
        try {
            var st = GamePulseTransport.ensureState();
            if (!st)
                return;

            var bUrl = UTF8ToString(batchUrlPtr);
            var bJson = UTF8ToString(batchJsonPtr);
            if (bJson && batchMaxSeq > st.batch.inFlightSeq && batchMaxSeq > st.batch.flushedSeq) {
                st.batch.url = bUrl;
                st.batch.json = bJson;
                st.batch.seq = batchMaxSeq;
            } else if (!bJson) {
                st.batch.json = '';
                st.batch.seq = 0;
            }

            var iUrl = UTF8ToString(identifyUrlPtr);
            var iJson = UTF8ToString(identifyJsonPtr);
            if (iJson && identifySeq > st.identify.inFlightSeq && identifySeq > st.identify.flushedSeq) {
                st.identify.url = iUrl;
                st.identify.json = iJson;
                st.identify.seq = identifySeq;
            } else if (!iJson) {
                st.identify.json = '';
                st.identify.seq = 0;
            }
        } catch (e) {
            // Ignore storage/lifecycle errors.
        }
    },

    GamePulse_ConsumeFlushedBatchSeq: function () {
        try {
            if (typeof window !== 'undefined' && window.__gamePulseState)
                return window.__gamePulseState.batch.flushedSeq || 0;
        } catch (e) {
            // Ignore.
        }
        return 0;
    },

    GamePulse_ConsumeFlushedIdentifySeq: function () {
        try {
            if (typeof window !== 'undefined' && window.__gamePulseState)
                return window.__gamePulseState.identify.flushedSeq || 0;
        } catch (e) {
            // Ignore.
        }
        return 0;
    },

    GamePulse_GetInFlightBatchSeq: function () {
        try {
            if (typeof window !== 'undefined' && window.__gamePulseState)
                return window.__gamePulseState.batch.inFlightSeq || 0;
        } catch (e) {
            // Ignore.
        }
        return 0;
    },

    GamePulse_GetInFlightIdentifySeq: function () {
        try {
            if (typeof window !== 'undefined' && window.__gamePulseState)
                return window.__gamePulseState.identify.inFlightSeq || 0;
        } catch (e) {
            // Ignore.
        }
        return 0;
    },

    GamePulse_ClearUnloadPayload: function () {
        try {
            if (typeof window !== 'undefined' && window.__gamePulseState) {
                window.__gamePulseState.batch.json = '';
                window.__gamePulseState.batch.seq = 0;
                window.__gamePulseState.identify.json = '';
                window.__gamePulseState.identify.seq = 0;
            }
        } catch (e) {
            // Ignore.
        }
    },

    GamePulse_ResetState: function () {
        try {
            if (typeof window !== 'undefined' && window.__gamePulseState) {
                var st = window.__gamePulseState;
                st.batch.json = '';
                st.batch.seq = 0;
                st.batch.inFlightSeq = 0;
                st.batch.flushedSeq = 0;
                st.identify.json = '';
                st.identify.seq = 0;
                st.identify.inFlightSeq = 0;
                st.identify.flushedSeq = 0;
            }
        } catch (e) {
            // Ignore.
        }
    }
});
