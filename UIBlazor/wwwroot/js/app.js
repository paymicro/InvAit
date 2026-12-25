// Функция для установки .NET обработчика UIBlazor
window.setVsBridgeHandler = function (dotNetRef) {
    window.vsBridgeHandler = dotNetRef;
    console.log('Visual Studio bridge handler initialized');
    return "OK";
};

const isVSCode = window.parent !== window;

// Sonar S2819 wants a verified origin on the VS Code bridge below. It cannot have one: the
// parent runs on `vscode-webview://<uuid>`, an OPAQUE origin that serialises to "null".
// `new URL('null')` throws, so there is no targetOrigin to pass but '*'; and every opaque
// sender reports "null", so an event.origin check would accept any sandboxed frame while
// rejecting the real parent. The channel is authenticated by payload shape instead
// (`source === 'vscode-parent'` + known `type`), and its trust boundary is the extension host
// that created this frame. WebView2 (`window.chrome.webview`) needs none of this — it is a
// host-object bridge, not a cross-origin channel.

// Глобальный флаг для C# (Blazor JS interop может не сохранять `this` при вызове методов объекта,
// поэтому используем простую глобальную функцию вместо метода на объекте)
window.isVsCodeEnv = function () {
    console.log('[InvAit] isVsCodeEnv check, isVSCode =', isVSCode);
    return isVSCode;
};

// VSCode localStorage proxy — must run BEFORE Blazor initializes
if (isVSCode) {
    // Initial storage injected by the static server into index.html
    var initialStorage = window.__vscodeInitialStorage__
        ? JSON.parse(window.__vscodeInitialStorage__)
        : {};

    // In-memory cache backed by globalState via postMessage
    var storageCache = initialStorage;

    // Persist a key to VSCode globalState asynchronously.
    // '*' is forced by the opaque parent origin — see the block above `isVSCode`.
    function persistSet(key, value) {
        window.parent.postMessage({
            target: 'vscode-webview',
            packet: {
                command: 'StorageSet',
                payload: { key: key, value: String(value) }
            }
        }, '*');
    }
    function persistRemove(key) {
        window.parent.postMessage({
            target: 'vscode-webview',
            packet: {
                command: 'StorageRemove',
                payload: { key: key }
            }
        }, '*');
    }

    // Use a real JS Proxy so Object.keys(localStorage) returns storage keys,
    // not method names. This is needed because LocalStorageService.cs calls
    // eval("Object.keys(localStorage)") to enumerate keys.
    var storageProxy = new Proxy({}, {
        get: function(_target, prop) {
            if (prop === 'getItem')
                return function(key) { return storageCache[key] !== undefined ? storageCache[key] : null; };
            if (prop === 'setItem')
                return function(key, value) { storageCache[key] = String(value); persistSet(key, value); };
            if (prop === 'removeItem')
                return function(key) { delete storageCache[key]; persistRemove(key); };
            if (prop === 'key')
                return function(index) { var ks = Object.keys(storageCache); return ks[index] || null; };
            if (prop === 'clear')
                return function() { var ks = Object.keys(storageCache); for (var i = 0; i < ks.length; i++) { delete storageCache[ks[i]]; persistRemove(ks[i]); } };
            if (prop === 'length')
                return Object.keys(storageCache).length;
            // Direct property access (e.g. localStorage['mykey'])
            if (typeof prop === 'string' && prop in storageCache)
                return storageCache[prop];
            return undefined;
        },
        ownKeys: function() {
            return Object.keys(storageCache);
        },
        getOwnPropertyDescriptor: function(_target, prop) {
            if (typeof prop === 'string' && prop in storageCache) {
                return { enumerable: true, configurable: true, writable: true, value: storageCache[prop] };
            }
            return undefined;
        }
    });

    // Replace localStorage with our proxy
    Object.defineProperty(window, 'localStorage', {
        value: storageProxy,
        writable: false,
        configurable: true
    });
}

