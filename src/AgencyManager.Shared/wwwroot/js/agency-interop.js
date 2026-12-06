window.agencyInterop = {
    copyToClipboard: async function (text) {
        if (navigator.clipboard && window.isSecureContext) {
            try {
                await navigator.clipboard.writeText(text);
                return true;
            } catch (err) {
                console.warn('Clipboard API fallback triggered', err);
            }
        }
        var textArea = document.createElement("textarea");
        textArea.value = text;
        textArea.style.position = "fixed";
        textArea.style.opacity = "0";
        textArea.style.left = "-9999px";
        document.body.appendChild(textArea);
        textArea.focus();
        textArea.select();
        var ok = false;
        try {
            ok = document.execCommand('copy');
        } catch (err) {
            console.error('Fallback copy failed', err);
        }
        document.body.removeChild(textArea);
        return ok;
    },

    printHtml: function (htmlContent) {
        var printIframe = document.getElementById('contract-print-iframe');
        if (printIframe && printIframe.parentNode) {
            printIframe.parentNode.removeChild(printIframe);
        }
        printIframe = document.createElement('iframe');
        printIframe.id = 'contract-print-iframe';
        printIframe.setAttribute('sandbox', 'allow-modals');
        printIframe.style.position = 'fixed';
        printIframe.style.right = '0';
        printIframe.style.bottom = '0';
        printIframe.style.width = '0';
        printIframe.style.height = '0';
        printIframe.style.border = '0';
        printIframe.onload = function () {
            setTimeout(function () {
                try {
                    printIframe.contentWindow.focus();
                    printIframe.contentWindow.print();
                } catch (err) { console.error('Print error:', err); }
            }, 220);
        };
        printIframe.srcdoc = String(htmlContent || '');
        document.body.appendChild(printIframe);
    },

    applyAccentColor: function (name, customHex) {
        try {
            var root = document.documentElement;
            var map = {
                'blue': {
                    main: '#2563EB',
                    hover: '#1D4ED8',
                    soft: '#EFF6FF',
                    border: '#BFDBFE',
                    activeBg: 'rgba(235, 243, 254, 0.88)',
                    activeText: '#1D4ED8',
                    glow: '0 4px 14px rgba(37, 99, 235, 0.30)'
                },
                'purple': {
                    main: '#6D28D9',
                    hover: '#5B21B6',
                    soft: '#F5F3FF',
                    border: '#DDD6FE',
                    activeBg: 'rgba(243, 238, 255, 0.88)',
                    activeText: '#5B21B6',
                    glow: '0 4px 14px rgba(109, 40, 217, 0.30)'
                },
                'emerald': {
                    main: '#059669',
                    hover: '#047857',
                    soft: '#ECFDF5',
                    border: '#A7F3D0',
                    activeBg: 'rgba(236, 253, 245, 0.90)',
                    activeText: '#047857',
                    glow: '0 4px 14px rgba(5, 150, 105, 0.28)'
                },
                'orange': {
                    main: '#EA580C',
                    hover: '#C2410C',
                    soft: '#FFF7ED',
                    border: '#FED7AA',
                    activeBg: 'rgba(255, 247, 237, 0.92)',
                    activeText: '#C2410C',
                    glow: '0 4px 14px rgba(234, 88, 12, 0.28)'
                },
                'graphite': {
                    main: '#1E293B',
                    hover: '#0F172A',
                    soft: '#F1F5F9',
                    border: '#CBD5E1',
                    activeBg: 'rgba(241, 245, 249, 0.92)',
                    activeText: '#0F172A',
                    glow: '0 4px 14px rgba(30, 41, 59, 0.25)'
                }
            };

            var col = null;
            if ((name === 'custom' || (typeof name === 'string' && name.startsWith('#'))) && customHex) {
                var hex = /^#[0-9A-Fa-f]{6}$/.test(customHex) ? customHex : '#78350F';
                var r = parseInt(hex.slice(1, 3), 16);
                var g = parseInt(hex.slice(3, 5), 16);
                var b = parseInt(hex.slice(5, 7), 16);
                var dr = Math.max(0, Math.round(r * 0.8));
                var dg = Math.max(0, Math.round(g * 0.8));
                var db = Math.max(0, Math.round(b * 0.8));
                col = {
                    main: hex,
                    hover: 'rgb(' + dr + ',' + dg + ',' + db + ')',
                    soft: 'rgba(' + r + ',' + g + ',' + b + ',0.10)',
                    border: 'rgba(' + r + ',' + g + ',' + b + ',0.35)',
                    activeBg: 'rgba(' + r + ',' + g + ',' + b + ',0.14)',
                    activeText: hex,
                    glow: '0 4px 14px rgba(' + r + ',' + g + ',' + b + ',0.28)'
                };
            }
            if (!col) {
                col = map[name] || map['blue'];
            }
            root.style.setProperty('--primary-blue', col.main);
            root.style.setProperty('--primary-blue-hover', col.hover);
            root.style.setProperty('--primary-blue-soft', col.soft);
            root.style.setProperty('--primary-blue-border', col.border);
            root.style.setProperty('--sidebar-active-bg', col.activeBg);
            root.style.setProperty('--sidebar-active-text', col.activeText);
            root.style.setProperty('--primary-blue-glow', col.glow);
        } catch (e) {
            console.error('applyAccentColor error', e);
        }
    },

    saveDraft: function (key, value) {
        try { localStorage.setItem('vp_draft_' + key, value || ''); return true; } catch (e) { return false; }
    },

    loadDraft: function (key) {
        try { return localStorage.getItem('vp_draft_' + key) || ''; } catch (e) { return ''; }
    },

    clearDraft: function (key) {
        try { localStorage.removeItem('vp_draft_' + key); } catch (e) { }
    },

    scrollToBottom: function (elId) {
        try {
            var el = document.getElementById(elId);
            if (el) el.scrollTop = el.scrollHeight;
        } catch (e) { }
    },

    applyGlassBlur: function (level) {
        try {
            var root = document.documentElement;
            var blurMap = {
                'high': 'blur(28px) saturate(200%)',
                'medium': 'blur(16px) saturate(160%)',
                'low': 'blur(6px) saturate(120%)'
            };
            root.style.setProperty('--backdrop-blur', blurMap[level] || blurMap['high']);
        } catch (e) { }
    },

    applyAnimations: function (enabled) {
        try {
            if (enabled === false) {
                document.body.classList.add('reduce-motion');
            } else {
                document.body.classList.remove('reduce-motion');
            }
        } catch (e) { }
    },

    applyCompactMode: function (enabled) {
        try {
            if (enabled) {
                document.body.classList.add('compact-mode');
            } else {
                document.body.classList.remove('compact-mode');
            }
        } catch (e) { }
    },

    setupGlobalShortcuts: function (dotNetHelper) {
        if (window._agencyGlobalKeyHandler) {
            window.removeEventListener('keydown', window._agencyGlobalKeyHandler, true);
        }

        window._agencyGlobalKeyHandler = function (e) {
            if ((e.ctrlKey || e.metaKey) && (e.key === 'k' || e.key === 'K')) {
                e.preventDefault();
                var searchInput = document.getElementById('apple-spotlight-input');
                if (searchInput) {
                    searchInput.focus();
                    searchInput.select();
                }
                if (dotNetHelper) {
                    dotNetHelper.invokeMethodAsync('HandleSpotlightShortcut');
                }
            } else if (e.key === 'Escape') {
                if (dotNetHelper) {
                    dotNetHelper.invokeMethodAsync('HandleEscapeShortcut');
                }
            }
        };

        window.addEventListener('keydown', window._agencyGlobalKeyHandler, true);
    },

    removeGlobalShortcuts: function () {
        if (window._agencyGlobalKeyHandler) {
            window.removeEventListener('keydown', window._agencyGlobalKeyHandler, true);
            window._agencyGlobalKeyHandler = null;
        }
    },

    setupLockInput: function (dotNetHelper) {
        var focusInput = function () {
            try {
                window.focus();
                if (document.body) document.body.focus();
                var input = document.getElementById('agency-master-pin-input');
                if (input) {
                    input.focus();
                }
            } catch (e) { }
        };

        focusInput();
        if (window._lockFocusTimers) {
            window._lockFocusTimers.forEach(clearTimeout);
        }
        window._lockFocusTimers = [50, 150, 300, 600, 1000].map(function (t) {
            return setTimeout(focusInput, t);
        });

        if (window._lockDocClickHandler) {
            document.removeEventListener('click', window._lockDocClickHandler, true);
        }
        window._lockDocClickHandler = function (e) {
            if (!document.getElementById('agency-master-pin-input')) {
                return;
            }
            if (!e.target || !e.target.closest('button, input, label, select, textarea, a')) {
                focusInput();
            }
        };
        document.addEventListener('click', window._lockDocClickHandler, true);

        if (window._agencyLockHandler) {
            window.removeEventListener('keydown', window._agencyLockHandler, true);
        }

        window._agencyLockHandler = function (e) {
            var pinInput = document.getElementById('agency-master-pin-input');
            if (!pinInput) {
                return;
            }
            var active = document.activeElement;
            if (active && active !== document.body && active.id !== 'agency-master-pin-input' &&
                typeof active.matches === 'function' && active.matches('input, textarea, select')) {
                return;
            }
            var digit = null;
            if (e.key >= '0' && e.key <= '9') {
                digit = e.key;
            } else if (e.key >= '٠' && e.key <= '٩') {
                digit = String(e.key.charCodeAt(0) - 1632);
            } else if (e.key >= '۰' && e.key <= '۹') {
                digit = String(e.key.charCodeAt(0) - 1776);
            } else if (e.code && e.code.startsWith('Numpad') && e.code.length === 7) {
                digit = e.code.replace('Numpad', '');
            }

            if (digit !== null) {
                e.preventDefault();
                e.stopPropagation();
                dotNetHelper.invokeMethodAsync('HandleKeyInput', digit);
            } else if (e.key === 'Backspace') {
                e.preventDefault();
                e.stopPropagation();
                dotNetHelper.invokeMethodAsync('HandleBackspace');
            } else if (e.key === 'Escape' || e.key === 'Delete') {
                e.preventDefault();
                e.stopPropagation();
                dotNetHelper.invokeMethodAsync('HandleClear');
            } else if (e.key === 'Enter') {
                e.preventDefault();
                e.stopPropagation();
                dotNetHelper.invokeMethodAsync('HandleSubmit');
            }
        };

        window.addEventListener('keydown', window._agencyLockHandler, true);
    },

    removeLockInput: function () {
        if (window._lockFocusTimers) {
            window._lockFocusTimers.forEach(clearTimeout);
            window._lockFocusTimers = [];
        }
        if (window._agencyLockHandler) {
            window.removeEventListener('keydown', window._agencyLockHandler, true);
            window._agencyLockHandler = null;
        }
        if (window._lockDocClickHandler) {
            document.removeEventListener('click', window._lockDocClickHandler, true);
            window._lockDocClickHandler = null;
        }
    },

    downloadFileFromBytes: function (fileName, mimeType, base64Data) {
        try {
            var binaryString = atob(base64Data);
            var len = binaryString.length;
            var bytes = new Uint8Array(len);
            for (var i = 0; i < len; i++) {
                bytes[i] = binaryString.charCodeAt(i);
            }
            var blob = new Blob([bytes], { type: mimeType || 'application/octet-stream' });
            var url = URL.createObjectURL(blob);
            var link = document.createElement('a');
            link.href = url;
            link.download = fileName;
            document.body.appendChild(link);
            link.click();
            document.body.removeChild(link);
            setTimeout(function () { URL.revokeObjectURL(url); }, 1000);
            return true;
        } catch (e) {
            console.error('Download failed:', e);
            return false;
        }
    },

    createBlobUrlFromBase64: function (mimeType, base64Data) {
        try {
            var binaryString = atob(base64Data);
            var len = binaryString.length;
            var bytes = new Uint8Array(len);
            for (var i = 0; i < len; i++) {
                bytes[i] = binaryString.charCodeAt(i);
            }
            var blob = new Blob([bytes], { type: mimeType || 'application/pdf' });
            return URL.createObjectURL(blob);
        } catch (e) {
            console.error('Blob preview failed:', e);
            return '';
        }
    },

    revokeBlobUrl: function (url) {
        try {
            if (url && typeof url === 'string' && url.indexOf('blob:') === 0) {
                URL.revokeObjectURL(url);
            }
        } catch (e) { }
    },

    printPdfFromBase64: function (mimeType, base64Data) {
        try {
            var url = this.createBlobUrlFromBase64(mimeType || 'application/pdf', base64Data);
            if (!url) return false;
            var frame = document.createElement('iframe');
            frame.style.position = 'fixed';
            frame.style.right = '0';
            frame.style.bottom = '0';
            frame.style.width = '0';
            frame.style.height = '0';
            frame.style.border = '0';
            frame.src = url;
            frame.onload = function () {
                try {
                    frame.contentWindow.focus();
                    frame.contentWindow.print();
                } catch (err) { console.error(err); }
                setTimeout(function () {
                    try { document.body.removeChild(frame); } catch (e2) { }
                    try { URL.revokeObjectURL(url); } catch (e3) { }
                }, 45000);
            };
            document.body.appendChild(frame);
            return true;
        } catch (e) {
            console.error('Print PDF failed:', e);
            return false;
        }
    },

    setupIdleAutoLock: function (dotNetHelper, minutes) {
        this.removeIdleAutoLock();
        if (!dotNetHelper || !minutes || minutes <= 0) return;

        var timeoutMs = minutes * 60 * 1000;
        var lastPing = 0;

        var resetTimer = function () {
            var now = Date.now();
            if (window._idleTimerId && (now - lastPing) < 1000) return;
            lastPing = now;
            if (window._idleTimerId) clearTimeout(window._idleTimerId);
            window._idleTimerId = setTimeout(function () {
                try {
                    dotNetHelper.invokeMethodAsync('HandleIdleAutoLock');
                } catch (e) { }
            }, timeoutMs);
        };

        window._idleActivityHandler = resetTimer;
        ['mousemove', 'keydown', 'pointerdown', 'scroll', 'touchstart'].forEach(function (evt) {
            window.addEventListener(evt, window._idleActivityHandler, { passive: true, capture: true });
        });
        resetTimer();
    },

    removeIdleAutoLock: function () {
        if (window._idleTimerId) {
            clearTimeout(window._idleTimerId);
            window._idleTimerId = null;
        }
        if (window._idleActivityHandler) {
            ['mousemove', 'keydown', 'pointerdown', 'scroll', 'touchstart'].forEach(function (evt) {
                window.removeEventListener(evt, window._idleActivityHandler, true);
            });
            window._idleActivityHandler = null;
        }
    }
};

