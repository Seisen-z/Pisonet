import { useEffect, useMemo, useRef, useState } from "react";
import { createClient } from "@supabase/supabase-js";
import { Capacitor } from "@capacitor/core";
import { Haptics, ImpactStyle } from "@capacitor/haptics";

function triggerHaptic(style = ImpactStyle.Medium) {
  if (Capacitor.isNativePlatform()) {
    Haptics.impact({ style }).catch(() => {});
  }
}

const supabaseUrl = import.meta.env.VITE_SUPABASE_URL || "";
const supabaseAnonKey = import.meta.env.VITE_SUPABASE_ANON_KEY || "";
const isConfigured =
  Boolean(supabaseUrl) &&
  Boolean(supabaseAnonKey) &&
  !supabaseUrl.includes("YOUR_PROJECT") &&
  !supabaseAnonKey.includes("YOUR_ANON_KEY");

const NO_AUTH_STORAGE = { auth: { persistSession: false, autoRefreshToken: false } };
const authClient = isConfigured ? createClient(supabaseUrl, supabaseAnonKey, NO_AUTH_STORAGE) : null;

// Holds a 7-day session token, never the owner key itself
const TOKEN_STORAGE_KEY = "pisonet_owner_token";
// Earlier versions saved the raw owner key here
localStorage.removeItem("pisonet_secret");
sessionStorage.removeItem("pisonet_secret");

const PRICING_STORAGE_KEY = "pisonet_pricing_v3";

const DEFAULT_PRICING = {
  currencySymbol: "₱",
  currencyCode: "PHP",
  minutesPerPeso: 4,
  minMinutes: 20,
  stepMinutes: 4,
  presetMinutes: [20, 40, 60, 80],
};

function getLocalDateKey(date = new Date()) {
  const year = date.getFullYear();
  const month = String(date.getMonth() + 1).padStart(2, "0");
  const day = String(date.getDate()).padStart(2, "0");
  return `${year}-${month}-${day}`;
}

function loadPricing() {
  try {
    const raw = localStorage.getItem(PRICING_STORAGE_KEY);
    if (!raw) return DEFAULT_PRICING;
    const parsed = JSON.parse(raw);
    return { ...DEFAULT_PRICING, ...parsed };
  } catch {
    return DEFAULT_PRICING;
  }
}

function calculatePrice(minutes, pricing) {
  const mpp = Math.max(1, Number(pricing.minutesPerPeso) || 4);
  return Number((minutes / mpp).toFixed(2));
}

function formatMoney(amount, symbol) {
  const num = Number(amount || 0);
  return `${symbol}${num.toLocaleString(undefined, {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  })}`;
}

function formatShortMoney(amount, symbol) {
  const num = Number(amount || 0);
  return Number.isInteger(num) ? `${symbol}${num}` : `${symbol}${num.toFixed(2)}`;
}

function createInitialDemoPcs() {
  const now = new Date().toISOString();
  return [
    { pc_name: "PC-1", status: "PENDING", requested_minutes: 20, approved_minutes: 0, updated_at: now },
    { pc_name: "PC-2", status: "ACTIVE", requested_minutes: 0, approved_minutes: 0, updated_at: now },
    { pc_name: "PC-3", status: "LOCKED", requested_minutes: 0, approved_minutes: 0, updated_at: now },
    { pc_name: "PC-4", status: "GRACE", requested_minutes: 0, approved_minutes: 0, updated_at: now },
  ];
}

function statusDotClass(status) {
  if (status === "PENDING") return "ochre";
  if (status === "ACTIVE") return "sage";
  if (status === "GRACE" || status === "SHUTDOWN") return "terracotta";
  return "ash";
}

function formatDuration(mins) {
  const h = Math.floor(mins / 60);
  const m = mins % 60;
  if (h > 0 && m > 0) return `${h}h ${m}m`;
  if (h > 0) return `${h} hour${h > 1 ? "s" : ""}`;
  return `${m} min`;
}

function formatTimeLeft(totalSeconds) {
  const h = Math.floor(totalSeconds / 3600);
  const m = Math.floor((totalSeconds % 3600) / 60);
  const s = String(totalSeconds % 60).padStart(2, "0");
  return h > 0 ? `${h}:${String(m).padStart(2, "0")}:${s}` : `${m}:${s}`;
}

// Counts down every second between server refreshes
function TimeLeft({ seconds, syncedAt }) {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const t = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(t);
  }, []);
  const left = Math.max(0, seconds - Math.max(0, Math.floor((now - syncedAt) / 1000)));
  return (
    <strong
      className="mono"
      style={{ fontSize: "1.5rem", color: left <= 300 ? "var(--ochre)" : "var(--bone)" }}
    >
      {formatTimeLeft(left)}
    </strong>
  );
}