// ОТПРАВКА: UIBlazor -> Бэкенд
window.postVsMessage = msg => {
    if (window.external && typeof window.external.sendMessage === 'function') {
        // Код для Standalone PhonioApp - принимает только сериализованные строки
        window.external.sendMessage(JSON.stringify(msg));
        if (msg.action != 'log_error')
            console.log("=> ", msg);
        return "OK";
    } else if (window.chrome?.webview) {
        // Код для Visual Studio 2026
        window.chrome.webview.postMessage(msg);
        if (msg.action != 'log_error')
            console.log("=> ", msg);
        return "OK";
    } else if (isVSCode) {
        // Код для VS Code (отправляем родителю iframe). '*' is forced by the opaque parent
        // origin — see the block above `isVSCode`.
        window.parent.postMessage({ target: 'vscode-webview', packet: msg }, '*');
        console.log("VSCode => ", msg);
        return "OK";
    } else {
        console.warn("API связи не обнаружено. Сообщение не отправлено:", msg);
        return "FAIL";
    }
};

// ПРИЕМ: Бэкенд -> UIBlazor
// Универсальный обработчик входящих сообщений
function handleIncomingMessage(data) {
    if (!window.vsBridgeHandler) {
        console.error('Visual Studio bridge handler is not initialized');
        return;
    }

    switch (data.type) {
        case 'VsResponse':
            console.log("<<< ", data.payload);
            window.vsBridgeHandler.invokeMethodAsync('HandleVsResponse', data.payload)
                .catch(err => console.error('Error invoking HandleVsResponse:', err));
            break;
        case 'VsMessage':
            window.vsBridgeHandler.invokeMethodAsync('HandleVsMessage', data.payload)
                .catch(err => console.error('Error invoking HandleVsMessage:', err));
            break;
        default:
            console.warn("Неизвестный тип сообщения:", data.type);
    }
}

// Подписываемся на события в зависимости от среды
if (window.external && typeof window.external.sendMessage === 'function') {
    // Для Standalone PhonioApp - отправляет сериализованные строки
    window.external.receiveMessage(function (msg) {
        handleIncomingMessage(JSON.parse(msg))
    });
} else if (window.chrome && window.chrome.webview) {
    // Для Visual Studio
    window.chrome.webview.addEventListener('message', ({ data }) => handleIncomingMessage(data));
} else if (isVSCode) {
    // Для VS Code (слушаем сообщения, пришедшие в iframe)
    // No event.origin check on purpose: the parent's origin is opaque ("null"), so the check
    // would either accept every sandboxed frame or reject the real parent — see the block above
    // `isVSCode`. The `source` marker below is the actual discriminator.
    window.addEventListener('message', (event) => {
        // Проверяем, что сообщение пришло от бэкенда VS Code
        if (event.data && event.data.source === 'vscode-parent') {
            const msgType = event.data.message?.type;
            // VsStreamingPacket и StorageKeys обрабатываются отдельными слушателями
            if (msgType === 'VsStreamingPacket' || msgType === 'StorageKeys') return;
            handleIncomingMessage(event.data.message);
        }
    });
} else {
    console.warn("Приложение запущено вне сред Visual Studio");
}

//определение темы
const isDarkMode = window.matchMedia('(prefers-color-scheme: dark)').matches;

// The archive plaque of the history window inserts earlier messages ABOVE the viewport.
// `.rz-chat-message` sets `overflow-anchor: none` (scroll anchoring off), so the browser will not
// compensate for us: capture the scroll height before the reveal and add the difference after it.
function findChatScroller() {
    const anchor = document.querySelector('.anchor');
    let el = anchor ? anchor.parentElement : document.querySelector('.rz-chat-messages');

    while (el && el !== document.body) {
        const overflowY = getComputedStyle(el).overflowY;
        if ((overflowY === 'auto' || overflowY === 'scroll') && el.scrollHeight > el.clientHeight) {
            return el;
        }
        el = el.parentElement;
    }

    return document.querySelector('.rz-chat-messages');
}

window.captureChatScrollHeight = function () {
    const el = findChatScroller();
    return el ? el.scrollHeight : 0;
};

window.restoreChatScrollHeight = function (previousHeight) {
    const el = findChatScroller();
    if (!el || !previousHeight) return;

    const delta = el.scrollHeight - previousHeight;
    if (delta > 0) {
        el.scrollTop += delta;
    }
};

