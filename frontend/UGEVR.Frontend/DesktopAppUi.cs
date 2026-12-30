namespace UGEVR.Frontend;

internal static class DesktopAppUi
{
    internal const string SvgIcon = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 128 128">
          <rect width="128" height="128" rx="28" fill="#141519"/>
          <rect x="6" y="6" width="116" height="116" rx="22" fill="none" stroke="#3D3F48" stroke-width="4"/>
          <rect x="20" y="38" width="88" height="52" rx="18" fill="#202127" stroke="#FF9155" stroke-width="6"/>
          <circle cx="47" cy="64" r="12" fill="#FF9155"/>
          <circle cx="81" cy="64" r="12" fill="#FF9155"/>
          <path d="M56 78 C60 72, 68 72, 72 78" fill="none" stroke="#141519" stroke-width="6" stroke-linecap="round"/>
        </svg>
        """;

    internal static string RenderHtml(string token) => HtmlTemplate.Replace("__UGEVR_TOKEN__", token, StringComparison.Ordinal);

    const string HtmlTemplate = """
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width,initial-scale=1">
        <title>UGEVR — VR Launcher</title>
        <link rel="icon" type="image/svg+xml" href="/icon.svg">
        <style>
          :root {
            --bg: #141519;
            --surface: #101115;
            --card: #202127;
            --card-hover: #2A2C34;
            --btn: #27292F;
            --edge: #3D3F48;
            --ink: #F5F5F7;
            --muted: #A6AAB8;
            --accent: #FF9155;
            --accent-hover: #FFB082;
            --accent-ink: #1F140E;
            --live: #25443F;
            --live-ink: #8CE8D5;
            --warn: #4B382B;
            --warn-ink: #FFD2A6;
            --danger: #5A282D;
            --danger-ink: #FFB3B8;
            --font-scale: 1;
          }
          [hidden], body:not(.windows) .native, body:not(.linux) .proton { display: none !important; }
          .panel, .hero > div, .profile-row > div { min-width: 0; overflow-wrap: anywhere; }
          #tools { margin-bottom: 16px; }
          #tools details { margin-top: 8px; }
          #tools .toolbar { margin: 12px 0 0; }
          #agentTranscript { max-height: 18rem; overflow-y: auto; }
          #agentEye { width: min(100%, 380px); max-height: 240px; object-fit: contain; }
          #agentText { min-width: 10em; flex: 1; }
          .input, select { max-width: 100%; }
          #tools .input, #tools select { min-width: 0; }
          .toast { overflow-wrap: anywhere; }
          .toast span { min-width: 0; }
          .setting-preview { display: flex; justify-content: space-between; gap: 10px; padding: 6px 0; border-bottom: 1px solid var(--edge); }
          .setting-preview span { color: var(--muted); }
          .settings-summary { margin: 12px 0; }
          .checks { white-space: pre-wrap; font-size: .86em; }
          body.large-text { --font-scale: 1.22; }
          * { box-sizing: border-box; }
          html, body {
            margin: 0; padding: 0; min-height: 100vh;
            background: var(--bg); color: var(--ink);
            font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", "Noto Sans", Inter, Roboto, sans-serif;
            font-size: calc(15px * var(--font-scale));
            line-height: 1.45;
          }
          button, input, select {
            font: inherit; color: var(--ink);
          }
          :focus-visible, .gp-focus {
            outline: 3px solid var(--accent) !important;
            outline-offset: 2px;
          }
          .shell { display: flex; flex-direction: column; min-height: 100vh; }
          .topbar {
            position: sticky; top: 0; z-index: 20;
            display: flex; align-items: center; gap: 12px; flex-wrap: wrap;
            padding: 12px 20px; background: var(--surface);
            border-bottom: 1px solid var(--edge);
          }
          .brand {
            display: flex; align-items: center; gap: 10px;
            font-weight: 800; letter-spacing: 0.04em; font-size: 1.15em;
            margin-right: 12px;
          }
          .brand img { width: 30px; height: 30px; }
          .host-pill {
            font-size: 0.78em; color: var(--muted); background: var(--card);
            border: 1px solid var(--edge); border-radius: 999px; padding: 3px 10px;
          }
          .tabs { display: flex; gap: 6px; }
          .tab {
            background: transparent; border: 1px solid transparent;
            padding: 8px 16px; border-radius: 8px; cursor: pointer; font-weight: 600;
            color: var(--muted);
          }
          .tab:hover { background: var(--card); color: var(--ink); }
          .tab.active {
            background: transparent; color: var(--ink); border-bottom: 3px solid var(--accent); border-radius: 0;
          }
          .spacer { flex: 1; }
          .btn {
            background: var(--btn); border: 1px solid var(--edge);
            border-radius: 8px; padding: 8px 14px; cursor: pointer; font-weight: 600;
            transition: background 0.12s ease, border-color 0.12s ease;
          }
          .btn:hover:not(:disabled) { background: var(--card-hover); border-color: #5C6070; }
          .btn:disabled { opacity: 0.45; cursor: not-allowed; }
          .btn.primary {
            background: var(--accent); color: var(--accent-ink); border-color: var(--accent);
            font-weight: 700;
          }
          .btn.primary:hover:not(:disabled) { background: var(--accent-hover); }
          .btn.danger { background: var(--danger); color: var(--danger-ink); border-color: #823C43; }
          .btn.success { background: var(--live); color: var(--live-ink); border-color: #3A6B63; }
          .main { flex: 1; padding: 20px; max-width: 1280px; width: 100%; margin: 0 auto; }
          .toast {
            display: none; margin-bottom: 16px; padding: 12px 16px; border-radius: 10px;
            background: var(--card); border: 1px solid var(--accent); color: var(--ink);
          }
          .toast.show { display: flex; align-items: center; justify-content: space-between; gap: 12px; }
          .toast.err { border-color: #E06C75; background: #2D1B1E; }
          .view { display: none; }
          .view.active { display: block; }
          .toolbar {
            display: flex; flex-wrap: wrap; gap: 10px; align-items: center; margin-bottom: 16px;
          }
          .input, select {
            background: var(--card); border: 1px solid var(--edge); border-radius: 8px;
            padding: 8px 12px; min-width: 220px;
          }
          .pills { display: flex; gap: 6px; flex-wrap: wrap; }
          .pill {
            background: var(--card); border: 1px solid var(--edge); border-radius: 999px;
            padding: 5px 12px; cursor: pointer; font-size: 0.88em; color: var(--muted);
          }
          .pill.active { border-color: var(--accent); color: var(--ink); background: #2B2320; }
          .grid {
            display: grid; grid-template-columns: repeat(auto-fill, minmax(min(170px, 43%), 1fr)); gap: 14px;
          }
          .game-card {
            display: flex; flex-direction: column; text-align: left;
            background: var(--card); border: 2px solid var(--edge); border-radius: 12px;
            overflow: hidden; cursor: pointer; padding: 0; transition: transform 0.12s ease, border-color 0.12s ease;
          }
          .game-card:hover { transform: translateY(-2px); border-color: #6B7082; }
          .game-card.selected { border-color: var(--accent); }
          .game-art {
            width: 100%; aspect-ratio: 2 / 3; background: #191B21;
            display: flex; align-items: center; justify-content: center; color: var(--muted); font-weight: 700;
          }
          .game-art img { width: 100%; height: 100%; object-fit: contain; display: block; }
          .game-body { padding: 10px 12px; display: flex; flex-direction: column; gap: 6px; }
          .game-title { font-weight: 700; font-size: 1.02em; word-break: break-word; }
          .badges { display: flex; flex-wrap: wrap; gap: 6px; }
          .badge {
            font-size: 0.76em; padding: 2px 8px; border-radius: 999px;
            background: #2A2D36; color: var(--muted); border: 1px solid var(--edge);
          }
          .badge.live { background: var(--live); color: var(--live-ink); border-color: #3A6B63; }
          .badge.warn { background: var(--warn); color: var(--warn-ink); border-color: #6D503C; }
          .hero {
            position: relative; isolation: isolate; overflow: hidden; border-radius: 14px;
            background: linear-gradient(125deg, #35313b, #202127); margin: 12px 0 16px;
            display: flex; align-items: center; min-height: clamp(195px, 26vw, 340px);
          }
          .hero-art, .hero-art::after { position: absolute; inset: 0; }
          .hero-art { z-index: -1; }
          .hero-art::after { content: ""; background: linear-gradient(90deg, #100e14ef, transparent 85%), linear-gradient(0deg, #111218a8, transparent 60%); }
          .hero-art img { width: 100%; height: 100%; object-fit: cover; }
          .hero-info, .profile-bar, .comfort-row { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 12px; }
          .hero-info { width: 100%; flex-direction: column; align-items: start; gap: 20px; padding: clamp(16px, 3vw, 32px); }
          .hero h1 { margin: 0; font-size: clamp(1.6em, 3vw, 2.5em); line-height: 1.12; text-shadow: 0 2px 10px #111; }
          #btnLaunchDirect { padding: 12px 22px; font-size: 1.08em; }
          #backLibrary { background: transparent; border: 0; padding-left: 0; color: var(--muted); }
          #launchProfile { margin-bottom: 16px; }
          #launchProfile h2 { margin: 0; }
          .profile-bar { padding-bottom: 12px; }
          .comfort-row { padding: 12px 0; border-top: 1px solid var(--edge); }
          .comfort-row select { min-width: min(220px, 100%); }
          .profile-bar .btn { margin-left: auto; }
          .tab[data-tab="play"] { max-width: 30vw; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; }
          .action-help { color: var(--muted); font-size: .9em; margin: 8px 0 14px; }
          .mono-path { font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace; font-size: 0.82em; color: var(--muted); word-break: break-all; }
          .cta-row { display: flex; flex-wrap: wrap; gap: 10px; margin-top: 14px; }
          .cta-row .btn { padding: 11px 20px; font-size: 1.02em; }
          .panel-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; }
          @media (max-width: 860px) { .panel-grid { grid-template-columns: 1fr; } }
          .panel {
            background: var(--card); border: 1px solid var(--edge); border-radius: 12px;
            padding: 16px;
          }
          .panel h2 { margin: 0 0 12px 0; font-size: 1.08em; }
          .field { display: flex; flex-direction: column; gap: 5px; margin-bottom: 12px; }
          .field label { font-size: 0.86em; color: var(--muted); font-weight: 600; }
          .status-list { list-style: none; padding: 0; margin: 0; display: flex; flex-direction: column; gap: 8px; }
          .status-item { padding: 8px 10px; border-radius: 8px; background: var(--surface); border: 1px solid var(--edge); font-size: 0.9em; }
          .status-item.ok { border-color: #3A6B63; background: #182926; color: var(--live-ink); }
          .status-item.bad { border-color: #7C4449; background: #2A1A1D; color: var(--danger-ink); }
          .session-banner {
            display: none; background: #182926; border: 1px solid #3A6B63; border-radius: 12px;
            padding: 14px 18px; margin-bottom: 16px; align-items: center; justify-content: space-between; gap: 12px; flex-wrap: wrap;
          }
          .session-banner.show { display: flex; }
          .profile-row {
            display: grid; grid-template-columns: 1.2fr 1fr auto; gap: 12px; align-items: center;
            background: var(--card); border: 1px solid var(--edge); border-radius: 10px;
            padding: 12px 14px; margin-bottom: 10px;
          }
          @media (max-width: 800px) { .profile-row { grid-template-columns: 1fr; } }
          .hint { font-size: 0.83em; color: var(--muted); margin-top: 3px; }
          details.advanced { margin-top: 14px; background: var(--surface); border: 1px solid var(--edge); border-radius: 10px; padding: 10px 14px; }
          details.advanced summary { cursor: pointer; font-weight: 600; color: var(--muted); }
          pre.code {
            background: #0B0C0F; border: 1px solid var(--edge); border-radius: 8px;
            padding: 10px; overflow-x: auto; font-size: 0.82em; white-space: pre-wrap; word-break: break-all;
          }
          .footer-hints {
            padding: 10px 20px; background: var(--surface); border-top: 1px solid var(--edge);
            font-size: 0.82em; color: var(--muted); display: flex; gap: 16px; flex-wrap: wrap;
          }
          .kbd {
            display: inline-block; padding: 1px 6px; border-radius: 5px;
            background: var(--card); border: 1px solid var(--edge); color: var(--ink); font-weight: 700; margin-right: 4px;
          }
        </style>
        </head>
        <body>
        <div class="shell">
          <header class="topbar">
            <div class="brand">
              <svg width="32" height="26" viewBox="0 0 32 26" fill="var(--accent)" aria-hidden="true"><path d="M4 2h7L7 15l5 5 6-18h6l-8 23H8L0 17ZM26 2h6l-8 23h-6Z"/></svg>
              <span>UGEVR</span>
              <span id="hostPill" class="host-pill">Desktop</span>
            </div>
            <nav class="tabs" role="tablist">
              <button class="tab active" data-tab="library" role="tab">Library</button>
              <button class="tab" data-tab="play" role="tab">Play</button>
              <button class="tab" data-tab="profiles" role="tab">Profiles</button>
            </nav>
            <div class="spacer"></div>
            <button id="btnTextSize" class="btn" title="Toggle larger text">Larger text</button>
            <button id="btnAddSteam" class="btn proton" title="Add UGEVR to Steam Gaming Mode">Add to Steam</button>
            <button id="btnQuit" class="btn">Quit</button>
          </header>

          <main class="main">
            <div id="toast" class="toast" role="status">
              <span id="toastText"></span>
              <button class="btn" onclick="hideToast()">Dismiss</button>
            </div>

            <div id="sessionBanner" class="session-banner">
              <div>
                <strong id="sessionTitle">VR Session Active</strong>
                <div id="sessionMetrics" class="hint" style="color:var(--live-ink)">Waiting for headset frames...</div>
              </div>
              <button class="btn native" id="btnToggleVr">Turn off VR</button>
              <button class="btn native" id="btnRecenter">Recenter</button>
              <button class="btn native" id="btnPlan">Review saved plan</button>
              <button class="btn native" id="btnExport">Export support bundle</button>
              <button id="btnStopSession" class="btn danger">Stop Session</button>
            </div>

            <div id="tools" class="native" hidden>
              <details class="advanced" id="controls">
                <summary>Session controls</summary>
                <div class="toolbar">
                  <select id="liveCommand" aria-label="Adjustment"></select>
                  <select id="liveChoice" aria-label="Value"></select>
                  <input class="input" id="liveValue" aria-label="Custom value" hidden>
                  <button class="btn" id="btnAdjust">Apply</button>
                </div>
              </details>
              <details class="advanced" id="studio">
                <summary>Agent Studio</summary>
                <div class="toolbar">
                  <select id="agentProvider" aria-label="Model provider">
                    <option value="openai">OpenAI</option>
                    <option value="anthropic">Anthropic</option>
                  </select>
                  <button class="btn" id="agentStart">Start local agent</button>
                  <button class="btn" id="agentStop">Stop local agent</button>
                  <button class="btn" id="agentCopy">Copy MCP configuration</button>
                </div>
                <p class="hint" id="agentStatus" role="status"></p>
                <div id="agentSelection" class="mono-path"></div>
                <img id="agentEye" alt="Latest eye capture" hidden>
                <div id="agentPath" class="mono-path"></div>
                <pre class="code" id="agentTranscript" aria-label="Agent conversation"></pre>
                <form id="agentForm" class="toolbar">
                  <input class="input" required id="agentText" maxlength="8192" placeholder="Message the agent" aria-label="Message the agent">
                  <label><input type="checkbox" id="agentInclude"> Include eye view</label>
                  <button class="btn primary" id="agentSend">Send</button>
                </form>
              </details>
            </div>
            <!-- PLAY TAB -->
            <section id="view-play" class="view">
              <div id="playEmpty" class="panel" style="display:none">
                <h2>No game selected</h2>
                <p class="hint">Choose a Unity game from your library or add a local Windows executable.</p>
                <button class="btn primary" onclick="switchTab('library')">Open Library</button>
              </div>
              <div id="playContent" style="display:none">
                <button id="backLibrary" class="btn" onclick="switchTab('library')">← Back to Library</button>
                <div class="hero">
                  <div id="heroArt" class="hero-art" aria-hidden="true"></div>
                  <div class="hero-info">
                    <h1 id="heroTitle">Game</h1>
                    <button id="btnLaunchDirect" class="btn primary" title="Start this game now for one VR session">Launch in VR</button>
                  </div>
                </div>
                <div class="panel" id="launchProfile">
                  <div class="profile-bar">
                    <h2><label for="cameraSlot">Launch profile</label></h2>
                    <select id="cameraSlot" aria-describedby="portalHelp" disabled></select>
                    <button class="btn" onclick="switchTab('profiles')">View settings</button>
                  </div>
                  <p id="portalHelp" class="action-help" role="status" hidden></p>
                  <h2>Comfort</h2>
                  <div class="action-help">Saved for this game’s next launch. <span class="proton">Use Launch in VR with OpenVR to apply these settings. Steam launch options are separate.</span></div>
                  <label class="comfort-row">Turning<select id="turnMode" disabled></select></label>
                  <label class="comfort-row">Movement reference<select id="movementRef" disabled></select></label>
                </div>
                <div class="panel proton" style="margin-bottom:16px">
                  <button id="btnSteamToggle" class="btn success proton">Enable VR in Steam</button>
                  <div id="steamHelp" class="action-help"></div>
                </div>

                <div class="panel-grid">
                  <div class="panel native">
                    <h2>Launch review</h2>
                    <div id="deploymentSummary" class="hint"></div>
                    <div id="settingPreview" class="settings-summary"></div>
                    <label id="quickLabel" hidden><input type="checkbox" id="quickSettings"> In-game Quick Settings</label>
                    <div class="cta-row"><button class="btn" onclick="switchTab('profiles')">Edit profile</button></div>
                  </div>
                  <div class="panel proton">
                    <h2>Proton &amp; VR Setup</h2>
                    <div class="field">
                      <label for="optVrRuntime">VR Runtime</label>
                      <select id="optVrRuntime">
                        <option value="openvr">OpenVR (SteamVR — works on 64-bit &amp; 32-bit)</option>
                        <option value="openxr">OpenXR (SteamVR / Monado / WiVRn)</option>
                      </select>
                    </div>
                    <div class="field">
                      <label for="optGraphicsApi">Graphics API</label>
                      <select id="optGraphicsApi">
                        <option value="d3d11">Direct3D 11 (DXVK — recommended default)</option>
                        <option value="d3d12">Direct3D 12 (VKD3D-Proton)</option>
                      </select>
                    </div>
                    <label id="framePadField" hidden><input type="checkbox" id="framePad"> Map Frame controllers to a gamepad for this launch</label>
                    <div class="field" id="fieldProton">
                      <label for="optProton">Proton Version</label>
                      <select id="optProton"><option value="">Auto-detect</option></select>
                    </div>
                    <div class="field" id="fieldRuntime">
                      <label for="optRuntime">Steam Linux Runtime</label>
                      <select id="optRuntime"><option value="">Auto-detect</option></select>
                    </div>
                    <div class="field" id="fieldFex" style="display:none">
                      <label for="optFexTso">Steam Frame ARM64 FEX TSO</label>
                      <select id="optFexTso">
                        <option value="">Default (Fast / Relaxed TSO)</option>
                        <option value="false">Fast (TSO disabled)</option>
                        <option value="true">Strict compatibility (TSO enabled)</option>
                      </select>
                    </div>
                    <div id="openXrFields" style="display:none">
                      <div class="field">
                        <label for="optXrLoader">Windows openxr_loader.dll path</label>
                        <input id="optXrLoader" class="input" placeholder="/home/deck/xr/openxr_loader.dll">
                      </div>
                      <div class="field">
                        <label for="optXrJson">Linux OpenXR runtime JSON (optional)</label>
                        <input id="optXrJson" class="input" placeholder="/usr/share/openxr/1/openxr_monado.json">
                      </div>
                    </div>
                  </div>

                  <div class="panel">
                    <div class="profile-bar"><h2>Readiness</h2>
                      <button id="btnRefreshInspect" class="btn">Re-check setup</button>
                    </div>
                    <div class="hint">Checks compatibility and installed files without starting the game.</div>
                    <div id="heroBadges" class="badges" style="margin:8px 0"></div>
                    <div id="heroPath" class="mono-path"></div>
                    <ul id="readinessList" class="status-list"></ul>
                    <details class="advanced native">
                      <summary>File inspection</summary>
                      <pre class="checks" id="fileChecks"></pre>
                    </details>
                    <details class="advanced proton" id="advancedBox">
                      <summary>Steam Launch Options (auto-applied by Enable VR in Steam)</summary>
                      <pre id="launchOptionsCode" class="code">Select a ready game to preview launch options.</pre>
                      <button id="btnCopyLaunch" class="btn">Copy Launch Options</button>
                    </details>
                  </div>
                </div>
              </div>
            </section>

            <!-- LIBRARY TAB -->
            <section id="view-library" class="view active">
              <h1>Detected games</h1>
              <div class="toolbar">
                <input id="searchBox" class="input" placeholder="Search Unity games...">
                <div class="pills" id="filterPills">
                  <button class="pill active" data-filter="all">All</button>
                  <button class="pill proton" data-filter="enabled">VR Enabled</button>
                  <button class="pill" data-filter="Steam">Steam</button>
                  <button class="pill native" data-filter="Epic Games Store">Epic</button>
                  <button class="pill native" data-filter="GOG Galaxy">GOG</button>
                  <button class="pill native" data-filter="Xbox">Xbox</button>
                  <button class="pill" data-filter="Local">Manual</button>
                </div>
                <div class="spacer"></div>
                <button id="btnReloadLib" class="btn">Refresh Library</button>
              </div>
              <div id="gameGrid" class="grid"></div>
              <details class="advanced" style="margin-top:18px">
                <summary>Add a local Windows Unity game (.exe) manually</summary>
                <div class="toolbar" style="margin-top:10px;margin-bottom:0">
                  <input id="addGamePath" class="input" style="flex:1" placeholder="/home/deck/.local/share/Steam/steamapps/common/Game/Game.exe">
                  <button id="btnAddLocalGame" class="btn primary">Add Game</button>
                </div>
              </details>
            </section>

            <!-- PROFILES TAB -->
            <section id="view-profiles" class="view">
              <div class="toolbar">
                <button class="btn" onclick="switchTab('play')">← Back to game</button>
                <strong id="profileGameLabel">Game Profile</strong>
                <div class="pills" id="profileCats">
                  <button class="pill active" data-cat="All">All</button>
                  <button class="pill" data-cat="Runtime & Graphics">Runtime &amp; Graphics</button>
                  <button class="pill" data-cat="Motion & Interaction">Motion &amp; Interaction</button>
                  <button class="pill" data-cat="HUD & Tracking">HUD &amp; Tracking</button>
                </div>
              </div>
              <div id="profileList"></div>
            </section>
          </main>

          <footer class="footer-hints">
            <span><span class="kbd">A</span> Select</span>
            <span><span class="kbd">B</span> Back</span>
            <span><span class="kbd">LB</span>/<span class="kbd">RB</span> Switch Tab</span>
            <span><span class="kbd">D-Pad</span> Navigate</span>
            <span id="footerStatus" style="margin-left:auto"></span>
          </footer>
        </div>

        <script>
        const TOKEN = "__UGEVR_TOKEN__";
        const state = {
          tab: "library",
          libraryScroll: 0,
          library: null,
          selectedGameId: null,
          inspect: null,
          profile: null,
          profileCategory: "All",
          filter: "all",
          search: "",
          largeText: false,
          windows: false,
          inspection: 0,
          session: null,
          busy: false
        };

        async function api(method, url, body) {
          const headers = { "X-UGEVR-Token": TOKEN };
          if (body !== undefined) headers["Content-Type"] = "application/json";
          const res = await fetch(url, {
            method,
            headers,
            body: body !== undefined ? JSON.stringify(body) : undefined
          });
          const data = await res.json().catch(() => ({}));
          if (!res.ok) throw new Error(data.error || ("Request failed (" + res.status + ")"));
          return data;
        }

        function showToast(msg, isErr) {
          const el = document.getElementById("toast");
          document.getElementById("toastText").textContent = msg;
          el.className = "toast show" + (isErr ? " err" : "");
        }
        function hideToast() { document.getElementById("toast").className = "toast"; }

        function switchTab(tab) {
          if (state.tab === "library") state.libraryScroll = window.scrollY;
          state.tab = tab;
          document.querySelectorAll(".tab").forEach(b => b.classList.toggle("active", b.dataset.tab === tab));
          document.querySelectorAll(".view").forEach(v => v.classList.toggle("active", v.id === "view-" + tab));
          if (tab === "profiles" && state.selectedGameId) loadProfile();
          if (tab === "play" && state.selectedGameId) { inspectSelected(); loadProfile(); }
          if (tab === "library") {
            document.querySelector(".game-card.selected")?.focus({ preventScroll: true });
            window.scrollTo(0, state.libraryScroll);
          } else window.scrollTo(0, 0);
        }

        document.querySelectorAll(".tab").forEach(b => b.addEventListener("click", () => switchTab(b.dataset.tab)));

        function currentOptions() {
          const fexVal = document.getElementById("optFexTso").value;
          return {
            vr_runtime: document.getElementById("optVrRuntime").value,
            graphics_api: document.getElementById("optGraphicsApi").value,
            proton: document.getElementById("optProton").value || null,
            runtime: document.getElementById("optRuntime").value || null,
            openxr_loader: document.getElementById("optXrLoader").value.trim() || null,
            openxr_runtime_json: document.getElementById("optXrJson").value.trim() || null,
            fex_tso_enabled: fexVal === "" ? null : fexVal === "true"
          };
        }

        let libraryTimer, libraryRequest = 0;
        async function loadLibrary(keepSelection, refresh = false, polling = false) {
          clearTimeout(libraryTimer);
          const request = ++libraryRequest;
          try {
            const data = await api("GET", "/api/library?stream=1" + (refresh ? "&refresh=1" : ""));
            if (request !== libraryRequest) return;
            if (data.scanning) libraryTimer = setTimeout(() => loadLibrary(true, false, true), 1500);
            const previous = state.selectedGameId;
            state.library = data;
            state.windows = data.platform === "windows";
            document.body.classList.toggle("windows", state.windows);
            document.body.classList.toggle("linux", !state.windows);
            if (state.windows) document.getElementById("addGamePath").placeholder = "C:\\Games\\Game\\Game.exe";
            state.largeText = !!data.larger_text;
            document.body.classList.toggle("large-text", state.largeText);
            document.getElementById("btnTextSize").textContent = state.largeText ? "Default text" : "Larger text";
            document.getElementById("hostPill").textContent = data.host_profile;
            document.getElementById("fieldFex").style.display = data.host_arch === "arm64" ? "flex" : "none";
            document.getElementById("footerStatus").textContent =
              (data.games.length) + " Unity game" + (data.games.length === 1 ? "" : "s") +
              (data.steam_root ? " · Steam found" : " · Steam not found") + (data.scanning ? " · Scanning…" : "");

            if (!keepSelection || !data.games.some(g => g.game_id === state.selectedGameId)) {
              state.selectedGameId = data.selected_game_id || (data.games[0] ? data.games[0].game_id : null);
            }
            renderLibrary();
            if (polling && previous === state.selectedGameId) return;
            if (!state.selectedGameId) renderPlayEmpty();
            else if (state.tab === "play") { await inspectSelected(); await loadProfile(); }
            else if (state.tab === "profiles") await loadProfile();
          } catch (e) {
            showToast(e.message, true);
          }
        }

        function renderLibrary() {
          const grid = document.getElementById("gameGrid");
          const q = state.search.trim().toLowerCase();
          const games = (state.library?.games || []).filter(g => {
            if (state.filter === "enabled" && !g.steam_vr_enabled) return false;
            if (!["all", "enabled"].includes(state.filter) && g.store !== state.filter) return false;
            if (q && !g.name.toLowerCase().includes(q) && !g.executable.toLowerCase().includes(q)) return false;
            return true;
          });
          grid.innerHTML = "";
          if (games.length === 0) {
            grid.innerHTML = state.library?.scanning ? '<div class="panel">Scanning libraries…</div>' : '<div class="panel">No Unity games matched. Install a Unity game in Steam or add one manually below.</div>';
            return;
          }
          for (const g of games) {
            const card = document.createElement("button");
            card.className = "game-card" + (g.game_id === state.selectedGameId ? " selected" : "");
            card.onclick = async () => {
              if (state.busy) return;
              try { await api("POST", "/api/library/select", { game_id: g.game_id }); }
              catch (error) { showToast(error.message, true); return; }
              state.selectedGameId = g.game_id;
              renderLibrary();
              switchTab("play");
            };
            const artHtml = g.has_artwork && g.app_id
              ? `<img src="/api/artwork/${g.app_id}?token=${encodeURIComponent(TOKEN)}" alt="" loading="lazy">`
              : `<span>${escapeHtml(g.name.slice(0, 2).toUpperCase())}</span>`;
            const vrBadge = g.steam_vr_enabled
              ? `<span class="badge live">VR Enabled (${escapeHtml((g.installed_backend || "").toUpperCase())} ${escapeHtml(g.installed_arch || "")})</span>`
              : "";
            card.innerHTML = `
              <div class="game-art">${artHtml}</div>
              <div class="game-body">
                <div class="game-title">${escapeHtml(g.name)}</div>
                ${vrBadge}
              </div>`;
            grid.appendChild(card);
          }
        }

        function renderPlayEmpty() {
          document.getElementById("playEmpty").style.display = "block";
          document.getElementById("playContent").style.display = "none";
        }

        async function inspectSelected() {
          const ticket = ++state.inspection;
          state.inspect = null;
          if (!state.selectedGameId) { renderPlayEmpty(); return; }
          document.getElementById("btnLaunchDirect").disabled = true;
          document.getElementById("btnSteamToggle").disabled = true;
          document.getElementById("heroTitle").textContent = "Checking game…";
          for (const id of ["heroPath", "heroBadges", "heroArt", "readinessList", "settingPreview", "fileChecks", "deploymentSummary", "launchOptionsCode"])
            document.getElementById(id).textContent = "";
          document.getElementById("playEmpty").style.display = "none";
          document.getElementById("playContent").style.display = "block";
          document.getElementById("openXrFields").style.display =
            document.getElementById("optVrRuntime").value === "openxr" ? "block" : "none";
          try {
            const opts = currentOptions();
            const qs = new URLSearchParams();
            qs.set("vr_runtime", opts.vr_runtime);
            qs.set("graphics_api", opts.graphics_api);
            if (opts.proton) qs.set("proton", opts.proton);
            if (opts.runtime) qs.set("runtime", opts.runtime);
            if (opts.openxr_loader) qs.set("openxr_loader", opts.openxr_loader);
            if (opts.openxr_runtime_json) qs.set("openxr_runtime_json", opts.openxr_runtime_json);
            if (opts.fex_tso_enabled !== null) qs.set("fex_tso_enabled", String(opts.fex_tso_enabled));
            const data = await api("GET", "/api/game/" + encodeURIComponent(state.selectedGameId) + "/inspect?" + qs.toString());
            if (ticket !== state.inspection || data.game_id !== state.selectedGameId) return;
            state.inspect = data;
            document.getElementById("quickSettings").checked = false;
            renderPlay();
          } catch (e) {
            showToast(e.message, true);
          }
        }

        function populateSelect(id, candidates, selectedPath, steamRoot) {
          const sel = document.getElementById(id);
          const prev = sel.value;
          sel.innerHTML = '<option value="">Auto-detect</option>';
          for (const name of (candidates || [])) {
            const opt = document.createElement("option");
            opt.value = steamRoot ? (steamRoot.replace(/[\\/]+$/, "") + "/steamapps/common/" + name) : name;
            opt.textContent = name;
            sel.appendChild(opt);
          }
          if (prev && Array.from(sel.options).some(o => o.value === prev)) sel.value = prev;
        }

        function renderPlay() {
          const d = state.inspect;
          if (!d) return;
          document.getElementById("heroTitle").textContent = d.name;
          document.getElementById("heroPath").textContent = d.executable;
          const gameMeta = (state.library?.games || []).find(g => g.game_id === d.game_id);
          const heroArt = document.getElementById("heroArt");
          document.querySelector('[data-tab="play"]').textContent = d.name;
          if (gameMeta?.has_banner && d.app_id) {
            heroArt.innerHTML = `<img src="/api/artwork/${d.app_id}?kind=banner&token=${encodeURIComponent(TOKEN)}" alt="">`;
          } else {
            heroArt.textContent = "";
          }

          const badges = [];
          if (d.player?.backend) {
            badges.push(`<span class="badge live">Unity ${escapeHtml(d.player.backend.toUpperCase())} · ${escapeHtml(d.player.architecture || "")}</span>`);
          } else if (d.player?.architecture) {
            badges.push(`<span class="badge warn">${escapeHtml(d.player.route || "unsupported")} · ${escapeHtml(d.player.architecture)}</span>`);
          }
          if (!state.windows && d.payload_available) badges.push(`<span class="badge">Payload: ${escapeHtml(d.payload_folder || "installed")}</span>`);
          else if (!state.windows) badges.push(`<span class="badge warn">${d.payload_error ? "Payload check failed" : "Payload not bundled"}</span>`);
          if (d.steam_vr_enabled) badges.push(`<span class="badge live">VR Enabled in Steam</span>`);
          document.getElementById("heroBadges").innerHTML = badges.join("");

          updateProfileLaunch();
          if (state.windows) {
            document.getElementById("deploymentSummary").textContent = !d.preflight_ready ? "Resolve the checks before launch." :
              d.temporary_setup ? "Temporary setup adds the VR loader beside the game and removes unchanged files after exit." :
              "UGEVR will verify your existing installation before launch.";
            document.getElementById("settingPreview").innerHTML = (d.settings || []).map(s =>
              `<div class="setting-preview"><span>${escapeHtml(s.name.split(".").pop())}</span><strong>${escapeHtml(s.value)}</strong></div>`).join("");
            document.getElementById("quickLabel").hidden = !d.quick_settings;
            document.getElementById("readinessList").innerHTML = d.preflight_ready
              ? '<li class="status-item ok">Ready for launch review</li>'
              : d.preflight.next_steps.map(step => `<li class="status-item bad">${escapeHtml(step)}</li>`).join("");
            document.getElementById("fileChecks").textContent = d.preflight.diagnostics.join("\n");
            return;
          }
          const steamRoot = d.preflight?.steam?.root || state.library?.steam_root;
          populateSelect("optProton", d.preflight?.proton?.candidates, d.preflight?.proton?.selected, steamRoot);
          populateSelect("optRuntime", d.preflight?.steam_linux_runtime?.candidates, d.preflight?.steam_linux_runtime?.selected, steamRoot);

          const btnSteam = document.getElementById("btnSteamToggle");
          element("steamHelp").textContent = d.steam_vr_enabled
            ? "Steam launches this game in VR. Remove VR to restore your previous Steam launch options."
            : "Launch in VR starts one session and restores temporary files afterward. Enable VR in Steam installs VR files and sets Steam launch options for future starts.";
          if (d.steam_vr_enabled) {
            btnSteam.textContent = "Remove VR from Steam";
            btnSteam.className = "btn danger";
            btnSteam.disabled = state.busy;
          } else {
            btnSteam.textContent = "Enable VR in Steam";
            btnSteam.className = "btn success";
            btnSteam.disabled = state.busy || !d.preflight_ready || !d.payload_available || !d.app_id;
          }

          const list = document.getElementById("readinessList");
          list.innerHTML = "";
          if (d.preflight_ready && d.payload_available) {
            list.innerHTML = `<li class="status-item ok">Ready for VR (${escapeHtml(d.preflight.proton?.name || "Proton")} · ${escapeHtml(d.preflight.graphics?.translation_layer || "DXVK")} · ${escapeHtml(d.preflight.requested?.vr_runtime || "OpenVR")})</li>`;
          } else {
            const steps = [...(d.preflight?.next_steps || [])];
            if (!d.payload_available) steps.unshift(d.payload_error || "Extract the complete UGEVR bundle containing payload / payload-x86 / payload-il2cpp / payload-il2cpp-x86.");
            if (steps.length === 0) steps.push("Check Proton, Steam Linux Runtime, Vulkan, and VR runtime setup.");
            for (const step of steps) {
              const li = document.createElement("li");
              li.className = "status-item bad";
              li.textContent = step;
              list.appendChild(li);
            }
          }
          document.getElementById("launchOptionsCode").textContent =
            d.launch_options_preview || d.current_steam_launch_options || "Resolve readiness items above to generate Steam Launch Options.";
        }

        const quickFields = [
          ["cameraSlot", "Tracking.CameraSlot", ["Default", "Seated · +15 cm", "Standing · −5 cm", "Custom"]],
          ["turnMode", "Motion.Turn", ["Game default", "Off", "Snap", "Smooth"]],
          ["movementRef", "Motion.Movement", ["Game default", "Off", "Body", "Head", "Left hand", "Right hand"]]
        ];
        function updateProfileLaunch() {
          const data = state.profile?.game_id === state.selectedGameId ? state.profile : null;
          const setting = name => data?.settings.find(s => s.name === name)?.value;
          const portal = setting("Rendering.PortalMode") === "true";
          const d = state.inspect;
          const framePad = element("framePad");
          if (!d?.frame_gamepad_available || framePad.dataset.game !== d.game_id) framePad.checked = false;
          framePad.dataset.game = d?.game_id ?? "";
          element("framePadField").hidden = !d?.frame_gamepad_available;
          const help = element("portalHelp");
          help.hidden = !portal;
          help.textContent = portal
            ? `Stereo window · ${setting("Rendering.PortalWidthMeters")} × ${setting("Rendering.PortalHeightMeters")} m · ${setting("Rendering.PortalDistanceMeters")} m away · ${setting("Rendering.PortalLockMode")}. Restart the game to apply.`
            : "";
          element("btnLaunchDirect").disabled = state.busy || !data || !d?.preflight_ready || !d.payload_available ||
            !!state.session?.active;
        }
        function renderComfort(data) {
          for (const [id, key, labels] of quickFields) {
            const field = data.settings.find(s => s.name === key);
            const select = element(id);
            if (!field?.choices?.length) continue;
            select.replaceChildren(...field.choices.map((value, i) => {
              let label = labels[i] ?? value;
              if (key === "Tracking.CameraSlot" && i > 0) {
                const preset = data.settings.find(s => s.name === "Tracking.CameraPreset" + value);
                if (preset && preset.source !== "built_in" && preset.value !== ["", "0,150,0", "0,-50,0"][i])
                  label = "Custom " + value + " · " + preset.value + " mm";
              }
              return new Option(label, value, false, value === field.value);
            }));
            const launch = key === "Tracking.CameraSlot";
            if (launch) {
              const portal = data.settings.some(s => s.name === "Rendering.PortalMode" && s.value === "true");
              select.add(new Option("Stereo portal", "stereo-portal"));
              if (portal) select.value = "stereo-portal";
            }
            const saved = select.value;
            select.disabled = false;
            select.onchange = async () => {
              if (state.busy || data.game_id !== state.selectedGameId) { select.value = saved; return; }
              state.busy = true;
              for (const [name] of quickFields) element(name).disabled = true;
              element("btnLaunchDirect").disabled = true;
              try {
                await api("POST", "/api/profile/" + encodeURIComponent(data.game_id), {setting:launch ? "LaunchProfile" : key, value:select.value});
                if (state.windows) await inspectSelected();
              } catch (error) { showToast(error.message, true); }
              finally {
                state.busy = false;
                await loadProfile();
                renderPlay();
              }
            };
          }
          updateProfileLaunch();
        }

        async function loadProfile() {
          if (!state.selectedGameId) return;
          for (const [name] of quickFields) { element(name).disabled = true; element(name).replaceChildren(); }
          try {
            const data = await api("GET", "/api/profile/" + encodeURIComponent(state.selectedGameId));
            if (data.game_id !== state.selectedGameId) return;
            state.profile = data;
            renderComfort(data);
            const g = (state.library?.games || []).find(x => x.game_id === state.selectedGameId);
            document.getElementById("profileGameLabel").textContent = "Profile · " + (g ? g.name : state.selectedGameId);
            renderProfile();
          } catch (e) {
            showToast(e.message, true);
          }
        }

        function renderProfile() {
          const gameId = state.profile?.game_id;
          const list = document.getElementById("profileList");
          list.innerHTML = "";
          const settings = (state.profile?.settings || []).filter(s =>
            state.profileCategory === "All" || s.category === state.profileCategory);
          for (const s of settings) {
            const row = document.createElement("div");
            row.className = "profile-row";
            const badgeCls = s.apply === "live" ? "badge live" : "badge warn";
            const badgeText = s.apply === "live" ? "Live" : "Next Launch";
            let controlHtml = "";
            if (s.choices && s.choices.length > 0) {
              controlHtml = `<select class="prof-input">${s.choices.map(c =>
                `<option value="${escapeHtml(c)}"${c === s.value ? " selected" : ""}>${escapeHtml(c)}</option>`).join("")}</select>`;
            } else {
              controlHtml = `<input class="input prof-input" value="${escapeHtml(s.value)}">`;
            }
            row.innerHTML = `
              <div>
                <div><strong>${escapeHtml(s.name)}</strong> <span class="${badgeCls}">${badgeText}</span></div>
                <div class="hint">${escapeHtml(s.hint)}</div>
              </div>
              <div>${controlHtml}</div>
              <div style="display:flex;gap:6px">
                <button class="btn primary prof-save">Save</button>
                <button class="btn prof-reset">Reset</button>
              </div>`;
            const input = row.querySelector(".prof-input");
            row.querySelector(".prof-save").onclick = async () => {
              try {
                if (!gameId || gameId !== state.selectedGameId) return;
                const res = await api("POST", "/api/profile/" + encodeURIComponent(gameId), {
                  setting: s.name, value: input.value, reset: false
                });
                showToast(res.message || "Profile saved.");
                await loadProfile();
              } catch (e) { showToast(e.message, true); }
            };
            row.querySelector(".prof-reset").onclick = async () => {
              try {
                if (!gameId || gameId !== state.selectedGameId) return;
                const res = await api("POST", "/api/profile/" + encodeURIComponent(gameId), {
                  setting: s.name, reset: true
                });
                showToast(res.message || "Reset to default.");
                await loadProfile();
              } catch (e) { showToast(e.message, true); }
            };
            list.appendChild(row);
          }
        }

        async function pollSession() {
          try {
            const s = await api("GET", "/api/session");
            const wasActive = !!state.session?.active;
            if (state.session?.run_id !== s.run_id) resetTools();
            state.session = s;
            element("tools").hidden = !s.active;
            element("controls").hidden = !s.can_change || s.resume || s.recover;
            if (s.active && element("studio").open) await refreshStudio();
            if (wasActive !== !!s.active) {
              if (!s.active && state.windows) await inspectSelected();
              else renderPlay();
              if (!s.active && s.restored === false) showToast("Game closed. Check the session receipt for cleanup.", true);
            }
            const banner = document.getElementById("sessionBanner");
            if (s.active) {
              banner.className = "session-banner show";
              document.getElementById("sessionTitle").textContent = (s.submitted_pairs > 0 ? "Playing in VR · " : "Session · ") + (s.game_name || "Game");
              document.getElementById("btnStopSession").disabled = state.windows && !s.can_stop;
              document.getElementById("btnToggleVr").disabled = !s.can_change;
              document.getElementById("btnToggleVr").textContent = s.recover ? "Turn off VR to recover" : s.resume ? "Resume VR" : "Turn off VR";
              document.getElementById("btnPlan").disabled = !s.can_change || s.resume || s.recover;
              document.getElementById("btnRecenter").disabled = !s.can_change || s.resume || s.recover;
              const resText = s.eye_width > 0 ? (` · ${s.eye_width}x${s.eye_height}/eye`) : "";
              const pairsText = s.submitted_pairs > 0 ? (`${s.submitted_pairs} stereo pairs submitted${resText}`) : (s.resume ? "VR off · Game running" : "Waiting for the headset…");
              const portal = s.feature_admission?.match(/(?:^| )Portal=([a-z0-9_]+)/)?.[1];
              const mode = !portal || portal === "off" ? "" : portal === "enabled" && s.submitted_pairs > 0
                ? "Stereo portal · " : portal === "enabled" ? "Starting portal · " : "Portal unavailable (" + portal.replaceAll("_", " ") + ") · ";
              document.getElementById("sessionMetrics").textContent = s.error ? ("Error: " + s.error) : mode + pairsText;
            } else {
              banner.className = "session-banner";
            }
          } catch (e) { if (state.session?.active) showToast(e.message, true); }
        }

        document.getElementById("btnLaunchDirect").onclick = async () => {
          if (!state.selectedGameId || state.busy) return;
          state.busy = true; renderPlay();
          try {
            const d = state.inspect;
            if (!d || d.game_id !== state.selectedGameId || !d.preflight_ready) return;
            if (state.windows && !confirm(["Launch " + d.name + " in VR?", d.executable,
              document.getElementById("deploymentSummary").textContent, ...(d.settings || []).map(s => s.name + " · " + s.value)].join("\n"))) return;
            const options = state.windows
              ? { review_id: d.review_id, quick_settings: document.getElementById("quickSettings").checked }
              : { ...currentOptions(), frame_gamepad: !!d.frame_gamepad_available && element("framePad").checked };
            showToast("Launching " + d.name + "…");
            const result = await api("POST", "/api/launch", { game_id: d.game_id, ...options });
            element("framePad").checked = false;
            showToast(result.message || "Launching game in VR via Proton…");
            await pollSession();
          } catch (e) { showToast(e.message, true); }
          finally {
            state.busy = false;
            if (state.windows) await inspectSelected();
            else renderPlay();
          }
        };

        document.getElementById("btnSteamToggle").onclick = async () => {
          if (!state.selectedGameId || state.busy) return;
          state.busy = true; renderPlay();
          try {
            if (state.inspect?.steam_vr_enabled) {
              const res = await api("POST", "/api/steam/disable", { game_id: state.selectedGameId });
              showToast(res.message);
            } else {
              const res = await api("POST", "/api/steam/enable", { game_id: state.selectedGameId, ...currentOptions() });
              showToast(res.message);
            }
            await loadLibrary(true);
          } catch (e) { showToast(e.message, true); }
          finally { state.busy = false; renderPlay(); }
        };

        const element = id => document.getElementById(id);
        const adjustments = [
          ["recenter", "Recenter view", ["position", "horizontal", "height", "yaw", "horizon", "rotation", "reset-horizon"]],
          ["camera-preset", "Camera slot", ["0", "1", "2", "3"]],
          ["retain-game-tilt", "Retain game tilt", ["false", "true"]],
          ["units-per-meter", "World scale", "Units per meter"],
          ["inspect", "Inspect target"], ["attachment-reload", "Reload attachment"], ["attachment-detach", "Detach"],
          ["lua-status", "Lua status"], ["lua-disable", "Disable Lua"], ["lua-reload", "Reload Lua", "Reviewed SHA-256"]
        ];
        for (const [operation, label] of adjustments) element("liveCommand").add(new Option(label, operation));
        element("liveCommand").onchange = () => {
          const choice = element("liveChoice"), input = element("liveValue");
          const values = adjustments[element("liveCommand").selectedIndex][2];
          choice.hidden = !Array.isArray(values);
          input.hidden = typeof values !== "string";
          choice.replaceChildren();
          input.value = "";
          if (!choice.hidden) for (const value of values) choice.add(new Option(value, value));
          if (!input.hidden) input.placeholder = values;
        };
        element("liveCommand").onchange();
        element("btnAdjust").onclick = () => {
          const operation = element("liveCommand").value;
          const value = element("liveChoice").hidden ? element("liveValue").value.trim() : element("liveChoice").value;
          if (operation === "lua-reload" && !confirm("Execute the reviewed Lua in " + state.session.game_name + "?\nSHA-256 " + value)) return;
          sessionCommand(operation, value);
        };
        function resetTools() {
          for (const id of ["controls", "studio"]) element(id).open = false;
          element("agentText").value = "";
          element("agentInclude").checked = false;
          element("agentEye").hidden = true;
          element("agentEye").removeAttribute("src");
          element("liveCommand").selectedIndex = 0;
          element("liveCommand").onchange();
          for (const id of ["agentPath", "agentSelection", "agentTranscript", "agentStatus"]) element(id).textContent = "";
          state.agentConfig = null;
        }
        async function refreshStudio() {
          const run = state.session?.run_id;
          if (!run || !element("studio").open) return;
          try {
            const data = await api("GET", "/api/agent?run_id=" + encodeURIComponent(run));
            if (run !== state.session?.run_id) return;
            element("agentStatus").textContent = data.status;
            element("agentSelection").textContent = data.selection || "No object selected";
            element("agentProvider").disabled = element("agentStart").disabled = data.running;
            element("agentStop").disabled = !data.running;
            const output = element("agentTranscript");
            const content = data.rows.map(row => row.author + "\n" + row.text).join("\n\n");
            if (output.textContent !== content) {
              const follow = output.scrollHeight - output.scrollTop - output.clientHeight < 18;
              output.textContent = content;
              if (follow) output.scrollTop = output.scrollHeight;
            }
            if (element("agentPath").textContent !== (data.eye || "")) {
              element("agentPath").textContent = data.eye || "";
              element("agentEye").hidden = !data.eye;
              if (data.eye) element("agentEye").src = "/api/agent/eye?run_id=" + encodeURIComponent(run) + "&token=" + encodeURIComponent(TOKEN) + "&v=" + Date.now();
            }
            state.agentConfig = data.config;
          } catch (error) { element("agentStatus").textContent = error.message; }
        }
        async function agentAction(operation) {
          const run = state.session?.run_id;
          if (!run || state.agentBusy) return;
          state.agentBusy = true;
          try {
            const provider = element("agentProvider").value;
            if (operation === "start" && !confirm("Start a local agent for " + state.session.game_name +
              "? The selected provider receives chat and game context. API usage may incur charges.")) return;
            await api("POST", "/api/agent", { run_id: run, operation, provider,
              message: operation === "send" ? element("agentText").value : null,
              include_eyes: operation === "send" && element("agentInclude").checked });
            if (operation === "send" && run === state.session?.run_id) {
              element("agentText").value = "";
              element("agentInclude").checked = false;
            }
            await refreshStudio();
          } catch (error) { showToast(error.message, true); }
          finally { state.agentBusy = false; }
        }
        element("studio").ontoggle = refreshStudio;
        element("agentStart").onclick = () => agentAction("start");
        element("agentStop").onclick = () => agentAction("stop");
        element("agentForm").onsubmit = e => { e.preventDefault(); agentAction("send"); };
        element("agentCopy").onclick = async () => {
          if (!state.agentConfig) return;
          try {
            await navigator.clipboard.writeText(JSON.stringify(state.agentConfig, null, 2));
            showToast("MCP configuration copied.");
          } catch (error) { showToast(error.message, true); }
        };

        async function sessionCommand(operation, value = null) {
          const s = state.session;
          if (!s?.active || state.busy) return;
          if (operation === "stop" && !confirm("Stop " + s.game_name + "? Save your progress first.")) return;
          state.busy = true;
          try {
            let result = await api("POST", operation === "stop" ? "/api/session/stop" : "/api/session/command",
              { operation, value, run_id: s.run_id, revision: s.revision });
            if (operation === "preview" && result.digest) {
              if (!confirm("Apply saved changes to " + s.game_name + "?\n\n" + result.changes)) return;
              result = await api("POST", "/api/session/command",
                { operation: "apply", run_id: s.run_id, revision: s.revision, digest: result.digest });
            }
            showToast(result.message || "Session stopped.");
            await pollSession();
          } catch (e) { showToast(e.message, true); }
          finally { state.busy = false; renderPlay(); }
        }
        document.getElementById("btnStopSession").onclick = () => sessionCommand("stop");
        document.getElementById("btnToggleVr").onclick = () => sessionCommand(state.session?.resume ? "resume" : "disable");
        document.getElementById("btnRecenter").onclick = () => sessionCommand("recenter");
        document.getElementById("btnPlan").onclick = () => sessionCommand("preview");
        document.getElementById("btnExport").onclick = () => sessionCommand("export");

        document.getElementById("btnRefreshInspect").onclick = () => inspectSelected();
        document.getElementById("btnReloadLib").onclick = () => loadLibrary(true, true);
        document.getElementById("btnCopyLaunch").onclick = async () => {
          const text = document.getElementById("launchOptionsCode").textContent;
          try { await navigator.clipboard.writeText(text); showToast("Copied Steam Launch Options."); }
          catch { showToast("Select and copy the text in the box.", false); }
        };
        document.getElementById("btnTextSize").onclick = async () => {
          try {
            const next = !state.largeText;
            await api("POST", "/api/preferences/text-size", { larger: next });
            state.largeText = next;
            document.body.classList.toggle("large-text", next);
            document.getElementById("btnTextSize").textContent = next ? "Default text" : "Larger text";
          } catch (e) { showToast(e.message, true); }
        };
        document.getElementById("btnAddSteam").onclick = async () => {
          try {
            const res = await api("POST", "/api/steam/register-app", {});
            showToast(res.message);
          } catch (e) { showToast(e.message, true); }
        };
        document.getElementById("btnQuit").onclick = async () => {
          try { await api("POST", "/api/quit", {}); } catch {}
          window.close();
          document.body.innerHTML = '<div style="padding:40px;text-align:center"><h2>UGEVR closed</h2><p>You can close this window.</p></div>';
        };
        document.getElementById("btnAddLocalGame").onclick = async () => {
          const path = document.getElementById("addGamePath").value.trim();
          if (!path) return;
          try {
            const res = await api("POST", "/api/library/add", { executable: path });
            document.getElementById("addGamePath").value = "";
            state.selectedGameId = res.game_id;
            showToast("Added game to library.");
            await loadLibrary(true);
            switchTab("play");
          } catch (e) { showToast(e.message, true); }
        };

        ["optVrRuntime", "optGraphicsApi", "optProton", "optRuntime", "optFexTso"].forEach(id => {
          document.getElementById(id).addEventListener("change", () => inspectSelected());
        });
        ["optXrLoader", "optXrJson"].forEach(id => {
          document.getElementById(id).addEventListener("change", () => inspectSelected());
        });
        document.getElementById("searchBox").addEventListener("input", e => {
          state.search = e.target.value;
          renderLibrary();
        });
        document.querySelectorAll("#filterPills .pill").forEach(p => p.addEventListener("click", () => {
          state.filter = p.dataset.filter;
          document.querySelectorAll("#filterPills .pill").forEach(x => x.classList.toggle("active", x === p));
          renderLibrary();
        }));
        document.querySelectorAll("#profileCats .pill").forEach(p => p.addEventListener("click", () => {
          state.profileCategory = p.dataset.cat;
          document.querySelectorAll("#profileCats .pill").forEach(x => x.classList.toggle("active", x === p));
          renderProfile();
        }));

        function escapeHtml(s) {
          return String(s ?? "").replace(/[&<>"']/g, c => ({ "&":"&amp;","<":"&lt;",">":"&gt;","\"":"&quot;","'":"&#39;" }[c]));
        }

        // Gamepad navigation for SteamOS Gaming Mode (Steam Deck & Steam Frame)
        let lastGpMove = 0;
        let lastGpBtn = {};
        function focusables() {
          return Array.from(document.querySelectorAll("#tools summary, #tools button:not(:disabled), #tools input:not(:disabled), #tools select:not(:disabled), .session-banner button:not(:disabled), .view.active button:not(:disabled), .view.active select:not(:disabled), .view.active input:not(:disabled), .topbar button:not(:disabled)"))
            .filter(el => el.offsetParent !== null);
        }
        function moveFocus(delta) {
          const list = focusables();
          if (list.length === 0) return;
          const idx = list.indexOf(document.activeElement);
          const next = list[(idx + delta + list.length) % list.length];
          document.querySelectorAll(".gp-focus").forEach(e => e.classList.remove("gp-focus"));
          next.classList.add("gp-focus");
          next.focus({ preventScroll: false });
          next.scrollIntoView({ block: "nearest" });
        }
        function pollGamepad() {
          const pads = navigator.getGamepads ? navigator.getGamepads() : [];
          const gp = pads && pads.find(p => p && p.connected);
          if (gp) {
            const now = performance.now();
            const pressed = idx => !!(gp.buttons[idx] && gp.buttons[idx].pressed);
            const justPressed = idx => {
              const cur = pressed(idx);
              const hit = cur && !lastGpBtn[idx];
              lastGpBtn[idx] = cur;
              return hit;
            };
            const tabs = ["library", "play", "profiles"];
            if (justPressed(4)) switchTab(tabs[(tabs.indexOf(state.tab) + 2) % 3]); // LB
            if (justPressed(5)) switchTab(tabs[(tabs.indexOf(state.tab) + 1) % 3]); // RB
            if (justPressed(1) && state.tab !== "library") switchTab("library");    // B
            if (justPressed(0) && document.activeElement) document.activeElement.click(); // A
            const axX = gp.axes[0] || 0, axY = gp.axes[1] || 0;
            if (now - lastGpMove > 170) {
              if (pressed(15) || pressed(13) || axX > 0.55 || axY > 0.55) { moveFocus(1); lastGpMove = now; }
              else if (pressed(14) || pressed(12) || axX < -0.55 || axY < -0.55) { moveFocus(-1); lastGpMove = now; }
            }
          }
          requestAnimationFrame(pollGamepad);
        }
        requestAnimationFrame(pollGamepad);

        loadLibrary(false);
        async function monitor() {
          await pollSession();
          setTimeout(monitor, 1500);
        }
        monitor();
        </script>
        </body>
        </html>
        """;
}
