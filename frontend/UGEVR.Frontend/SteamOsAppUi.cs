namespace UGEVR.Frontend;

internal static class SteamOsAppUi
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
        <title>UGEVR — SteamOS VR Launcher</title>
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
            background: var(--card); color: var(--ink); border-color: var(--accent);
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
            display: grid; grid-template-columns: repeat(auto-fill, minmax(240px, 1fr)); gap: 14px;
          }
          .game-card {
            display: flex; flex-direction: column; text-align: left;
            background: var(--card); border: 2px solid var(--edge); border-radius: 12px;
            overflow: hidden; cursor: pointer; padding: 0; transition: transform 0.12s ease, border-color 0.12s ease;
          }
          .game-card:hover { transform: translateY(-2px); border-color: #6B7082; }
          .game-card.selected { border-color: var(--accent); }
          .game-art {
            width: 100%; height: 132px; background: #191B21; object-fit: cover;
            display: flex; align-items: center; justify-content: center; color: var(--muted); font-weight: 700;
          }
          .game-art img { width: 100%; height: 100%; object-fit: cover; display: block; }
          .game-body { padding: 12px; display: flex; flex-direction: column; gap: 6px; }
          .game-title { font-weight: 700; font-size: 1.02em; word-break: break-word; }
          .badges { display: flex; flex-wrap: wrap; gap: 6px; }
          .badge {
            font-size: 0.76em; padding: 2px 8px; border-radius: 999px;
            background: #2A2D36; color: var(--muted); border: 1px solid var(--edge);
          }
          .badge.live { background: var(--live); color: var(--live-ink); border-color: #3A6B63; }
          .badge.warn { background: var(--warn); color: var(--warn-ink); border-color: #6D503C; }
          .hero {
            display: grid; grid-template-columns: 220px 1fr; gap: 20px;
            background: var(--card); border: 1px solid var(--edge); border-radius: 14px;
            padding: 18px; margin-bottom: 18px;
          }
          @media (max-width: 720px) { .hero { grid-template-columns: 1fr; } }
          .hero-art {
            width: 100%; height: 160px; border-radius: 10px; overflow: hidden;
            background: #181A20; display: flex; align-items: center; justify-content: center;
            color: var(--muted); font-weight: 700; font-size: 1.2em;
          }
          .hero-art img { width: 100%; height: 100%; object-fit: cover; }
          .hero h1 { margin: 0 0 6px 0; font-size: 1.55em; }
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
              <img src="/icon.svg" alt="UGEVR">
              <span>UGEVR</span>
              <span id="hostPill" class="host-pill">SteamOS</span>
            </div>
            <nav class="tabs" role="tablist">
              <button class="tab active" data-tab="play" role="tab">Play</button>
              <button class="tab" data-tab="library" role="tab">Library</button>
              <button class="tab" data-tab="profiles" role="tab">Profiles</button>
            </nav>
            <div class="spacer"></div>
            <button id="btnTextSize" class="btn" title="Toggle larger text">Larger text</button>
            <button id="btnAddSteam" class="btn" title="Add UGEVR to Steam Gaming Mode">Add to Steam</button>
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
              <button id="btnStopSession" class="btn danger">Stop Session</button>
            </div>

            <!-- PLAY TAB -->
            <section id="view-play" class="view active">
              <div id="playEmpty" class="panel" style="display:none">
                <h2>No game selected</h2>
                <p class="hint">Pick an installed Steam Unity game from the Library tab (or add a local Windows .exe) to enable VR in one click.</p>
                <button class="btn primary" onclick="switchTab('library')">Open Library</button>
              </div>
              <div id="playContent" style="display:none">
                <div class="hero">
                  <div id="heroArt" class="hero-art">VR</div>
                  <div>
                    <h1 id="heroTitle">Game</h1>
                    <div id="heroPath" class="mono-path"></div>
                    <div id="heroBadges" class="badges" style="margin-top:8px"></div>
                    <div class="cta-row">
                      <button id="btnLaunchDirect" class="btn primary">Launch in VR</button>
                      <button id="btnSteamToggle" class="btn success">Enable VR in Steam</button>
                      <button id="btnRefreshInspect" class="btn">Re-check</button>
                    </div>
                  </div>
                </div>

                <div class="panel-grid">
                  <div class="panel">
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
                    <h2>Readiness &amp; Diagnostics</h2>
                    <ul id="readinessList" class="status-list"></ul>
                    <details class="advanced" id="advancedBox">
                      <summary>Steam Launch Options (auto-applied by Enable VR in Steam)</summary>
                      <pre id="launchOptionsCode" class="code">Select a ready game to preview launch options.</pre>
                      <button id="btnCopyLaunch" class="btn">Copy Launch Options</button>
                    </details>
                  </div>
                </div>
              </div>
            </section>

            <!-- LIBRARY TAB -->
            <section id="view-library" class="view">
              <div class="toolbar">
                <input id="searchBox" class="input" placeholder="Search Unity games...">
                <div class="pills" id="filterPills">
                  <button class="pill active" data-filter="all">All</button>
                  <button class="pill" data-filter="enabled">VR Enabled</button>
                  <button class="pill" data-filter="steam">Steam</button>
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
          tab: "play",
          library: null,
          selectedGameId: null,
          inspect: null,
          profile: null,
          profileCategory: "All",
          filter: "all",
          search: "",
          largeText: false,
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
          state.tab = tab;
          document.querySelectorAll(".tab").forEach(b => b.classList.toggle("active", b.dataset.tab === tab));
          document.querySelectorAll(".view").forEach(v => v.classList.toggle("active", v.id === "view-" + tab));
          if (tab === "profiles" && state.selectedGameId) loadProfile();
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

        async function loadLibrary(keepSelection) {
          try {
            const data = await api("GET", "/api/library");
            state.library = data;
            state.largeText = !!data.larger_text;
            document.body.classList.toggle("large-text", state.largeText);
            document.getElementById("btnTextSize").textContent = state.largeText ? "Default text" : "Larger text";
            document.getElementById("hostPill").textContent = data.host_profile;
            document.getElementById("fieldFex").style.display = data.host_arch === "arm64" ? "flex" : "none";
            document.getElementById("footerStatus").textContent =
              (data.games.length) + " Unity game" + (data.games.length === 1 ? "" : "s") +
              (data.steam_root ? " · Steam found" : " · Steam not found");

            if (!keepSelection || !data.games.some(g => g.game_id === state.selectedGameId)) {
              state.selectedGameId = data.selected_game_id || (data.games[0] ? data.games[0].game_id : null);
            }
            renderLibrary();
            if (state.selectedGameId) await inspectSelected();
            else renderPlayEmpty();
          } catch (e) {
            showToast(e.message, true);
          }
        }

        function renderLibrary() {
          const grid = document.getElementById("gameGrid");
          const q = state.search.trim().toLowerCase();
          const games = (state.library?.games || []).filter(g => {
            if (state.filter === "enabled" && !g.steam_vr_enabled) return false;
            if (state.filter === "steam" && g.store !== "Steam") return false;
            if (q && !g.name.toLowerCase().includes(q) && !g.executable.toLowerCase().includes(q)) return false;
            return true;
          });
          grid.innerHTML = "";
          if (games.length === 0) {
            grid.innerHTML = '<div class="panel">No Unity games matched. Install a Unity game in Steam or add one manually below.</div>';
            return;
          }
          for (const g of games) {
            const card = document.createElement("button");
            card.className = "game-card" + (g.game_id === state.selectedGameId ? " selected" : "");
            card.onclick = async () => {
              state.selectedGameId = g.game_id;
              renderLibrary();
              await api("POST", "/api/library/select", { game_id: g.game_id }).catch(() => {});
              switchTab("play");
              await inspectSelected();
            };
            const artHtml = g.has_artwork && g.app_id
              ? `<img src="/api/artwork/${g.app_id}?token=${encodeURIComponent(TOKEN)}" alt="" loading="lazy">`
              : `<span>${escapeHtml(g.name.slice(0, 2).toUpperCase())}</span>`;
            const vrBadge = g.steam_vr_enabled
              ? `<span class="badge live">VR Enabled (${escapeHtml((g.installed_backend || "").toUpperCase())} ${escapeHtml(g.installed_arch || "")})</span>`
              : `<span class="badge">${escapeHtml(g.store)}</span>`;
            card.innerHTML = `
              <div class="game-art">${artHtml}</div>
              <div class="game-body">
                <div class="game-title">${escapeHtml(g.name)}</div>
                <div class="badges">${vrBadge}</div>
              </div>`;
            grid.appendChild(card);
          }
        }

        function renderPlayEmpty() {
          document.getElementById("playEmpty").style.display = "block";
          document.getElementById("playContent").style.display = "none";
        }

        async function inspectSelected() {
          if (!state.selectedGameId) { renderPlayEmpty(); return; }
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
            state.inspect = data;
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
          if (gameMeta?.has_artwork && d.app_id) {
            heroArt.innerHTML = `<img src="/api/artwork/${d.app_id}?token=${encodeURIComponent(TOKEN)}" alt="">`;
          } else {
            heroArt.textContent = d.name.slice(0, 2).toUpperCase();
          }

          const badges = [];
          if (d.player?.backend) {
            badges.push(`<span class="badge live">Unity ${escapeHtml(d.player.backend.toUpperCase())} · ${escapeHtml(d.player.architecture || "")}</span>`);
          } else if (d.player?.architecture) {
            badges.push(`<span class="badge warn">${escapeHtml(d.player.route || "unsupported")} · ${escapeHtml(d.player.architecture)}</span>`);
          }
          if (d.payload_available) badges.push(`<span class="badge">Payload: ${escapeHtml(d.payload_folder)}</span>`);
          else badges.push(`<span class="badge warn">Payload not bundled</span>`);
          if (d.steam_vr_enabled) badges.push(`<span class="badge live">VR Enabled in Steam</span>`);
          document.getElementById("heroBadges").innerHTML = badges.join("");

          const steamRoot = d.preflight?.steam?.root || state.library?.steam_root;
          populateSelect("optProton", d.preflight?.proton?.candidates, d.preflight?.proton?.selected, steamRoot);
          populateSelect("optRuntime", d.preflight?.steam_linux_runtime?.candidates, d.preflight?.steam_linux_runtime?.selected, steamRoot);

          const btnSteam = document.getElementById("btnSteamToggle");
          if (d.steam_vr_enabled) {
            btnSteam.textContent = "Remove VR from Steam";
            btnSteam.className = "btn danger";
            btnSteam.disabled = state.busy;
          } else {
            btnSteam.textContent = "Enable VR in Steam";
            btnSteam.className = "btn success";
            btnSteam.disabled = state.busy || !d.preflight_ready || !d.payload_available || !d.app_id;
          }
          document.getElementById("btnLaunchDirect").disabled = state.busy || !d.preflight_ready || !d.payload_available;

          const list = document.getElementById("readinessList");
          list.innerHTML = "";
          if (d.preflight_ready && d.payload_available) {
            list.innerHTML = `<li class="status-item ok">Ready for VR (${escapeHtml(d.preflight.proton?.name || "Proton")} · ${escapeHtml(d.preflight.graphics?.translation_layer || "DXVK")} · ${escapeHtml(d.preflight.requested?.vr_runtime || "OpenVR")})</li>`;
          } else {
            const steps = [...(d.preflight?.next_steps || [])];
            if (!d.payload_available) steps.unshift("Extract the complete UGEVR bundle containing payload / payload-il2cpp / payload-il2cpp-x86.");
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

        async function loadProfile() {
          if (!state.selectedGameId) return;
          try {
            const data = await api("GET", "/api/profile/" + encodeURIComponent(state.selectedGameId));
            state.profile = data;
            const g = (state.library?.games || []).find(x => x.game_id === state.selectedGameId);
            document.getElementById("profileGameLabel").textContent = "Profile · " + (g ? g.name : state.selectedGameId);
            renderProfile();
          } catch (e) {
            showToast(e.message, true);
          }
        }

        function renderProfile() {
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
                const res = await api("POST", "/api/profile/" + encodeURIComponent(state.selectedGameId), {
                  setting: s.name, value: input.value, reset: false
                });
                showToast(res.message || "Profile saved.");
                await loadProfile();
              } catch (e) { showToast(e.message, true); }
            };
            row.querySelector(".prof-reset").onclick = async () => {
              try {
                const res = await api("POST", "/api/profile/" + encodeURIComponent(state.selectedGameId), {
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
            const banner = document.getElementById("sessionBanner");
            if (s.active) {
              banner.className = "session-banner show";
              document.getElementById("sessionTitle").textContent = "Playing in VR · " + (s.game_name || "Game");
              const resText = s.eye_width > 0 ? (` · ${s.eye_width}x${s.eye_height}/eye`) : "";
              const pairsText = s.submitted_pairs > 0 ? (`${s.submitted_pairs} stereo pairs submitted${resText}`) : "Starting Proton & waiting for headset...";
              document.getElementById("sessionMetrics").textContent = s.error ? ("Error: " + s.error) : pairsText;
            } else {
              banner.className = "session-banner";
            }
          } catch {}
        }

        document.getElementById("btnLaunchDirect").onclick = async () => {
          if (!state.selectedGameId || state.busy) return;
          state.busy = true; renderPlay();
          try {
            await api("POST", "/api/launch", { game_id: state.selectedGameId, ...currentOptions() });
            showToast("Launching game in VR via Proton...");
            await pollSession();
          } catch (e) { showToast(e.message, true); }
          finally { state.busy = false; renderPlay(); }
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

        document.getElementById("btnStopSession").onclick = async () => {
          try {
            await api("POST", "/api/session/stop", {});
            showToast("VR session stopped and game directory restored.");
            await pollSession();
          } catch (e) { showToast(e.message, true); }
        };

        document.getElementById("btnRefreshInspect").onclick = () => inspectSelected();
        document.getElementById("btnReloadLib").onclick = () => loadLibrary(true);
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
          return Array.from(document.querySelectorAll(".view.active button:not(:disabled), .view.active select:not(:disabled), .view.active input:not(:disabled), .topbar button:not(:disabled)"))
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
            const tabs = ["play", "library", "profiles"];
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
        setInterval(pollSession, 1200);
        </script>
        </body>
        </html>
        """;
}