// ── Auto-scroll on first overflow ───────────────────────────────────────────
// `.rz-chat-message` opts out of native scroll anchoring (overflow-anchor: none), so a growing
// transcript never pulls the viewport down by itself: the `.anchor` row only keeps the view pinned
// once it is ALREADY inside the viewport. The first long answer therefore pushes its own tail below
// the fold and the user loses the live output.
//
// This watcher makes ONE hop, at the moment the transcript becomes scrollable, and then leaves the
// viewport alone - scrolling on every growth would fight a user who is reading the middle of the
// history. After the hop the native anchor takes over.
//
// The observation is scoped to the transcript element, not to document.body: the callback fires per
// streamed token, and a body-wide characterData observer would walk the whole page on every delta.
// Checks are coalesced through requestAnimationFrame because reading scrollHeight forces a layout.
let chatOverflowWatch = null;

function chatHasOverflow(el) {
    // 1px tolerance: sub-pixel rounding otherwise makes the state flicker at the boundary.
    return el.scrollHeight > el.clientHeight + 1;
}

window.watchChatOverflow = function (enabled) {
    window.stopChatOverflowWatch();

    const state = {
        enabled: enabled === true,
        hasScroll: /** @type {boolean | null} */ (null),
        frame: 0,
        observed: /** @type {Element | null} */ (null),
        resizeObserver: null,
        mutationObserver: null
    };

    const update = () => {
        state.frame = 0;

        const el = findChatScroller();
        if (!el) return;

        // The transcript element survives session switches, but a re-created one must be
        // re-observed: a detached node reports no mutations at all.
        if (state.observed !== el) {
            state.observed = el;
            state.mutationObserver.disconnect();
            state.mutationObserver.observe(el, { childList: true, subtree: true, characterData: true });
            if (state.resizeObserver) {
                state.resizeObserver.disconnect();
                state.resizeObserver.observe(el);
            }
        }

        const hasScroll = chatHasOverflow(el);

        // Only the TRANSITION matters. The first measurement (hasScroll === null) counts as one:
        // a session loaded with a long history is already scrollable when the watcher starts.
        if (hasScroll === state.hasScroll) return;
        state.hasScroll = hasScroll;

        if (!hasScroll || !state.enabled) return;

        el.scrollTop = el.scrollHeight;
    };

    const schedule = () => {
        if (state.frame) return;
        state.frame = requestAnimationFrame(update);
    };

    state.mutationObserver = new MutationObserver(schedule);
    if (typeof ResizeObserver !== 'undefined') {
        state.resizeObserver = new ResizeObserver(schedule);
    }

    chatOverflowWatch = state;
    update(); // first measurement, and the initial observe
    return "OK";
};

window.stopChatOverflowWatch = function () {
    const state = chatOverflowWatch;
    if (state)
    {
        chatOverflowWatch = null;
        if (state.frame) cancelAnimationFrame(state.frame);
        state.mutationObserver.disconnect();
        if (state.resizeObserver) state.resizeObserver.disconnect();
    }
};

// скролл к самому низу сообщений
window.scrollToAnchor = function() {
    const anchor = document.querySelector(".anchor");
    if (anchor) {
        // scrollIntoView плавно или мгновенно доведет скролл до низа
        anchor.scrollIntoView({ behavior: 'instant', block: 'end' });
    }
};

// скролл к конкретному сообщению (например, к сводке сжатия: она встаёт в СЕРЕДИНУ истории,
// а не в конец чата — пользователь смотрит вниз и решил бы, что сообщения пропали)
window.scrollToMessage = function(messageId) {
    const el = document.querySelector(`[data-message-id="${messageId}"]`);
    if (!el) return;

    el.scrollIntoView({ behavior: 'smooth', block: 'center' });
    el.classList.add('message-highlight');
    setTimeout(() => el.classList.remove('message-highlight'), 2600);
};