// The customer pays at the counter and the owner adds time from here
function ExtendTime({ pc, pricing, disabled, onExtend }) {
  const [open, setOpen] = useState(false);
  const [minutes, setMinutes] = useState("");
  const mins = Math.round(Number(minutes));
  const valid = mins >= 1 && mins <= 480;

  if (!open) {
    return (
      <button
        disabled={disabled}
        className="btn btn-bone extend-open"
        onClick={() => {
          setMinutes(String(pricing.presetMinutes[0] || pricing.minMinutes));
          setOpen(true);
        }}
      >
        Extend time
      </button>
    );
  }

  return (
    <div className="extend-box">
      <div className="preset-label">How many minutes to add?</div>
      <div className="extend-options">
        {pricing.presetMinutes.map((m) => (
          <button
            key={m}
            className={`extend-option ${m === mins ? "selected" : ""}`}
            onClick={() => setMinutes(String(m))}
          >
            {formatDuration(m)}
          </button>
        ))}
        <label className="preset-chip extend-custom">
          <input
            type="number"
            min="1"
            max="480"
            aria-label={`Minutes to add to ${pc.pc_name}`}
            value={minutes}
            onChange={(e) => setMinutes(e.target.value)}
          />
          <span>min</span>
        </label>
      </div>
      <div className="btn-row">
        <button
          disabled={disabled || !valid}
          className="btn btn-bone"
          onClick={async () => {
            if (await onExtend(pc, mins)) setOpen(false);
          }}
        >
          {valid
            ? `Add ${formatDuration(mins)} (${formatShortMoney(calculatePrice(mins, pricing), pricing.currencySymbol)})`
            : "Enter 1 to 480"}
        </button>
        <button className="btn btn-graphite" onClick={() => setOpen(false)}>
          Cancel
        </button>
      </div>
    </div>
  );
}

const PC_CONFIRMATIONS = {
  LOCK: {
    title: (name) => `Force lock ${name}?`,
    text: "The PC locks right away and any time left is lost.",
    button: "Force Lock",
    updates: { status: "LOCKED", requested_minutes: 0 },
  },
  SHUTDOWN: {
    title: (name) => `Shut down ${name}?`,
    text: "The PC turns off right away. Any time left and unsaved work are lost.",
    button: "Shutdown",
    updates: { status: "SHUTDOWN", requested_minutes: 0 },
  },
  REMOVE: {
    title: (name) => `Remove ${name}?`,
    text: "It must be paired again before it can be used.",
    button: "Remove",
  },
};

function ConfirmDialog({ pcName, action, onConfirm, onClose }) {
  const ref = useRef(null);
  const { title, text, button } = PC_CONFIRMATIONS[action];
  useEffect(() => {
    if (!ref.current.open) ref.current.showModal();
  }, []);
  return (
    <dialog
      ref={ref}
      className="confirm-dialog"
      aria-labelledby="confirm-title"
      aria-describedby="confirm-text"
      onClose={onClose}
    >
      <h2 id="confirm-title">{title(pcName)}</h2>
      <p id="confirm-text">{text}</p>
      <div className="btn-row">
        <button autoFocus className="btn btn-graphite" onClick={onClose}>
          Cancel
        </button>
        <button
          className="btn btn-danger"
          onClick={() => {
            onClose();
            onConfirm();
          }}
        >
          {button}
        </button>
      </div>
    </dialog>
  );
}

