(() => {
  const state = {
    peripherals: [],
    diagnostics: [],
    telemetry: null,
    settings: null,
    overlayPreviewActive: false,
    overlayVisible: false,
    isElevated: false,
    demoMode: false
  };

  const DEMO_DEVICES = [
    {
      id: "demo-logi",
      name: "Logitech G Pro X Superlight 2",
      brand: "Logitech",
      category: "Mouse",
      connection: "Wireless24G",
      batteryPercent: 84,
      chargeState: "Discharging",
      powerState: "Online",
      protocolTag: "HID++ 2.0 Lightspeed",
      estimatedRemaining: "约 68 小时",
      batteryHistory: [91, 90, 89, 88, 87, 86, 85, 84]
    },
    {
      id: "demo-rog",
      name: "ASUS ROG Azoth Wireless",
      brand: "ASUS ROG",
      category: "Keyboard",
      connection: "Bluetooth",
      batteryPercent: 62,
      chargeState: "Discharging",
      powerState: "Online",
      protocolTag: "Bluetooth 5.1",
      estimatedRemaining: "约 4 天",
      batteryHistory: [68, 67, 66, 65, 64, 63, 62]
    },
    {
      id: "demo-sony",
      name: "Sony INZONE / WH-1000XM5",
      brand: "Sony",
      category: "Headset",
      connection: "Bluetooth",
      batteryPercent: 18,
      chargeState: "Charging",
      powerState: "Online",
      protocolTag: "Bluetooth Audio",
      estimatedRemaining: "充电中",
      batteryHistory: [24, 22, 20, 18, 16, 17, 18]
    },
    {
      id: "demo-ps5",
      name: "PlayStation 5 DualSense",
      brand: "Sony",
      category: "Gamepad",
      connection: "Bluetooth",
      batteryPercent: 95,
      chargeState: "Discharging",
      powerState: "Online",
      protocolTag: "BT HID 0x31",
      estimatedRemaining: "电量充足",
      batteryHistory: [100, 99, 98, 97, 96, 95]
    }
  ];

  function send(action, payload = {}) {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage({ action, ...payload });
    }
  }

  // Titlebar drag, double-click maximize & controls
  const titlebar = document.getElementById("titlebar");
  titlebar.addEventListener("mousedown", (e) => {
    if (e.target.closest("button")) return;
    if (e.button === 0 && e.detail === 1) {
      e.preventDefault();
      send("windowDrag");
    }
  });
  titlebar.addEventListener("dblclick", (e) => {
    if (e.target.closest("button")) return;
    send("windowMaximize");
  });
  document.getElementById("btnMin").onclick = () => send("windowMinimize");
  document.getElementById("btnMax").onclick = () => send("windowMaximize");
  document.getElementById("btnClose").onclick = () => send("windowClose");
  document.getElementById("btnElevate").onclick = () => send("restartAsAdmin");

  // Navigation tabs
  document.querySelectorAll(".nav-item").forEach((btn) => {
    btn.addEventListener("click", () => {
      const target = btn.dataset.tab;
      document.querySelectorAll(".nav-item").forEach((b) => b.classList.remove("active"));
      btn.classList.add("active");
      document.querySelectorAll(".tab-panel").forEach((p) => p.classList.remove("active"));
      const panel = document.getElementById(`tab-${target}`);
      if (panel) panel.classList.add("active");
    });
  });

  // Buttons
  document.getElementById("btnRefreshDevices").onclick = () => send("refreshPeripherals");
  document.getElementById("btnDiagRefresh").onclick = () => send("refreshPeripherals");
  document.getElementById("btnPreviewHud").onclick = () => send("toggleOverlayPreview");
  document.getElementById("btnHudStudioPreview").onclick = () => send("toggleOverlayPreview");
  document.getElementById("btnSysToggleHud").onclick = () => send("toggleOverlayPreview");
  document.getElementById("btnTestToast").onclick = () => send("testLowBatteryToast");

  document.getElementById("btnDemoToggle").onclick = () => {
    state.demoMode = !state.demoMode;
    document.getElementById("btnDemoToggle").classList.toggle("active-demo", state.demoMode);
    renderPeripherals();
  };

  document.getElementById("btnQuickWidget").onclick = () => send("toggleDesktopWidget");
  document.getElementById("btnResetWidgetPos").onclick = () => send("resetWidgetPosition");

  document.getElementById("btnQuickAutoHud").onclick = () => {
    if (!state.settings) return;
    const next = { ...state.settings, autoShowOverlayInGame: !state.settings.autoShowOverlayInGame };
    send("updateSettings", { settings: next });
  };

  // HUD Studio controls
  document.querySelectorAll(".corner-zone").forEach((btn) => {
    btn.onclick = () => {
      if (!state.settings) return;
      send("updateSettings", { settings: { ...state.settings, overlayPosition: btn.dataset.corner } });
    };
  });

  document.querySelectorAll(".preset-card").forEach((btn) => {
    btn.onclick = () => {
      if (!state.settings) return;
      send("updateSettings", { settings: { ...state.settings, overlayLayout: btn.dataset.layout } });
    };
  });

  function bindCheckbox(id, key) {
    document.getElementById(id).addEventListener("change", (e) => {
      if (!state.settings) return;
      send("updateSettings", { settings: { ...state.settings, [key]: e.target.checked } });
    });
  }

  bindCheckbox("optAutoShow", "autoShowOverlayInGame");
  bindCheckbox("optShowFps", "showFps");
  bindCheckbox("optShowGraph", "showFrametimeGraph");
  bindCheckbox("optShowCpu", "showCpu");
  bindCheckbox("optShowGpu", "showGpu");
  bindCheckbox("optShowRam", "showRam");
  bindCheckbox("optLowBatAlert", "lowBatteryAlertEnabled");
  bindCheckbox("optMinToTray", "minimizeToTrayOnClose");
  bindCheckbox("optStartup", "launchOnStartup");
  bindCheckbox("optDeepCpu", "enableDeepCpuSensors");
  bindCheckbox("optShowWidget", "showDesktopWidget");
  bindCheckbox("optWidgetHorizontal", "widgetCompactHorizontal");
  bindCheckbox("optWidgetTopmost", "widgetTopmost");
  bindCheckbox("optWidgetLocked", "widgetLocked");
  bindCheckbox("optWidgetHideInGame", "widgetHideInGame");

  document.getElementById("rngWidgetOpacity").addEventListener("input", (e) => {
    const val = Number(e.target.value);
    document.getElementById("valWidgetOpacity").textContent = `${val}%`;
    if (!state.settings) return;
    send("updateSettings", { settings: { ...state.settings, widgetOpacity: val / 100 } });
  });

  document.getElementById("rngOpacity").addEventListener("input", (e) => {
    const val = Number(e.target.value);
    document.getElementById("valOpacity").textContent = `${val}%`;
    if (!state.settings) return;
    send("updateSettings", { settings: { ...state.settings, overlayOpacity: val / 100 } });
  });

  document.getElementById("rngScale").addEventListener("input", (e) => {
    const val = Number(e.target.value);
    document.getElementById("valScale").textContent = `${val}%`;
    if (!state.settings) return;
    send("updateSettings", { settings: { ...state.settings, overlayScale: val / 100 } });
  });

  document.getElementById("rngLowThreshold").addEventListener("input", (e) => {
    const val = Number(e.target.value);
    document.getElementById("valLowThreshold").textContent = `${val}%`;
    if (!state.settings) return;
    send("updateSettings", { settings: { ...state.settings, lowBatteryThreshold: val } });
  });

  // Render helpers
  function categoryIcon(cat) {
    switch (cat) {
      case "Mouse":
        return `<svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5">
          <rect x="6" y="2.5" width="12" height="19" rx="6"/>
          <line x1="12" y1="6.5" x2="12" y2="10.5" stroke-linecap="round"/>
          <line x1="6" y1="11" x2="18" y2="11" stroke-opacity="0.35"/>
        </svg>`;
      case "Keyboard":
        return `<svg width="30" height="30" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5">
          <rect x="2" y="6" width="20" height="12" rx="2.5"/>
          <path d="M5.5 10h1.5M9.5 10h1.5M13.5 10h1.5M17.5 10h1M6 14h12" stroke-linecap="round"/>
        </svg>`;
      case "Headset":
        return `<svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5">
          <path d="M4 14v-2a8 8 0 0 1 16 0v2"/>
          <rect x="3" y="13" width="4" height="7" rx="2"/>
          <rect x="17" y="13" width="4" height="7" rx="2"/>
        </svg>`;
      case "Gamepad":
        return `<svg width="30" height="30" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5">
          <path d="M6 10h12a4 4 0 0 1 3.8 5.2l-.7 2.2a2.5 2.5 0 0 1-4.3.9L14.8 16H9.2l-2 2.3a2.5 2.5 0 0 1-4.3-.9l-.7-2.2A4 4 0 0 1 6 10Z"/>
          <path d="M7.5 12v3M6 13.5h3" stroke-linecap="round"/>
          <circle cx="16.5" cy="12.5" r="0.8" fill="currentColor"/>
          <circle cx="18" cy="14" r="0.8" fill="currentColor"/>
        </svg>`;
      default:
        return `<svg width="26" height="26" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5">
          <rect x="5" y="5" width="14" height="14" rx="3"/>
          <circle cx="12" cy="12" r="2.5"/>
        </svg>`;
    }
  }

  function categoryLabel(cat) {
    return { Mouse: "无线鼠标", Keyboard: "机械键盘", Headset: "无线耳机", Gamepad: "游戏手柄", Other: "外设设备" }[cat] || "外设";
  }

  function connectionLabel(conn) {
    return { Wireless24G: "2.4GHz 无线", Bluetooth: "Bluetooth", UsbWired: "USB 有线", UsbDongle: "USB 接收器", Unknown: "已连接" }[conn] || "已连接";
  }

  function batteryColor(pct, chargeState) {
    if (pct == null) return "#64748B";
    if (chargeState === "Charging") return "#F59E0B";
    if (pct <= 20) return "#EF4444";
    if (pct <= 45) return "#38BDF8";
    return "#22C55E";
  }

  function buildSparklineSvg(values, color, width = 90, height = 26) {
    if (!values || values.length < 2) return "";
    const min = Math.min(...values, 0);
    const max = Math.max(...values, 100);
    const range = Math.max(10, max - min);
    const step = width / (values.length - 1);
    const pts = values.map((v, i) => {
      const x = (i * step).toFixed(1);
      const y = (height - 3 - ((v - min) / range) * (height - 6)).toFixed(1);
      return `${x},${y}`;
    }).join(" ");
    return `<svg width="${width}" height="${height}" viewBox="0 0 ${width} ${height}">
      <polyline fill="none" stroke="${color}" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" points="${pts}" />
    </svg>`;
  }

  function buildRingSvg(pct, color) {
    const r = 19;
    const c = 2 * Math.PI * r;
    const offset = c * (1 - Math.max(0, Math.min(100, pct)) / 100);
    return `<svg class="dev-ring" viewBox="0 0 48 48">
      <circle cx="24" cy="24" r="${r}" fill="none" stroke="#222938" stroke-width="4.2"/>
      <circle cx="24" cy="24" r="${r}" fill="none" stroke="${color}" stroke-width="4.2"
              stroke-dasharray="${c.toFixed(1)}" stroke-dashoffset="${offset.toFixed(1)}"
              stroke-linecap="round" transform="rotate(-90 24 24)"/>
      <text x="24" y="27.5" text-anchor="middle" fill="#E2E8F0" font-size="10.5" font-family="Consolas,monospace" font-weight="700">${pct}%</text>
    </svg>`;
  }

  function renderPeripherals() {
    const grid = document.getElementById("peripheralGrid");
    const list = state.demoMode ? DEMO_DEVICES : state.peripherals;

    const onlineCount = list.filter((d) => d.powerState !== "Offline").length;
    document.getElementById("onlineCountText").textContent = state.demoMode
      ? `${onlineCount} 台示例设备`
      : `${onlineCount} 台设备在线`;

    if (!list.length) {
      grid.innerHTML = `
        <div class="empty-card">
          <h3>暂未探测到可上报电量的无线外设</h3>
          <p>请确保罗技 2.4G 接收器、蓝牙耳机/键盘或 Xbox / PS5 手柄已连接并处于唤醒状态（轻动鼠标或按一下按键即可唤醒）。<br/>您也可以点击右上角 <strong>「示例预览」</strong> 体验多外设看板效果，或前往 <strong>「设备诊断」</strong> 查看原始 HID 列表。</p>
        </div>`;
      return;
    }

    grid.innerHTML = list.map((d) => {
      const hasBat = d.batteryPercent !== null && d.batteryPercent !== undefined;
      const color = batteryColor(d.batteryPercent, d.chargeState);
      const isCharging = d.chargeState === "Charging";
      const isLow = hasBat && d.batteryPercent <= (state.settings?.lowBatteryThreshold ?? 20) && !isCharging;
      const isSleeping = d.powerState === "Sleeping";

      return `
        <article class="device-card ${isSleeping ? "sleeping" : ""}">
          <div class="dev-top">
            <div class="dev-icon-box">${categoryIcon(d.category)}</div>
            <div class="dev-info">
              <div class="dev-name" title="${escapeHtml(d.name)}">${escapeHtml(d.name)}</div>
              <div class="dev-type">${escapeHtml(d.brand)} · ${categoryLabel(d.category)}</div>
              <div class="dev-metric-row">
                <div class="dev-percent mono ${hasBat ? "" : "na"}" style="color:${hasBat ? color : "#94A3B8"}">
                  ${hasBat ? `${d.batteryPercent}%` : "已连接"}
                </div>
                <div class="dev-spark-wrap">
                  ${hasBat ? buildSparklineSvg(d.batteryHistory, color, 88, 26) : ""}
                </div>
                ${hasBat ? buildRingSvg(d.batteryPercent, color) : ""}
              </div>
            </div>
          </div>

          ${hasBat ? `
            <div class="dev-bar-track">
              <div class="dev-bar-fill" style="width:${d.batteryPercent}%; background:${color};"></div>
            </div>` : ""}

          <div class="dev-tags">
            <span class="tag">${connectionLabel(d.connection)}</span>
            ${d.protocolTag ? `<span class="tag">${escapeHtml(d.protocolTag)}</span>` : ""}
            ${isCharging ? `<span class="tag charging">⚡ 充电中</span>` : ""}
            ${isLow ? `<span class="tag low">电量偏低</span>` : ""}
            ${isSleeping ? `<span class="tag sleep">休眠中（保留上次电量）</span>` : ""}
            ${d.estimatedRemaining && !isCharging ? `<span class="tag">${escapeHtml(d.estimatedRemaining)}</span>` : ""}
          </div>
        </article>`;
    }).join("");
  }

  function renderTelemetry() {
    const t = state.telemetry;
    if (!t) return;

    // Bottom snapshot strip
    const cpuTempStr = t.cpuTempC != null ? `${Math.round(t.cpuTempC)}°C` : "--°C";
    const cpuClkStr = t.cpuClockGhz != null ? `${t.cpuClockGhz.toFixed(1)}GHz` : "";
    document.getElementById("snapCpuValues").textContent =
      `${Math.round(t.cpuUsagePercent)}% | ${cpuTempStr}${cpuClkStr ? ` | ${cpuClkStr}` : ""}`;

    const gpuTempStr = t.gpuTempC != null ? `${Math.round(t.gpuTempC)}°C` : "--°C";
    const gpuPwrStr = t.gpuPowerWatts != null ? `${Math.round(t.gpuPowerWatts)}W` : "--W";
    document.getElementById("snapGpuValues").textContent =
      `${Math.round(t.gpuUsagePercent)}% | ${gpuTempStr} | ${gpuPwrStr}`;

    document.getElementById("snapRamValues").textContent =
      `${t.ramUsedGb.toFixed(1)} / ${Math.round(t.ramTotalGb)} GB`;
    document.getElementById("snapRamFill").style.width = `${Math.min(100, Math.round(t.ramUsagePercent))}%`;

    renderMiniSpark("snapCpuSpark", t.cpuHistory, "#94A3B8");
    renderMiniSpark("snapGpuSpark", t.gpuHistory, "#38BDF8");

    // System Monitor tab
    document.getElementById("sysGpuName").textContent = t.gpuName || "NVIDIA GPU";
    document.getElementById("sysGpuLoad").textContent = `${Math.round(t.gpuUsagePercent)}%`;
    document.getElementById("sysGpuTemp").textContent = t.gpuTempC != null ? `${Math.round(t.gpuTempC)} °C` : "-- °C";
    document.getElementById("sysGpuPower").textContent = t.gpuPowerWatts != null ? `${t.gpuPowerWatts.toFixed(1)} W` : "-- W";
    document.getElementById("sysGpuVram").textContent = t.gpuVramUsedGb != null
      ? `${t.gpuVramUsedGb.toFixed(1)} / ${t.gpuVramTotalGb?.toFixed(0) ?? "?"} GB`
      : "-- GB";
    document.getElementById("sysGpuClock").textContent = t.gpuClockMhz != null ? `${t.gpuClockMhz} MHz` : "-- MHz";

    document.getElementById("sysCpuName").textContent = t.cpuName || "CPU";
    document.getElementById("sysCpuLoad").textContent = `${Math.round(t.cpuUsagePercent)}%`;
    document.getElementById("sysCpuTemp").textContent = t.cpuTempC != null ? `${t.cpuTempC.toFixed(1)} °C` : "未开启";
    document.getElementById("sysCpuPower").textContent = t.cpuPowerWatts != null ? `${t.cpuPowerWatts.toFixed(1)} W` : "-- W";
    document.getElementById("sysCpuClock").textContent = t.cpuClockGhz != null ? `${t.cpuClockGhz.toFixed(2)} GHz` : "-- GHz";
    document.getElementById("sysRamDetail").textContent = `${t.ramUsedGb.toFixed(1)} / ${t.ramTotalGb.toFixed(0)} GB (${Math.round(t.ramUsagePercent)}%)`;

    renderAreaChart("chartGpu", t.gpuHistory, "#38BDF8");
    renderAreaChart("chartCpu", t.cpuHistory, "#34E8B8");

    const gameStatusText = document.getElementById("sysGameStatusText");
    gameStatusText.textContent = t.isInGame
      ? `正在运行游戏: ${t.activeGameName}`
      : "桌面待机模式（进入全屏游戏自动唤起 HUD）";

    const fpsHead = document.getElementById("sysFpsHeadline");
    const fpsSub = document.getElementById("sysFpsSub");
    if (t.fps > 0) {
      fpsHead.textContent = `实时帧率：${t.fps} FPS · 1% Low ${t.fps1PercentLow} · ${t.frameTimeMs.toFixed(1)} ms`;
      fpsSub.textContent = t.isInGame ? `正在监测进程：${t.activeGameName}` : "ETW 无注入采集运行正常";
    } else if (t.fpsState === "NeedsAdmin") {
      fpsHead.textContent = "实时帧率：等待管理员权限启用 ETW";
      fpsSub.textContent = "点击窗口顶部「以管理员重启启用实时 FPS」，即可零注入采集全屏/无边框游戏帧率";
    } else {
      fpsHead.textContent = "实时帧率：-- FPS（等待游戏渲染）";
      fpsSub.textContent = "ETW 无注入帧率引擎已就绪，进入游戏后将自动采集 DXGI / D3D9 帧率";
    }

    // Preview button state
    const prevBtn = document.getElementById("btnPreviewHud");
    const prevLabel = document.getElementById("previewHudLabel");
    prevBtn.classList.toggle("active", state.overlayVisible);
    prevLabel.textContent = state.overlayVisible ? "隐藏游戏浮层" : "预览游戏浮层";
  }

  function renderMiniSpark(svgId, values, color) {
    const svg = document.getElementById(svgId);
    if (!svg || !values || values.length < 2) return;
    const w = 80, h = 22;
    const step = w / (values.length - 1);
    const pts = values.map((v, i) => `${(i * step).toFixed(1)},${(h - 2 - (Math.min(100, Math.max(0, v)) / 100) * (h - 4)).toFixed(1)}`).join(" ");
    svg.innerHTML = `<polyline fill="none" stroke="${color}" stroke-width="1.6" stroke-linecap="round" points="${pts}"/>`;
  }

  function renderAreaChart(svgId, values, color) {
    const svg = document.getElementById(svgId);
    if (!svg || !values || values.length < 2) return;
    const w = 420, h = 90;
    const step = w / (values.length - 1);
    const pts = values.map((v, i) => `${(i * step).toFixed(1)},${(h - 4 - (Math.min(100, Math.max(0, v)) / 100) * (h - 10)).toFixed(1)}`);
    const line = pts.join(" ");
    const area = `0,${h} ${line} ${w},${h}`;
    svg.innerHTML = `
      <polygon points="${area}" fill="${color}" fill-opacity="0.14"/>
      <polyline points="${line}" fill="none" stroke="${color}" stroke-width="2" stroke-linejoin="round"/>`;
  }

  function renderSettings() {
    const s = state.settings;
    if (!s) return;

    document.getElementById("widgetBadge").textContent =
      `桌面小组件: ${s.showDesktopWidget ? "开启" : "关闭"}`;
    document.getElementById("autoHudBadge").textContent =
      `自动游戏 HUD: ${s.autoShowOverlayInGame ? "开启" : "关闭"}`;

    document.getElementById("optShowWidget").checked = !!s.showDesktopWidget;
    document.getElementById("optWidgetHorizontal").checked = !!s.widgetCompactHorizontal;
    document.getElementById("optWidgetTopmost").checked = !!s.widgetTopmost;
    document.getElementById("optWidgetLocked").checked = !!s.widgetLocked;
    document.getElementById("optWidgetHideInGame").checked = !!s.widgetHideInGame;

    const wOpPct = Math.round((s.widgetOpacity ?? 0.88) * 100);
    document.getElementById("rngWidgetOpacity").value = wOpPct;
    document.getElementById("valWidgetOpacity").textContent = `${wOpPct}%`;

    document.getElementById("optAutoShow").checked = !!s.autoShowOverlayInGame;
    document.getElementById("optShowFps").checked = !!s.showFps;
    document.getElementById("optShowGraph").checked = !!s.showFrametimeGraph;
    document.getElementById("optShowCpu").checked = !!s.showCpu;
    document.getElementById("optShowGpu").checked = !!s.showGpu;
    document.getElementById("optShowRam").checked = !!s.showRam;
    document.getElementById("optLowBatAlert").checked = !!s.lowBatteryAlertEnabled;
    document.getElementById("optMinToTray").checked = !!s.minimizeToTrayOnClose;
    document.getElementById("optStartup").checked = !!s.launchOnStartup;
    document.getElementById("optDeepCpu").checked = !!s.enableDeepCpuSensors;

    const opPct = Math.round((s.overlayOpacity ?? 0.88) * 100);
    document.getElementById("rngOpacity").value = opPct;
    document.getElementById("valOpacity").textContent = `${opPct}%`;

    const scPct = Math.round((s.overlayScale ?? 1.0) * 100);
    document.getElementById("rngScale").value = scPct;
    document.getElementById("valScale").textContent = `${scPct}%`;

    const th = s.lowBatteryThreshold ?? 20;
    document.getElementById("rngLowThreshold").value = th;
    document.getElementById("valLowThreshold").textContent = `${th}%`;

    document.querySelectorAll(".corner-zone").forEach((b) => {
      b.classList.toggle("active", b.dataset.corner === s.overlayPosition);
    });
    document.querySelectorAll(".preset-card").forEach((b) => {
      b.classList.toggle("active", b.dataset.layout === s.overlayLayout);
    });

    document.getElementById("btnElevate").classList.toggle("hidden", !!state.isElevated);
    document.getElementById("elevatedPill").classList.toggle("hidden", !state.isElevated);
  }

  function renderDiagnostics() {
    const body = document.getElementById("diagTableBody");
    const list = state.diagnostics || [];
    if (!list.length) {
      body.innerHTML = `<tr><td colspan="4" style="text-align:center;color:#64748B;padding:24px;">暂无诊断记录，请点击「重新探测硬件」</td></tr>`;
      return;
    }
    body.innerHTML = list.map((item) => `
      <tr>
        <td>${escapeHtml(item.source)}</td>
        <td><strong>${escapeHtml(item.name || "Unknown")}</strong></td>
        <td class="mono-cell">${escapeHtml(item.hardwareId)}</td>
        <td>${escapeHtml(item.detail)}</td>
      </tr>`).join("");
  }

  function escapeHtml(str) {
    return String(str ?? "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  // Receive messages from C# host
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener("message", (event) => {
      const msg = event.data;
      if (!msg || !msg.type) return;

      if (msg.type === "fullState") {
        state.peripherals = msg.peripherals || [];
        state.diagnostics = msg.diagnostics || [];
        state.telemetry = msg.telemetry || null;
        state.settings = msg.settings || null;
        state.overlayPreviewActive = !!msg.overlayPreviewActive;
        state.overlayVisible = !!msg.overlayVisible;
        state.isElevated = !!msg.isElevated;
        renderSettings();
        renderPeripherals();
        renderTelemetry();
        renderDiagnostics();
      } else if (msg.type === "telemetry") {
        state.telemetry = msg.telemetry;
        state.overlayVisible = !!msg.overlayVisible;
        state.overlayPreviewActive = !!msg.overlayPreviewActive;
        renderTelemetry();
      } else if (msg.type === "peripherals") {
        state.peripherals = msg.peripherals || [];
        state.diagnostics = msg.diagnostics || [];
        renderPeripherals();
        renderDiagnostics();
      }
    });
  }

  send("ready");
})();