// скролл к инструменту, требующему действия пользователя (апрув или ask_user)
// подсветка цветом + уведомление
window.scrollToToolCall = function(toolCallId) {
    const el = document.querySelector(`[data-toolcall-id="${toolCallId}"]`);
    if (!el) return;

    // Сначала разворачиваем родительский sub-agent блок, если он свёрнут
    const subAgentBlock = el.closest('.subagent-block');
    if (subAgentBlock) {
        const body = subAgentBlock.querySelector('.subagent-body');
        if (!body) {
            // Sub-agent свёрнут — разворачиваем через клик по заголовку
            const header = subAgentBlock.querySelector('.subagent-header');
            if (header) header.click();
        }
    }

    // Небольшая задержка, чтобы DOM успел обновиться после разворачивания
    setTimeout(() => {
        el.scrollIntoView({ behavior: 'smooth', block: 'center' });

        // Подсветка
        el.classList.add('tool-call-highlight');
    }, subAgentBlock ? 150 : 0);
};

// скролл диалога сабагента к последнему сообщению
window.focusSubAgentInput = function(subAgentId) {
    const block = document.querySelector(`[data-subagent-id="${subAgentId}"]`);
    if (!block) return;
    const input = block.querySelector('.subagent-interject-input');
    if (input) {
        input.focus();
    }
};

window.scrollSubAgentToBottom = function(subAgentId) {
    const block = document.querySelector(`[data-subagent-id="${subAgentId}"]`);
    if (!block) return;

    // .subagent-body is the scroll container (has max-height + overflow-y: auto)
    // .subagent-conversation is not a scroll container itself
    const body = block.querySelector('.subagent-body');
    if (body) {
        body.scrollTop = body.scrollHeight;
    }
};

let chatHandler;
window.setChatHandler = function (dotNetRef) {
    chatHandler = dotNetRef;
    return "OK";
};

window.approveTool = function (messageId, callId, approved) {
    if (chatHandler) {
        chatHandler.invokeMethodAsync('HandleToolApproval', messageId, callId, approved);
    }
};

// для Home и End. Приходится их отправлять программно т.к. они перехватываются в VS.
window.handleNavigationKey = function (key, isShift) {
    const el = document.activeElement;
    const isHome = key === 'Home';

    // Если фокус в текстовом поле или контенте
    if (el && (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.isContentEditable)) {
        const text = el.value || el.innerText || '';
        const cursorPos = el.selectionStart;

        // Находим границы текущей строки
        let lineStart, lineEnd;

        if (isHome) {
            // Ищем начало текущей строки (после ближайшего \n слева)
            const lastNewLine = text.lastIndexOf('\n', cursorPos - 1);
            lineStart = lastNewLine === -1 ? 0 : lastNewLine + 1;
        } else {
            // Ищем конец текущей строки (до ближайшего \n справа)
            const nextNewLine = text.indexOf('\n', cursorPos);
            lineEnd = nextNewLine === -1 ? text.length : nextNewLine;
        }

        const targetPos = isHome ? lineStart : lineEnd;

        if (isShift) {
            // Логика выделения (Selection)
            if (isHome) {
                el.setSelectionRange(targetPos, cursorPos, 'backward');
            } else {
                el.setSelectionRange(cursorPos, targetPos, 'forward');
            }
        } else {
            // Просто перенос курсора
            el.setSelectionRange(targetPos, targetPos);
        }
        el.focus();
    } else {
        // Если фокус не в тексте — скроллим страницу
        window.scrollTo({
            top: isHome ? 0 : document.body.scrollHeight,
            behavior: 'smooth'
        });
    }
};

// Module-level variable — НЕ используем `this` т.к. Blazor JS interop
// может вызывать функцию без сохранения this контекста
const _pendingNetworkRequests = new Map();

