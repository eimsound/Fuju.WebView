// Browser side of Fuju.WebView: an Emscripten JavaScript library linked into dotnet.native.js
// via --js-library (build/Fuju.WebView.targets). Self-contained with no dependency on $FujuWeb.

addToLibrary({
  $FujuWebView__deps: ['$UTF16ToString'],
  $FujuWebView: {
    callbacks: null,
    scratch: 0,
    scratchChars: 0,
    busy: 0,
    queue: [],
    flushScheduled: false,
    views: new Map(),
    messageListenerAttached: false,

    // Callback slots matching BrowserWebView.Callbacks in C#.
    SCRATCH: 0,
    NAV_STARTING: 1,
    NAV_COMPLETED: 2,
    TITLE: 3,
    MESSAGE: 4,
    SCRIPT_RESULT: 5,

    call(slot, ...args) {
      return FujuWebView.callbacks[slot](...args);
    },

    deliver(fn) {
      if (FujuWebView.busy > 0) {
        FujuWebView.queue.push(fn);
        FujuWebView.scheduleFlush();
        return undefined;
      }
      FujuWebView.busy++;
      try {
        return fn();
      } finally {
        FujuWebView.busy--;
        if (FujuWebView.busy === 0 && FujuWebView.queue.length > 0) FujuWebView.scheduleFlush();
      }
    },

    scheduleFlush() {
      if (FujuWebView.flushScheduled) return;
      FujuWebView.flushScheduled = true;
      queueMicrotask(() => {
        FujuWebView.flushScheduled = false;
        while (FujuWebView.queue.length > 0 && FujuWebView.busy === 0) {
          FujuWebView.deliver(FujuWebView.queue.shift());
        }
      });
    },

    guard(fn) {
      FujuWebView.busy++;
      try {
        return fn();
      } finally {
        FujuWebView.busy--;
        if (FujuWebView.busy === 0 && FujuWebView.queue.length > 0) FujuWebView.scheduleFlush();
      }
    },

    text(pointer, length) {
      return length > 0 ? UTF16ToString(pointer, length * 2) : '';
    },

    writeStrings(...strings) {
      let total = 0;
      for (const s of strings) total += s.length;
      if (total > FujuWebView.scratchChars) {
        const pointer = FujuWebView.call(FujuWebView.SCRATCH, total);
        if (!pointer) return false;
        FujuWebView.scratch = pointer;
        FujuWebView.scratchChars = total;
      }
      let index = FujuWebView.scratch >> 1;
      for (const s of strings) {
        for (let i = 0; i < s.length; i++) HEAPU16[index++] = s.charCodeAt(i);
      }
      return true;
    },

    bridgeSource() {
      return '(function(){' +
        'if(window.__fujuBridgeInstalled)return;' +
        'window.__fujuBridgeInstalled=true;' +
        'var target=new EventTarget();' +
        'var bridge={' +
          'postMessage:function(m){' +
            'var p=typeof m==="string"?m:(JSON.stringify(m)||"null");' +
            'window.parent.postMessage({__fujuWebViewBridge:1,payload:p},"*");' +
          '},' +
          'addEventListener:function(t,l,o){target.addEventListener(t,l,o);},' +
          'removeEventListener:function(t,l,o){target.removeEventListener(t,l,o);}' +
        '};' +
        'Object.defineProperty(bridge,"__fujuDispatch",{value:function(data,isJson){' +
          'if(isJson){try{data=JSON.parse(data);}catch(e){}}' +
          'target.dispatchEvent(new MessageEvent("message",{data:data,origin:location.origin,source:window}));' +
        '}});' +
        'window.addEventListener("message",function(e){' +
          'if(e.source===window.parent&&e.data&&e.data.__fujuWebViewHost===1){' +
            'bridge.__fujuDispatch(e.data.data,Boolean(e.data.isJson));' +
          '}' +
        '});' +
        'window.chrome=window.chrome||{};' +
        'try{Object.defineProperty(window.chrome,"webview",{value:bridge,configurable:false,enumerable:true});}' +
        'catch(e){window.chrome.webview=bridge;}' +
      '})();';
    },

    injectBridge(html) {
      const tag = '<script>' + FujuWebView.bridgeSource() + '</script>';
      let match = /<head(?:\s[^>]*)?>/i.exec(html);
      if (match) {
        const at = match.index + match[0].length;
        return html.slice(0, at) + tag + html.slice(at);
      }
      match = /<html(?:\s[^>]*)?>/i.exec(html);
      if (match) {
        const at = match.index + match[0].length;
        return html.slice(0, at) + tag + html.slice(at);
      }
      match = /<!doctype\s[^>]*>/i.exec(html);
      if (match) {
        const at = match.index + match[0].length;
        return html.slice(0, at) + tag + html.slice(at);
      }
      return tag + html;
    },

    installBridgeInWindow(win) {
      if (!win || win.__fujuBridgeInstalled) return;
      win.eval(FujuWebView.bridgeSource());
    },

    emitTitle(v, title) {
      const next = title || '';
      if (next === v.lastTitle) return;
      v.lastTitle = next;
      FujuWebView.deliver(() => {
        if (v.disposed) return;
        if (next.length === 0) FujuWebView.call(FujuWebView.TITLE, v.id, 0);
        else if (FujuWebView.writeStrings(next)) FujuWebView.call(FujuWebView.TITLE, v.id, next.length);
      });
    },

    watchTitle(v, doc) {
      if (v.titleObserver) {
        v.titleObserver.disconnect();
        v.titleObserver = null;
      }
      if (!doc || !globalThis.MutationObserver) return;
      const target = doc.querySelector('title') || doc.head;
      if (!target) return;
      const observer = new MutationObserver(() => {
        if (!v.disposed) FujuWebView.emitTitle(v, doc.title || '');
      });
      observer.observe(target, { childList: true, characterData: true, subtree: true });
      v.titleObserver = observer;
    },

    deliverScriptResult(requestId, hasResult, text) {
      FujuWebView.deliver(() => {
        if (!hasResult) {
          FujuWebView.call(FujuWebView.SCRIPT_RESULT, requestId, 0, 0);
          return;
        }
        const s = text == null ? 'null' : String(text);
        if (s.length === 0) FujuWebView.call(FujuWebView.SCRIPT_RESULT, requestId, 1, 0);
        else if (FujuWebView.writeStrings(s)) FujuWebView.call(FujuWebView.SCRIPT_RESULT, requestId, 1, s.length);
        else FujuWebView.call(FujuWebView.SCRIPT_RESULT, requestId, 0, 0);
      });
    },

    updateLayout(v) {
      if (v.disposed) return;
      const b = v.bounds;
      const c = v.clip;
      if (!v.visible || !v.hasBounds || c.width <= 0 || c.height <= 0 || b.width <= 0 || b.height <= 0) {
        v.clipEl.style.display = 'none';
        return;
      }
      const zoom = v.zoom > 0 ? v.zoom : 1;
      v.clipEl.style.display = 'block';
      v.clipEl.style.left = c.x + 'px';
      v.clipEl.style.top = c.y + 'px';
      v.clipEl.style.width = c.width + 'px';
      v.clipEl.style.height = c.height + 'px';
      v.iframe.style.left = (b.x - c.x) + 'px';
      v.iframe.style.top = (b.y - c.y) + 'px';
      v.iframe.style.width = (b.width / zoom) + 'px';
      v.iframe.style.height = (b.height / zoom) + 'px';
      v.iframe.style.transform = Math.abs(zoom - 1) < 1e-6 ? '' : 'scale(' + zoom + ')';
    },

    onWindowMessage(e) {
      const data = e.data;
      if (!data || typeof data !== 'object' || data.__fujuWebViewBridge !== 1 || typeof data.payload !== 'string') return;
      for (const v of FujuWebView.views.values()) {
        if (!v.disposed && v.iframe.contentWindow === e.source) {
          const payload = data.payload;
          const origin = e.origin && e.origin !== 'null' ? e.origin : '';
          FujuWebView.deliver(() => {
            if (v.disposed) return;
            if (FujuWebView.writeStrings(payload, origin)) {
              FujuWebView.call(FujuWebView.MESSAGE, v.id, payload.length, origin.length);
            }
          });
          return;
        }
      }
    },
  },

  fuju_webview_init__deps: ['$FujuWebView'],
  fuju_webview_init: (callbacks, count, scratch, scratchChars) => {
    FujuWebView.callbacks = [];
    for (let i = 0; i < count; i++) {
      const pointer = HEAPU32[(callbacks >> 2) + i];
      FujuWebView.callbacks.push({{{ makeDynCall('v', 'pointer') }}});
    }
    FujuWebView.scratch = scratch;
    FujuWebView.scratchChars = scratchChars;
    if (!FujuWebView.messageListenerAttached) {
      FujuWebView.messageListenerAttached = true;
      window.addEventListener('message', FujuWebView.onWindowMessage);
    }
  },

  fuju_webview_create__deps: ['$FujuWebView'],
  fuju_webview_create: (id, windowId, enableJavaScript, enableContextMenus) => FujuWebView.guard(() => {
    const host = document.querySelector('[data-fuju-window-id="' + windowId + '"]') || document.body;
    const clipEl = document.createElement('div');
    clipEl.className = 'fuju-webview-clip';
    clipEl.setAttribute('data-fuju-webview-id', String(id));
    clipEl.style.cssText = 'position:absolute;overflow:hidden;z-index:500;display:none;box-sizing:border-box;';

    const iframe = document.createElement('iframe');
    iframe.style.cssText = 'position:absolute;left:0;top:0;width:100%;height:100%;border:0;margin:0;padding:0;background:#ffffff;transform-origin:0 0;';
    if (!enableJavaScript) {
      iframe.setAttribute('sandbox', 'allow-same-origin allow-forms');
    }
    clipEl.appendChild(iframe);
    host.appendChild(clipEl);

    const v = {
      id,
      clipEl,
      iframe,
      disposed: false,
      visible: true,
      hasBounds: false,
      hasNavigated: false,
      isHtml: false,
      requestedUri: '',
      lastTitle: '',
      titleObserver: null,
      enableJavaScript: enableJavaScript !== 0,
      enableContextMenus: enableContextMenus !== 0,
      zoom: 1,
      bounds: { x: 0, y: 0, width: 0, height: 0 },
      clip: { x: 0, y: 0, width: 0, height: 0 },
    };
    FujuWebView.views.set(id, v);

    iframe.addEventListener('load', () => {
      if (v.disposed || !v.hasNavigated) return;
      let completedUri = v.isHtml ? '' : v.requestedUri;
      try {
        const win = iframe.contentWindow;
        const doc = iframe.contentDocument || (win ? win.document : null);
        if (doc) {
          FujuWebView.emitTitle(v, doc.title || '');
          FujuWebView.watchTitle(v, doc);
          if (!v.enableContextMenus) {
            doc.addEventListener('contextmenu', (ev) => ev.preventDefault());
          }
        }
        if (win) {
          if (v.enableJavaScript) FujuWebView.installBridgeInWindow(win);
          const href = win.location ? win.location.href : '';
          if (v.isHtml || href === 'about:srcdoc' || href === 'about:blank') completedUri = '';
          else if (href) completedUri = href;
        }
      } catch (_) {
        // Cross-origin frame: keep requestedUri and suppress DOM inspection.
      }
      FujuWebView.deliver(() => {
        if (v.disposed) return;
        if (completedUri.length === 0) FujuWebView.call(FujuWebView.NAV_COMPLETED, v.id, 0, 1, 0, 0);
        else if (FujuWebView.writeStrings(completedUri)) FujuWebView.call(FujuWebView.NAV_COMPLETED, v.id, completedUri.length, 1, 0, 0);
      });
    });
  }),

  fuju_webview_destroy__deps: ['$FujuWebView'],
  fuju_webview_destroy: (id) => FujuWebView.guard(() => {
    const v = FujuWebView.views.get(id);
    if (!v) return;
    v.disposed = true;
    if (v.titleObserver) {
      v.titleObserver.disconnect();
      v.titleObserver = null;
    }
    v.clipEl.remove();
    FujuWebView.views.delete(id);
  }),

  fuju_webview_navigate__deps: ['$FujuWebView'],
  fuju_webview_navigate: (id, uriPtr, uriLen) => FujuWebView.guard(() => {
    const v = FujuWebView.views.get(id);
    if (!v || v.disposed) return;
    const uri = FujuWebView.text(uriPtr, uriLen);
    if (uri.length > 0 && FujuWebView.writeStrings(uri)) {
      const cancel = FujuWebView.call(FujuWebView.NAV_STARTING, v.id, uri.length, 0);
      if (cancel) {
        const msg = 'The navigation was cancelled.';
        FujuWebView.deliver(() => {
          if (!v.disposed && FujuWebView.writeStrings(uri, msg)) {
            FujuWebView.call(FujuWebView.NAV_COMPLETED, v.id, uri.length, 0, 0, msg.length);
          }
        });
        return;
      }
    }
    v.hasNavigated = true;
    v.isHtml = false;
    v.requestedUri = uri;
    v.iframe.removeAttribute('srcdoc');
    v.iframe.src = uri;
  }),

  fuju_webview_navigate_html__deps: ['$FujuWebView'],
  fuju_webview_navigate_html: (id, htmlPtr, htmlLen) => FujuWebView.guard(() => {
    const v = FujuWebView.views.get(id);
    if (!v || v.disposed) return;
    const html = FujuWebView.text(htmlPtr, htmlLen);
    v.hasNavigated = true;
    v.isHtml = true;
    v.requestedUri = '';
    v.iframe.removeAttribute('src');
    v.iframe.srcdoc = v.enableJavaScript ? FujuWebView.injectBridge(html) : html;
  }),

  fuju_webview_go_back__deps: ['$FujuWebView'],
  fuju_webview_go_back: (id) => {
    const v = FujuWebView.views.get(id);
    if (!v || v.disposed) return;
    try { if (v.iframe.contentWindow) v.iframe.contentWindow.history.back(); } catch (_) { }
  },

  fuju_webview_go_forward__deps: ['$FujuWebView'],
  fuju_webview_go_forward: (id) => {
    const v = FujuWebView.views.get(id);
    if (!v || v.disposed) return;
    try { if (v.iframe.contentWindow) v.iframe.contentWindow.history.forward(); } catch (_) { }
  },

  fuju_webview_reload__deps: ['$FujuWebView'],
  fuju_webview_reload: (id) => {
    const v = FujuWebView.views.get(id);
    if (!v || v.disposed) return;
    try {
      if (v.iframe.contentWindow && v.iframe.contentWindow.location) {
        v.iframe.contentWindow.location.reload();
        return;
      }
    } catch (_) {
      if (v.requestedUri) v.iframe.src = v.requestedUri;
    }
  },

  fuju_webview_stop__deps: ['$FujuWebView'],
  fuju_webview_stop: (id) => {
    const v = FujuWebView.views.get(id);
    if (!v || v.disposed) return;
    try { if (v.iframe.contentWindow && v.iframe.contentWindow.stop) v.iframe.contentWindow.stop(); } catch (_) { }
  },

  fuju_webview_execute_script__deps: ['$FujuWebView'],
  fuju_webview_execute_script: (id, requestId, scriptPtr, scriptLen) => {
    const v = FujuWebView.views.get(id);
    const script = FujuWebView.text(scriptPtr, scriptLen);
    if (!v || v.disposed || !v.enableJavaScript || !v.iframe.contentWindow) {
      FujuWebView.deliverScriptResult(requestId, false, '');
      return;
    }
    try {
      const value = v.iframe.contentWindow.eval(script);
      Promise.resolve(value).then(
        (resolved) => {
          let json = resolved === undefined ? 'null' : JSON.stringify(resolved);
          if (json === undefined) json = 'null';
          FujuWebView.deliverScriptResult(requestId, true, json);
        },
        () => FujuWebView.deliverScriptResult(requestId, false, '')
      );
    } catch (_) {
      FujuWebView.deliverScriptResult(requestId, false, '');
    }
  },

  fuju_webview_post_message__deps: ['$FujuWebView'],
  fuju_webview_post_message: (id, messagePtr, messageLen, isJson) => {
    const v = FujuWebView.views.get(id);
    if (!v || v.disposed || !v.enableJavaScript || !v.iframe.contentWindow) return;
    const message = FujuWebView.text(messagePtr, messageLen);
    try {
      v.iframe.contentWindow.postMessage({ __fujuWebViewHost: 1, data: message, isJson: isJson !== 0 }, '*');
    } catch (_) { }
  },

  fuju_webview_set_bounds__deps: ['$FujuWebView'],
  fuju_webview_set_bounds: (id, x, y, width, height, clipX, clipY, clipWidth, clipHeight, zoom) => {
    const v = FujuWebView.views.get(id);
    if (!v || v.disposed) return;
    v.hasBounds = true;
    v.bounds.x = x;
    v.bounds.y = y;
    v.bounds.width = width;
    v.bounds.height = height;
    v.clip.x = clipX;
    v.clip.y = clipY;
    v.clip.width = clipWidth;
    v.clip.height = clipHeight;
    v.zoom = zoom > 0 ? zoom : 1;
    FujuWebView.updateLayout(v);
  },

  fuju_webview_set_visible__deps: ['$FujuWebView'],
  fuju_webview_set_visible: (id, visible) => {
    const v = FujuWebView.views.get(id);
    if (!v || v.disposed) return;
    v.visible = visible !== 0;
    FujuWebView.updateLayout(v);
  },
});