// محرك زيد السحري: مؤشر افتراضي متوهج + كتابة حية + صوت كيبورد عبر Web Audio API + لصق الصور
window.zaidMagic = {
    _audioCtx: null,
    _muted: false,
    _cancelled: false,
    _activeTarget: null,
    _pasteHandler: null,
    _pasteElement: null,

    setSoundMuted: function (muted) {
        this._muted = !!muted;
    },

    setCancelled: function (cancelled) {
        this._cancelled = !!cancelled;
        if (this._cancelled) {
            this.hideCursor();
        }
    },

    _ensureAudio: function () {
        try {
            var Ctx = window.AudioContext || window.webkitAudioContext;
            if (!Ctx) return null;
            if (!this._audioCtx) {
                this._audioCtx = new Ctx();
            }
            if (this._audioCtx.state === 'suspended') {
                this._audioCtx.resume();
            }
            return this._audioCtx;
        } catch (e) {
            return null;
        }
    },

    playKeyClick: function () {
        if (this._muted) return;
        var ctx = this._ensureAudio();
        if (!ctx) return;
        try {
            // صوت كيبورد ميكانيكي دافئ واحترافي (zaidThock - Creamy Tactile Switch)
            var now = ctx.currentTime;
            var jitter = 0.93 + Math.random() * 0.14;

            // 1. نغمة الهبوط العميقة الناعمة (Bottom-out thock بدون حدة رقمية)
            var bodyOsc = ctx.createOscillator();
            var bodyGain = ctx.createGain();
            bodyOsc.type = 'sine';
            bodyOsc.frequency.setValueAtTime(142 * jitter, now);
            bodyOsc.frequency.exponentialRampToValueAtTime(52, now + 0.036);
            bodyGain.gain.setValueAtTime(0.001, now);
            bodyGain.gain.linearRampToValueAtTime(0.085, now + 0.003);
            bodyGain.gain.exponentialRampToValueAtTime(0.0008, now + 0.044);
            bodyOsc.connect(bodyGain);
            bodyGain.connect(ctx.destination);
            bodyOsc.start(now);
            bodyOsc.stop(now + 0.048);

            // 2. لمسة جسم المفتاح الخشبية الدافئة (PBT Keycap lowpass thock)
            var bufLen = Math.floor(ctx.sampleRate * 0.028);
            var noiseBuf = ctx.createBuffer(1, bufLen, ctx.sampleRate);
            var data = noiseBuf.getChannelData(0);
            for (var i = 0; i < bufLen; i++) {
                data[i] = (Math.random() * 2 - 1) * Math.pow(1 - i / bufLen, 1.8);
            }
            var noise = ctx.createBufferSource();
            noise.buffer = noiseBuf;
            var lowFilter = ctx.createBiquadFilter();
            lowFilter.type = 'lowpass';
            lowFilter.frequency.value = 1180 * jitter;
            var warmFilter = ctx.createBiquadFilter();
            warmFilter.type = 'bandpass';
            warmFilter.frequency.value = 690 * jitter;
            warmFilter.Q.value = 0.95;
            var nGain = ctx.createGain();
            nGain.gain.setValueAtTime(0.048, now);
            nGain.gain.exponentialRampToValueAtTime(0.0008, now + 0.03);
            noise.connect(lowFilter);
            lowFilter.connect(warmFilter);
            warmFilter.connect(nGain);
            nGain.connect(ctx.destination);
            noise.start(now);
        } catch (e) { }
    },

    playMouseClick: function () {
        if (this._muted) return;
        var ctx = this._ensureAudio();
        if (!ctx) return;
        try {
            var now = ctx.currentTime;
            var osc = ctx.createOscillator();
            var gain = ctx.createGain();
            osc.type = 'sine';
            osc.frequency.setValueAtTime(290, now);
            osc.frequency.exponentialRampToValueAtTime(92, now + 0.032);
            gain.gain.setValueAtTime(0.001, now);
            gain.gain.linearRampToValueAtTime(0.065, now + 0.002);
            gain.gain.exponentialRampToValueAtTime(0.0008, now + 0.038);
            osc.connect(gain);
            gain.connect(ctx.destination);
            osc.start(now);
            osc.stop(now + 0.04);
        } catch (e) { }
    },

    playSuccessChime: function () {
        if (this._muted) return;
        var ctx = this._ensureAudio();
        if (!ctx) return;
        try {
            var notes = [523.25, 659.25, 783.99];
            notes.forEach(function (freq, idx) {
                var start = ctx.currentTime + idx * 0.085;
                var osc = ctx.createOscillator();
                var gain = ctx.createGain();
                osc.type = 'sine';
                osc.frequency.setValueAtTime(freq, start);
                gain.gain.setValueAtTime(0.001, start);
                gain.gain.linearRampToValueAtTime(0.045, start + 0.012);
                gain.gain.exponentialRampToValueAtTime(0.0008, start + 0.25);
                osc.connect(gain);
                gain.connect(ctx.destination);
                osc.start(start);
                osc.stop(start + 0.27);
            });
        } catch (e) { }
    },

    _ensureCursor: function () {
        var el = document.getElementById('zaid-virtual-cursor');
        if (el) return el;
        el = document.createElement('div');
        el.id = 'zaid-virtual-cursor';
        el.className = 'zaid-virtual-cursor';
        el.innerHTML =
            '<svg class="zaid-cursor-svg" width="26" height="26" viewBox="0 0 28 28" fill="none">' +
            '  <path d="M5 3L22 12.5L13.8 15.2L10.8 23.5L5 3Z" fill="url(#zaidGrad)" stroke="#FFFFFF" stroke-width="2" stroke-linejoin="round"/>' +
            '  <defs><linearGradient id="zaidGrad" x1="5" y1="3" x2="22" y2="23" gradientUnits="userSpaceOnUse">' +
            '    <stop stop-color="#2563EB"/><stop offset="1" stop-color="#7C3AED"/>' +
            '  </linearGradient></defs>' +
            '</svg>' +
            '<span class="zaid-cursor-pill"><span class="zaid-cursor-spark">✦</span><span id="zaid-cursor-label">زيد يشتغل...</span></span>';
        el.style.left = Math.max(40, window.innerWidth * 0.45) + 'px';
        el.style.top = Math.max(40, window.innerHeight * 0.72) + 'px';
        document.body.appendChild(el);
        return el;
    },

    _clearHighlight: function () {
        if (this._activeTarget) {
            try { this._activeTarget.classList.remove('zaid-magic-highlight', 'zaid-typing-active'); } catch (e) { }
            this._activeTarget = null;
        }
    },

    hideCursor: function () {
        this._clearHighlight();
        var el = document.getElementById('zaid-virtual-cursor');
        if (el) {
            el.classList.remove('visible');
        }
    },

    _spawnRipple: function (x, y, variant) {
        try {
            var r = document.createElement('div');
            r.className = 'zaid-click-ripple ' + (variant || '');
            r.style.left = x + 'px';
            r.style.top = y + 'px';
            document.body.appendChild(r);
            setTimeout(function () {
                if (r.parentNode) r.parentNode.removeChild(r);
            }, 560);
        } catch (e) { }
    },

    waitForElement: async function (selector, timeoutMs) {
        if (!selector || this._cancelled) return null;
        var limit = Math.max(200, timeoutMs || 2600);
        var started = Date.now();
        while (!this._cancelled) {
            var el = document.querySelector(selector);
            if (el) {
                var r = el.getBoundingClientRect();
                if (el.offsetParent !== null || (r && (r.width > 0 || r.height > 0))) {
                    return el;
                }
            }
            if (Date.now() - started >= limit) {
                return document.querySelector(selector);
            }
            await new Promise(function (res) { setTimeout(res, 60); });
        }
        return null;
    },

    moveToElement: async function (selector, labelText, durationMs) {
        if (this._cancelled) return false;
        var target = await this.waitForElement(selector, 2600);
        if (!target || this._cancelled) return false;

        try {
            target.scrollIntoView({ behavior: 'smooth', block: 'center', inline: 'nearest' });
        } catch (e) { }
        await new Promise(function (res) { setTimeout(res, 140); });
        if (this._cancelled) return false;

        var rect = target.getBoundingClientRect();
        var x = Math.round(rect.left + Math.min(rect.width * 0.5, 110));
        var y = Math.round(rect.top + rect.height * 0.55);

        var cursor = this._ensureCursor();
        var lbl = document.getElementById('zaid-cursor-label');
        if (lbl) lbl.textContent = labelText || 'زيد';

        var glideMs = durationMs || 640;
        cursor.style.transitionDuration = glideMs + 'ms';
        cursor.classList.add('visible');
        cursor.style.left = x + 'px';
        cursor.style.top = y + 'px';

        this._clearHighlight();
        this._activeTarget = target;
        target.classList.add('zaid-magic-highlight');

        await new Promise(function (res) { setTimeout(res, glideMs); });
        return !this._cancelled;
    },

    clickElement: async function (selector, labelText, clickActualDom) {
        var moved = await this.moveToElement(selector, labelText, 620);
        if (!moved) return false;
        var target = document.querySelector(selector);
        if (!target) return false;

        var rect = target.getBoundingClientRect();
        var x = Math.round(rect.left + Math.min(rect.width * 0.5, 110));
        var y = Math.round(rect.top + rect.height * 0.55);

        this._spawnRipple(x, y);
        this.playMouseClick();
        if (clickActualDom !== false && typeof target.click === 'function') {
            target.click();
        }
        await new Promise(function (res) { setTimeout(res, 360); });
        return true;
    },

    typeIntoField: async function (selector, labelText, textValue) {
        var moved = await this.moveToElement(selector, labelText, 540);
        if (!moved) return false;
        var el = document.querySelector(selector);
        if (!el) return false;

        el.classList.add('zaid-typing-active');
        try { el.focus(); } catch (e) { }

        var str = String(textValue || '');
        if (!str) {
            el.classList.remove('zaid-typing-active');
            return true;
        }

        var isLiveSearch = el.hasAttribute('data-zaid-search');
        var step = str.length > 42 ? 2 : 1;
        var delay = 52;

        el.value = '';
        if (isLiveSearch) {
            try { el.dispatchEvent(new Event('input', { bubbles: true })); } catch (e) { }
        }
        for (var i = step; i <= str.length + step; i += step) {
            if (this._cancelled) return false;
            var slice = str.slice(0, Math.min(i, str.length));
            el.value = slice;
            if (isLiveSearch) {
                try { el.dispatchEvent(new Event('input', { bubbles: true })); } catch (e) { }
            }
            this.playKeyClick();
            if (slice.length >= str.length) break;
            await new Promise(function (res) { setTimeout(res, delay); });
        }
        el.value = str;
        if (isLiveSearch) {
            try { el.dispatchEvent(new Event('input', { bubbles: true })); } catch (e) { }
        }
        await new Promise(function (res) { setTimeout(res, 190); });
        el.classList.remove('zaid-typing-active');
        return true;
    },

    flashSavedAndClose: async function (submitSelector, closeSelector, labelText) {
        if (submitSelector) {
            var moved = await this.moveToElement(submitSelector, labelText || 'حفظ النتيجة', 560);
            if (moved) {
                var btn = document.querySelector(submitSelector);
                if (btn) {
                    var r = btn.getBoundingClientRect();
                    this._spawnRipple(Math.round(r.left + r.width / 2), Math.round(r.top + r.height / 2), 'success');
                    btn.classList.add('zaid-save-success-flash');
                    this.playSuccessChime();
                    await new Promise(function (res) { setTimeout(res, 640); });
                    btn.classList.remove('zaid-save-success-flash');
                }
            }
        } else {
            this.playSuccessChime();
        }

        if (closeSelector) {
            var closeBtn = document.querySelector(closeSelector);
            if (closeBtn && typeof closeBtn.click === 'function') {
                closeBtn.click();
            }
        }
        await new Promise(function (res) { setTimeout(res, 320); });
        this.hideCursor();
        return true;
    },

    scrollToBottom: function (elementId) {
        try {
            var el = document.getElementById(elementId);
            if (el) {
                el.scrollTo({ top: el.scrollHeight, behavior: 'smooth' });
            }
        } catch (e) { }
    },

    attachPasteImageHandler: function (elementId, dotNetHelper) {
        this.detachPasteImageHandler();
        var el = document.getElementById(elementId);
        if (!el || !dotNetHelper) return;
        this._pasteElement = el;
        this._pasteHandler = function (e) {
            if (!e.clipboardData || !e.clipboardData.items) return;
            var items = e.clipboardData.items;
            var allowedImageMimes = { 'image/png': 'png', 'image/jpeg': 'jpg', 'image/webp': 'webp', 'image/gif': 'gif' };
            var maxPasteBytes = 5 * 1024 * 1024;
            for (var i = 0; i < items.length; i++) {
                var item = items[i];
                if (item.type && allowedImageMimes[item.type]) {
                    e.preventDefault();
                    var blob = item.getAsFile();
                    if (!blob || blob.size > maxPasteBytes) continue;
                    var reader = new FileReader();
                    (function (mime, safeExt) {
                        reader.onload = function () {
                            try {
                                var res = String(reader.result || '');
                                var commaIdx = res.indexOf(',');
                                var b64 = commaIdx >= 0 ? res.slice(commaIdx + 1) : res;
                                dotNetHelper.invokeMethodAsync('HandlePastedImage', 'clipboard_' + Date.now() + '.' + safeExt, mime, b64);
                            } catch (err) { }
                        };
                    })(item.type, allowedImageMimes[item.type]);
                    reader.readAsDataURL(blob);
                }
            }
        };
        el.addEventListener('paste', this._pasteHandler);
    },

    detachPasteImageHandler: function () {
        if (this._pasteElement && this._pasteHandler) {
            try { this._pasteElement.removeEventListener('paste', this._pasteHandler); } catch (e) { }
        }
        this._pasteElement = null;
        this._pasteHandler = null;
    },

    autoResizeTextarea: function (elementId, maxHeight) {
        try {
            var el = document.getElementById(elementId);
            if (!el) return;
            el.style.height = 'auto';
            var limit = maxHeight || 168;
            el.style.height = Math.min(Math.max(42, el.scrollHeight), limit) + 'px';
        } catch (e) { }
    },

    resetTextareaHeight: function (elementId) {
        try {
            var el = document.getElementById(elementId);
            if (el) el.style.height = '42px';
        } catch (e) { }
    },

    toggleDictation: function (dotNetHelper) {
        try {
            var SpeechRec = window.SpeechRecognition || window.webkitSpeechRecognition;
            if (!SpeechRec) {
                return false;
            }
            if (this._recognition && this._isListening) {
                try { this._recognition.stop(); } catch (e) { }
                return true;
            }
            var self = this;
            var rec = new SpeechRec();
            rec.lang = 'ar-PS';
            rec.interimResults = false;
            rec.maxAlternatives = 1;
            rec.onresult = function (evt) {
                try {
                    var transcript = evt.results[0][0].transcript || '';
                    if (transcript && dotNetHelper) {
                        dotNetHelper.invokeMethodAsync('HandleDictatedText', transcript);
                    }
                } catch (err) { }
            };
            rec.onend = function () {
                self._isListening = false;
                if (dotNetHelper) {
                    try { dotNetHelper.invokeMethodAsync('HandleDictationStopped'); } catch (err) { }
                }
            };
            rec.onerror = function () {
                self._isListening = false;
                if (dotNetHelper) {
                    try { dotNetHelper.invokeMethodAsync('HandleDictationStopped'); } catch (err) { }
                }
            };
            this._recognition = rec;
            this._isListening = true;
            rec.start();
            return true;
        } catch (e) {
            return false;
        }
    },

    compressImagePreview: function (dataUrl, maxDim, quality) {
        return new Promise(function (resolve) {
            try {
                if (!dataUrl || typeof dataUrl !== 'string' || !dataUrl.startsWith('data:image/')) {
                    resolve(null);
                    return;
                }
                if (dataUrl.startsWith('data:image/svg')) {
                    resolve(null);
                    return;
                }
                var limit = Math.max(240, maxDim || 760);
                var q = typeof quality === 'number' ? quality : 0.82;
                var img = new Image();
                img.onload = function () {
                    try {
                        var w = img.naturalWidth || img.width || limit;
                        var h = img.naturalHeight || img.height || limit;
                        var scale = Math.min(1, limit / Math.max(w, h));
                        var cw = Math.max(1, Math.round(w * scale));
                        var ch = Math.max(1, Math.round(h * scale));
                        var canvas = document.createElement('canvas');
                        canvas.width = cw;
                        canvas.height = ch;
                        var ctx = canvas.getContext('2d');
                        if (!ctx) { resolve(null); return; }
                        ctx.fillStyle = '#FFFFFF';
                        ctx.fillRect(0, 0, cw, ch);
                        ctx.drawImage(img, 0, 0, cw, ch);
                        var out = canvas.toDataURL('image/jpeg', q);
                        resolve(out && out.length <= 400000 ? out : canvas.toDataURL('image/jpeg', 0.65));
                    } catch (e) {
                        resolve(null);
                    }
                };
                img.onerror = function () { resolve(null); };
                img.src = dataUrl;
            } catch (e) {
                resolve(null);
            }
        });
    }
};