window.vscodeInterop = {
    sendNetworkRequest: function (requestId, url, method, headers, body, dotNetRef) {
        console.log('[InvAit] sendNetworkRequest:', method, url);
        _pendingNetworkRequests.set(requestId, dotNetRef);

        // '*' is forced by the opaque parent origin — see the block above `isVSCode`.
        window.parent.postMessage({
            target: 'vscode-webview',
            packet: {
                command: 'NetworkProxyRequest',
                payload: { requestId, url, method, headers, body }
            }
        }, '*');
    },

    // Пользователь отменил запрос: C#-мост уже уничтожен, сообщаем расширению
    // прервать соединение (destroy underlying request mid-stream)
    cancelNetworkRequest: function (requestId) {
        console.log('[InvAit] cancelNetworkRequest:', requestId);
        _pendingNetworkRequests.delete(requestId);

        // '*' is forced by the opaque parent origin — see the block above `isVSCode`.
        window.parent.postMessage({
            target: 'vscode-webview',
            packet: {
                command: 'NetworkProxyCancel',
                payload: { requestId }
            }
        }, '*');
    },

    // Обработка разных типов пакетов от VS Code
    handleVsMessage: function (msg) {
        const dotNetRef = _pendingNetworkRequests.get(msg.requestId);
        if (!dotNetRef) return;

        if (msg.type === 'headers') {
            // Response headers travel with the status: the usage strip reads the
            // x-ratelimit-* pair from them (see VscodeResponseBridge.ReceiveHeaders).
            dotNetRef.invokeMethodAsync('ReceiveHeaders', msg.statusCode, msg.statusText || '', msg.headers || null);
        }
        else if (msg.type === 'chunk') {
            dotNetRef.invokeMethodAsync('ReceiveChunk', msg.chunk);
        }
        else if (msg.type === 'end') {
            dotNetRef.invokeMethodAsync('ReceiveEnd', msg.success, msg.error || null);
            _pendingNetworkRequests.delete(msg.requestId);
            // dotNetRef is disposed by C# side in ReceiveEnd to avoid double-dispose
        }
    }
};

// Слушаем сообщения из TS расширения VS Code.
// No event.origin check — opaque parent origin, see the block above `isVSCode`.
window.addEventListener('message', (event) => {
    if (event.data && event.data.source === 'vscode-parent' && event.data.message?.type === 'VsStreamingPacket') {
        window.vscodeInterop.handleVsMessage(event.data.message.payload);
    }
});

// ── Вставка изображений из буфера обмена ────────────────────────────────────
// Реестр живых paste-обработчиков, ключ — сам элемент. Форма `x = x || new WeakMap()`
// переживает повторную загрузку скрипта: повторный `var` не затирает уже собранный
// реестр, и уже подвешенные обработчики не осиротеют.
var imagePasteHandlers = imagePasteHandlers || new WeakMap();

// Подписка поля ввода чата на вставку изображений (вызывается из Blazor при init):
// из clipboardData забираются только файлы-изображения и уходят в C# как data:URL.
// preventDefault вызывается ТОЛЬКО когда найдена хотя бы одна картинка — обычная
// вставка текста работает штатно. Повторный init на тот же элемент игнорируется.
window.initImagePaste = function (dotNetRef, elementId) {
    var el = document.getElementById(elementId);
    if (!el) return;

    // Guard double-init: у одного элемента не больше одного обработчика,
    // сколько бы раз инициализация ни повторилась
    if (imagePasteHandlers.has(el)) return;

    function handler(e) {
        var files = (e.clipboardData && e.clipboardData.files) || [];
        var images = [];
        for (var i = 0; i < files.length; i++) {
            if (files[i].type && files[i].type.indexOf('image/') === 0) images.push(files[i]);
        }
        if (images.length === 0) return;
        e.preventDefault();
        images.forEach(function (file) {
            var reader = new FileReader();
            reader.onload = function () {
                try {
                    // invokeMethodAsync возвращает Promise: отказ (компонент уже уничтожен)
                    // асинхронный, try/catch его не видит — нужен .catch.
                    var p = dotNetRef.invokeMethodAsync('AddImageFromDataUrl', reader.result, file.name || '');
                    if (p && p.catch) p.catch(function (err) { console.error('image paste failed', err); });
                } catch (err) {
                    console.error('image paste failed', err);
                }
            };
            reader.readAsDataURL(file);
        });
    }

    imagePasteHandlers.set(el, handler);
    el.addEventListener('paste', handler);
    return "OK";
};

// Отписка от вставки изображений (вызывается из Blazor при dispose): снимаем
// listener и убираем элемент из реестра, чтобы его можно было инициализировать заново.
window.disposeImagePaste = function (elementId) {
    var el = document.getElementById(elementId);
    if (!el) return;

    var handler = imagePasteHandlers.get(el);
    if (handler) {
        el.removeEventListener('paste', handler);
        imagePasteHandlers.delete(el);
    }
};
