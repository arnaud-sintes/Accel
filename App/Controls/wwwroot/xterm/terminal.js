// P2-T5b: Accel's own glue script (NOT vendored - see THIRD_PARTY_NOTICES.txt for what is).
// Wires xterm.js to a live PtySession over /pty/{tabId}. Must match Server/PtyRoutes.cs's framing
// convention exactly:
//   - server -> client is ALWAYS a WebSocket TEXT frame carrying decoded UTF-8 text
//     (PtySession.Output already did the one-time, stateful UTF-8 decode - PtyRoutes just
//     re-encodes it losslessly as UTF-8 bytes for the frame).
//   - client -> server BINARY frames are raw input bytes, written verbatim to the pty. This is
//     load-bearing for control bytes: Ctrl+C is the single byte 0x03, which is not valid UTF-8 on
//     its own - if it were routed through a text frame/JS string round trip it would corrupt or
//     get replaced. TextEncoder().encode() still produces the byte 0x03 correctly (UTF-8 is
//     byte-identical to ASCII/C0 control codes below 0x80); what matters is the FRAME TYPE, not
//     the encoder.
//   - client -> server TEXT frames are the one JSON control message, {"resize":[cols,rows]}.
(function () {
  "use strict";

  var term = null;
  var fitAddon = null;
  var socket = null;
  var resizeObserver = null;
  var webglActive = false;

  // TERMINAL_RENDERER_AUDIT.md Step 2: today nothing distinguished "WebGL addon never attempted"
  // from "WebGL context failed/was lost" - both just left webglActive false forever. This retry
  // state turns a context-loss event from a one-way, permanent trip to the DOM fallback (the
  // reported "column-0 ghosting... goes back to normal only after opening another tab" symptom)
  // into a capped, backed-off series of re-attempts, settling into DOM only once those are
  // exhausted - and logs that final state clearly (see logTerminalEvent) instead of silently.
  var webglRetryAttempts = 0;
  var webglRetryTimer = null;
  var MAX_WEBGL_RETRIES = 3;
  var WEBGL_RETRY_BASE_DELAY_MS = 1000;

  // Reconnect state for the loopback PTY WebSocket. A resume-from-standby cycle commonly drops
  // this socket (the loopback stack resets, or Kestrel's own idle/keep-alive timeout fires while
  // the process was suspended) with no corresponding accelDetachPty call - previously this left
  // the terminal silently inert (socket null forever, every keystroke dropped by
  // handleTerminalData's readyState guard, no code path ever called accelAttachPty again unless
  // the user switched to a different tab and back, which TabsViewModel's SelectedTab no-op on an
  // unchanged value means never happens for a single open tab). lastTabId/lastPort remember the
  // most recent accelAttachPty call so a dropped connection can be re-established with the same
  // tabId/port; detachRequested distinguishes that case (reconnect) from an actual
  // accelDetachPty (don't reconnect).
  var lastTabId = null;
  var lastPort = null;
  var detachRequested = false;
  var reconnectTimer = null;
  var reconnectAttempts = 0;

  // Font-size (zoom) bounds. MUST mirror App/Services/TerminalFontSizeStore.cs's TerminalFontSize
  // constants (Default/Minimum/Maximum) - the host clamps with those when it reads the saved value
  // back from disk, this side clamps with these on every step, and the two must agree or a value the
  // host accepts could be rejected here (or vice versa) and the persisted size would drift from what
  // is displayed.
  var DEFAULT_FONT_SIZE = 14;
  var MIN_FONT_SIZE = 8;
  var MAX_FONT_SIZE = 32;

  // Diagnostic accumulator, read back via CoreWebView2.ExecuteScriptAsync by
  // Program.cs's `terminal-e2e-smoke-test` verb to prove real bytes from a real child arrived
  // over the wire. Not used by any production code path.
  window.accelReceivedText = "";

  // The font size to start at: whatever the user last chose, injected by the host at document
  // creation (TerminalView.InitializeAsync reads it from accel-ui.json into
  // window.accelTerminalFontSize, the same AddScriptToExecuteOnDocumentCreatedAsync mechanism as
  // accelConPtyBuildNumber, for the same reason - it has to be known before the Terminal
  // constructor runs). Falls back to the default when the host did not inject anything (e.g. the
  // page opened outside Accel during local development).
  function initialFontSize() {
    return clampFontSize(
      typeof window.accelTerminalFontSize === "number" ? window.accelTerminalFontSize : DEFAULT_FONT_SIZE);
  }

  function clampFontSize(value) {
    var rounded = Math.round(value);
    if (!isFinite(rounded)) {
      return DEFAULT_FONT_SIZE;
    }
    return Math.min(MAX_FONT_SIZE, Math.max(MIN_FONT_SIZE, rounded));
  }

  function createTerminal() {
    term = new Terminal({
      // convertEol MUST stay off (xterm's default). Reported bug: the first column of the
      // transcript intermittently filled with garbage, mostly while it scrolled - it survived two
      // renderer fixes because it was never a rendering problem: the garbage was really in xterm's
      // buffer. convertEol makes every bare LF a CR+LF, but ConPTY is not a raw stream - it is a
      // renderer that emits "\r\n" itself whenever it means "next line, column 0", and a bare "\n"
      // to mean "down one row, SAME column" (captured from this machine's in-box conhost: a run
      // painted at row 4 col 6 followed by one at row 5 col 9 comes out as "ESC[4;6Habc\ndef").
      // With convertEol that next run was written from column 0 instead, overwriting the row's
      // leading cells (the ⏺/● bullets), and since ConPTY believes the screen already matches its
      // own buffer it never repaints them. Scrolling repaints many rows at once, which is why it
      // showed up mostly then.

      // ConPTY is the backend on every target (locked-in decision 1). This was originally
      // `windowsMode: true`, which forces xterm's LEGACY ConPTY workarounds on unconditionally: a
      // line-feed heuristic that guesses which lines are wrapped, plus reflow disabled outright
      // (xterm's Buffer._isReflowEnabled is `!windowsMode`). Those workarounds exist for the
      // pre-21376 ConPTY that could not report wrapping, and applying them to a modern ConPTY makes
      // a full-screen app's repaint interleave old and new glyphs (see this task's report for the
      // reproduction). `windowsPty` is the option xterm added to replace `windowsMode` precisely so
      // the host can state the backend and build number and let xterm decide - which is what
      // TerminalView's injected accelConPtyBuildNumber supplies. The `windowsMode` fallback below
      // keeps the old behaviour if the host ever fails to inject it, rather than silently dropping
      // the workarounds on a machine that may genuinely need them (Accel supports Windows 10 1809+,
      // i.e. builds well below 21376).
      windowsPty: typeof window.accelConPtyBuildNumber === "number"
        ? { backend: "conpty", buildNumber: window.accelConPtyBuildNumber }
        : {},
      windowsMode: typeof window.accelConPtyBuildNumber !== "number",

      // Integer cell metrics (plan risk register item 4, explicit callout): fontSize is a whole
      // number and lineHeight is the default 1 (a multiplier, not a pixel value). letterSpacing
      // starts at 0 here but is NOT the final value - see snapCellWidthToIntegerPixels() below.
      // Measured on this dev machine (Cascadia Mono, 14px, 125% Windows display scaling): row
      // height already comes out to an exact 16px with these settings, but the *glyph advance
      // width* xterm measures for a monospace font at an arbitrary font size is not guaranteed to
      // land on a whole CSS pixel (measured here: 8.20754716981132px) - that is what produces the
      // smearing/misalignment the plan warns about, and no combination of integer fontSize alone
      // fixes it, because the browser's font-metrics measurement is sub-pixel-accurate regardless
      // of the font size being a whole number. See the task report for the real numbers read back
      // off a live instance via window.accelCellMetrics(), before and after the correction below.
      //
      // User-adjustable since the zoom shortcuts (Ctrl+= / Ctrl+- / Ctrl+0 / Ctrl+wheel, see
      // setFontSize) - still always a whole number, and every change re-runs the same snap.
      fontSize: initialFontSize(),
      lineHeight: 1,
      letterSpacing: 0,

      // Cascadia Mono, confirmed installed on this dev machine (System.Drawing.Text.
      // InstalledFontCollection query - see task report). Consolas is the documented fallback: it
      // ships with Windows itself, so a target machine without Cascadia Mono still gets a
      // monospace font with integer metrics rather than silently falling back to a proportional
      // browser-default font.
      fontFamily: "Cascadia Mono, Consolas, monospace",

      // Reported bug: ordinary (non-bold, non-SGR-1) terminal output rendered visibly bold
      // throughout the whole session. It is NOT an attribute/CSS-plumbing bug, and it is NOT the
      // CLI marking everything bold - both were ruled out by measurement against a live instance:
      //   - xterm 5.5.0's DOM renderer's injected style block was read back off the live page and
      //     was already correct ("span:not(.xterm-bold) { font-weight: 400 }" /
      //     "span.xterm-bold { font-weight: 700 }"), and getComputedStyle on real rendered rows
      //     confirmed ordinary output really did compute to 400 - so pinning fontWeight to 400
      //     (which is exactly what xterm's own "normal" default already resolves to) was a no-op,
      //     which is why it produced no visible change at all;
      //   - a real `claude` child captured through a real ConPTY emitted SGR 1 for only ~6% of its
      //     visible glyphs, so "the CLI bolds everything" was wrong too - the plain, attribute-free
      //     output of even `cmd.exe` looked equally heavy.
      // The actual cause is the pinned FONT, not the weight option: measured on a live page by
      // rasterizing the same string to a canvas per weight and summing alpha coverage ("ink"),
      // Cascadia Mono's Regular (400) instance renders HEAVIER in Chromium/WebView2 than Consolas
      // *Bold* does at the same 14px (ink 196803 vs 194596), and ~21% heavier than Consolas Regular
      // (162136). So weight-400 output is legitimately bold-looking; nothing about the bold
      // attribute path was ever broken. Cascadia Mono is a variable font whose wght axis Chromium
      // does honour here (measured ink rises monotonically 200 -> 700), so the fix is to render
      // ordinary output at its genuine Light instance, 300 (ink 155123 - i.e. the same ink density
      // as Consolas Regular, the conventional Windows console look), and to keep SGR-1 bold clearly
      // heavier at 600 (ink 225080, a 1.45x jump). Cell metrics are unaffected: the measured advance
      // width is identical (237.89px for the same probe string) at every weight on this axis, so
      // snapCellWidthToIntegerPixels() below still lands on the same integer cell.
      fontWeight: "300",
      fontWeightBold: "600",

      // From App/Theme.xaml - pure black #000000 (TerminalBackgroundBrush), near-white #F2F2F2 text,
      // apricot caret #F5B88F (AccentColor) and a 25%-alpha sky selection #7FC4F0
      // (TealTintStrongColor) - so the terminal is the same design system as the WPF chrome around it.
      // so there's no visible seam between the WPF chrome and panel D's terminal surface - xterm's
      // own default theme (see xterm.css) would otherwise not match the rest of the window exactly.
      theme: {
        background: "#000000",
        foreground: "#f2f2f2",
        cursor: "#f5b88f",
        cursorAccent: "#000000",
        selectionBackground: "#7fc4f040",
      },
    });

    fitAddon = new FitAddon.FitAddon();
    term.loadAddon(fitAddon);
    term.open(document.getElementById("term"));

    // A full reset (RIS, ESC c) drops every terminal mode, including the mouse reporting this file
    // tracks itself in appWantsMouse. The server sends one at the start of every attach (see
    // Server/PtyOutputHub.cs) so a tab switch never inherits the previous tab's alternate-screen /
    // mouse state; registered here, not in installNativeSelection, so it holds even when native
    // selection is turned off. Returning false lets xterm perform the reset itself.
    term.parser.registerEscHandler({ final: "c" }, function () {
      appWantsMouse = false;
      mouseWheelAccumulator = 0;
      scheduleScrollbarRefresh();
      return false;
    });

    installNativeSelection();
    installCopyHandling();

    // Must come after term.open() (the WebGL addon needs the element/renderer to exist) and
    // before the first fit/snap below, so cell metrics are measured against the renderer that
    // will actually paint.
    activateWebglRenderer();

    fitAddon.fit();

    // Runtime correction, done once the renderer has actually measured the real font (it cannot
    // be computed ahead of time - it depends on the font actually installed and resolved on this
    // machine, per the fontFamily fallback chain above): nudge letterSpacing up by exactly the
    // fractional remainder of the measured cell width, rounding the *total* advance width (glyph
    // + letterSpacing) up to the next whole CSS pixel. This is the standard fix for xterm's
    // sub-pixel monospace measurement, not a fontSize/letterSpacing guess - see
    // window.accelCellMetrics() for how this is verified to actually work, with real numbers,
    // rather than assumed.
    snapCellWidthToIntegerPixels();

    installScrollbar();

    // The one onData handler for real user input. xterm.js already produces the correct raw
    // character for every key the user types, including control sequences - Ctrl+C arrives here
    // as the single character U+0003 - so this forwards verbatim with no per-key special
    // casing. window.accelSimulateInput (below) calls this exact function too, so the Ctrl+C
    // smoke-test check exercises the real production path, not a look-alike.
    term.onData(handleTerminalData);

    // xterm.js has no built-in notion of "Shift+Enter = soft newline" - it maps every Enter to a
    // plain CR ("\r") regardless of modifiers, since that distinction is an app/CLI convention, not
    // a terminal-emulator one. The Claude Code CLI (Ink-based) expects the conventional ESC-CR
    // ("\x1b\r") sequence to tell a soft newline apart from a submit, so intercept Shift+Enter here
    // and send that instead, before xterm's own default handling emits a plain "\r" for it too.
    term.attachCustomKeyEventHandler(function (event) {
      // Ctrl+Tab / Ctrl+Shift+Tab switch Accel's tabs, not the terminal's: xterm would send a plain Tab (0x09)
      // for either, which Claude Code reads as autocomplete. WPF never sees keys that land in this page, so the
      // gesture is reported to the host, which owns the tab strip. Every event type of the combination is
      // swallowed (so no stray keypress/keyup reaches xterm), but only the first keydown acts - a held key would
      // otherwise queue a re-attach per repeat.
      // Ctrl+Shift+A: Accel's "next session that needs you", reported the same way as Ctrl+Tab below.
      if (event.ctrlKey && event.shiftKey && !event.altKey && (event.key === "A" || event.key === "a")) {
        event.preventDefault();
        if (event.type === "keydown" && !event.repeat && window.chrome && window.chrome.webview) {
          window.chrome.webview.postMessage({ source: "terminal-key", action: "next-attention" });
        }
        return false;
      }

      if (event.ctrlKey && !event.altKey && event.key === "Tab") {
        event.preventDefault();
        if (event.type === "keydown" && !event.repeat) {
          try {
            if (window.chrome && window.chrome.webview) {
              window.chrome.webview.postMessage({ source: "terminal-key", action: event.shiftKey ? "previous-tab" : "next-tab" });
            }
          } catch (bridgeError) {
            // Best-effort - outside a WebView2 host there is no tab strip to switch.
          }
        }
        return false;
      }

      // Returning false only tells xterm's OWN keydown handler to skip its default terminal-sequence
      // processing for this key - it does NOT call event.preventDefault(), so without doing that
      // ourselves the browser's native default action (e.g. inserting a real newline / firing its
      // own native paste on xterm's hidden textarea) still runs too, on top of whatever we send
      // below - the terminal ends up processing the key twice. Found empirically: Shift+Enter was
      // sending "\x1b\r" here AND a plain "\r" from the untouched native default, and Ctrl+V was
      // pasting via the clipboard read below AND via xterm's own native textarea paste listener -
      // both looked like the terminal "doing it twice".
      if (event.type === "keydown" && event.key === "Enter" && event.shiftKey) {
        event.preventDefault();
        handleTerminalData("\x1b\r");
        return false;
      }

      // Ctrl+C is the terminal's own SIGINT byte (0x03) by default, which pre-empts the usual
      // browser "copy selection" convention every other app follows - so only steal it for copy
      // when there is actually a selection to copy, and fall through to the normal SIGINT send
      // (return true, no handling here) otherwise. Matches Windows Terminal/most modern terminal
      // emulators' own Ctrl+C convention.
      if (event.type === "keydown" && event.ctrlKey && !event.shiftKey && !event.altKey && event.key === "c" && term.hasSelection()) {
        event.preventDefault();
        copySelection();
        return false;
      }

      // Ctrl+Shift+C: copy, and never the interrupt byte (Windows Terminal's convention). Unlike plain
      // Ctrl+C this is swallowed even with no selection, so it cannot kill a running turn by accident.
      if (event.type === "keydown" && event.ctrlKey && event.shiftKey && !event.altKey && (event.key === "C" || event.key === "c")) {
        event.preventDefault();
        copySelection();
        return false;
      }

      // Ctrl+V has no terminal meaning of its own (real terminals have no "paste" control byte),
      // so unlike Ctrl+C above this is always safe to intercept unconditionally.
      if (event.type === "keydown" && event.ctrlKey && !event.shiftKey && !event.altKey && event.key === "v") {
        event.preventDefault();
        pasteFromClipboard();
        return false;
      }

      // Font-size zoom, the Windows Terminal / Warp convention: Ctrl+= (or Ctrl++, which on a US
      // layout is Shift+= so shift is allowed here) grows, Ctrl+- shrinks, Ctrl+0 resets. Matched on
      // event.key - the produced character, not the physical key - so it works the same on AZERTY
      // (where "-" and "=" sit on different keys than US) and on the numpad's +/- keys.
      //
      // Ctrl+- is deliberately restricted to the un-shifted key: xterm maps both Ctrl+- and
      // Ctrl+Shift+- (i.e. Ctrl+_) to the same 0x1F byte, which some CLIs bind (undo in a readline
      // style input), so the shifted form is left alone and still reaches the child - a user who
      // needs 0x1F has a way to send it. Ctrl+= and Ctrl+0 produce no terminal sequence in xterm at
      // all, so stealing them costs nothing.
      if (event.type === "keydown" && event.ctrlKey && !event.altKey) {
        if (event.key === "=" || event.key === "+") {
          event.preventDefault();
          adjustFontSize(1);
          return false;
        }
        if (event.key === "-" && !event.shiftKey) {
          event.preventDefault();
          adjustFontSize(-1);
          return false;
        }
        if (event.key === "0" && !event.shiftKey) {
          event.preventDefault();
          setFontSize(DEFAULT_FONT_SIZE);
          return false;
        }
      }

      return true;
    });

    // Ctrl+wheel zoom. Registered on the container in the CAPTURE phase with passive:false so it
    // runs before, and can suppress, xterm's own wheel listener on .xterm-viewport (which would
    // otherwise scroll the scrollback by however many lines the wheel notch maps to), and so that
    // preventDefault() is honoured at all (Chromium treats a wheel listener as passive by default,
    // in which case preventDefault is a silent no-op). Chromium's own Ctrl+wheel page zoom is
    // disabled host-side (TerminalView sets CoreWebView2Settings.IsZoomControlEnabled = false) -
    // page zoom would scale the cells fractionally and defeat snapCellWidthToIntegerPixels().
    //
    // Delta is ACCUMULATED to one step per mouse-wheel notch rather than one step per event: a
    // classic wheel delivers one event of ~100px per notch, but a precision touchpad delivers a
    // stream of small pixel deltas for the same gesture, which per-event stepping would turn into a
    // zoom that flies from minimum to maximum in one swipe. deltaMode 1/2 (lines/pages) are folded
    // into the same pixel scale with Chromium's conventional factors.
    var wheelAccumulator = 0;
    var WHEEL_STEP_PX = 50;
    document.getElementById("term").addEventListener("wheel", function (event) {
      if (!event.ctrlKey) {
        wheelAccumulator = 0;
        forwardWheelToApp(event);
        return;
      }
      mouseWheelAccumulator = 0;

      event.preventDefault();
      event.stopPropagation();

      var delta = event.deltaY;
      if (event.deltaMode === 1) {
        delta *= 40;
      } else if (event.deltaMode === 2) {
        delta *= 800;
      }

      // A direction flip discards what was accumulated the other way, so a reversal responds
      // immediately instead of first "unwinding" the previous direction's remainder.
      if ((delta < 0 && wheelAccumulator > 0) || (delta > 0 && wheelAccumulator < 0)) {
        wheelAccumulator = 0;
      }
      wheelAccumulator += delta;

      while (Math.abs(wheelAccumulator) >= WHEEL_STEP_PX) {
        adjustFontSize(wheelAccumulator < 0 ? 1 : -1);
        wheelAccumulator -= WHEEL_STEP_PX * Math.sign(wheelAccumulator);
      }
    }, { passive: false, capture: true });

    // FitAddon -> resize-over-the-wire: observe the terminal container itself (not `window`,
    // which only fires on the whole WebView2 control's own size changing and would miss e.g. a
    // GridSplitter drag that resizes panel D without resizing the window) so every real layout
    // change re-fits and re-sends {"resize":[cols,rows]}.
    resizeObserver = new ResizeObserver(function () {
      if (fitAddon) {
        fitAddon.fit();
      }
      sendResize();
    });
    resizeObserver.observe(document.getElementById("term"));

    // From here on a renderer swap or a display-scale change must re-fit (see refit).
    terminalReady = true;
    watchDevicePixelRatio();
  }

  // The terminal's own geometry, recomputed from scratch and sent to the server. Needed after anything that
  // changes the CELL WIDTH without changing the container: xterm keeps `cols` when the renderer is swapped
  // (WebGL <-> DOM compute the cell width differently: WebGL floors the glyph width in device pixels, the DOM
  // renderer does not) or when devicePixelRatio changes (moving between monitors, docking, RDP). With a stale
  // `cols` the screen ends up wider than its container and the last columns are clipped.
  var terminalReady = false;

  function refit() {
    if (!terminalReady || !term || !fitAddon) {
      return;
    }

    try {
      term.options.letterSpacing = 0;
      fitAddon.fit();
      snapCellWidthToIntegerPixels();
      sendResize();
    } catch (e) {
      // Best-effort: a failed refit leaves the previous geometry, which is what happened before.
    }
  }

  // matchMedia("(resolution: Ndppx)") only fires for the ratio it was created with, so it is re-armed on
  // every change (the standard way to observe devicePixelRatio).
  function watchDevicePixelRatio() {
    try {
      var query = window.matchMedia("(resolution: " + window.devicePixelRatio + "dppx)");
      query.addEventListener("change", function () {
        setTimeout(refit, 50);
        watchDevicePixelRatio();
      }, { once: true });
    } catch (e) {
      // matchMedia unavailable - no DPR tracking, as before.
    }
  }

  // Everything needed to tell the "missing last letter" family of problems apart from a field report:
  // xterm's columns vs what FitAddon would propose now, the container/screen/scrollbar rectangles, the
  // renderer, the pixel ratio and cell metrics. Call from DevTools or ExecuteScriptAsync.
  window.accelDiag = function () {
    function rect(el) {
      if (!el) {
        return null;
      }
      var r = el.getBoundingClientRect();
      return { left: r.left, right: r.right, width: r.width, height: r.height };
    }
    var proposed = null;
    try {
      proposed = fitAddon && fitAddon.proposeDimensions();
    } catch (e) {
      proposed = String(e);
    }
    return {
      cols: term && term.cols,
      rows: term && term.rows,
      proposed: proposed,
      dpr: window.devicePixelRatio,
      renderer: window.accelRendererType && window.accelRendererType(),
      cell: window.accelCellMetrics && window.accelCellMetrics(),
      term: rect(document.getElementById("term")),
      screen: rect(document.querySelector(".xterm-screen")),
      viewport: rect(document.querySelector(".xterm-viewport")),
      scrollbar: rect(document.getElementById("accel-scrollbar")),
    };
  };

  // Reported bug: scrolling Claude Code's transcript left a "remanence" of previous content -
  // stale glyph pixels (notably the first-column `⏺`/`●` bullets) persisting over areas that
  // should be blank/black after the scroll. Root cause class: with no renderer addon loaded,
  // xterm falls back to its DOM renderer, where erasing old glyphs is delegated entirely to
  // Chromium's paint invalidation - and two things here defeat it: the fractional letter-spacing
  // snapCellWidthToIntegerPixels() deliberately sets (sub-pixel-positioned text on composited
  // layers is a known Chromium invalidation weak spot), and glyphs whose ink overflows their
  // layout box (those bullets, box drawing) leaving pixels outside the rect Chromium repaints
  // when the row re-renders blank. The WebGL renderer clears and redraws the whole frame every
  // render, so stale-pixel ghosting is structurally impossible (it is also what VS Code ships,
  // and much faster for a heavy TUI). DOM renderer remains the automatic fallback: xterm itself
  // reverts to it whenever the WebGL addon is disposed or fails to construct.
  function activateWebglRenderer() {
    // Guarded on the global existing at all so a missing/failed-to-load addon-webgl.js script
    // degrades to the DOM renderer instead of throwing out of createTerminal().
    if (typeof WebglAddon === "undefined") {
      logTerminalEvent("warn", "addon-webgl.js did not load; staying on the DOM renderer");
      return;
    }

    try {
      var webglAddon = new WebglAddon.WebglAddon();

      // Per the addon's own README: the browser can revoke the WebGL context at any time (GPU
      // reset, driver update, too many live contexts). This used to unconditionally dispose the
      // addon and never look back - a live GPU driver hiccup (dock/undock, DPI change, resume
      // from standby) then meant a PERMANENT DOM-renderer fallback for the rest of the app run,
      // which is exactly the "sometimes... goes back to normal only after opening another
      // session tab" symptom in TERMINAL_RENDERER_AUDIT.md (the "another tab" part just happened
      // to incidentally trigger the DOM renderer's own repaint-on-focus, not a real fix). Retry
      // instead of a one-way dispose, capped so a genuinely dead GPU still settles into DOM.
      webglAddon.onContextLoss(function () {
        logTerminalEvent("warn", "WebGL context lost");
        try {
          webglAddon.dispose();
        } catch (disposeError) {
          // Best-effort - the addon may already be torn down by the context-loss event itself.
        }
        webglActive = false;
        retryWebglAfterContextLoss();
        // The DOM renderer measures a different cell width than WebGL did: re-fit (see refit).
        setTimeout(refit, 0);
      });

      term.loadAddon(webglAddon);
      webglActive = true;
      webglRetryAttempts = 0;
      logTerminalEvent("log", "WebGL renderer active");
      // Coming back from the DOM fallback changes the cell width again (no-op during first start-up).
      setTimeout(refit, 0);
    } catch (e) {
      // WebGL context creation failed (e.g. GPU/driver blocklisted, remote session without GPU) -
      // stay on the DOM renderer, which is functionally complete, just artifact-prone. Previously
      // this catch was empty, so a failed init was indistinguishable from "never attempted" and
      // never logged - see TERMINAL_RENDERER_AUDIT.md Step 2.
      webglActive = false;
      logTerminalEvent("error", "WebGL renderer init failed, staying on the DOM renderer: " + (e && e.message));
    }
  }

  // Re-attempts WebGL after a context-loss event, with linear backoff (1s, 2s, 3s), instead of
  // the previous permanent fallback. Only settles into DOM once MAX_WEBGL_RETRIES is exhausted,
  // logging that terminal state clearly so it is field-diagnosable (window.accelRendererType()
  // reads back "dom" from that point on, for this app run).
  function retryWebglAfterContextLoss() {
    if (webglRetryTimer) {
      return;
    }

    if (webglRetryAttempts >= MAX_WEBGL_RETRIES) {
      logTerminalEvent("error",
        "WebGL context-loss retries exhausted (" + MAX_WEBGL_RETRIES + "); staying on the DOM " +
        "renderer for the rest of this session");
      return;
    }

    webglRetryAttempts++;
    var delay = WEBGL_RETRY_BASE_DELAY_MS * webglRetryAttempts;
    logTerminalEvent("warn",
      "retrying WebGL renderer in " + delay + "ms (attempt " + webglRetryAttempts + "/" + MAX_WEBGL_RETRIES + ")");
    webglRetryTimer = setTimeout(function () {
      webglRetryTimer = null;
      activateWebglRenderer();
    }, delay);
  }

  // TERMINAL_RENDERER_AUDIT.md Step 1: routes renderer-state messages both to the page's own
  // DevTools console (unchanged, for local debugging) and, best-effort, to Accel's host process
  // via the WebView2 postMessage bridge (see TerminalView.xaml.cs's WebMessageReceived handler),
  // so a field report of "sometimes, not systematic" ghosting can be confirmed from Accel's own
  // logs instead of relying on the user noticing/reproducing it live under DevTools.
  function logTerminalEvent(level, message) {
    try {
      (console[level] || console.log).call(console, "[accel-terminal] " + message);
    } catch (consoleError) {
      // Best-effort - DevTools console should always exist, but never let logging crash the terminal.
    }

    try {
      if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage({ source: "terminal-renderer", level: level, message: message });
      }
    } catch (bridgeError) {
      // Best-effort - e.g. running this page outside a WebView2 host during local development.
    }
  }

  // Full-screen CLIs (Claude Code) switch on xterm mouse reporting (DECSET 9/1000/1001/1002/1003),
  // after which xterm.js forwards every click/drag to the app and only selects text while Shift is
  // held. Swallowing those "enable" sequences keeps mouse tracking permanently off, so selection is
  // always native. Mode 1006 (SGR encoding) is left alone: it only changes the format of reports
  // that are never sent once tracking is off. Host-controlled via window.accelNativeSelection
  // (accel-ui.json "terminalNativeSelection", default on); false leaves mouse reporting to the app.
  var MOUSE_TRACKING_MODES = [9, 1000, 1001, 1002, 1003];

  // Whether the app asked for mouse tracking that installNativeSelection swallowed (modes that carry
  // wheel events: everything but X10's mode 9, which reports button presses only). Because xterm never
  // sees the request, with tracking "off" it treats a wheel notch in the alternate screen (Claude Code
  // runs there, so there is no scrollback to scroll) as Up/Down arrow keys - which the app reads as
  // prompt-history navigation. forwardWheelToApp below sends the wheel to the app instead, as the
  // mouse report it asked for, so it scrolls its own transcript.
  var appWantsMouse = false;
  var mouseWheelAccumulator = 0;
  var MOUSE_WHEEL_STEP_PX = 100;

  function forwardWheelToApp(event) {
    if (!appWantsMouse || !term || term.buffer.active.type !== "alternate") {
      mouseWheelAccumulator = 0;
      return;
    }

    // Take the gesture away from xterm (its arrow-key fallback) and from the page.
    event.preventDefault();
    event.stopPropagation();

    var delta = event.deltaY;
    if (event.deltaMode === 1) {
      delta *= 40;
    } else if (event.deltaMode === 2) {
      delta *= 800;
    }

    if ((delta < 0 && mouseWheelAccumulator > 0) || (delta > 0 && mouseWheelAccumulator < 0)) {
      mouseWheelAccumulator = 0;
    }
    mouseWheelAccumulator += delta;

    // One report per notch: a classic wheel sends ~100px per notch, a precision touchpad a stream of
    // small deltas for the same gesture (same reasoning as the Ctrl+wheel zoom above).
    while (Math.abs(mouseWheelAccumulator) >= MOUSE_WHEEL_STEP_PX) {
      sendWheelReport(mouseWheelAccumulator < 0, event.clientX, event.clientY);
      mouseWheelAccumulator -= MOUSE_WHEEL_STEP_PX * Math.sign(mouseWheelAccumulator);
    }
  }

  // One SGR (1006) wheel report for the cell under (clientX, clientY), 1-based as the format expects.
  // 64 = wheel up, 65 = wheel down. Shared by the real wheel and the scrollbar's alt-screen arrows.
  function sendWheelReport(up, clientX, clientY) {
    var screen = term.element && term.element.querySelector(".xterm-screen");
    var rect = (screen || document.getElementById("term")).getBoundingClientRect();
    var col = Math.min(term.cols, Math.max(1, Math.floor((clientX - rect.left) / (rect.width / term.cols)) + 1));
    var row = Math.min(term.rows, Math.max(1, Math.floor((clientY - rect.top) / (rect.height / term.rows)) + 1));
    handleTerminalData("\x1b[<" + (up ? 64 : 65) + ";" + col + ";" + row + "M");
  }

  // Custom scrollbar, drawn in the 14px strip FitAddon already reserves on the right (so term.cols is
  // unchanged and no cell is ever under it). The native one is collapsed in index.html because it is
  // structurally unusable here: Claude Code runs in the alternate screen, which has no scrollback, so
  // the native bar has nothing to scroll and draws an empty track; and in the normal buffer it was an
  // ~8px, low-contrast thumb that only painted at all thanks to a browser feature flag.
  //  - normal buffer: thumb mirrors the scrollback position; drag it, or click the track to page.
  //  - alternate screen, app wants mouse: no position exists (the app owns its transcript), so the
  //    strip shows up/down arrows that send the same wheel reports the real wheel does.
  //  - alternate screen, no mouse tracking: nothing can scroll, so the bar hides.
  var scrollbar = null;
  var scrollbarThumb = null;
  var scrollbarRefreshScheduled = false;
  var MIN_THUMB_PX = 24;

  function scheduleScrollbarRefresh() {
    if (scrollbarRefreshScheduled) {
      return;
    }
    scrollbarRefreshScheduled = true;
    requestAnimationFrame(function () {
      scrollbarRefreshScheduled = false;
      refreshScrollbar();
    });
  }

  function scrollbarMetrics() {
    var buffer = term.buffer.active;
    var total = buffer.length;
    var rows = term.rows;
    var trackPx = scrollbar.clientHeight;
    var thumbPx = total > rows ? Math.max(MIN_THUMB_PX, Math.round(trackPx * rows / total)) : trackPx;
    return { maxLine: Math.max(0, total - rows), trackPx: trackPx, thumbPx: thumbPx, viewportY: buffer.viewportY };
  }

  function refreshScrollbar() {
    if (!term || !scrollbar) {
      return;
    }

    var alt = term.buffer.active.type === "alternate";
    scrollbar.hidden = alt && !appWantsMouse;
    scrollbar.dataset.mode = alt ? "alt" : "normal";
    if (alt) {
      return;
    }

    var m = scrollbarMetrics();
    scrollbarThumb.style.display = m.maxLine > 0 ? "" : "none";
    scrollbarThumb.style.height = m.thumbPx + "px";
    scrollbarThumb.style.top = Math.round((m.trackPx - m.thumbPx) * m.viewportY / Math.max(1, m.maxLine)) + "px";
  }

  function installScrollbar() {
    scrollbar = document.getElementById("accel-scrollbar");
    if (!scrollbar) {
      return;
    }
    scrollbarThumb = scrollbar.querySelector(".thumb");
    var grabOffset = 0;

    // preventDefault on every pointerdown keeps focus in xterm's textarea, so typing continues.
    scrollbarThumb.addEventListener("pointerdown", function (e) {
      e.preventDefault();
      e.stopPropagation();
      grabOffset = e.clientY - scrollbarThumb.getBoundingClientRect().top;
      scrollbar.classList.add("dragging");
      scrollbarThumb.setPointerCapture(e.pointerId);
    });
    scrollbarThumb.addEventListener("pointermove", function (e) {
      if (!scrollbar.classList.contains("dragging")) {
        return;
      }
      var m = scrollbarMetrics();
      var range = m.trackPx - m.thumbPx;
      var y = e.clientY - scrollbar.getBoundingClientRect().top - grabOffset;
      term.scrollToLine(range <= 0 ? 0 : Math.round(Math.min(1, Math.max(0, y / range)) * m.maxLine));
    });
    ["pointerup", "pointercancel", "lostpointercapture"].forEach(function (type) {
      scrollbarThumb.addEventListener(type, function () {
        scrollbar.classList.remove("dragging");
      });
    });

    // Track click: page toward the pointer (the Windows convention).
    scrollbar.addEventListener("pointerdown", function (e) {
      if (e.target !== scrollbar) {
        return;
      }
      e.preventDefault();
      term.scrollPages(e.clientY < scrollbarThumb.getBoundingClientRect().top ? -1 : 1);
    });

    // Alternate-screen arrows: one wheel report per click, auto-repeating while held.
    scrollbar.querySelectorAll(".arrow").forEach(function (arrow) {
      var up = arrow.classList.contains("up");
      var timer = null;
      function stop() {
        clearTimeout(timer);
        clearInterval(timer);
        timer = null;
      }
      arrow.addEventListener("pointerdown", function (e) {
        e.preventDefault();
        e.stopPropagation();
        arrow.setPointerCapture(e.pointerId);
        var fire = function () {
          sendWheelReport(up, e.clientX, e.clientY);
        };
        fire();
        timer = setTimeout(function () {
          timer = setInterval(fire, 60);
        }, 300);
      });
      ["pointerup", "pointercancel", "lostpointercapture"].forEach(function (type) {
        arrow.addEventListener(type, stop);
      });
    });

    term.onScroll(scheduleScrollbarRefresh);
    term.onResize(scheduleScrollbarRefresh);
    term.onWriteParsed(scheduleScrollbarRefresh);
    term.buffer.onBufferChange(scheduleScrollbarRefresh);
    new ResizeObserver(scheduleScrollbarRefresh).observe(scrollbar);
    refreshScrollbar();
  }

  // Diagnostic for terminal-e2e-smoke-test / DevTools.
  window.accelScrollbarState = function () {
    if (!term || !scrollbar) {
      return null;
    }
    var b = term.buffer.active;
    return {
      mode: scrollbar.dataset.mode,
      hidden: scrollbar.hidden,
      length: b.length,
      viewportY: b.viewportY,
      thumbTop: scrollbarThumb.offsetTop,
      thumbHeight: scrollbarThumb.offsetHeight,
    };
  };

  function installNativeSelection() {
    if (window.accelNativeSelection === false) {
      return;
    }

    // The app turning mouse tracking back off (Claude Code does on exit/suspend): stop forwarding.
    // Returns false so xterm still processes the reset itself.
    term.parser.registerCsiHandler({ prefix: "?", final: "l" }, function (params) {
      for (var i = 0; i < params.length; i++) {
        var mode = Array.isArray(params[i]) ? params[i][0] : params[i];
        if (MOUSE_TRACKING_MODES.indexOf(mode) >= 0) {
          appWantsMouse = false;
          scheduleScrollbarRefresh();
        }
      }
      return false;
    });

    term.parser.registerCsiHandler({ prefix: "?", final: "h" }, function (params) {
      var passThrough = [];
      var swallowed = false;
      for (var i = 0; i < params.length; i++) {
        var mode = Array.isArray(params[i]) ? params[i][0] : params[i];
        if (MOUSE_TRACKING_MODES.indexOf(mode) >= 0) {
          swallowed = true;
          if (mode !== 9) {
            appWantsMouse = true;
            scheduleScrollbarRefresh();
          }
        } else {
          passThrough.push(mode);
        }
      }

      if (!swallowed) {
        return false;
      }

      if (passThrough.length > 0) {
        term.write("\x1b[?" + passThrough.join(";") + "h");
      }
      return true;
    });
  }

  function adjustFontSize(delta) {
    if (!term) {
      return;
    }
    setFontSize(term.options.fontSize + delta);
  }

  // Applies a new font size and everything that has to follow from it. Order matters:
  //   1. letterSpacing back to 0 FIRST - the snap below measures the *total* advance width (glyph +
  //      letterSpacing), so re-measuring with the previous size's fractional spacing still applied
  //      would snap to the wrong integer;
  //   2. fontSize - xterm re-measures the font synchronously on this option change (the same
  //      assumption createTerminal() already relies on when it snaps straight after fit());
  //   3. fit() + snap - a new cell size means a new column/row count for the same container box,
  //      and a new fractional remainder to round away;
  //   4. sendResize() - the ResizeObserver will NOT fire here (the container's box is unchanged,
  //      only the cells inside it), so the child has to be told the new cols/rows explicitly or it
  //      keeps laying out for the old grid and the picture wraps/tears;
  //   5. tell the host, so the value is persisted (TerminalView's WebMessageReceived handler) - the
  //      page deliberately does not remember it itself (see TerminalFontSizeStore's doc).
  function setFontSize(requested) {
    if (!term) {
      return;
    }

    var fontSize = clampFontSize(requested);
    if (fontSize === term.options.fontSize) {
      return;
    }

    term.options.letterSpacing = 0;
    term.options.fontSize = fontSize;
    if (fitAddon) {
      fitAddon.fit();
    }
    snapCellWidthToIntegerPixels();
    sendResize();

    logTerminalEvent("log", "fontSize=" + fontSize + " cellMetrics=" + JSON.stringify(window.accelCellMetrics()));

    try {
      if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage({ source: "terminal-font", fontSize: fontSize });
      }
    } catch (bridgeError) {
      // Best-effort - outside a WebView2 host the size simply is not persisted.
    }
  }

  function snapCellWidthToIntegerPixels() {
    try {
      var dimensions = term._core._renderService.dimensions;
      var measuredWidth = dimensions.css.cell.width;

      // CEIL, not round-to-nearest: measured empirically (see this task's report) that
      // dimensions.css.cell.width has a floor of Math.ceil(rawGlyphWidth) which letterSpacing
      // cannot push below - a negative/rounds-down correction (e.g. Math.round's -0.2075 result
      // for this font/size) measurably does nothing, while any positive letterSpacing up to and
      // including the ceiling's own remainder reliably snaps the cell width to that ceiling.
      var integerWidth = Math.ceil(measuredWidth);
      var delta = integerWidth - measuredWidth;

      // Only adjust if there is a real fractional remainder (guards against floating-point noise
      // right at an already-integer value - Math.ceil of an exact integer equals itself, so delta
      // is exactly 0 there, not close to 1).
      if (delta > 0.01) {
        term.options.letterSpacing = delta;
        fitAddon.fit();
      }
    } catch (e) {
      // term._core._renderService.dimensions is xterm 5.5.0's private renderer surface (the only
      // place these numbers are exposed in this vendored version) - if it is ever unavailable,
      // degrade to whatever letterSpacing:0 measures rather than throwing out of createTerminal().
    }
  }

  // navigator.clipboard.writeText() is allowed for a same-page, user-gesture-triggered call with
  // no permission prompt (unlike readText() below) - see TerminalView.InitializeAsync's
  // PermissionRequested handler for the read side.
  // Whether the current selection was started with Alt held, which is xterm's column (rectangular)
  // selection: its per-row whitespace is the user's choice, so it is not trimmed (see copytext.js).
  var columnSelect = false;

  // The selection as it should reach the clipboard: xterm's text with the padding Claude Code / ConPTY
  // write at line ends removed (copytext.js has the why). Falls back to the raw text if copytext.js did not load.
  function selectionForClipboard() {
    var text = term.getSelection();
    var api = window.accelCopyText;
    if (!api) {
      return text;
    }

    // Where the selection began on its first row: a partial first row looks shorter than it was, which would
    // hide that it ended in a soft wrap (copytext.js joins those back into one sentence).
    var position = term.getSelectionPosition && term.getSelectionPosition();
    return api.normalizeTerminalCopy(text, {
      rectangular: columnSelect,
      columns: term.cols,
      startColumn: position && position.start ? position.start.x : 0,
    });
  }

  function copySelection() {
    if (!term.hasSelection()) {
      return;
    }

    var text = selectionForClipboard();
    if (text) {
      navigator.clipboard.writeText(text).catch(function () {
        // Best-effort - nothing actionable client-side if the OS clipboard write itself fails.
      });
    }

    // Clear it like Windows Terminal does: a second Ctrl+C with no selection is then the interrupt byte,
    // instead of silently re-copying until the user types or clicks.
    term.clearSelection();
  }

  // xterm has two more copy routes of its own, both of which would bypass copySelection and hand the clipboard
  // the raw (padded) selection: the browser `copy` event (Ctrl+Insert, the context menu's Copy), and the
  // right-click handler, which parks the selection text in xterm's hidden textarea for the native menu.
  function installCopyHandling() {
    var host = document.getElementById("term");
    host.addEventListener("mousedown", function (event) {
      columnSelect = event.altKey;
    }, true);

    // Capture phase on an ancestor, so this runs before - and, by stopping propagation, instead of - xterm's.
    host.addEventListener("copy", function (event) {
      if (!term.hasSelection() || !event.clipboardData) {
        return;
      }
      event.clipboardData.setData("text/plain", selectionForClipboard());
      event.preventDefault();
      event.stopPropagation();
    }, true);

    // Registered after term.open(), on the same element as xterm's own handler, so it runs after it and
    // overwrites the text xterm just parked in the textarea.
    term.element.addEventListener("contextmenu", function () {
      if (term.hasSelection() && term.textarea) {
        term.textarea.value = selectionForClipboard();
        term.textarea.select();
      }
    });
  }

  function pasteFromClipboard() {
    navigator.clipboard.readText().then(function (text) {
      if (text) {
        // term.paste() (not handleTerminalData directly) so xterm applies its own bracketed-paste
        // wrapping when the child has requested it, exactly as its built-in textarea paste path
        // does - handleTerminalData is still what actually reaches the socket underneath.
        term.paste(text);
      }
    }, function () {
      // Best-effort - e.g. an empty/non-text clipboard, or the permission grant not yet applied.
    });
  }

  function handleTerminalData(data) {
    if (!socket || socket.readyState !== WebSocket.OPEN) {
      // The user is actively trying to type into what looks like a dead terminal - if a
      // reconnect is already scheduled (backoff timer pending), jump it now instead of making
      // them wait out the delay. This keystroke itself is still dropped (no safe way to buffer it
      // across a socket that doesn't exist yet), same as before.
      if (!detachRequested && lastTabId && reconnectTimer) {
        clearTimeout(reconnectTimer);
        reconnectTimer = null;
        connect(lastTabId, lastPort);
      }

      return;
    }

    // BINARY frame, raw UTF-8 bytes - never text. See this file's header comment for why frame
    // type (not payload content) is what PtyRoutes.cs switches on.
    var bytes = new TextEncoder().encode(data);
    socket.send(bytes);
  }

  function sendResize() {
    if (!socket || socket.readyState !== WebSocket.OPEN || !term) {
      return;
    }

    // TEXT frame - the one JSON control message PtyRoutes.HandleControlMessage parses. Sending a
    // JS string to WebSocket.send always produces a text frame, never binary.
    socket.send(JSON.stringify({ resize: [term.cols, term.rows] }));
  }

  // --- performance reporting -------------------------------------------------------------------------------
  // Slow things are posted to the host (source "terminal-perf"), which writes them to accel-perf.log next to
  // the host's own UI-thread measurements, so "switching tabs is slow" can be told apart: the WPF UI thread,
  // the page's own main thread, or the attach itself (connect, replay, the app's redraw).
  function postPerf(text) {
    try {
      if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage({ source: "terminal-perf", message: text });
      }
    } catch (bridgeError) {
      // Best-effort.
    }
  }

  // Main-thread tasks over 100 ms in this page: a busy page delays input and painting for the whole terminal.
  try {
    if (window.PerformanceObserver) {
      new PerformanceObserver(function (list) {
        list.getEntries().forEach(function (entry) {
          postPerf("page long task " + Math.round(entry.duration) + " ms");
        });
      }).observe({ entryTypes: ["longtask"] });
    }
  } catch (observerError) {
    // longtask is not available everywhere; this is diagnostics only.
  }

  // One attach, from the host's accelAttachPty call to the point the output went quiet: how long the socket took
  // to open, to the first byte (server attach + replay), and until the stream settled (the app's own redraw).
  var attachTiming = null;

  function startAttachTiming(tabId) {
    if (attachTiming && attachTiming.timer) {
      clearTimeout(attachTiming.timer);
    }
    attachTiming = { tabId: tabId, t0: performance.now(), open: null, first: null, last: null, chars: 0, timer: null };
  }

  function noteAttachOpen() {
    if (attachTiming && attachTiming.open === null) {
      attachTiming.open = performance.now() - attachTiming.t0;
    }
  }

  function noteAttachData(length) {
    var timing = attachTiming;
    if (!timing) {
      return;
    }

    var elapsed = performance.now() - timing.t0;
    if (timing.first === null) {
      timing.first = elapsed;
    }
    timing.last = elapsed;
    timing.chars += length;

    if (timing.timer) {
      clearTimeout(timing.timer);
    }
    timing.timer = setTimeout(function () {
      if (attachTiming === timing) {
        attachTiming = null;
      }
      if (timing.last >= 150) {
        postPerf("attach tab=" + timing.tabId.slice(0, 8) + " open=" + Math.round(timing.open || 0) +
          " ms firstData=" + Math.round(timing.first) + " ms settled=" + Math.round(timing.last) +
          " ms chars=" + timing.chars);
      }
    }, 300);
  }

  // Called from C# (TerminalView.AttachPtyAsync) once CoreWebView2 navigation has completed and
  // xterm.js is already initialized - see TerminalView.BuildAttachScript's doc comment for the
  // tabId/port-passing mechanism (P2-T5b's stopgap, ahead of Phase 3's real tab/registry).
  window.accelAttachPty = function (tabId, port) {
    startAttachTiming(tabId);
    if (!term) {
      createTerminal();
    }

    // Without this, a freshly created (or reattached-to) session leaves keyboard focus wherever
    // it last was in the host WPF app (e.g. panel A's tree, or nowhere) instead of xterm's own
    // hidden input textarea - the terminal renders and the session is live, but the user's first
    // keystrokes go nowhere until they click into panel D themselves.
    term.focus();

    detachRequested = false;
    reconnectAttempts = 0;
    if (reconnectTimer) {
      clearTimeout(reconnectTimer);
      reconnectTimer = null;
    }

    // Belt-and-braces (TERMINAL_RENDERER_AUDIT.md Step 2): forces a full repaint of every row on
    // every tab attach. While WebGL is active this is a harmless no-op (it always redraws the
    // whole frame anyway); while in a DOM-fallback state, this turns today's *incidental* self-heal
    // (some other repaint path happening to scrub the ghost pixels) into a *guaranteed* one, without
    // waiting on the real WebGL retry fix above.
    try {
      term.refresh(0, term.rows - 1);
    } catch (refreshError) {
      // Best-effort - never block attach on a diagnostic/cosmetic repaint.
    }

    logTerminalEvent("log",
      "attach tab=" + tabId + " renderer=" + window.accelRendererType() +
      " cellMetrics=" + JSON.stringify(window.accelCellMetrics()));

    window.accelReceivedText = "";
    connect(tabId, port);
  };

  // Opens (or re-opens, on an unplanned drop - see scheduleReconnect) the PTY WebSocket for
  // tabId/port. Split out of accelAttachPty so a reconnect after a network-level drop (no
  // explicit accelDetachPty, no fresh accelAttachPty call from the host) can reuse the exact same
  // connection logic instead of duplicating it.
  function connect(tabId, port) {
    lastTabId = tabId;
    lastPort = port;

    if (socket) {
      try {
        socket.close();
      } catch (e) {
        // Best-effort close of a previous attach.
      }
    }

    // Deliberately a REAL loopback address, not the virtual host name: CoreWebView2.
    // SetVirtualHostNameToFolderMapping (see TerminalView.xaml.cs) only intercepts document/
    // subresource GET requests for the static files it maps to a folder - it does not proxy a
    // WebSocket upgrade to an arbitrary local TCP listener, and "accel-terminal" is not a real,
    // DNS- or hosts-file-resolvable host, so "wss://accel-terminal/..." would fail outright. The
    // real EventServer/Kestrel PTY route listens on 127.0.0.1:{port} in plain HTTP (loopback
    // only, per EventServer's own binding - see its class doc), so this is ws://, not wss://:
    // there is no TLS listener to speak TLS to. The browser still sends
    // "Origin: https://accel-terminal" on the upgrade request regardless of the connection
    // target, because Origin reflects the *page's* origin (this script runs on a page navigated
    // to https://accel-terminal/index.html) - exactly what PtyRoutes.ExpectedOrigin checks.
    // Confirmed empirically against the real route by this task's end-to-end smoke test, not
    // assumed - see the task report for what was actually observed.
    //
    // `mySocket` is captured per-attach, and every handler below checks identity against the
    // shared `socket` variable before mutating it. Found necessary empirically
    // (terminal-e2e-smoke-test's check (c), reattaching to a second tabId, caught it): closing
    // the OLD socket above does not make its close event fire synchronously, so by the time it
    // does fire, `socket` has already been reassigned to the NEW one - an identity-unchecked
    // `onclose { socket = null; }` would then null out the *new* socket's reference, not the
    // stale one it actually belongs to, since all handlers close over the same outer variable.
    var mySocket = new WebSocket("ws://127.0.0.1:" + port + "/pty/" + tabId);
    socket = mySocket;
    mySocket.binaryType = "arraybuffer";

    mySocket.onopen = function () {
      if (socket === mySocket) {
        reconnectAttempts = 0;
        noteAttachOpen();
        sendResize();
      }
    };

    mySocket.onmessage = function (event) {
      if (socket !== mySocket) {
        return;
      }

      // Server -> client is always a text frame (PtyRoutes.PumpOutputAsync), which the WebSocket
      // API always delivers here as a JS string, never an ArrayBuffer - nothing to decode.
      if (typeof event.data === "string") {
        // A test hook (the smoke tests read it back), capped so it cannot grow for as long as a tab stays attached.
        window.accelReceivedText = (window.accelReceivedText + event.data).slice(-262144);
        noteAttachData(event.data.length);

        var writtenAt = performance.now();
        var chars = event.data.length;
        term.write(event.data, function () {
          // The callback runs once xterm has parsed this chunk: a big one that takes long is a page-side stall.
          var took = performance.now() - writtenAt;
          if (took >= 100) {
            postPerf("xterm write of " + chars + " chars took " + Math.round(took) + " ms");
          }
        });
      }
    };

    mySocket.onclose = function () {
      if (socket === mySocket) {
        socket = null;
        if (!detachRequested) {
          scheduleReconnect();
        }
      }
    };

    mySocket.onerror = function () {
      // Cleanup happens in onclose; nothing else actionable client-side today.
    };
  }

  // Retries the same tabId/port after an unplanned socket drop (standby/resume being the common
  // case - see the reconnect-state comment near the top of this file), with capped exponential
  // backoff (0.5s, 1s, 2s, 4s, then flat 5s) so a PC that just woke up and is still bringing its
  // network stack back doesn't get hammered with immediate retries.
  function scheduleReconnect() {
    if (reconnectTimer || !lastTabId) {
      return;
    }

    var delay = Math.min(500 * Math.pow(2, reconnectAttempts), 5000);
    reconnectAttempts++;
    reconnectTimer = setTimeout(function () {
      reconnectTimer = null;
      connect(lastTabId, lastPort);
    }, delay);
  }

  // Called from C# (TerminalView.DetachPtyAsync) when panel C has no tab left to show (the last
  // open session's tab just closed) - closes any live socket and wipes the screen buffer so panel
  // D goes back to a blank black surface instead of freezing on the closed session's last frame.
  window.accelDetachPty = function () {
    detachRequested = true;
    lastTabId = null;
    lastPort = null;
    if (reconnectTimer) {
      clearTimeout(reconnectTimer);
      reconnectTimer = null;
    }

    if (socket) {
      try {
        socket.close();
      } catch (e) {
        // Best-effort close - the socket is being abandoned either way.
      }
      socket = null;
    }

    if (term) {
      term.reset();
    }
    appWantsMouse = false;
    mouseWheelAccumulator = 0;
    scheduleScrollbarRefresh();
  };

  // Test-only entry point for terminal-e2e-smoke-test's raw-Ctrl+C-byte check. Calls the exact
  // same handler xterm.js's real onData is wired to above - not a separate/special-cased send
  // path - so the check exercises production code, matching the task's explicit requirement not
  // to intercept/special-case Ctrl+C separately from normal typed input.
  window.accelSimulateInput = function (text) {
    handleTerminalData(text);
  };

  // Diagnostics for the integer-cell-metrics check (risk register item 4). term._core.
  // _renderService.dimensions is xterm 5.5.0's private renderer surface - the only place these
  // numbers are exposed in this vendored version - so this is wrapped defensively and returns
  // null rather than throwing if the internal shape ever changes.
  window.accelCellMetrics = function () {
    try {
      var dimensions = term._core._renderService.dimensions;
      return {
        cssWidth: dimensions.css.cell.width,
        cssHeight: dimensions.css.cell.height,
        deviceWidth: dimensions.device.cell.width,
        deviceHeight: dimensions.device.cell.height,
      };
    } catch (e) {
      return null;
    }
  };

  // Diagnostics for terminal-e2e-smoke-test's ConPTY-mode check: proves the host's injected build
  // number actually reached the Terminal's options, i.e. that xterm decided for itself whether this
  // machine's ConPTY needs the legacy wrapping workarounds, rather than being forced into them by
  // `windowsMode: true`. reflowEnabled reads xterm 5.5.0's private Buffer._isReflowEnabled - the only
  // place that decision is observable - so it is wrapped defensively like accelCellMetrics above.
  window.accelConPtyOptions = function () {
    if (!term) {
      return null;
    }

    var reflowEnabled = null;
    try {
      reflowEnabled = term._core._bufferService.buffers.normal._isReflowEnabled;
    } catch (e) {
      // Left null - reported as unknown rather than throwing out of a diagnostic.
    }

    return {
      injectedBuildNumber: typeof window.accelConPtyBuildNumber === "number" ? window.accelConPtyBuildNumber : null,
      windowsMode: term.options.windowsMode,
      convertEol: term.options.convertEol,
      windowsPtyBackend: term.options.windowsPty ? term.options.windowsPty.backend : null,
      windowsPtyBuildNumber: term.options.windowsPty ? term.options.windowsPty.buildNumber : null,
      reflowEnabled: reflowEnabled,
    };
  };

  window.accelSocketState = function () {
    return socket ? socket.readyState : -1;
  };

  // Diagnostic: which renderer is actually painting - "webgl" only while the WebGL addon is
  // loaded and its context alive (see activateWebglRenderer's onContextLoss fallback), "dom"
  // otherwise. Lets a host/smoke test verify the ghosting fix's renderer actually engaged on
  // this machine instead of silently degrading.
  window.accelRendererType = function () {
    return webglActive ? "webgl" : "dom";
  };

  // Exposed for terminal-e2e-smoke-test's resize-reaches-child check: the exact function the
  // ResizeObserver callback above calls in production, so driving it from a test exercises the
  // real send path, not a look-alike. `term`/`fitAddon`/etc. are private to this file's closure
  // (not reachable from a bare CoreWebView2.ExecuteScriptAsync("term...") call from the host, which
  // runs in the page's own global scope, not inside this IIFE) - window.accelResizeTerminal is
  // the one exposed entry point a test needs to drive a resize the same way FitAddon would.
  window.accelSendResize = sendResize;
  window.accelResizeTerminal = function (cols, rows) {
    if (term) {
      term.resize(cols, rows);
    }
    sendResize();
  };

  // Diagnostic: term.cols/term.rows are otherwise unreachable from outside this closure (same
  // reason accelResizeTerminal exists) - used by terminal-e2e-smoke-test to confirm a resize
  // was actually applied client-side before asserting it reached the child.
  window.accelTermSize = function () {
    return term ? { cols: term.cols, rows: term.rows } : null;
  };

  // Host-callable font-size control (TerminalView.SetFontSizeAsync) and its read-back, so the host
  // - or a smoke test - can drive the exact same code path the keyboard/wheel shortcuts use. The
  // setter is the real setFontSize, not a look-alike, so it clamps, re-fits, re-snaps, resizes the
  // child and reports back to the host exactly like a keypress would.
  window.accelSetTerminalFontSize = function (fontSize) {
    setFontSize(fontSize);
  };
  window.accelGetTerminalFontSize = function () {
    return term ? term.options.fontSize : null;
  };

  try {
    createTerminal();
    document.title = "accel-terminal-ready";
  } catch (e) {
    document.title = "accel-terminal-error:" + e.message;
  }
})();