export default function App() {
  const [demoMode] = useState(!isConfigured);
  const [token, setToken] = useState(() => localStorage.getItem(TOKEN_STORAGE_KEY) || "");
  const [inputKey, setInputKey] = useState("");
  const [activeTab, setActiveTab] = useState("control");

  // Every owner function checks this token on the server
  const supabase = useMemo(() => {
    if (!isConfigured || !token) return null;
    return createClient(supabaseUrl, supabaseAnonKey, {
      ...NO_AUTH_STORAGE,
      global: { headers: { "x-owner-token": token } },
    });
  }, [token]);

  // The polling timer outlives renders, so it needs the current tab, not the one it started with
  const activeTabRef = useRef(activeTab);
  activeTabRef.current = activeTab;

  const [pcs, setPcs] = useState(() => (isConfigured ? [] : createInitialDemoPcs()));
  const [dailySales, setDailySales] = useState([]);
  const [auditLogs, setAuditLogs] = useState([]);
  const [pricing, setPricing] = useState(loadPricing);
  const [selectedDate, setSelectedDate] = useState(() => getLocalDateKey());
  const [errorMsg, setErrorMsg] = useState("");
  const [toastMsg, setToastMsg] = useState("");
  const [loginError, setLoginError] = useState("");
  const [loginLoading, setLoginLoading] = useState(false);
  const [loginLockSeconds, setLoginLockSeconds] = useState(0);
  const [busyPcs, setBusyPcs] = useState({});
  const [pairingCode, setPairingCode] = useState("");
  const [confirming, setConfirming] = useState(null); // { pcName, action }
  const [syncedAt, setSyncedAt] = useState(Date.now);

  function showToast(msg) {
    setToastMsg(msg);
    setTimeout(() => setToastMsg(""), 3000);
  }

  // Countdown for rate-limited login lockout
  useEffect(() => {
    if (loginLockSeconds <= 0) return;
    const t = setInterval(() => {
      setLoginLockSeconds((s) => (s <= 1 ? 0 : s - 1));
    }, 1000);
    return () => clearInterval(t);
  }, [loginLockSeconds]);

  function showError(error) {
    if (error.code === "42501") {
      clearSession();
      setLoginError("Session expired. Please log in again.");
      return;
    }
    setErrorMsg(error.message);
  }

  async function fetchAllData() {
    if (demoMode || !supabase) return;

    const { data, error } = await supabase.rpc("owner_dashboard");
    if (error) {
      showError(error);
      return;
    }

    setErrorMsg("");
    setPcs(data.pcs);
    setSyncedAt(Date.now());
    setDailySales(data.daily_sales);
    setAuditLogs(data.audit_logs);
    if (activeTabRef.current !== "pricing") {
      const s = data.settings;
      const synced = {
        currencySymbol: s.currency_symbol,
        currencyCode: s.currency_code,
        minutesPerPeso: s.minutes_per_peso,
        minMinutes: s.min_minutes,
        stepMinutes: s.step_minutes,
        presetMinutes: Array.isArray(s.preset_minutes) ? s.preset_minutes : DEFAULT_PRICING.presetMinutes,
      };
      setPricing(synced);
      localStorage.setItem(PRICING_STORAGE_KEY, JSON.stringify(synced));
    }
  }

  useEffect(() => {
    if (demoMode || !supabase) return;
    fetchAllData();
    const interval = setInterval(fetchAllData, 2500);
    return () => clearInterval(interval);
  }, [demoMode, supabase]);

  async function acceptRequest(pc, isTopUpWhileActive) {
    if (busyPcs[pc.pc_name]) return;
    setBusyPcs((prev) => ({ ...prev, [pc.pc_name]: true }));

    try {
      const action = isTopUpWhileActive ? "PC_ADD" : "ACCEPT";
      const saleDate = getLocalDateKey();

      if (demoMode) {
        const mins = Number(pc.requested_minutes);
        const amount = calculatePrice(mins, pricing);
        setPcs((prev) =>
          prev.map((row) =>
            row.pc_name === pc.pc_name
              ? { ...row, status: "ACTIVE", approved_minutes: mins, requested_minutes: 0 }
              : row
          )
        );
        setAuditLogs((prev) => [
          {
            id: Date.now(),
            pc_name: pc.pc_name,
            action,
            minutes: mins,
            amount,
            currency: pricing.currencyCode,
            created_at: new Date().toISOString(),
          },
          ...prev,
        ]);
        setDailySales((prev) => {
          const exists = prev.find((d) => d.sale_date === saleDate);
          if (exists) {
            return prev.map((d) =>
              d.sale_date === saleDate
                ? {
                    ...d,
                    total_minutes: Number(d.total_minutes) + mins,
                    total_amount: Number(d.total_amount) + amount,
                    sessions_count: Number(d.sessions_count) + 1,
                  }
                : d
            );
          }
          return [
            { sale_date: saleDate, currency: pricing.currencyCode, total_minutes: mins, total_amount: amount, sessions_count: 1 },
            ...prev,
          ];
        });
        showToast(`${pc.pc_name}: +${mins} min (${formatMoney(amount, pricing.currencySymbol)}) accepted`);
        return;
      }

      if (!supabase) return;
      const { data, error } = await supabase.rpc("owner_accept_request", {
        p_pc_name: pc.pc_name,
        p_expected_minutes: Number(pc.requested_minutes),
        p_sale_date: saleDate,
      });

      if (error) {
        showError(error);
        return;
      }

      if (!data.ok) {
        // A toast, because the refresh below clears the error banner
        showToast(data.error);
      } else {
        triggerHaptic(ImpactStyle.Medium);
        showToast(
          `${pc.pc_name}: +${data.minutes} min (${formatMoney(data.amount, pricing.currencySymbol)}) recorded`
        );
      }
      await fetchAllData();
    } finally {
      setTimeout(() => {
        setBusyPcs((prev) => ({ ...prev, [pc.pc_name]: false }));
      }, 600);
    }
  }

  // Returns true when the time was added
  async function extendTime(pc, minutes) {
    if (busyPcs[pc.pc_name]) return false;
    setBusyPcs((prev) => ({ ...prev, [pc.pc_name]: true }));

    try {
      if (demoMode) {
        setPcs((prev) => prev.map((row) => (row.pc_name === pc.pc_name ? { ...row, status: "ACTIVE" } : row)));
        showToast(`${pc.pc_name}: +${minutes} min added`);
        return true;
      }

      if (!supabase) return false;
      const { data, error } = await supabase.rpc("owner_extend_time", {
        p_pc_name: pc.pc_name,
        p_minutes: minutes,
        p_sale_date: getLocalDateKey(),
      });
      if (error) {
        showError(error);
        return false;
      }
      if (data.ok) triggerHaptic(ImpactStyle.Medium);
      showToast(
        data.ok
          ? `${pc.pc_name}: +${data.minutes} min (${formatMoney(data.amount, pricing.currencySymbol)}) added`
          : data.error
      );
      await fetchAllData();
      return data.ok;
    } finally {
      setTimeout(() => {
        setBusyPcs((prev) => ({ ...prev, [pc.pc_name]: false }));
      }, 600);
    }
  }

  async function runPcAction(pcName, action, updates) {
    if (busyPcs[pcName]) return;
    setBusyPcs((prev) => ({ ...prev, [pcName]: true }));

    try {
      if (demoMode) {
        setPcs((prev) =>
          action === "REMOVE"
            ? prev.filter((pc) => pc.pc_name !== pcName)
            : prev.map((pc) => (pc.pc_name === pcName ? { ...pc, ...updates } : pc))
        );
        showToast(`${pcName}: ${action.toLowerCase()} done`);
        return;
      }

      if (!supabase) return;
      const { error } = await supabase.rpc("owner_pc_action", { p_pc_name: pcName, p_action: action });
      if (error) {
        showError(error);
        return;
      }
      triggerHaptic(ImpactStyle.Light);
      showToast(`${pcName}: ${action.toLowerCase()} done`);
      await fetchAllData();
    } finally {
      setTimeout(() => {
        setBusyPcs((prev) => ({ ...prev, [pcName]: false }));
      }, 500);
    }
  }

  async function clearAuditLogs() {
    if (
      !confirm(
        "Clear detailed audit logs? Your Daily Profit totals in the Currency Sheet will remain saved."
      )
    ) {
      return;
    }

    if (demoMode) {
      setAuditLogs([]);
      showToast("Detailed audit logs cleared. Daily profit totals preserved.");
      return;
    }

    if (!supabase) return;
    const { error } = await supabase.rpc("owner_clear_audit_logs");
    if (error) {
      showError(error);
      return;
    }
    setAuditLogs([]);
    showToast("Detailed audit logs cleared from database.");
  }

  async function createPairingCode() {
    if (!supabase) return;
    const { data, error } = await supabase.rpc("owner_create_pairing_code");
    if (error) {
      showError(error);
      return;
    }
    setPairingCode(data);
  }

  async function handleSavePricing(e) {
    e.preventDefault();
    const safe = {
      currencySymbol: (pricing.currencySymbol || "₱").trim().slice(0, 4) || "₱",
      currencyCode: (pricing.currencyCode || "PHP").trim().toUpperCase().slice(0, 6) || "PHP",
      minutesPerPeso: Math.min(60, Math.max(1, Math.round(Number(pricing.minutesPerPeso) || 4))),
      minMinutes: Math.min(240, Math.max(1, Math.round(Number(pricing.minMinutes) || 20))),
      stepMinutes: Math.min(60, Math.max(1, Math.round(Number(pricing.stepMinutes) || 4))),
      presetMinutes: (Array.isArray(pricing.presetMinutes) ? pricing.presetMinutes : [])
        .map((m) => Math.round(Number(m)))
        .filter((m) => m >= 1 && m <= 480)
        .filter((m, i, a) => a.indexOf(m) === i)
        .sort((a, b) => a - b)
        .slice(0, 10),
    };
    if (safe.presetMinutes.length === 0) safe.presetMinutes = [...DEFAULT_PRICING.presetMinutes];
    setPricing(safe);
    localStorage.setItem(PRICING_STORAGE_KEY, JSON.stringify(safe));

    if (!demoMode && supabase) {
      const { error } = await supabase.rpc("update_shop_settings", {
        p_currency_symbol: safe.currencySymbol,
        p_currency_code: safe.currencyCode,
        p_minutes_per_peso: safe.minutesPerPeso,
        p_min_minutes: safe.minMinutes,
        p_step_minutes: safe.stepMinutes,
        p_preset_minutes: safe.presetMinutes,
      });

      if (error) {
        showError(error);
        return;
      }
      showToast("Rates saved — all PCs will sync automatically.");
      return;
    }

    showToast("Currency & pricing sheet saved.");
  }

  function exportCsv() {
    const headers = ["Date", "Currency", "Sessions", "Total Minutes", "Daily Profit"];
    const rows = dailySales.map((d) => [
      d.sale_date,
      d.currency || pricing.currencyCode,
      d.sessions_count,
      d.total_minutes,
      Number(d.total_amount).toFixed(2),
    ]);
    const csv = [headers, ...rows].map((r) => r.join(",")).join("\n");
    const blob = new Blob([csv], { type: "text/csv;charset=utf-8;" });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = `pisonet-daily-profit-${getLocalDateKey()}.csv`;
    link.click();
    URL.revokeObjectURL(url);
  }

  async function handleLogin(e) {
    e.preventDefault();
    if (loginLockSeconds > 0) return;

    const trimmed = inputKey.trim();
    if (!trimmed) return;
    setLoginError("");

    if (!authClient) return;
    setLoginLoading(true);
    const { data, error } = await authClient.rpc("login_owner", { p_key: trimmed });
    setLoginLoading(false);

    if (error) {
      setLoginError(error.message);
      return;
    }
    if (!data.ok) {
      if (data.retry_after > 0) setLoginLockSeconds(Number(data.retry_after));
      setLoginError(data.error);
      return;
    }

    localStorage.setItem(TOKEN_STORAGE_KEY, data.token);
    setInputKey("");
    setToken(data.token);
  }

  function clearSession() {
    localStorage.removeItem(TOKEN_STORAGE_KEY);
    setToken("");
    setInputKey("");
    setPairingCode("");
    setPcs([]);
    setDailySales([]);
    setAuditLogs([]);
    setErrorMsg("");
  }

  async function handleLogout() {
    // End the session on the server too, so a copied token stops working
    const { error } = await supabase.rpc("logout_owner");
    clearSession();
    if (error) setLoginError("Signed out here, but the server could not be reached to end the session.");
  }

  const todayKey = getLocalDateKey();

  const pendingCount = useMemo(
    () => pcs.filter((p) => p.status === "PENDING" || Number(p.requested_minutes) > 0).length,
    [pcs]
  );

  const activePcs = useMemo(() => pcs.filter((p) => p.status === "ACTIVE" && p.online !== false), [pcs]);
  const activeCount = activePcs.length;

  const todayStats = useMemo(
    () =>
      dailySales.find((d) => d.sale_date === todayKey) || {
        sale_date: todayKey,
        total_amount: 0,
        total_minutes: 0,
        sessions_count: 0,
      },
    [dailySales, todayKey]
  );

  const selectedDayStats = useMemo(
    () =>
      dailySales.find((d) => d.sale_date === selectedDate) || {
        sale_date: selectedDate,
        total_amount: 0,
        total_minutes: 0,
        sessions_count: 0,
      },
    [dailySales, selectedDate]
  );

  const filteredLogs = useMemo(
    () => auditLogs.filter((log) => getLocalDateKey(new Date(log.created_at)) === selectedDate),
    [auditLogs, selectedDate]
  );

  const totalAllTimeProfit = useMemo(
    () => dailySales.reduce((sum, d) => sum + Number(d.total_amount || 0), 0),
    [dailySales]
  );

  const previewPresetTable = useMemo(
    () => [...new Set(pricing.presetMinutes.map((m) => Math.round(Number(m))))].filter((m) => m >= 1 && m <= 480).sort((a, b) => a - b),
    [pricing.presetMinutes]
  );

  if (!demoMode && !token) {
    return (
      <div className="login-wrap">
        <form onSubmit={handleLogin} className="login-card">
          <div className="brand-icon">P</div>
          <h2>Pisonet Owner Login</h2>
          <p>Enter your owner key. 5 wrong attempts lock this network for 15 minutes.</p>
          <input
            id="secret-key-input"
            name="secretKey"
            type="password"
            autoComplete="current-password"
            placeholder="Owner key"
            value={inputKey}
            disabled={loginLockSeconds > 0}
            onChange={(e) => {
              setInputKey(e.target.value);
              setLoginError("");
            }}
            className="input"
            style={{ marginBottom: 12 }}
          />
          {loginError && (
            <div className="banner error" style={{ marginBottom: 12, padding: "8px 12px" }}>
              {loginError}
              {loginLockSeconds > 0 ? ` (${loginLockSeconds}s)` : ""}
            </div>
          )}
          <button
            type="submit"
            disabled={loginLoading || loginLockSeconds > 0}
            className="btn btn-bone"
            style={{ width: "100%", opacity: loginLockSeconds > 0 ? 0.5 : 1 }}
          >
            {loginLockSeconds > 0
              ? `Locked (${loginLockSeconds}s)`
              : loginLoading
                ? "Verifying..."
                : "Unlock Dashboard"}
          </button>
        </form>
      </div>
    );
  }

  const minMins = Number(pricing.minMinutes) || 20;

  return (
    <div className="app-shell">
      <header className="topbar">
        <div className="brand">
          <div className="brand-icon">P</div>
          <div>
            <h1>Pisonet Control</h1>
            <div className="brand-sub">
              {pricing.currencySymbol}1 = {pricing.minutesPerPeso} mins · Min {minMins} mins (
              {formatShortMoney(calculatePrice(minMins, pricing), pricing.currencySymbol)})
            </div>
          </div>
        </div>

        <div className="topbar-right">
          <span className={`pill-badge ${demoMode ? "demo" : "live"}`}>
            <span className={`dot ${demoMode ? "ochre" : "sage"}`} />
            {demoMode ? "Local Preview" : "Live"}
          </span>
          {!demoMode && (
            <button onClick={handleLogout} className="btn btn-graphite btn-auto">
              Logout
            </button>
          )}
        </div>
      </header>

      <section className="kpi-strip">
        <div className="kpi-card">
          <span className="kpi-label">Today&apos;s Profit</span>
          <span className="kpi-value mono">
            {formatMoney(todayStats.total_amount, pricing.currencySymbol)}
          </span>
          <span className="kpi-sub">
            {todayStats.sessions_count} sessions · {todayStats.total_minutes} mins
          </span>
        </div>

        <div className="kpi-card">
          <span className="kpi-label">Active Right Now</span>
          <span className="kpi-value sage mono">{activeCount}</span>
          <span className="kpi-sub">
            {activeCount > 0 ? activePcs.map((p) => p.pc_name).join(", ") : "No active stations"}
          </span>
        </div>

        <div className="kpi-card">
          <span className="kpi-label">Pending Approval</span>
          <span className={`kpi-value mono ${pendingCount > 0 ? "ochre" : ""}`}>
            {pendingCount}
          </span>
          <span className="kpi-sub">
            {pendingCount > 0 ? "Waiting for cash" : "All clear"}
          </span>
        </div>

        <div className="kpi-card">
          <span className="kpi-label">All-Time Recorded</span>
          <span className="kpi-value mono">
            {formatMoney(totalAllTimeProfit, pricing.currencySymbol)}
          </span>
          <span className="kpi-sub">{dailySales.length} day(s) in ledger</span>
        </div>
      </section>

      <nav className="nav-tabs" aria-label="Dashboard sections">
        <button
          onClick={() => setActiveTab("control")}
          className={`nav-tab ${activeTab === "control" ? "active" : ""}`}
        >
          PC Control
          {pendingCount > 0 && <span className="tab-count">{pendingCount}</span>}
        </button>
        <button
          onClick={() => setActiveTab("audit")}
          className={`nav-tab ${activeTab === "audit" ? "active" : ""}`}
        >
          Audit &amp; Daily Profit Sheet
        </button>
        <button
          onClick={() => setActiveTab("pricing")}
          className={`nav-tab ${activeTab === "pricing" ? "active" : ""}`}
        >
          Currency &amp; Rates ({pricing.currencySymbol}1 / {pricing.minutesPerPeso}m)
        </button>
      </nav>

      {toastMsg && <div className="banner toast">{toastMsg}</div>}
      {errorMsg && <div className="banner error">{errorMsg}</div>}

      {activeTab === "control" && (
        <section className="pc-grid">
          {!demoMode && (
            <div className="panel" style={{ gridColumn: "1 / -1" }}>
              <button onClick={createPairingCode} className="btn btn-graphite btn-auto">
                Add PC
              </button>
              {pairingCode && (
                <p style={{ margin: "12px 0 0" }}>
                  Pairing code: <strong className="mono">{pairingCode}</strong> (one PC, valid for 10
                  minutes)
                </p>
              )}
            </div>
          )}
          {pcs.length === 0 ? (
            <div className="panel" style={{ gridColumn: "1 / -1" }}>
              <p style={{ margin: 0, color: "var(--text-muted)" }}>
                No PCs paired yet. Press Add PC, then run PisonetClient.exe as administrator on the PC.
              </p>
            </div>
          ) : (
            pcs.map((pc) => {
              const hasRequest = pc.status === "PENDING" || Number(pc.requested_minutes) > 0;
              const isTopUpWhileActive =
                pc.status === "ACTIVE" && Number(pc.requested_minutes) > 0;
              const cardStatusClass = hasRequest ? "PENDING" : pc.online === false ? "LOCKED" : pc.status;
              const isBusy = Boolean(busyPcs[pc.pc_name]);
              const isOffline = pc.online === false;
              const shownStatus = isOffline ? "OFFLINE" : pc.status;

              return (
                <article key={pc.pc_name} className={`pc-card status-${cardStatusClass}`}>
                  <div className="pc-header">
                    <span className="pc-title">{pc.pc_name}</span>
                    <span className={`status-pill ${isOffline ? "LOCKED" : pc.status}`}>
                      <span className={`dot ${statusDotClass(shownStatus)}`} />
                      {shownStatus}
                    </span>
                  </div>

                  {!isOffline && pc.status === "ACTIVE" && pc.seconds_left > 0 && (
                    <div style={{ marginBottom: 12 }}>
                      <TimeLeft seconds={pc.seconds_left} syncedAt={syncedAt} />{" "}
                      <span style={{ color: "var(--text-muted)" }}>left</span>
                    </div>
                  )}

                  {hasRequest && Number(pc.requested_minutes) > 0 ? (
                    <div className="pending-box">
                      <div className="pending-meta">
                        <span className="pending-mins">
                          {isTopUpWhileActive ? "PC Add Request:" : "PC Request:"}{" "}
                          <strong>{pc.requested_minutes} mins</strong>
                        </span>
                        <span className="pending-price mono">
                          Collect{" "}
                          {formatMoney(
                            calculatePrice(pc.requested_minutes, pricing),
                            pricing.currencySymbol
                          )}
                        </span>
                      </div>
                      <div className="btn-row">
                        <button
                          disabled={isBusy}
                          className="btn btn-bone"
                          onClick={() => acceptRequest(pc, isTopUpWhileActive)}
                        >
                          {isBusy
                            ? "Accepting..."
                            : `Accept (${formatShortMoney(
                                calculatePrice(pc.requested_minutes, pricing),
                                pricing.currencySymbol
                              )})`}
                        </button>
                        <button
                          disabled={isBusy}
                          className="btn btn-danger-outline"
                          onClick={() =>
                            runPcAction(pc.pc_name, "DECLINE", {
                              status: isTopUpWhileActive ? "ACTIVE" : "LOCKED",
                              requested_minutes: 0,
                            })
                          }
                        >
                          Decline
                        </button>
                      </div>
                    </div>
                  ) : (
                    <div className="pc-idle-note">
                      {isOffline && pc.paired !== false
                        ? pc.last_seen_at
                          ? `PC is off or has no internet. Last seen ${new Date(pc.last_seen_at).toLocaleString([], {
                              month: "short",
                              day: "numeric",
                              hour: "numeric",
                              minute: "2-digit",
                            })}.`
                          : "PC has not connected yet."
                        : pc.status === "ACTIVE"
                        ? "Session active."
                        : pc.status === "GRACE"
                          ? "Time is up. Extend it here or wait for a request."
                          : pc.paired === false
                            ? "Not paired yet. Use Add PC to connect it."
                            : "Waiting for customer request on this PC."}
                    </div>
                  )}

                  {!isOffline && !hasRequest && (pc.status === "ACTIVE" || pc.status === "GRACE") && (
                    <ExtendTime pc={pc} pricing={pricing} disabled={isBusy} onExtend={extendTime} />
                  )}

                  <div className="btn-row">
                    <button
                      disabled={isBusy}
                      className="btn btn-graphite"
                      onClick={() => setConfirming({ pcName: pc.pc_name, action: "LOCK" })}
                    >
                      Force Lock
                    </button>
                    <button
                      disabled={isBusy}
                      className="btn btn-danger-outline"
                      onClick={() => setConfirming({ pcName: pc.pc_name, action: "SHUTDOWN" })}
                    >
                      Shutdown
                    </button>
                    <button
                      disabled={isBusy}
                      className="btn btn-danger-outline"
                      onClick={() => setConfirming({ pcName: pc.pc_name, action: "REMOVE" })}
                    >
                      Remove
                    </button>
                  </div>
                </article>
              );
            })
          )}
        </section>
      )}

      {activeTab === "audit" && (
        <section className="stack">
          <div className="panel">
            <div className="panel-header">
              <div>
                <h2>Daily Profit Currency Sheet</h2>
                <div className="panel-sub">
                  Selected day ({selectedDate}):{" "}
                  <strong className="mono" style={{ color: "var(--bone)" }}>
                    {formatMoney(selectedDayStats.total_amount, pricing.currencySymbol)}
                  </strong>{" "}
                  · {selectedDayStats.sessions_count} sessions ({selectedDayStats.total_minutes}{" "}
                  mins)
                </div>
              </div>
              <div style={{ display: "flex", gap: 8, flexWrap: "wrap" }}>
                <input
                  id="audit-date-picker"
                  name="selectedDate"
                  type="date"
                  value={selectedDate}
                  onChange={(e) => setSelectedDate(e.target.value)}
                  className="date-input"
                />
                <button onClick={exportCsv} className="btn btn-bone btn-auto">
                  Export CSV
                </button>
              </div>
            </div>

            {dailySales.length === 0 ? (
              <p style={{ margin: 0, color: "var(--text-muted)" }}>
                No daily sales recorded yet.
              </p>
            ) : (
              <div className="table-wrap">
                <table className="ledger">
                  <thead>
                    <tr>
                      <th>Date</th>
                      <th>Sessions</th>
                      <th>Minutes Sold</th>
                      <th className="align-right">Daily Profit</th>
                    </tr>
                  </thead>
                  <tbody>
                    {dailySales.map((day) => (
                      <tr
                        key={day.sale_date}
                        onClick={() => setSelectedDate(day.sale_date)}
                        className={`clickable ${day.sale_date === selectedDate ? "selected" : ""}`}
                      >
                        <td>
                          <strong className="mono">{day.sale_date}</strong>
                          {day.sale_date === todayKey && <span className="today-chip">Today</span>}
                        </td>
                        <td className="mono">{day.sessions_count}</td>
                        <td className="mono">{day.total_minutes} mins</td>
                        <td className="align-right amount-pos mono">
                          {formatMoney(day.total_amount, pricing.currencySymbol)}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>

          <div className="panel">
            <div className="panel-header">
              <div>
                <h2>Audit Log ({selectedDate})</h2>
                <div className="panel-sub">
                  Prices are calculated server-side in Postgres; detailed logs auto-prune after 7
                  days while daily profit totals stay saved.
                </div>
              </div>
              <button onClick={clearAuditLogs} className="btn btn-graphite btn-auto">
                Clear Audit Logs
              </button>
            </div>

            {filteredLogs.length === 0 ? (
              <p style={{ margin: 0, color: "var(--text-muted)" }}>
                No transactions logged for {selectedDate}.
              </p>
            ) : (
              <div className="table-wrap">
                <table className="ledger">
                  <thead>
                    <tr>
                      <th>Time</th>
                      <th>Station</th>
                      <th>Action</th>
                      <th>Duration</th>
                      <th className="align-right">Amount</th>
                    </tr>
                  </thead>
                  <tbody>
                    {filteredLogs.map((log) => (
                      <tr key={log.id}>
                        <td className="mono">
                          {new Date(log.created_at).toLocaleTimeString([], {
                            hour: "2-digit",
                            minute: "2-digit",
                          })}
                        </td>
                        <td>
                          <strong>{log.pc_name}</strong>
                        </td>
                        <td>
                          <span className="action-chip">{log.action}</span>
                        </td>
                        <td className="mono">+{log.minutes} mins</td>
                        <td className="align-right amount-pos mono">
                          {formatMoney(log.amount, pricing.currencySymbol)}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        </section>
      )}

      {activeTab === "pricing" && (
        <section className="stack">
          <div className="panel">
            <form onSubmit={handleSavePricing}>
              <div className="panel-header">
                <div>
                  <h2>Currency &amp; Time Pricing</h2>
                  <div className="panel-sub">
                    Synced via Supabase to all PCs. Rate-limited to 15 updates per minute.
                  </div>
                </div>
              </div>

              <div className="form-grid">
                <label className="field">
                  <span>Currency Symbol</span>
                  <input
                    id="currency-symbol"
                    name="currencySymbol"
                    maxLength={4}
                    value={pricing.currencySymbol}
                    onChange={(e) => setPricing({ ...pricing, currencySymbol: e.target.value })}
                    className="input"
                  />
                </label>

                <label className="field">
                  <span>Currency Code</span>
                  <input
                    id="currency-code"
                    name="currencyCode"
                    maxLength={6}
                    value={pricing.currencyCode}
                    onChange={(e) =>
                      setPricing({ ...pricing, currencyCode: e.target.value.toUpperCase() })
                    }
                    className="input"
                  />
                </label>

                <label className="field">
                  <span>Minutes per {pricing.currencySymbol}1</span>
                  <input
                    id="minutes-per-peso"
                    name="minutesPerPeso"
                    type="number"
                    step="1"
                    min="1"
                    max="60"
                    value={pricing.minutesPerPeso}
                    onChange={(e) =>
                      setPricing({ ...pricing, minutesPerPeso: Number(e.target.value) || 4 })
                    }
                    className="input mono"
                  />
                </label>

                <label className="field">
                  <span>Minimum Start Time (mins)</span>
                  <input
                    id="min-minutes"
                    name="minMinutes"
                    type="number"
                    step="4"
                    min="4"
                    max="240"
                    value={pricing.minMinutes}
                    onChange={(e) =>
                      setPricing({ ...pricing, minMinutes: Number(e.target.value) || 20 })
                    }
                    className="input mono"
                  />
                </label>

              </div>

              <div className="preset-editor">
                <div className="preset-label">Time buttons shown on every PC</div>
                <div className="preset-list">
                  {pricing.presetMinutes.map((m, i) => (
                    <div key={i} className="preset-chip">
                      <input
                        type="number"
                        min="1"
                        max="480"
                        value={m}
                        aria-label={`Time button ${i + 1}, minutes`}
                        onChange={(e) =>
                          setPricing({
                            ...pricing,
                            presetMinutes: pricing.presetMinutes.map((old, j) => (j === i ? e.target.value : old)),
                          })
                        }
                      />
                      <span>min</span>
                      <button
                        type="button"
                        aria-label={`Remove time button ${i + 1}`}
                        onClick={() =>
                          setPricing({ ...pricing, presetMinutes: pricing.presetMinutes.filter((_, j) => j !== i) })
                        }
                      >
                        ×
                      </button>
                    </div>
                  ))}
                  {pricing.presetMinutes.length < 10 && (
                    <button
                      type="button"
                      className="preset-add"
                      onClick={() => setPricing({ ...pricing, presetMinutes: [...pricing.presetMinutes, ""] })}
                    >
                      + Add time
                    </button>
                  )}
                </div>
                <div className="preset-hint">In minutes: 60 = 1 hour, 300 = 5 hours. Up to 10 buttons, 480 minutes max.</div>
              </div>

              <button type="submit" className="btn btn-bone btn-auto">
                Save Currency &amp; Rates
              </button>
            </form>
          </div>

          <div className="panel">
            <div className="panel-header">
              <div>
                <h2>Price Chart Preview</h2>
                <div className="panel-sub">
                  Calculated automatically at {pricing.currencySymbol}1 = {pricing.minutesPerPeso}{" "}
                  minutes.
                </div>
              </div>
            </div>
            <div className="table-wrap">
              <table className="ledger">
                <thead>
                  <tr>
                    <th>Time</th>
                    <th>Type</th>
                    <th className="align-right">Price</th>
                  </tr>
                </thead>
                <tbody>
                  {previewPresetTable.map((mins, idx) => (
                    <tr key={`${mins}-${idx}`}>
                      <td className="mono">
                        <strong>{formatDuration(mins)}</strong>
                      </td>
                      <td>
                        <span className="action-chip">{mins === minMins ? "Minimum Start" : "Preset"}</span>
                      </td>
                      <td className="align-right amount-pos mono">
                        {formatMoney(calculatePrice(mins, pricing), pricing.currencySymbol)}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        </section>
      )}

      {confirming && (
        <ConfirmDialog
          {...confirming}
          onClose={() => setConfirming(null)}
          onConfirm={() =>
            runPcAction(confirming.pcName, confirming.action, PC_CONFIRMATIONS[confirming.action].updates)
          }
        />
      )}
    </div>
  );
}