window.agencyChatMedia = {
    _recorder: null,
    _stream: null,
    _chunks: [],

    startVoiceRecording: async function () {
        try {
            if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia || typeof MediaRecorder === 'undefined') {
                return false;
            }
            this.cancelVoiceRecording();
            var stream = await navigator.mediaDevices.getUserMedia({ audio: true });
            var mime = MediaRecorder.isTypeSupported('audio/webm;codecs=opus')
                ? 'audio/webm;codecs=opus'
                : (MediaRecorder.isTypeSupported('audio/webm') ? 'audio/webm' : '');
            var rec = mime ? new MediaRecorder(stream, { mimeType: mime }) : new MediaRecorder(stream);
            this._stream = stream;
            this._recorder = rec;
            this._chunks = [];
            var self = this;
            rec.ondataavailable = function (e) {
                if (e.data && e.data.size > 0) self._chunks.push(e.data);
            };
            rec.start();
            return true;
        } catch (e) {
            this.cancelVoiceRecording();
            return false;
        }
    },

    stopVoiceRecording: function () {
        var self = this;
        return new Promise(function (resolve) {
            if (!self._recorder) {
                resolve(null);
                return;
            }
            var rec = self._recorder;
            var stream = self._stream;
            rec.onstop = function () {
                try {
                    if (stream) stream.getTracks().forEach(function (t) { t.stop(); });
                    var mime = rec.mimeType || 'audio/webm';
                    var blob = new Blob(self._chunks, { type: mime });
                    self._recorder = null;
                    self._stream = null;
                    self._chunks = [];
                    if (!blob || blob.size === 0) {
                        resolve(null);
                        return;
                    }
                    var reader = new FileReader();
                    reader.onloadend = function () {
                        var dataUrl = String(reader.result || '');
                        var comma = dataUrl.indexOf(',');
                        resolve({
                            base64: comma >= 0 ? dataUrl.slice(comma + 1) : dataUrl,
                            contentType: mime.split(';')[0] || 'audio/webm'
                        });
                    };
                    reader.onerror = function () { resolve(null); };
                    reader.readAsDataURL(blob);
                } catch (e) {
                    resolve(null);
                }
            };
            try { rec.stop(); } catch (e) { resolve(null); }
        });
    },

    cancelVoiceRecording: function () {
        try {
            if (this._recorder && this._recorder.state !== 'inactive') {
                this._recorder.onstop = null;
                this._recorder.stop();
            }
        } catch (e) { }
        try {
            if (this._stream) {
                this._stream.getTracks().forEach(function (t) { t.stop(); });
            }
        } catch (e) { }
        this._recorder = null;
        this._stream = null;
        this._chunks = [];
    }
};
