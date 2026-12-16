#nullable enable annotations
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
// Disambiguate System.Drawing.Color from Autodesk.Revit.DB.Color (CS0104).
using DrawingColor = System.Drawing.Color;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.Attributes;
using Newtonsoft.Json.Linq;
using StingTools.UI;
using StingTools.BIMManager;
using StingTools.Core.Clash;
using StingTools.Mcp;
using Planscape.PluginSync;
using StingTools.Core.Drawing;
using StingTools.Core.Validation;
using StingTools.Core.Validation.Healthcare;
using StingTools.UI.Plumbing;

namespace StingTools.Core
{
    /// <summary>
    /// Main Revit external application. Registers the STING Tools dockable panel
    /// as the single unified UI for all 160+ commands across 6 tabs:
    /// SELECT, ORGANISE, DOCS, TEMP, CREATE, VIEW.
    /// The ribbon tab contains only a single toggle button to show/hide the panel.
    /// </summary>
    // Note: CA1416 coverage is provided assembly-wide by
    // [assembly: SupportedOSPlatform("windows")] in Properties/AssemblyInfo.cs.
    public partial class StingToolsApp : IExternalApplication
    {
        public static string AssemblyPath { get; private set; }
        public static string DataPath { get; private set; }
#pragma warning disable CS0649 // Reserved for Phase 175 SLD sync updater wiring
        private static UpdaterId _sldUpdaterId = null;
#pragma warning restore CS0649

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                AssemblyPath = Assembly.GetExecutingAssembly().Location;
                DataPath = Path.Combine(
                    Path.GetDirectoryName(AssemblyPath) ?? string.Empty,
                    "data");

                // Validate data directory and critical files at startup
                ValidateDataFiles();

                // Pre-flight: log assembly environment for crash diagnostics
                LogAssemblyEnvironment();

                // --- LICENSE GATE (hard lock) -------------------------------
                // Switched off while LicenseGate.Enforced is false: IsLicensed is
                // then always true and none of the branches below do anything.
                if (!StingTools.Core.Licensing.LicenseGate.Enforced)
                    StingLog.Info("Licence check switched off in this build (LicenseGate.Enforced = false).");
                // No valid licence (machine-bound or portable) and the 90-day
                // trial is over => register only an "Activate STING" button
                // and load nothing else.
                if (!StingTools.Core.Licensing.LicenseGate.IsLicensed)
                {
                    StingLog.Warn("STING not licensed (" + StingTools.Core.Licensing.LicenseGate.Status.Message +
                                  ") machineCode=" + StingTools.Core.Licensing.MachineFingerprint.Stable +
                                  " — panels withheld; Activate button only.");
                    try { EnsureStingRibbonTab(application); RegisterActivationButton(application); }
                    catch (Exception lex) { StingLog.Warn("Activation button: " + lex.Message); }
                    return Result.Succeeded;
                }
                // -----------------------------------------------------------

                // Phase 244 — install the global WPF window-owner class handler.
                // It has existed since Phase 104 and its own comment claims
                // "Registered once at plugin load by StingToolsApp" — but nothing
                // ever called it. Without it, any dialog that does not call
                // StingWindowHelper.ApplyOwner itself opens unowned, which lets it
                // fall behind the Revit main window (or the BCC). A modeless one is
                // then unreachable: Revit is input-blocked while the launching
                // ExternalEvent is pending, so the user cannot click Revit to
                // uncover it. This is the general form of the Drawing Type Editor
                // "invisible window" report.
                try { StingTools.UI.StingWindowHelper.InstallGlobalOwnerHandler(); }
                catch (Exception wex) { StingLog.Warn("InstallGlobalOwnerHandler: " + wex.Message); }

                // Pack 0 — establish offline-first defaults. Per-project config
                // loads later in OnDocumentOpened and can flip the flag off.
                StingOfflineConfig.ApplyDefaults();

                // Report which licence this machine is running. Fire-and-forget
                // and entirely advisory — the licence is verified offline above
                // and does not depend on this call succeeding, or happening at
                // all. Opt out with STING_LICENSE_PRESENT=0. Skipped entirely
                // while licensing is switched off (LicenseGate.Enforced).
                if (StingTools.Core.Licensing.LicenseGate.Enforced)
                {
                    try
                    {
                        StingTools.Core.Licensing.LicensePresenter.PresentInBackground(
                            application.ControlledApplication.VersionNumber);
                    }
                    catch (Exception pex) { StingLog.Warn("License presentation: " + pex.Message); }
                }

                // Pack 7 — wire the DocumentChanged cascade handler (room
                // renumbers, level changes, sheet ISO violations). Gated by
                // StingOfflineConfig.RealtimeCascadesEnabled at callback time.
                StingDocumentChangedHandler.Register(application);

                // Pack 8 — wire the Idling scheduler. Commands enqueue jobs
                // via StingIdlingScheduler.Enqueue(job).
                StingIdlingScheduler.Register(application);

                // planscape:// deep links. Two halves, both cheap:
                //   1. Point HKCU\Software\Classes\planscape at StingLink.exe
                //      beside this DLL, so Windows knows what the scheme means.
                //      HKCU only — no elevation, no machine-wide state.
                //   2. Queue the inbox watcher so a link clicked while Revit is
                //      running opens the Coordination Center.
                // Both are non-fatal: a plugin folder without StingLink.exe just
                // means links stay inert, exactly as they were before.
                RegisterPlanscapeProtocol();
                StingIdlingScheduler.Enqueue(new PlanscapeLinkWatcher());

                // Document sync — start the Planscape Companion if it shipped
                // with this plugin and isn't already up. This is the piece that
                // makes sync zero-touch for a user who only ever opens Revit.
                LaunchCompanionIfInstalled();

                // Register the dockable panel — the single unified UI.
                // Create the shared "STING Tools" ribbon tab FIRST and in its
                // own try/catch so a failure inside any single panel
                // registration can never deprive the others of a tab to attach
                // to. Without this, a throw in StingDockPanel.Initialise or
                // RegisterDockablePane would skip CreateRibbonTab and then
                // silently take down both follow-up panels too — the Plumbing
                // pane would still appear (cached UIState) but its ribbon
                // button, the Electrical button and the main STING Panel
                // button would all be missing.
                EnsureStingRibbonTab(application);
                RegisterDockablePanel(application);
                RegisterElectricalPanel(application);
                RegisterPlumbingPanel(application);
                RegisterHvacPanel(application);
                RegisterLpsPanel(application);
                RegisterSustainabilityPanel(application);
                RegisterCopilotPanel(application);

                // During the built-in trial the full plugin loads, but the user still needs a
                // way to paste a licence before the trial ends — keep the Activate button.
                if (StingTools.Core.Licensing.LicenseGate.Status.IsTrial)
                {
                    StingLog.Info("STING running on trial: " + StingTools.Core.Licensing.LicenseGate.Status.Message);
                    try { RegisterActivationButton(application); }
                    catch (Exception aex) { StingLog.Warn("Activation button (trial): " + aex.Message); }
                }

                // Register the real-time auto-tagger (IUpdater) — starts disabled
                StingAutoTagger.Register(application);

                // Register the Material Updater (IUpdater) — auto-apply OFF,
                // auto-fill ON. Both behaviours share one trigger budget so
                // the cost when fully idle is the same as one disabled updater.
                StingTools.UI.StingMaterialUpdater.Register(application);

                // STING Material Hub — modeless dockable pane (separate
                // from the main STING dock panel). Three-pane material
                // dashboard, floats independently.
                try
                {
                    var hubProvider = new StingTools.UI.MaterialHubProvider();
                    application.RegisterDockablePane(StingTools.UI.MaterialHubProvider.PaneId,
                        "STING Material Hub", hubProvider);
                    StingLog.Info("Material Hub: dockable pane registered.");
                }
                catch (Exception hubEx) { StingLog.Warn($"Material Hub register: {hubEx.Message}"); }

                // Single consolidated "STING Panels" ribbon group — one toggle
                // per dockable panel. Built after every pane is registered so
                // each button targets a live pane. Replaces the scattered
                // per-discipline ribbon buttons + duplicate HVAC toggles.
                try { BuildStingPanelsGroup(application); }
                catch (Exception grpEx) { StingLog.Warn($"STING Panels group: {grpEx.Message}"); }

                // Register the cost stale marker (IUpdater) — starts disabled.
                // Toggled via Cost_ToggleStaleMarker. Marks ASS_CST_STALE_BOOL
                // when geometry / material / type changes invalidate a costed
                // element so the QS sees the stale BOQ row before exporting.
                StingCostStaleMarker.Register(application);

                // Register the tag stale marker (IUpdater) — starts disabled.
                // Marks STING_STALE_BOOL when geometry / material / spatial
                // context changes invalidate a tagged element so ComplianceScan
                // reports a non-zero StaleCount. State is restored from
                // TagConfig.AutoTaggerStaleMarker on document open; registering
                // here only connects the actuator the UI toggle already drives.
                StingStaleMarker.Register(application);

                // Register the HVAC envelope stale marker (IUpdater) — starts
                // disabled; toggled via Hvac_StaleUpdaterEnable. Flags HVAC
                // Spaces as load-stale when exterior walls / windows / roofs
                // change so the user re-runs Hvac_BlockLoad before trusting
                // downstream sizing.
                Core.Hvac.Loads.HvacEnvelopeStaleUpdater.Register(application);

                // Phase 2D — incremental BOQ take-off dirty marker. Records which
                // cost elements changed so the Cost Manager can re-take-off only
                // those. Registered disabled; the BOQ panel enables it on open.
                StingTools.BOQ.StingCostDirtyMarker.Register(application);

                // Wave 3 — flag LPS elements (ATs / DCs / earth / bonding /
                // SPDs) as stale when their geometry changes so the LPS
                // panel + compliance check pick up modifications without
                // a manual "Load model" press. Disabled by default.
                StingTools.Core.Lightning.StingLpsStaleMarker.Register(application);

                // Register the Tag 7 narrative auto-updater (IUpdater) — starts disabled.
                // Keeps ASS_TAG_7_TXT in sync with the active paragraph preset when
                // source parameters change. Users enable it from Tag Studio.
                StingTag7NarrativeUpdater.Register(application);

                // Register the Live Clash Updater and attach its geometry /
                // addition / deletion triggers. The comment here previously claimed
                // triggers were deferred; they were always attached. Models that never
                // use clash detection opt out via LIVE_CLASH_TRIGGERS_ENABLED=false
                // in project_config.json.
                LiveClashUpdater.Register(application);
                // C2 - geometry sync has its own updater over ALL model
                // categories. Registered separately (and unconditionally) so
                // turning off clash triggers cannot silently stop the federated
                // model from receiving changes.
                GeometrySyncUpdater.Register(application);

                // Register the Planscape live element-sync updater (IUpdater) —
                // registered with NO triggers. Triggers are attached only on a
                // successful Planscape connect and removed on disconnect, so users
                // who never touch Planscape pay nothing for it (Revit evaluates an
                // updater's trigger filter on every element change even while the
                // updater is disabled).
                StingTools.Core.Sync.LiveSyncUpdater.Register(application);

                // Register the SLD sync updater (IUpdater) — starts disabled. The
                // SLD panel's "live sync" toggle writes sld_sync_enabled; without
                // this registration that flag governed nothing.
                StingTools.Core.SLD.SLDSyncUpdater.Register(application);

                // Register the live standards validator (IUpdater) — starts disabled;
                // enabled from the standards panel. Previously its Register had no
                // caller despite the header claiming startup registration.
                StingTools.Core.Validation.LiveStandardsUpdater.Register(application);

                // Register real-time plumbing pipe auto-sizer (IUpdater) — starts disabled.
                // Enabled via Plumbing tab toggle; sizes newly placed pipes on-the-fly.
                StingTools.Core.Plumbing.RealTimePipeSizer.Register(application);

                // MG-1 generalised: when a STING seed element changes type, restamp its
                // "followsType" instance values (product code, gas, fire rating, ...) from
                // the new type's declaration — never over a value a user typed.
                // Registered enabled — it reacts only to a type change on a family
                // instance and returns at once unless the family is a STING seed.
                StingTools.Core.Symbols.SeedTypeSwapUpdater.Register(application);

                // WS I13: register the sustainability stale marker (IUpdater) — starts
                // disabled; the dashboard enables it after the first run so later
                // envelope/fixture edits flag the result as out of date.
                StingTools.Core.Sustainability.SustainStaleUpdater.Register(application);

                // Subscribe DocumentChanged → drain LiveClashUpdater.DirtyQueue
                // by raising LiveClashHandler.Event. Without this, edits queue
                // forever and the live + scheduled clash paths never run after
                // the first scheduler tick (the scheduler's dirty gate reads
                // ClashSession.LastDirtyAtUtc, which is only advanced inside
                // RefreshElement/RemoveElement on the live path).
                LiveClashWireup.Subscribe(application);

                // Plugin update check — CheckAsync previously had zero callers, so the
                // update notification described in CLAUDE.md never happened. Fired
                // fire-and-forget so a slow or unreachable server never delays startup;
                // the result is logged and surfaced by the status bar on next refresh.
                try
                {
                    string updateUrl = StingOfflineConfig.IsOnline
                        ? "https://api.planscape.build" : null;
                    if (!string.IsNullOrEmpty(updateUrl))
                    {
                        _ = System.Threading.Tasks.Task.Run(async () =>
                        {
                            try
                            {
                                var info = await PluginUpdateChecker.CheckAsync(updateUrl);
                                if (info != null)
                                    StingLog.Info($"Plugin update available: {info.Version} (channel {info.Channel}).");
                            }
                            catch (Exception uEx) { StingLog.Warn($"Plugin update check: {uEx.Message}"); }
                        });
                    }
                }
                catch (Exception upEx) { StingLog.Warn($"Plugin update check scheduling: {upEx.Message}"); }

                // Eager-init the GeometrySyncHandler ExternalEvent so it is
                // created on the Revit API thread at startup, not lazily inside
                // the DocumentSaved event handler where it would be too late.
                try { var _ = StingTools.Commands.IFC.GeometrySyncHandler.Instance; }
                catch (Exception geoEx) { StingLog.Warn($"GeometrySyncHandler init: {geoEx.Message}"); }

                // CRASH FIX: Eagerly load ParamRegistry at startup instead of lazy-loading
                // on first command. This ensures:
                //   1. JSON parsing errors surface at startup where they're diagnosable
                //   2. Newtonsoft.Json assembly conflicts are caught before any command runs
                //   3. All subsequent commands get pre-loaded data with zero crash risk
                //   4. The data file path is validated once, not on every button click
                try
                {
                    ParamRegistry.EnsureLoaded();
                    StingLog.Info("ParamRegistry pre-loaded at startup successfully");
                }
                catch (Exception ex)
                {
                    StingLog.Error("ParamRegistry pre-load failed (commands will use defaults)", ex);
                }

                // Load user-preferred output directory from project_config.json
                try { OutputLocationHelper.LoadFromConfig(); }
                catch (Exception ex) { StingLog.Warn($"OutputLocationHelper config load: {ex.Message}"); }

                // Load project folder root from project_config.json
                try { ProjectFolderEngine.LoadRootFromConfig(); }
                catch (Exception ex) { StingLog.Warn($"ProjectFolderEngine config load: {ex.Message}"); }

                // Route BcfEngine warnings into StingLog. BcfEngine.cs lives in
                // Planscape.Shared.dll (server-compatible, no Revit dependency),
                // so it can't reference StingLog directly — the hook bridges the
                // two assemblies without creating a namespace dependency.
                Planscape.Shared.BCF.BcfEngine.Warn = msg => StingLog.Warn(msg);

                // CRASH FIX: Subscribe to DocumentClosing to clear stale static caches.
                // ElementId-based caches and Definition caches become invalid when a
                // document closes. Using them against a new document causes native crashes.
                application.ControlledApplication.DocumentClosing += OnDocumentClosing;
                // MEP-from-DWG P6-2.3: drop the per-import detection cache on ANY model
                // change so a Preview→Convert cache hit always reflects the current model.
                application.ControlledApplication.DocumentChanged += OnDocumentChangedMepCache;
                // BUG-05: Also clear param cache on document open to prevent cross-document
                // cache collisions when switching between documents.
                application.ControlledApplication.DocumentOpened += OnDocumentOpened;
                // FIX-15: Removed duplicate DocumentOpened subscription (was ENH-06)

                // FIX-06: Invalidate auto-tagger cache when switching between open documents
                application.ViewActivated += OnViewActivated;

                // R-02: Retry deferred auto-tag elements after sync-to-central
                application.ControlledApplication.DocumentSynchronizedWithCentral += OnDocumentSynchronizedWithCentral;
                // TAGACC-17: Reload Latest refreshes counters too — retry deferred elements then.
                application.ControlledApplication.DocumentReloadedLatest += OnDocumentReloadedLatest;

                // INT-03: Auto-sync to Planscape server after every successful STC.
                // Separate handler from OnDocumentSynchronizedWithCentral so the
                // deferred auto-tag retry stays isolated from the server sync concern.
                application.ControlledApplication.DocumentSynchronizedWithCentral += OnPlanscapeSyncAfterSTC;

                // AUTO-SYNC: Queue lightweight compliance sync on document save
                application.ControlledApplication.DocumentSaved += OnDocumentSaved;

                // Phase 184c — migrate the LiveProfileSync disk snapshot on
                // File > Save As so cross-session profile-drift detection
                // keeps working in the copied project. The Saving event
                // captures the (old, new) path pair before the .rvt moves;
                // the SavedAs event copies the snapshot once the save
                // succeeds.
                application.ControlledApplication.DocumentSavingAs += OnDocumentSavingAs;
                application.ControlledApplication.DocumentSavedAs += OnDocumentSavedAs;

                // S03b / Phase 91 — Start the Planscape sync scheduler if the plugin has
                // already authenticated with the server (persisted from a previous session).
                // Runs on a 5-min timer in-process: on each tick PluginSyncTickBridge builds
                // a payload from the active document and enqueues it for drain. Safe no-op
                // if not configured — in that case PlanscapeConnectCommand will lazy-start
                // the scheduler after LoginAsync succeeds.
                try
                {
                    // Always wire the tick bridge so whichever path starts the scheduler
                    // (OnStartup persisted creds, PlanscapeConnect, or SyncToPlanscapeServer
                    // lazy-start) gets the OnTick callback marshalled to the Revit thread.
                    StingTools.BIMManager.PluginSyncTickBridge.EnsureWired();

                    var serverUrl = PlanscapeServerClient.Instance?.ServerUrl;
                    var authToken = PlanscapeServerClient.Instance?.AuthToken;
                    if (!string.IsNullOrEmpty(serverUrl) && !string.IsNullOrEmpty(authToken))
                    {
                        if (SyncScheduler.Instance == null)
                        {
                            SyncScheduler.Start(serverUrl, authToken);
                            StingLog.Info($"SyncScheduler started against {serverUrl} (5-min tick, offline queue enabled)");
                        }

                        // INT-07 — keep the dock-panel sync chip in step with each sync attempt.
                        if (SyncScheduler.Instance != null)
                        {
                            SyncScheduler.Instance.OnSyncComplete += result =>
                            {
                                var panel = StingDockPanel.LastInstance;
                                if (panel == null) return;
                                panel.RefreshSyncIndicator();
                                var state = result.Success
                                    ? UI.StingDockPanel.SyncState.Synced
                                    : UI.StingDockPanel.SyncState.Error;
                                panel.UpdateSyncStatus(state, result.ErrorMessage);

                                // INT-10 — pull server issues on every successful background sync
                                // so locally-created mobile issues appear in the plugin's sidecar.
                                if (result.Success)
                                {
                                    try
                                    {
                                        var doc = _lastActiveDoc;
                                        if (doc != null)
                                            _ = BIMManager.PlanscapeServerClient.Instance.PullServerIssuesAsync(doc);
                                    }
                                    catch (Exception pullEx) { StingLog.Warn($"INT-10 PullServerIssues: {pullEx.Message}"); }
                                }
                            };
                        }
                    }
                    else
                    {
                        StingLog.Info("SyncScheduler not started — no server URL / auth token yet; PlanscapeConnect will start it after login");
                    }
                }
                catch (Exception syncEx) { StingLog.Warn($"SyncScheduler start failed: {syncEx.Message}"); }

                // MCP v2 — create the dedicated read-back job bridge ExternalEvent
                // BEFORE the server starts serving, so no request can hit a null event.
                // ExternalEvent.Create requires this API context (the MCP ThreadPool
                // thread cannot create it), hence startup registration.
                try { StingTools.Mcp.McpJobBridge.Initialise(); }
                catch (Exception mcpEx) { StingLog.Error("McpJobBridge.Initialise", mcpEx); }

                StingMcpServer.StartIfConfigured();
                StingLog.Info("STING Tools dockable panel loaded successfully");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("STING Tools",
                    "Failed to initialise STING Tools:\n" + ex.Message);
                StingLog.Error("Startup failed", ex);
                return Result.Failed;
            }
        }

        /// <summary>
        /// Point the <c>planscape://</c> scheme at the StingLink.exe helper
        /// shipped beside this DLL.
        ///
        /// Re-checked on every startup rather than once: the plugin folder moves
        /// between deployments, and a protocol registered against a path that no
        /// longer exists fails in a way Windows reports as a broken app rather
        /// than a missing one. <see cref="PlanscapeProtocol.EnsureRegistered"/>
        /// is a no-op when the command is already correct, so the common case
        /// costs one registry read.
        ///
        /// HKEY_CURRENT_USER only — writing a machine-wide handler unattended
        /// from a plugin's startup is not something to do without being asked.
        /// </summary>
        private static void RegisterPlanscapeProtocol()
        {
            try
            {
                string dir = Path.GetDirectoryName(AssemblyPath);
                if (string.IsNullOrEmpty(dir)) return;
                string helper = Path.Combine(dir, PlanscapeProtocol.HelperExeName);

                if (PlanscapeProtocol.EnsureRegistered(helper, out string detail))
                    StingLog.Info($"planscape:// protocol registered → {detail}");
                else
                    StingLog.Info($"planscape:// protocol not registered: {detail}");
            }
            catch (Exception ex)
            {
                StingLog.Warn($"planscape:// registration: {ex.Message}");
            }
        }

        /// <summary>File name of the document-sync tray app, shipped beside this DLL.</summary>
        internal const string CompanionExeName = "Planscape.Companion.exe";

        /// <summary>
        /// Start the Planscape Companion if it is installed beside this plugin and
        /// is not already running. Document sync has to work while Revit is
        /// closed, so the Companion runs on its own; this is only the convenience
        /// that gets it going for a user whose first act of the day is opening
        /// Revit.
        ///
        /// <para><b>"Installed" means present in the plugin's own output
        /// directory</b> — the same place <c>StingLink.exe</c> lives, put there by
        /// the <c>CopyPlanscapeCompanion</c> MSBuild target. If it is absent that
        /// is a packaging problem, and it is logged as one rather than worked
        /// around by hunting for a copy somewhere else on disk: launching an
        /// unknown build from a stale dev path is worse than not launching.</para>
        ///
        /// <para>Fire-and-forget on a background thread. The "is it running"
        /// probe is a pipe connect with a short timeout, and Revit's startup path
        /// must not wait on it — startup is already the most contended moment in
        /// the session.</para>
        /// </summary>
        private static void LaunchCompanionIfInstalled()
        {
            try
            {
                string dir = Path.GetDirectoryName(AssemblyPath);
                if (string.IsNullOrEmpty(dir)) return;
                string exe = Path.Combine(dir, CompanionExeName);

                if (!File.Exists(exe))
                {
                    StingLog.Info(
                        $"Planscape Companion not installed ({exe}); document sync will not run. "
                        + "This is a packaging issue if sync is expected — the build copies it next to the plugin.");
                    return;
                }

                System.Threading.Tasks.Task.Run(async () =>
                {
                    try
                    {
                        // Ask the Companion itself rather than scanning the process
                        // list: a process by that name might be another user's
                        // session, and what actually matters is whether THIS user's
                        // pipe answers.
                        if (await Planscape.Companion.CompanionIpcClient.IsRunningAsync())
                        {
                            StingLog.Info("Planscape Companion already running.");
                            return;
                        }

                        var psi = new System.Diagnostics.ProcessStartInfo(exe)
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            WorkingDirectory = dir,
                        };
                        using var started = System.Diagnostics.Process.Start(psi);
                        StingLog.Info($"Planscape Companion started (pid {started?.Id}).");
                    }
                    catch (Exception ex)
                    {
                        // Never fatal. Sync not running is a degraded state, not a
                        // reason to fail Revit startup.
                        StingLog.Warn($"Planscape Companion launch: {ex.Message}");
                    }
                });
            }
            catch (Exception ex)
            {
                StingLog.Warn($"Planscape Companion launch: {ex.Message}");
            }
        }

        /// <summary>
        /// CRASH FIX: Clear all static caches that hold ElementId or Definition references.
        /// These become invalid when a document closes and cause native crashes if used
        /// against a different document.
        /// </summary>
        // MEP-from-DWG P6-2.3 — invalidate the per-import detection cache on any model change.
        private static void OnDocumentChangedMepCache(object sender,
            Autodesk.Revit.DB.Events.DocumentChangedEventArgs e)
        {
            try { Core.Cad.Mep.MepDetectionEngine.InvalidateCache(e.GetDocument()); }
            catch { /* never let cache housekeeping disturb the edit */ }
        }

        private static void OnDocumentClosing(object sender,
            Autodesk.Revit.DB.Events.DocumentClosingEventArgs e)
        {
            try
            {
                // GAP-FIX: Auto-save warning baseline on document close
                if (TagConfig.AutoSaveWarningBaseline)
                {
                    try
                    {
                        var doc = e.Document;
                        if (doc != null && !doc.IsFamilyDocument && !doc.IsLinked)
                        {
                            WarningsEngine.SaveBaseline(doc);
                            StingLog.Info("DocumentClosing: auto-saved warning baseline");
                        }
                    }
                    catch (Exception wex) { StingLog.Warn($"Auto-save warning baseline: {wex.Message}"); }
                }

                ParameterHelpers.ClearParamCache();
                ParameterHelpers.InvalidateSessionCaches();
                ComplianceScan.InvalidateCache();
                Temp.FormulaEngine.InvalidateFormulaCache();
                UI.StingCommandHandler.ClearStaticState();
                // Phase 167: Drop the per-doc ProjectSetup cache so reopens re-detect.
                try { ProjectFolderEngine.InvalidateSetupCache(e.Document?.PathName); }
                catch (Exception cEx) { StingLog.Warn($"Setup cache invalidate: {cEx.Message}"); }
                // Phase 187c: drop HVAC per-document caches so they don't outlive
                // the source document (block-load top-level, climate, MEP sizing).
                try { Commands.Hvac.HvacBlockLoadCommand.InvalidateTopLevelCache(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"HVAC top-level cache invalidate: {cEx.Message}"); }
                try { Core.Climate.ClimateRegistry.Reload(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"Climate cache invalidate: {cEx.Message}"); }
                try { Core.Mep.MepSizingRegistry.Reload(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"MEP sizing cache invalidate: {cEx.Message}"); }
                try { Core.Mep.MepSystemTypeRegistry.Reload(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"MEP system-type cache invalidate: {cEx.Message}"); }
                try { Core.Classification.ClassificationStandard.Reload(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"Classification standard cache invalidate: {cEx.Message}"); }
                try { Core.Hvac.Loads.LoadProfileRegistry.Reload(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"Load profile cache invalidate: {cEx.Message}"); }
                try { Core.Hvac.Loads.LoadAssumptionsRegistry.Reload(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"Load assumptions cache invalidate: {cEx.Message}"); }
                try { Commands.Hvac.HvacGenerateCxChecklistCommand.InvalidateTaskCache(); }
                catch (Exception cEx) { StingLog.Warn($"Cx task cache invalidate: {cEx.Message}"); }
                try { Core.Refrigerant.RefrigerantVendorRegistry.Reload(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"Refrig vendor cache invalidate: {cEx.Message}"); }
                try { Core.Refrigerant.RefrigerantChargeRegistry.Reload(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"Refrig charge cache invalidate: {cEx.Message}"); }
                try { Core.Refrigerant.IduCatalogueRegistry.Reload(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"IDU catalogue invalidate: {cEx.Message}"); }
                try { Core.Refrigerant.RefnetRegistry.Reload(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"REFNET catalogue invalidate: {cEx.Message}"); }
                try { Core.Hvac.Loads.CtfRtsRegistry.Reload(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"CTF RTS cache invalidate: {cEx.Message}"); }
                // Phase 195: drop the per-document sustainability registry caches
                // (schemes / baselines / water / measures / monthly climate).
                try { Core.Sustainability.SustainabilityRegistries.Reload(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"Sustainability cache invalidate: {cEx.Message}"); }
                // WS E1: drop the cached sustainability run + material take-off so a
                // re-open re-walks the model.
                try { Core.Sustainability.SustainabilityEngine.Invalidate(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"Sustainability run cache invalidate: {cEx.Message}"); }
                // MEP-from-DWG: drop the per-document fixture-map cache so a re-open
                // re-reads the corporate baseline + project _BIM_COORD override.
                try { Core.Cad.Mep.MepFixtureMap.Invalidate(); }
                catch (Exception cEx) { StingLog.Warn($"MEP fixture-map invalidate: {cEx.Message}"); }
                try { Core.Cad.Mep.MepDetectionEngine.InvalidateCache(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"MEP detection cache invalidate: {cEx.Message}"); }
                try { Core.Cad.Mep.MepRunRulesRegistry.Invalidate(); }
                catch (Exception cEx) { StingLog.Warn($"MEP run-rules invalidate: {cEx.Message}"); }
                // PBR Material Hub: drop per-document PBR state cache.
                try { UI.MaterialHubPanel.DropDocumentCache(e.Document); }
                catch (Exception cEx) { StingLog.Warn($"PBR state cache drop: {cEx.Message}"); }
                // Phase 78: Save dropped element IDs to sidecar before clearing queue
                StingAutoTagger.SaveDroppedElementsSidecar(e.Document);
                // R-02: Clear deferred elements on document close
                StingAutoTagger.ClearDeferredQueue();
                // PERF-CRIT: Clear stale marker room index cache
                StingStaleMarker.ClearRoomIndexCache();
                // GAP-STP-02: Clear cached tag types on document close
                Tags.TagPlacementEngine.ClearTagTypeCache();
                // ME-HIGH-01: Clear per-document workset ID cache to prevent stale workset IDs
                // from the closed document being applied to subsequently opened documents.
                Model.ModelWorksetAssigner.ClearCache();
                // TAG-SORT-LEVEL-01: Clear cached level elevations to prevent stale data
                Tags.BatchTagCommand.ClearLevelElevationCache();
                // C-6 / D-3: cascade through Drawing-Type subsystem caches so
                // a stale ElementId from this document never resolves to an
                // element in the next.
                try { Drawing.DrawingTypeRegistry.Reload(e.Document); }
                catch (Exception ex) { StingLog.Warn($"DocumentClosing DrawingTypeRegistry.Reload: {ex.Message}"); }
                // DTW-190: the pack and match-line registries cache per document
                // too and were never dropped on close.
                try { Drawing.ViewStylePackRegistry.Reload(e.Document); }
                catch (Exception ex) { StingLog.Warn($"DocumentClosing ViewStylePackRegistry.Reload: {ex.Message}"); }
                try { Drawing.MatchLineConfigRegistry.Reload(e.Document); }
                catch (Exception ex) { StingLog.Warn($"DocumentClosing MatchLineConfigRegistry.Reload: {ex.Message}"); }
                // Phase 183 — drop the LiveProfileSync snapshot + staged
                // diff for this document so the next session starts clean.
                try { Drawing.LiveProfileSync.InvalidateCache(e.Document); }
                catch (Exception ex) { StingLog.Warn($"DocumentClosing LiveProfileSync.InvalidateCache: {ex.Message}"); }
                // Phase 192 (A2) — drop the per-document tag-scheme registry +
                // ProjectInformation cache so the next document re-reads its own
                // _BIM_COORD/tag_schemes.json overlay.
                try { TagSchemeRegistry.InvalidateCache(e.Document); }
                catch (Exception ex) { StingLog.Warn($"DocumentClosing TagSchemeRegistry.InvalidateCache: {ex.Message}"); }
                // Phase 192 (B1/B2) — drop the per-document LOD matrix + Owner
                // standards pack caches so the next document re-reads its overlays.
                try { Validation.LodMatrixRegistry.InvalidateCache(e.Document); }
                catch (Exception ex) { StingLog.Warn($"DocumentClosing LodMatrixRegistry.InvalidateCache: {ex.Message}"); }
                try { Validation.OwnerStandardsRegistry.InvalidateCache(e.Document); }
                catch (Exception ex) { StingLog.Warn($"DocumentClosing OwnerStandardsRegistry.InvalidateCache: {ex.Message}"); }
                // P1.2 — drop the BOQ per-link takeoff cache so the next document
                // (or a reopen with changed links) re-walks links rather than
                // serving stale rows.
                try { StingTools.BOQ.BOQCostManager.InvalidateLinkCache(); }
                catch (Exception ex) { StingLog.Warn($"DocumentClosing BOQCostManager.InvalidateLinkCache: {ex.Message}"); }
                // Phase 2D — drop the per-document incremental host take-off cache
                // + dirty set so a reopen rebuilds fully (the dirty set can't be
                // trusted across a close).
                try { StingTools.BOQ.BOQCostManager.ClearHostIncremental(e.Document); }
                catch (Exception ex) { StingLog.Warn($"DocumentClosing BOQCostManager.ClearHostIncremental: {ex.Message}"); }
                StingLog.Info("DocumentClosing: cleared parameter, compliance, formula, selection, deferred, workset, level, drawing-type, tag-scheme, and BOQ link caches");
            }
            catch (Exception ex)
            {
                StingLog.Warn($"DocumentClosing cleanup: {ex.Message}");
            }
        }

        /// <summary>R-02: Retry deferred auto-tag elements after sync-to-central completes.
        /// Elements skipped during auto-tagging due to workset ownership are retried here.</summary>
        private static void OnDocumentSynchronizedWithCentral(object sender,
            Autodesk.Revit.DB.Events.DocumentSynchronizedWithCentralEventArgs e)
        {
            RetryAfterCentralRefresh(e.Document, "sync-to-central");
            // ED-03 (DSCH-27): workset ownership is current after a sync; record who
            // checked out or released a workset since the last sync in team activity.
            WorksetChangeNotifier.CheckWorksetChanges(e.Document);
        }

        /// <summary>
        /// TAGACC-17: Reload Latest also brings in other users' SEQ counters and tags, so it
        /// retries deferred elements and repairs duplicates exactly as a sync does. Before
        /// this, an element deferred because another user held the SEQ counter waited for
        /// this user's own next sync even after they had reloaded.
        /// </summary>
        private static void OnDocumentReloadedLatest(object sender,
            Autodesk.Revit.DB.Events.DocumentReloadedLatestEventArgs e)
            => RetryAfterCentralRefresh(e.Document, "reload latest");

        private static void RetryAfterCentralRefresh(Document doc, string trigger)
        {
            try
            {
                var deferredIds = StingAutoTagger.DrainDeferredQueue();

                if (doc == null || !doc.IsValidObject) return;

                // TAGACC-2: SEQ numbers are allocated from the local model, so two users who
                // tag before syncing can hand out the same number. After a sync both sets
                // are in the model: rebuild the index (the auto-tagger's cached counters are
                // stale too) and find every element holding a tag an older element holds.
                StingAutoTagger.InvalidateContext();
                // TAGACC-13: the sync relinquished the SEQ counter; forget the cached answer
                // so the index build below borrows it afresh (and sees others' numbers).
                StingTools.Core.Storage.StingSeqLockStore.Invalidate(doc);
                var (tagIndex, seqCounters) = TagConfig.BuildTagIndexAndCounters(doc);
                var duplicateIds = TagConfig.DuplicateHoldersFor(tagIndex);
                if (duplicateIds.Count > 0)
                {
                    if (StingAutoTagger.IsEnabled)
                    {
                        // Auto-tagging is on, so the user has asked for tags to be kept
                        // right automatically: re-sequence the newer holders now. Elements
                        // owned by someone else are skipped and stay reported.
                        var queued = new HashSet<long>(deferredIds.Select(x => x.Value));
                        foreach (long dupId in duplicateIds)
                            if (queued.Add(dupId)) deferredIds.Add(new ElementId(dupId));
                        StingLog.Warn($"After sync: {duplicateIds.Count} element(s) held a tag another element also holds — re-sequencing the newer ones.");
                    }
                    else
                    {
                        StingLog.Warn($"After sync: {duplicateIds.Count} element(s) hold a tag another element also holds.");
                        try
                        {
                            TaskDialog.Show("STING — duplicate tags after sync",
                                $"{duplicateIds.Count} element(s) now hold a tag that another element also holds. "
                                + "This happens when two people tag before syncing, or when elements are copied.\n\n"
                                + "Run Batch Tag (any mode) or Fix Duplicates: the newer element of each pair is "
                                + "given a new sequence number and the older keeps its tag.");
                        }
                        catch (Exception dlgEx) { StingLog.Warn($"Duplicate-after-sync dialog: {dlgEx.Message}"); }
                    }
                }
                if (deferredIds.Count == 0) return;

                var known = new HashSet<string>(TagConfig.DiscMap.Keys);
                var popCtx = TokenAutoPopulator.PopulationContext.Build(doc);
                var formulas = TagPipelineHelper.LoadFormulas();
                var gridLines = TagPipelineHelper.LoadGridLines(doc);
                var stats = new TaggingStats();
                int processed = 0;

                using (var tx = new Transaction(doc, "STING AutoTag deferred retry"))
                {
                    tx.Start();
                    foreach (var id in deferredIds)
                    {
                        try
                        {
                            Element el = doc.GetElement(id);
                            if (el == null || !el.IsValidObject) continue;
                            string cat = ParameterHelpers.GetCategoryName(el);
                            if (!known.Contains(cat)) continue;
                            if (!TagPipelineHelper.IsEditableInWorksharing(doc, el)) continue;

                            bool ok = TagPipelineHelper.RunFullPipeline(
                                doc, el, popCtx, tagIndex, seqCounters,
                                formulas, gridLines,
                                overwrite: false,
                                skipComplete: true,
                                collisionMode: TagCollisionMode.AutoIncrement,
                                stats: stats);
                            if (ok) processed++;
                        }
                        catch (Exception elEx) { StingLog.Warn($"AutoTagger deferred retry element {id.Value}: {elEx.Message}"); }
                    }
                    tx.Commit();
                }

                if (processed > 0)
                {
                    try { TagConfig.SaveSeqSidecar(doc, seqCounters); } catch (Exception ex) { StingLog.Warn($"Deferred retry SEQ sidecar: {ex.Message}"); }
                    ComplianceScan.InvalidateCache();
                    StingAutoTagger.InvalidateContext();
                }

                StingLog.Info($"AutoTagger deferred retry: processed {processed}/{deferredIds.Count} elements after {trigger}");
            }
            catch (Exception ex)
            {
                StingLog.Warn($"Deferred retry after {trigger}: {ex.Message}");
            }
        }

        // GAP 1-B (INT-02) — debounce state for OnPlanscapeSyncAfterSTC.
        // STC can fire multiple times in quick succession (user hitting
        // Sync-to-Central twice, or worksharing-initiated re-syncs); we
        // throttle to at most one full payload every DebounceSeconds per
        // document path. The _pendingSyncDoc field tracks the document
        // whose sync is being held so a subsequent same-doc STC during
        // the window is a no-op, but a different doc's STC still fires.
        private static readonly object _planscapeSyncLock = new object();
        private static Document _pendingSyncDoc;
        private static DateTime _lastPlanscapeSync = DateTime.MinValue;
        private const int PlanscapeSyncDebounceSeconds = 60;

        /// <summary>INT-03: After a successful STC, trigger a Planscape server sync.
        /// Exits silently if the plugin isn't authenticated; otherwise delegates to the
        /// existing PlatformSyncCommand.SyncToPlanscapeServer() path which collects tags,
        /// builds the payload, and hands off to Planscape.PluginSync.SyncScheduler
        /// (queueing for retry on network failure).</summary>
        private static void OnPlanscapeSyncAfterSTC(object sender,
            Autodesk.Revit.DB.Events.DocumentSynchronizedWithCentralEventArgs e)
        {
            try
            {
                var client = PlanscapeServerClient.Instance;
                if (client == null || !client.IsConnected) return; // silent — not authenticated

                Document doc = e.Document;
                if (doc == null || !doc.IsValidObject || doc.IsFamilyDocument) return;

                // GAP 1-B — 60s debounce. Multiple STCs in the same window collapse
                // into a single sync. Doc-scoped so swapping documents still syncs.
                lock (_planscapeSyncLock)
                {
                    var sincePrev = DateTime.UtcNow - _lastPlanscapeSync;
                    bool sameDocPending = _pendingSyncDoc != null
                        && _pendingSyncDoc.IsValidObject
                        && string.Equals(_pendingSyncDoc.PathName, doc.PathName, StringComparison.OrdinalIgnoreCase);
                    if (sameDocPending && sincePrev.TotalSeconds < PlanscapeSyncDebounceSeconds)
                    {
                        StingLog.Info($"Planscape STC sync debounced ({sincePrev.TotalSeconds:F0}s < {PlanscapeSyncDebounceSeconds}s) for {doc.Title}");
                        return;
                    }
                }

                StingLog.Info("Planscape: auto-sync triggered by STC");

                // Push dirty element geometry accumulated since the last save to the
                // federated-model endpoint. Routed through GeometrySyncHandler — the
                // real, working sync path also used by DocumentSaved. It raises an
                // ExternalEvent, so the STC callback returns immediately and never
                // blocks the worksharing path.
                try
                {
                    if (!StingTools.Core.Clash.LiveClashUpdater.GeometrySyncQueue.IsEmpty)
                        StingTools.Commands.IFC.GeometrySyncHandler.RaiseIfConnected();
                }
                catch (Exception geoEx) { StingLog.Warn($"STC geometry sync trigger: {geoEx.Message}"); }

                // UIApplication fallback chain:
                //   1. StingCommandHandler.CurrentApp (set during any prior command)
                //   2. Construct from the document's Application (available in event args)
                UIApplication uiApp = UI.StingCommandHandler.CurrentApp;
                if (uiApp == null)
                {
                    var revitApp = doc.Application;
                    if (revitApp != null) uiApp = new UIApplication(revitApp);
                }
                if (uiApp == null) { StingLog.Warn("Planscape STC auto-sync: no UIApplication available"); return; }

                PlatformSyncCommand.SyncToPlanscapeServer(uiApp);
            }
            catch (Exception ex)
            {
                StingLog.Warn($"OnPlanscapeSyncAfterSTC: {ex.Message}");
            }
        }

        // Force-show guard: ensures every STING dockable panel is surfaced
        // exactly once per Revit session, even when Revit ignored
        // VisibleByDefault (typically because the previous session's
        // UIState.dat had it hidden and the cached state survived).
        private static bool _mainPaneForceShown;

        /// <summary>Helper for the OnDocumentOpened force-show pass. Safe to call
        /// for a pane that doesn't exist or is already shown — logs and returns.</summary>
        private static void ForceShowPane(UIApplication uiApp, DockablePaneId paneId, string label)
        {
            try
            {
                var pane = uiApp.GetDockablePane(paneId);
                if (pane == null) { StingLog.Info($"ForceShowPane {label}: pane not registered"); return; }
                if (pane.IsShown())
                {
                    StingLog.Info($"ForceShowPane {label}: already visible — left alone");
                    return;
                }
                pane.Show();
                StingLog.Info($"ForceShowPane {label}: pane was hidden — forced visible");
            }
            catch (Exception ex)
            {
                StingLog.Warn($"ForceShowPane {label}: {ex.Message}");
            }
        }

        /// <summary>BUG-05: Clear param cache on document open to prevent cross-document collisions.</summary>
        /// <summary>WS I13 — cheap sustainability-readiness pre-warn on document open.
        /// Loads the saved setup + a couple of collectors (no full engine run) and logs
        /// / surfaces a warning when location or use is unset.</summary>
        private static void PreWarnSustainabilityReadiness(Autodesk.Revit.DB.Document doc)
        {
            if (doc == null) return;
            var setup = Core.Sustainability.SustainProjectSetup.Load(
                StingPaths.Meta(doc, "_BIM_COORD", "sustainability"), out _);

            bool locationSet = !string.IsNullOrWhiteSpace(setup.ClimateSiteId)
                            || !string.IsNullOrWhiteSpace(setup.ClimateZone);
            try { locationSet = locationSet || !string.IsNullOrWhiteSpace(Core.Climate.ClimateRegistry.ActiveSite(doc)?.Id); }
            catch { }
            bool fixtures = false;
            try
            {
                fixtures = new Autodesk.Revit.DB.FilteredElementCollector(doc)
                    .OfCategory(Autodesk.Revit.DB.BuiltInCategory.OST_PlumbingFixtures)
                    .WhereElementIsNotElementType().Any();
            }
            catch { }

            var rd = Core.Sustainability.SustainReadiness.Evaluate(
                locationSet, setup.UseExplicit, setup.TotalOccupancy > 0, fixtures);
            string line = Core.Sustainability.SustainReadiness.StatusLine(rd);
            if (!rd.Ready)
            {
                StingLog.Info($"Sustainability readiness on open: {line}");
                try { StingTools.UI.Sustainability.StingSustainabilityPanel.Instance?.UpdateStatus(line); } catch { }
            }
        }

        private static void OnDocumentOpened(object sender,
            Autodesk.Revit.DB.Events.DocumentOpenedEventArgs e)
        {
            try
            {
                // Revit raises DocumentOpened for every LINKED model too. TagConfig is one static
                // for the process, so each link reloaded it with its own project config (last one
                // wins), and the folder bootstrap / climate stamp ran against the link (KUT deep
                // review PERF-1: a host with six building links tagged with a link's config).
                if (e.Document == null || e.Document.IsLinked)
                {
                    if (e.Document != null) StingLog.Info($"DocumentOpened: skipped linked model '{e.Document.Title}'");
                    return;
                }

                Temp.FormulaEngine.ClearCache();
                ParameterHelpers.ClearParamCache();
                StingAutoTagger.InvalidateContext();
                ComplianceScan.InvalidateCache();

                // MUST run before anything can touch the project root: resolving a path
                // creates <projDir>/<CODE> as a side effect, which would make the greenfield
                // probe below always answer "no" and leave the CdeFirst layout unreachable.
                try { ProjectFolderEngine.CaptureGreenfieldState(e.Document); }
                catch (Exception gx) { StingLog.Warn($"CaptureGreenfieldState: {gx.Message}"); }

                // WS I13 — pre-warn on open when the sustainability inputs are unset,
                // so a mis-set project is flagged before the dashboard is opened.
                // Cheap: setup load + a few collectors, no full engine run.
                try { PreWarnSustainabilityReadiness(e.Document); }
                catch (Exception sx) { StingLog.Warn($"Sustain readiness pre-warn: {sx.Message}"); }

                // Force-show every STING dock panel on first document open per
                // Revit session. RegisterDockablePane + VisibleByDefault is meant
                // to handle this, but Revit silently honours the cached
                // UIState.dat visibility in some upgrade scenarios — panes end
                // up registered-but-hidden with no on-screen affordance. Show()
                // can only be called when a document is open, so we defer it
                // from OnStartup to here.
                if (!_mainPaneForceShown)
                {
                    try
                    {
                        var uiApp = new UIApplication(e.Document.Application);
                        ForceShowPane(uiApp, StingTools.UI.StingDockPanelProvider.PaneId, "Main");
                        ForceShowPane(uiApp, StingTools.UI.StingElectricalPanelProvider.PaneId, "Electrical");
                        ForceShowPane(uiApp, StingTools.UI.StingHvacPanelProvider.PaneId, "HVAC");
                        ForceShowPane(uiApp, StingTools.UI.Plumbing.StingPlumbingPanelProvider.PaneId, "Plumbing");
                    }
                    catch (Exception showEx) { StingLog.Warn($"Panel force-show: {showEx.Message}"); }
                }

                // FIX-C01: Reset selection scope to view-only on document switch
                // Prevents stale project-wide scope from carrying over between projects
                Select.SelectionScopeHelper.SetScope(false);

                // Restore the per-document Planscape project link into the
                // in-memory CurrentProjectId so the invite path + background
                // sync target the project this model is linked to (and so a
                // stale link from a previously-active model doesn't leak across
                // project switches). No-op when the model isn't linked.
                try { StingTools.BIMManager.PlanscapeProjectLink.RestoreInto(e.Document); }
                catch (Exception linkEx) { StingLog.Warn($"Planscape link restore: {linkEx.Message}"); }

                // Standards: sync ProjectStandardsManager from this document.
                // The manager persists to %APPDATA% (per-user, not per-project)
                // so without a per-project hint, opening a different .rvt keeps
                // the previous region's electrical / fire / structural bindings
                // active. Read order: PROJECT_REGION param → sidecar JSON next
                // to the .rvt → leave singleton unchanged.
                try
                {
                    // KUT-8 — attach the engine wire BEFORE ApplyRegionalPreset fires, or
                    // the StandardsChanged raised below reaches nobody and the engines keep
                    // the previous document's region. Attach() is idempotent and seeds once.
                    StingTools.Core.EngineRegionSync.Attach();

                    var pi = e.Document?.ProjectInformation;
                    string projectRegion = pi?.LookupParameter(ParamRegistry.PROJECT_REGION)?.AsString();
                    string source = "PROJECT_REGION";
                    if (string.IsNullOrWhiteSpace(projectRegion))
                    {
                        projectRegion = ProjectRegionSidecar.Read(e.Document);
                        source = "sting_region.json";
                    }
                    if (!string.IsNullOrWhiteSpace(projectRegion))
                    {
                        var mgr = StingTools.Standards.ProjectStandardsManager.Instance;
                        if (!string.Equals(mgr.Region, projectRegion, StringComparison.OrdinalIgnoreCase))
                        {
                            mgr.ApplyRegionalPreset(projectRegion);
                            StingLog.Info($"Standards: synced active region → {projectRegion} (from {source})");
                        }
                        else
                        {
                            // Already on the right region, so ApplyRegionalPreset raises
                            // nothing — but on the first document of a session the engines
                            // have never been pushed. An unchanged setting is not the same
                            // as a propagated one.
                            StingTools.Core.EngineRegionSync.SyncNow("document-open (region unchanged)");
                        }
                    }
                }
                catch (Exception regEx) { StingLog.Warn($"Standards region sync skipped: {regEx.Message}"); }

                // Phase 187b — HVAC climate auto-stamp. Resolves the active site
                // once on document open (PRJ_CLIMATE_SITE_ID → address fuzzy
                // match → fallback) and stamps both the id and human-readable
                // label back onto ProjectInformation. Subsequent commands read
                // the stamp directly without re-fuzzing the address.
                try
                {
                    var pi = e.Document?.ProjectInformation;
                    if (pi != null)
                    {
                        string already = pi.LookupParameter("PRJ_CLIMATE_SITE_ID")?.AsString();
                        if (string.IsNullOrWhiteSpace(already))
                        {
                            var site = StingTools.Core.Climate.ClimateRegistry.ActiveSite(e.Document);
                            if (site != null && !string.Equals(site.Id, "fallback", StringComparison.OrdinalIgnoreCase))
                            {
                                using (var tx = new Transaction(e.Document, "STING — Stamp climate site"))
                                {
                                    if (tx.Start() == TransactionStatus.Started)
                                    {
                                        ParameterHelpers.SetString(pi, "PRJ_CLIMATE_SITE_ID",
                                            site.Id, overwrite: true);
                                        ParameterHelpers.SetString(pi, "PRJ_CLIMATE_SITE_LABEL_TXT",
                                            site.Label, overwrite: true);
                                        tx.Commit();
                                        StingLog.Info($"HVAC climate site auto-stamped: {site.Id} ({site.Label})");
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception climEx) { StingLog.Warn($"Climate auto-stamp skipped: {climEx.Message}"); }

                // C4 / G1.3: Reload TagConfig on document open — prefer project-adjacent config
                // to prevent config bleed between projects
                try
                {
                    // First: the project's own config — beside the .rvt, else the project
                    // overlay (_BIM_COORD/project_config.json, where an owner pack deploys it).
                    var located = TagConfig.LocateProjectConfig(e.Document);
                    string configPath = located.Path;
                    if (configPath != null)
                        StingLog.Info($"TagConfig: project_config.json from {located.Source}: {configPath}");
                    // Fallback: look in plugin data directory
                    if (configPath == null)
                        configPath = FindDataFile("project_config.json");

                    if (configPath != null)
                        TagConfig.LoadFromFile(configPath);
                    else
                        TagConfig.LoadDefaults();
                }
                catch (Exception cfgEx)
                {
                    StingLog.Warn($"DocumentOpened TagConfig reload: {cfgEx.Message}");
                    TagConfig.LoadDefaults();
                }

                Temp.FormulaEngine.InvalidateFormulaCache();
                StingLog.Info("DocumentOpened: cleared formula, param, auto-tagger, compliance caches; reloaded TagConfig");

                // Name the content libraries in search order, and shout if a
                // higher-priority one shadows the deployed baseline. Nothing said
                // either of these before 2026-09-21, and a stale shared library
                // silently won every family lookup for six weeks.
                try
                {
                    var roots = StingTools.Core.Content.ContentRoots.Resolve(e.Document);
                    var info = StingTools.Core.Content.ContentRootReport.Describe(
                        roots, StingTools.Tags.TagFamilyConfig.LegacyTagDirectory());
                    StingTools.Core.Content.ContentRootReport.LogRoots(info);
                }
                catch (Exception crEx) { StingLog.Warn($"Content root report: {crEx.Message}"); }

                // FUT-19: Pre-warm ONLY non-Revit-API caches (file I/O) on background thread.
                // PERF-CRIT: Revit API is NOT thread-safe — ComplianceScan.Scan() and
                // LoadGridLines() use FilteredElementCollector which MUST run on the UI thread.
                // Previously this caused native Revit instability and slowdowns.
                try
                {
                    System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            // Pre-load formulas from CSV — pure file I/O, safe on background thread
                            TagPipelineHelper.LoadFormulas();
                            StingLog.Info("FUT-19: Background pre-warming completed (formulas only — Revit API deferred)");
                        }
                        catch (Exception prEx) { StingLog.Warn($"FUT-19 pre-warm: {prEx.Message}"); }
                    });
                }
                catch (Exception pwEx) { StingLog.Warn($"FUT-19 pre-warm launch: {pwEx.Message}"); }

                // GAP 1-C (INT-01) — Lazy-start SyncScheduler on document open.
                // OnStartup only succeeds if credentials were in memory before any
                // document was loaded. When the user connects AFTER plugin start and
                // THEN opens the project document, OnStartup's check already missed.
                // This hook retries: if the client is authenticated, the project is
                // linked (planscape_connection.json present with a projectId), and
                // the scheduler is still idle, start it now.
                try
                {
                    if (Planscape.PluginSync.SyncScheduler.Instance == null)
                    {
                        var pClient = PlanscapeServerClient.Instance;
                        bool connected = pClient != null && pClient.IsConnected
                            && !string.IsNullOrEmpty(pClient.ServerUrl)
                            && !string.IsNullOrEmpty(pClient.AuthToken);
                        if (connected)
                        {
                            string docPath = e.Document?.PathName;
                            string projectDir = !string.IsNullOrEmpty(docPath)
                                ? System.IO.Path.GetDirectoryName(docPath)
                                : null;
                            string cfgPath = null;
                            if (!string.IsNullOrEmpty(projectDir))
                            {
                                // Preferred: _bim_manager/planscape_connection.json
                                string bimDir = ProjectFolderEngine.GetMetaPath(e.Document, "STING_BIM_MANAGER");
                                cfgPath = System.IO.Path.Combine(bimDir, "planscape_connection.json");
                                if (!System.IO.File.Exists(cfgPath)) cfgPath = null;
                            }
                            bool hasProjectLink = false;
                            if (cfgPath != null)
                            {
                                try
                                {
                                    var jc = Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(cfgPath));
                                    string pid = jc["projectId"]?.Value<string>();
                                    hasProjectLink = !string.IsNullOrWhiteSpace(pid)
                                        && Guid.TryParse(pid, out var _g) && _g != Guid.Empty;
                                }
                                catch (Exception cfgReadEx) { StingLog.Warn($"GAP 1-C cfg read: {cfgReadEx.Message}"); }
                            }
                            if (hasProjectLink)
                            {
                                Planscape.PluginSync.SyncScheduler.Start(pClient.ServerUrl, pClient.AuthToken);
                                StingTools.BIMManager.PluginSyncTickBridge.EnsureWired();
                                StingLog.Info($"GAP 1-C: SyncScheduler lazy-started on DocumentOpened against {pClient.ServerUrl}");
                                try
                                {
                                    if (Planscape.PluginSync.SyncScheduler.Instance != null)
                                    {
                                        Planscape.PluginSync.SyncScheduler.Instance.OnSyncComplete += result =>
                                        {
                                            var panel = StingTools.UI.StingDockPanel.LastInstance;
                                            if (panel == null) return;
                                            panel.RefreshSyncIndicator();
                                            var state = result.Success
                                                ? StingTools.UI.StingDockPanel.SyncState.Synced
                                                : StingTools.UI.StingDockPanel.SyncState.Error;
                                            panel.UpdateSyncStatus(state, result.ErrorMessage);
                                        };
                                    }
                                }
                                catch (Exception icEx) { StingLog.Warn($"GAP 1-C OnSyncComplete wire: {icEx.Message}"); }
                            }
                        }
                    }
                }
                catch (Exception lzEx) { StingLog.Warn($"GAP 1-C SyncScheduler lazy-start: {lzEx.Message}"); }

                // FIX-B10: Restore auto-tagger state from persisted config
                try
                {
                    if (TagConfig.AutoTaggerEnabled.HasValue)
                    {
                        bool want = TagConfig.AutoTaggerEnabled.Value;
                        if (want != StingAutoTagger.IsEnabled) StingAutoTagger.Toggle();
                    }
                    if (TagConfig.AutoTaggerVisual.HasValue)
                        StingAutoTagger.SetVisualTagging(TagConfig.AutoTaggerVisual.Value);
                    if (TagConfig.AutoTaggerStaleMarker.HasValue)
                        // G-47: pass the document so the ISO token parameters (SHARED, so
                        // per-document ElementIds) can be watched for staleness.
                        StingStaleMarker.SetEnabled(TagConfig.AutoTaggerStaleMarker.Value, e.Document);
                    // GAP-AT-03: Restore discipline filter from project config
                    StingAutoTagger.RestoreDisciplineFilter();
                }
                catch (Exception atEx)
                {
                    StingLog.Warn($"AutoTagger state restore: {atEx.Message}");
                }

                // TAG-DEFERRED-OVERFLOW-01: Restore previously-dropped auto-tag elements
                // from sidecar so a session that overflowed the deferred queue does not
                // permanently lose those elements. The sidecar is rotated to .consumed
                // after a successful load so we never replay it twice.
                try
                {
                    int restored = StingAutoTagger.LoadDroppedElementsSidecar(e.Document);
                    if (restored > 0)
                        StingLog.Info($"DocumentOpened: re-queued {restored} previously-dropped auto-tag elements; will drain on next sync-to-central.");
                }
                catch (Exception drEx) { StingLog.Warn($"DocumentOpened deferred sidecar load: {drEx.Message}"); }

                // AL-07: Queue the configured auto-run workflow. Enqueued through the
                // WorkflowScheduler pending-preset queue, which the block below drains
                // onto the ExternalEvent — so the preset actually executes rather than
                // only being logged as "run it manually".
                try
                {
                    string autoWorkflow = TagConfig.AutoRunWorkflowOnOpen;
                    if (!string.IsNullOrEmpty(autoWorkflow))
                    {
                        WorkflowScheduler.EnqueuePreset(autoWorkflow);
                        StingLog.Info($"OnDocumentOpened: AUTO_RUN_WORKFLOW_ON_OPEN queued preset '{autoWorkflow}'.");
                    }
                }
                catch (Exception arwEx)
                {
                    StingLog.Warn($"AUTO_RUN_WORKFLOW_ON_OPEN check failed: {arwEx.Message}");
                }

                // Phase 184 — Gap 9 IfcDropWatcher auto-start block removed.
                // The Document-open hot path was deactivated alongside the
                // _activeIfcDropWatcher field. Commands that need a drop-folder
                // watcher should instantiate StingBridge.IFC.IfcDropWatcher
                // directly and manage its lifetime themselves.

                // Phase 188 (Tier 2) — auto-populate the HVAC panel if it is open.
                // Cheap no-op when the panel hasn't been shown yet (Instance is null).
                try
                {
                    StingTools.UI.StingHvacPanel.Instance?.RefreshFromDoc(e.Document);
                }
                catch (Exception hvEx) { StingLog.Warn($"HVAC panel auto-refresh: {hvEx.Message}"); }

                // Phase 77: Consume any pending workflow presets from WorkflowScheduler triggers
                // (document-open, compliance-fall, SLA-violation, warning-threshold triggers)
                try
                {
                    // WF-01: load the project's trigger definitions first. LoadFromConfig
                    // previously had no caller, so _triggers was always empty and every
                    // trigger check below iterated nothing.
                    try
                    {
                        string cfg = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(e.Document.PathName) ?? "", "project_config.json");
                        WorkflowScheduler.LoadFromConfig(cfg);
                    }
                    catch (Exception tEx) { StingLog.Warn($"WorkflowScheduler.LoadFromConfig: {tEx.Message}"); }

                    // DSCH-40: queued presets (these, AUTO_RUN_WORKFLOW_ON_OPEN above, and
                    // compliance-fall / warning-threshold triggers mid-session) are drained on
                    // Idling by WorkflowTriggerDrainJob. This block used to dequeue one preset
                    // and set a parameter without raising the command, so it never ran.
                    WorkflowScheduler.CheckDocumentOpenTriggers(e.Document);
                }
                catch (Exception wsEx)
                {
                    StingLog.Warn($"WorkflowScheduler document-open execution: {wsEx.Message}");
                }

                // PERF-CRIT: Morning briefing DEFERRED to Idling event.
                // Previously ran ComplianceScan.Scan() (iterates ALL elements), GetWarnings(),
                // CheckSLAViolations (disk I/O), ComplianceTrendTracker (disk I/O), and showed
                // a BLOCKING TaskDialog — all inside the DocumentOpened event handler.
                // This blocked the Revit UI thread for 5-30+ seconds on large models, making
                // even native Revit buttons unresponsive.
                //
                // Now deferred to Revit's Idling event which fires after the UI is fully ready.
                // The briefing runs ONCE on first idle after document open, then unsubscribes.
                try
                {
                    _pendingBriefingDoc = e.Document;
                    // Idling event fires repeatedly when Revit is idle — we use a flag to run once
                    if (!_briefingSubscribed)
                    {
                        _briefingSubscribed = true;
                        // We can't subscribe to Idling from ControlledApplication — use static flag
                        // and check in StingCommandHandler's first Execute() call instead
                        _briefingPending = true;
                        StingLog.Info("Morning briefing deferred to first idle/command");
                    }
                }
                catch (Exception mbEx)
                {
                    StingLog.Warn($"Morning briefing defer: {mbEx.Message}");
                }

                // Template engine v1.1 (S11/S15): extract default templates,
                // workflows, and manifest on first open per project.
                //
                // KNOWN RESIDUAL (see ROADMAP IM-1): this runs before any consolidation,
                // so on a project whose customised templates still sit in a legacy folder,
                // extraction puts stock templates in the destination first. A later
                // Folders_Consolidate then hits the collision guard, renames the user's
                // customised copies aside, and the registry keeps loading the stock ones.
                // Nothing is lost on disk, but the customisation stops taking effect.
                // Not fixed here to keep this PR to its agreed scope.
                try
                {
                    Planscape.Docs.Templates.EmbeddedTemplates.ExtractIfMissing(e.Document);

                    // The discipline vocabulary, before anything asks for a discipline.
                    // Without this the built-in defaults answer every question until
                    // someone happens to open the Disciplines dialog, so a project
                    // override would appear to work only after a command nobody knew
                    // to run.
                    try
                    {
                        StingTools.Commands.Drawing.SheetDisciplineLoader.Load(
                            e.Document, out _, out _);
                    }
                    catch (Exception exDisc)
                    {
                        StingLog.Warn($"SheetDisciplines load on open: {exDisc.Message}");
                    }
                }
                catch (Exception tEx)
                {
                    StingLog.Warn($"DocumentOpened template extraction: {tEx.Message}");
                }

                // BOQ 5D Phase 1 (slice a) — unify the two legacy schedule stores
                // (Cost Manager boq_schedule.json + BCC schedule_4d.json) into the
                // single canonical <project>/_BIM_COORD/schedule.json. Idempotent:
                // writes only when schedule.json is absent AND a legacy store exists.
                try
                {
                    Core.Schedule.ScheduleStore.EnsureMigrated(e.Document);
                }
                catch (Exception schEx)
                {
                    StingLog.Warn($"DocumentOpened schedule migration: {schEx.Message}");
                }

                // Pack 0 — project-scoped offline config override. File is at
                // <project>/_BIM_COORD/sting_config.json. Missing file keeps defaults.
                try
                {
                    string bimDir = BIMManager.BIMManagerEngine.GetBIMManagerDir(e.Document);
                    StingOfflineConfig.LoadFromProject(bimDir);
                    UI.StingDockPanel.UpdateOfflineStatus(StingOfflineConfig.IsOffline, StingOfflineConfig.Source);
                }
                catch (Exception ocEx)
                {
                    StingLog.Warn($"DocumentOpened offline-config reload: {ocEx.Message}");
                }

                // Phase 165 (NEW-02 / Clash wiring) — lazy-start the ClashScheduler
                // when a project is opened. Pulls the cadence from the project's
                // default_clash_matrix.json (SchedulerIntervalMinutes) and falls
                // back to 60 minutes. Idempotent: re-opens hit Instance.Stop()
                // first so we don't stack timers across documents.
                try
                {
                    if (TagConfig.AutoStartClashScheduler && e.Document != null && !e.Document.IsFamilyDocument)
                    {
                        UIApplication uiAppForClash = UI.StingCommandHandler.CurrentApp;
                        if (uiAppForClash == null)
                        {
                            var revitApp = e.Document.Application;
                            if (revitApp != null) uiAppForClash = new UIApplication(revitApp);
                        }
                        if (uiAppForClash != null)
                        {
                            try { Clash.ClashScheduler.Instance.Stop(); } catch { /* first-run no-op */ }
                            Clash.ClashScheduler.Instance.Start(uiAppForClash, intervalMinutes: 0);
                            StingLog.Info("ClashScheduler started for active document");
                        }
                    }
                }
                catch (Exception csEx) { StingLog.Warn($"DocumentOpened ClashScheduler start: {csEx.Message}"); }

                // Phase 167 + folder consolidation: auto-bootstrap a default
                // ProjectSetup so every subsystem writes into ONE project root,
                // then silently sweep any legacy sibling folders (_BIM_COORD,
                // _bim_manager, STING_BIM_MANAGER, STING_Exports, STING_Project,
                // .bimmanager, *_Briefcase_*, STING_BOQ_RateHeatMap,
                // STING_WORKFLOW_LOG.json) into the unified container.
                try
                {
                    if (e.Document != null && !e.Document.IsFamilyDocument && !string.IsNullOrEmpty(e.Document.PathName))
                    {
                        var setup = ProjectFolderEngine.LoadOrBootstrapSetup(e.Document);
                        if (setup != null)
                        {
                            string root = setup.ResolveRootPath(e.Document.PathName);
                            StingLog.Info($"DocumentOpened: project setup ready — root={root}, mode={setup.Mode}");

                            // DETECT ONLY — never move a user's files on document open.
                            //
                            // This used to call MigrateFromLegacy() unprompted on every
                            // open, relocating project data the user had not asked to
                            // relocate, deleting the drained source folders, and leaving
                            // no record of what went where. Consolidation is now opt-in
                            // and at-most-once: the user runs Folders_Consolidate, which
                            // previews the move, asks, and writes a breadcrumb.
                            try
                            {
                                if (!ProjectFolderEngine.HasConsolidated(e.Document))
                                {
                                    var scan = ProjectFolderEngine.ScanLegacy(e.Document);
                                    int pending = scan?.Items?.Sum(i => i.FileCount) ?? 0;
                                    if (pending > 0)
                                    {
                                        StingLog.Info(
                                            $"DocumentOpened: {pending} file(s) in legacy STING folders. " +
                                            "Run the Folders_Consolidate command to review and consolidate them. " +
                                            "Nothing has been moved.");
                                    }
                                }
                            }
                            catch (Exception mEx) { StingLog.Warn($"DocumentOpened legacy scan: {mEx.Message}"); }

                            // BIM-CDE-FOLDER-01: materialise the CDE folders so exports
                            // never race a missing directory. Idempotent — existing
                            // folders are skipped and the call returns 0.
                            if (TagConfig.AutoCreateCdeFolders)
                            {
                                try
                                {
                                    int createdFolders = ProjectFolderEngine.CreateFolderStructure(e.Document);
                                    if (createdFolders > 0)
                                        StingLog.Info($"DocumentOpened: created {createdFolders} CDE folders (AUTO_CREATE_CDE_FOLDERS).");
                                }
                                catch (Exception fcEx) { StingLog.Warn($"DocumentOpened CDE folder creation: {fcEx.Message}"); }
                            }

                            // Stamp the resolved root onto ProjectInformation (ES) so it
                            // survives a later project-number rename. Best-effort, guarded,
                            // and a no-op once stamped — follows the HVAC climate-stamp
                            // pattern of writing to ProjectInformation from DocumentOpened.
                            try { Core.Storage.StingProjectRootSchema.EnsureStamped(e.Document); }
                            catch (Exception rsEx) { StingLog.Warn($"DocumentOpened root stamp: {rsEx.Message}"); }
                        }
                    }
                }
                catch (Exception cfEx) { StingLog.Warn($"DocumentOpened CDE folder bootstrap: {cfEx.Message}"); }

                // Pack 8 — drip-feed a compliance refresh through the Idling
                // scheduler so the dashboard is live within a second of open.
                try { StingIdlingScheduler.Enqueue(new ComplianceRefreshJob()); }
                catch (Exception schEx) { StingLog.Warn($"DocumentOpened Idling enqueue: {schEx.Message}"); }

                // TAG-STALE-WARN-01: After the compliance refresh populates the cache,
                // promote any pre-existing stale elements that exceed the threshold into
                // a BIM issue so coordinators see the work outstanding from a previous
                // session immediately on open. The job is single-shot and dedupes against
                // any existing OPEN stale issue, so re-opening a model is a no-op.
                try
                {
                    if (TagConfig.StaleWarningThreshold > 0)
                        StingIdlingScheduler.Enqueue(new StaleWarningPromotionJob());
                }
                catch (Exception swEx) { StingLog.Warn($"DocumentOpened stale-warning enqueue: {swEx.Message}"); }
            }
            catch (Exception ex)
            {
                StingLog.Warn($"DocumentOpened cleanup: {ex.Message}");
            }
        }

        // PERF-CRIT: Deferred morning briefing state — runs on first command after document open

        /// <summary>PERF-CRIT: Run the morning briefing on demand (called from StingCommandHandler
        /// on first command execution after document open, NOT from DocumentOpened event).
        /// This prevents blocking the Revit UI thread during document load.</summary>
        internal static void RunDeferredMorningBriefing(Document doc)
        {
            if (!_briefingPending) return;
            _briefingPending = false;

            if (doc == null || !doc.IsValidObject) return;

            try
            {
                var briefing = new System.Text.StringBuilder();
                bool hasAlerts = false;

                // 1. Compliance scan (now runs on demand, not during document open)
                var comp = ComplianceScan.Scan(doc);
                if (comp != null)
                {
                    try { ComplianceTrendTracker.RecordSnapshot(doc, comp); }
                    catch (Exception ex) { StingLog.Warn($"Trend snapshot: {ex.Message}"); }

                    string trendDir = "unknown"; double trendDelta = 0;
                    try { (trendDir, trendDelta) = ComplianceTrendTracker.GetTrend(doc); }
                    catch (Exception ex) { StingLog.Warn($"Trend read: {ex.Message}"); }

                    briefing.AppendLine($"Tag Compliance: {comp.CompliancePercent:F0}% ({comp.RAGStatus})" +
                        (trendDir != "unknown" && trendDir != "insufficient data" ?
                        $"  [{trendDir} {trendDelta:+0.0;-0.0}% over 7 days]" : ""));
                    briefing.AppendLine($"  Tagged: {comp.TaggedComplete}/{comp.TotalElements}  |  " +
                        $"Untagged: {comp.Untagged}  |  Stale: {comp.StaleCount}");
                    if (comp.PlaceholderCount > 0)
                        briefing.AppendLine($"  Placeholders (GEN/XX/ZZ): {comp.PlaceholderCount}");
                    if (comp.StaleCount > 0) hasAlerts = true;
                    if (comp.CompliancePercent < 60) hasAlerts = true;
                    if (trendDir == "declining") hasAlerts = true;
                }

                // 2. Warnings — lightweight count only (no full classification)
                try
                {
                    int warnCount = doc.GetWarnings()?.Count ?? 0;
                    briefing.AppendLine($"\nModel Warnings: {warnCount}");
                    if (warnCount > 100) { briefing.AppendLine("  (HIGH warning count — run Warnings Auto-Fix)"); hasAlerts = true; }
                    WorkflowScheduler.CheckWarningThresholdTriggers(doc, warnCount);
                }
                catch (Exception wEx) { StingLog.Warn($"Morning briefing warnings: {wEx.Message}"); }

                // 3. SLA violations (disk I/O — acceptable here since we're not in event handler)
                try
                {
                    var overdue = BIMManager.BIMManagerEngine.CheckSLAViolations(doc);
                    if (overdue.Count > 0)
                    {
                        hasAlerts = true;
                        int critCount = overdue.Count(o => o.priority == "CRITICAL");
                        int highCount = overdue.Count(o => o.priority == "HIGH");
                        briefing.AppendLine($"\nOverdue Issues: {overdue.Count}");
                        if (critCount > 0) briefing.AppendLine($"  CRITICAL: {critCount} (SLA: 4 hrs)");
                        if (highCount > 0) briefing.AppendLine($"  HIGH: {highCount} (SLA: 24 hrs)");
                        briefing.AppendLine($"  Most overdue: {overdue[0].issueId} ({overdue[0].hoursOverdue:F0}h)");
                    }
                }
                catch (Exception slaEx) { StingLog.Warn($"Morning briefing SLA: {slaEx.Message}"); }

                // Healthcare Pack HC-07 — surface healthcare facility-type and run
                // a quick gated healthcare validator sweep. Hits the cache built
                // by RunAllHealthcareValidators so the cost is bounded.
                bool isHealthcareProject = false;
                int healthcareErrors = 0, healthcareWarnings = 0;
                try
                {
                    var p = doc.ProjectInformation?.LookupParameter("PRJ_ORG_HEALTH_FACILITY_TYPE_TXT");
                    string facType = "";
                    if (p != null && p.HasValue && p.StorageType == StorageType.String)
                        facType = (p.AsString() ?? "").Trim();
                    if (!string.IsNullOrEmpty(facType))
                    {
                        isHealthcareProject = true;
                        var hcResults = Core.Validation.Healthcare.RunAllHealthcareValidators.Validate(doc);
                        healthcareErrors   = hcResults.Count(r => r.Severity == Core.Validation.ValidationSeverity.Error);
                        healthcareWarnings = hcResults.Count(r => r.Severity == Core.Validation.ValidationSeverity.Warning);
                        briefing.AppendLine($"Healthcare ({facType}): {hcResults.Count} findings — {healthcareErrors} errors, {healthcareWarnings} warnings");
                        if (healthcareErrors > 0) hasAlerts = true;
                    }
                }
                catch (Exception hcEx) { StingLog.Warn($"Morning briefing healthcare: {hcEx.Message}"); }

                // 4. Show briefing only if alerts — now safe to show TaskDialog (not in event handler)
                if (hasAlerts)
                {
                    briefing.AppendLine("\n────────────────────────────────────");
                    briefing.AppendLine("Open BIM Coordination Center for full details.");
                    var dlg = new TaskDialog("STING Morning Briefing");
                    dlg.MainInstruction = "Model Status Summary";
                    dlg.MainContent = briefing.ToString();
                    dlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,
                        "Run Morning Health Check workflow", "Auto-fix stale elements, warnings, and validate tags");
                    if (isHealthcareProject)
                        dlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink2,
                            "Run Healthcare Commissioning workflow", "Healthcare validators + Room Data Sheets + COBie export");
                    dlg.CommonButtons = TaskDialogCommonButtons.Close;
                    var dlgResult = dlg.Show();

                    if (dlgResult == TaskDialogResult.CommandLink1)
                    {
                        UI.StingCommandHandler.SetExtraParam("WorkflowPresetName", "MorningHealthCheck");
                        StingLog.Info("Morning briefing: user requested MorningHealthCheck workflow");
                    }
                    else if (dlgResult == TaskDialogResult.CommandLink2 && isHealthcareProject)
                    {
                        UI.StingCommandHandler.SetExtraParam("WorkflowPresetName", "HealthcareCommissioning");
                        StingLog.Info("Morning briefing: user requested HealthcareCommissioning workflow");
                    }
                }
                else
                {
                    StingLog.Info($"Morning briefing: model healthy — {comp?.CompliancePercent:F0}% compliance, no alerts");
                }
            }
            catch (Exception ex)
            {
                StingLog.Warn($"Deferred morning briefing: {ex.Message}");
            }
        }

        /// <summary>
        /// FIX-06: Invalidate auto-tagger cache when switching between documents.
        /// ViewActivated fires when user switches active view or document — clear cached
        /// context so the auto-tagger picks up the correct document's data.
        /// </summary>
        private static Document _lastActiveDoc;
        private static void OnViewActivated(object sender,
            Autodesk.Revit.UI.Events.ViewActivatedEventArgs e)
        {
            try
            {
                Autodesk.Revit.DB.View view = e.CurrentActiveView;
                Document currentDoc = view?.Document;
                // Cache doc path (API thread) for the modeless panel — no off-thread API access.
                try { StingTools.UI.StingCommandHandler.SetDocPath(currentDoc?.PathName); } catch { }
                if (currentDoc != null && currentDoc != _lastActiveDoc)
                {
                    StingAutoTagger.InvalidateContext();
                    ComplianceScan.InvalidateCache();
                    // GAP-05: Clear parameter lookup cache on document switch to prevent
                    // stale Definition objects from a different document being reused
                    ParameterHelpers.ClearParamCache();
                    StingLog.Info("ViewActivated: document switch detected — caches invalidated");
                }

                if (view != null) UpdateScaleTabInfo(view);
                if (view != null && currentDoc != null) MaybeAutoApplyScaleSize(currentDoc, view);

                // E4: repopulate the Tokens & Depth panel from this view's saved config so
                // each view remembers its own tag style. Marshal to the panel's UI thread.
                if (view != null && currentDoc != null)
                {
                    try
                    {
                        var cfg = StingTools.Tags.TokenDepthViewStore.Get(currentDoc, view.UniqueId);
                        var panel = StingTools.UI.StingDockPanel.LastInstance;
                        if (cfg != null && panel != null)
                            panel.Dispatcher.BeginInvoke(new System.Action(() =>
                            { try { panel.ApplyTokenDepthConfig(cfg); } catch { } }));
                    }
                    catch (Exception exE4) { StingLog.Warn($"E4 view-config recall: {exE4.Message}"); }
                }
            }
            catch (Exception ex)
            {
                StingLog.Warn($"ViewActivated handler: {ex.Message}");
            }
        }

        /// <summary>
        /// Push the active view's scale, resolved tier, and offset to the
        /// three Scale-tab info labels. Safe to call from any thread — marshals
        /// onto the Dispatcher and tolerates a closed / detached panel.
        /// </summary>
        private static void UpdateScaleTabInfo(Autodesk.Revit.DB.View view)
        {
            try
            {
                var panel = UI.StingDockPanel.LastInstance;
                if (panel == null || !panel.IsLoaded) return;
                ScaleTiers.Tier tier = ScaleTiers.ForView(view);
                int scale = view.Scale > 0 ? view.Scale : 100;
                double offsetFt = (tier.OffsetMm / 304.8) * scale;
                double cappedFt = System.Math.Min(offsetFt, ScaleTiers.OffsetCapFt);

                string scaleTxt  = $"Scale: 1:{scale}";
                string tierTxt   = $"Tier: {tier.Label}  (size {tier.TextSizeMm}mm)";
                string offsetTxt = $"Offset: {tier.OffsetMm:F1} mm ({cappedFt:F2} ft)";

                panel.Dispatcher.BeginInvoke(new System.Action(() =>
                {
                    try { panel.UpdateScaleInfoLabels(scaleTxt, tierTxt, offsetTxt); }
                    catch (Exception ex) { StingLog.Warn($"UpdateScaleTabInfo dispatch: {ex.Message}"); }
                }));
            }
            catch (Exception ex)
            {
                StingLog.Warn($"UpdateScaleTabInfo: {ex.Message}");
            }
        }

        /// <summary>
        /// When <c>TAG_SCALE_TIER_AUTO_BOOL</c> is set on Project Information,
        /// auto-apply <see cref="Tags.SetScaleAwareTagSizeCommand"/> to the
        /// activated view. Defaults to Instance mode so the switch is
        /// side-effect free across views. Suppresses the task dialog.
        /// </summary>
        private static void MaybeAutoApplyScaleSize(Document doc, Autodesk.Revit.DB.View view)
        {
            try
            {
                Element projInfo = doc.ProjectInformation;
                if (projInfo == null) return;
                Parameter flag = projInfo.LookupParameter(ParamRegistry.TAG_SCALE_TIER_AUTO);
                if (flag == null || flag.StorageType != StorageType.Integer) return;
                if (flag.AsInteger() == 0) return;

                ScaleTiers.Tier tier = ScaleTiers.ForView(view);
                if (!ParamRegistry.TagStyleSizes.Contains(tier.TextSizeMm)) return;

                var result = Tags.SetScaleAwareTagSizeCommand.ApplyToView(
                    doc, view, tier.TextSizeMm, "Auto");
                int total = result.InstanceSwitches + result.TypeMatrixFlips;
                if (total > 0)
                    StingLog.Info($"AutoScaleTagSize on view activation: view='{view.Name}' " +
                                  $"changed={total} (instances={result.InstanceSwitches}, " +
                                  $"typeFlips={result.TypeMatrixFlips})");
            }
            catch (Exception ex)
            {
                StingLog.Warn($"MaybeAutoApplyScaleSize: {ex.Message}");
            }
        }

        // ── Auto-Sync on DocumentSaved ─────────────────────────────
        private static volatile bool _isSyncing;

        /// <summary>
        /// AUTO-SYNC: Collect a lightweight compliance summary when the user saves
        /// and hand it to the Planscape OfflineQueue — the SyncScheduler drains the
        /// queue on its own timer. HTTP calls must NEVER happen inside Revit event
        /// handlers (S03c/d: replaced the old _pendingSyncDoc / _pendingSyncTime
        /// dead-code fields with a proper enqueue).
        /// </summary>
        // Phase 184c — capture (old path → new path) on Save As so the
        // LiveProfileSync snapshot can be migrated alongside the .rvt.
        // Keyed by Document identity so concurrent Save As of multiple
        // open projects doesn't cross-pollute.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, (string OldPath, string NewPath)>
            _savingAsPaths = new System.Collections.Concurrent.ConcurrentDictionary<int, (string, string)>();

        private static void OnDocumentSavingAs(object sender,
            Autodesk.Revit.DB.Events.DocumentSavingAsEventArgs e)
        {
            try
            {
                var doc = e.Document;
                if (doc == null) return;
                var oldPath = doc.PathName;
                var newPath = e.PathName;
                if (string.IsNullOrEmpty(newPath)) return;
                if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) return;
                _savingAsPaths[doc.GetHashCode()] = (oldPath, newPath);
            }
            catch (Exception ex) { StingLog.Warn($"OnDocumentSavingAs: {ex.Message}"); }
        }

        private static void OnDocumentSavedAs(object sender,
            Autodesk.Revit.DB.Events.DocumentSavedAsEventArgs e)
        {
            try
            {
                var doc = e.Document;
                if (doc == null) return;
                if (!_savingAsPaths.TryRemove(doc.GetHashCode(), out var paths)) return;
                if (string.IsNullOrEmpty(paths.OldPath) || string.IsNullOrEmpty(paths.NewPath)) return;
                // Save-As fires for FAMILY documents too. The snapshot migration resolves
                // through the path-only StingPaths overloads, which cannot see
                // IsFamilyDocument and used to mint a project folder beside the .rfa —
                // the content-library leak. The resolver now refuses family paths; this
                // is the belt-and-braces guard at the site that has the Document.
                if (doc.IsFamilyDocument) return;
                MigrateLiveProfileSyncSnapshot(paths.OldPath, paths.NewPath);

                // Save As moves the .rvt, so the STING project root resolves somewhere new.
                // The per-document root / greenfield / folder-stats caches are keyed by the OLD
                // path, and CoordStores memoises which canonical stores it has already merged —
                // leaving both in place means every subsequent write (issues, register,
                // transmittals, exports) lands in the ORIGINAL project's tree.
                try
                {
                    ProjectFolderEngine.InvalidateSetupCache(paths.OldPath);
                    ProjectFolderEngine.InvalidateSetupCache(paths.NewPath);
                    CoordStores.ResetMergeState();
                    StingLog.Info($"OnDocumentSavedAs: reset project-root and store caches ({paths.OldPath} → {paths.NewPath})");
                }
                catch (Exception pathEx) { StingLog.Warn($"OnDocumentSavedAs path cache reset: {pathEx.Message}"); }

                // A-3 — Invalidate material caches keyed by old path so a
                // Save As doesn't leave stale name + usage indexes behind.
                try
                {
                    StingTools.UI.MaterialNameCache.InvalidateAll();
                    StingTools.UI.MaterialUsageIndex.InvalidateAll();
                    StingTools.UI.MaterialOverrideRegistry.Reload(doc);
                }
                catch (Exception cacheEx) { StingLog.Warn($"OnDocumentSavedAs cache invalidate: {cacheEx.Message}"); }
            }
            catch (Exception ex) { StingLog.Warn($"OnDocumentSavedAs: {ex.Message}"); }
        }

        private static void MigrateLiveProfileSyncSnapshot(string oldRvt, string newRvt)
        {
            try
            {
                const string FileName = ".sting_live_profile_sync.json";
                if (string.IsNullOrEmpty(oldRvt) || string.IsNullOrEmpty(newRvt)) return;
                var oldFile = StingPaths.MetaFileFrom(oldRvt, "_BIM_COORD", FileName);
                if (string.IsNullOrEmpty(oldFile) || !System.IO.File.Exists(oldFile)) return;
                var newCoord = StingPaths.MetaFrom(newRvt, "_BIM_COORD");
                if (string.IsNullOrEmpty(newCoord)) return;
                if (!System.IO.Directory.Exists(newCoord)) System.IO.Directory.CreateDirectory(newCoord);
                var newFile = System.IO.Path.Combine(newCoord, FileName);
                if (System.IO.File.Exists(newFile)) return; // don't clobber an existing snapshot
                System.IO.File.Copy(oldFile, newFile, overwrite: false);
                StingLog.Info($"LiveProfileSync: migrated snapshot from '{oldFile}' to '{newFile}'");
            }
            catch (Exception ex) { StingLog.Warn($"MigrateLiveProfileSyncSnapshot: {ex.Message}"); }
        }

        private static void OnDocumentSaved(object sender,
            Autodesk.Revit.DB.Events.DocumentSavedEventArgs e)
        {
            if (_isSyncing) return;
            try
            {
                var doc = e.Document;
                if (doc == null || doc.IsFamilyDocument) return;

                StingLog.Info($"DocumentSaved: {doc.Title} — queuing server sync");

                // Save-triggered scheduled exports (opt-in per project). Queued to Idling
                // so the export never runs inside the save event.
                try { StingIdlingScheduler.Enqueue(new StingTools.Docs.ScheduledExportJob(doc)); }
                catch (Exception schEx) { StingLog.Warn($"DocumentSaved scheduled exports: {schEx.Message}"); }

                // Collect lightweight compliance summary (cached scan — fast path)
                int totalElements = 0;
                int taggedCount = 0;
                int staleCount = 0;
                int placeholderCount = 0;
                int warningCount = 0;
                double tagPct = 0;
                double strictPct = 0;
                double containerPct = 0;
                string ragStatus = "RED";
                try
                {
                    var comp = ComplianceScan.Scan(doc);
                    if (comp != null)
                    {
                        totalElements    = comp.TotalElements;
                        taggedCount      = comp.TaggedComplete;
                        staleCount       = comp.StaleCount;
                        placeholderCount = comp.PlaceholderCount;
                        tagPct           = comp.CompliancePercent;
                        ragStatus        = comp.RAGStatus ?? "RED";
                    }
                }
                catch (Exception compEx)
                {
                    StingLog.Warn($"DocumentSaved compliance scan: {compEx.Message}");
                }

                // C3 — also populate TagElements so SyncNow has something to push
                // besides the compliance summary. Capped at 5000 elements to keep
                // the save → queue latency in the sub-second range.
                List<Planscape.Shared.Models.TagElementSync> tagElements = null;
                try { tagElements = CollectTagElements(doc, max: 5000); }
                catch (Exception tagEx) { StingLog.Warn($"DocumentSaved tag collect: {tagEx.Message}"); }

                // Build the sync payload and hand it to the offline queue.
                // If SyncScheduler hasn't been started yet (user isn't logged in),
                // OfflineQueue.Shared is null and we log+skip.
                try
                {
                    var client = PlanscapeServerClient.Instance;

                    // The linked Planscape project id, NOT Guid.Empty. The server
                    // does not resolve the project from auth/tenant scope — it
                    // matches on request.ProjectId and returns 404 when it can't
                    // find one. A 404 is a 4xx, which the offline queue classifies
                    // as a fatal request error and DELETES the payload, so every
                    // save-triggered sync used to be silently discarded.
                    string bimDirSync = BIMManagerEngine.GetBIMManagerDir(doc);
                    Guid syncProjectId = BIMManager.PlatformSyncCommand.LoadPlanscapeProjectId(
                        Path.Combine(bimDirSync, "planscape_connection.json"));
                    // NOTE: skip the enqueue, do NOT return — returning here would
                    // also skip the geometry-delta trigger further down, which is a
                    // separate and working channel.
                    if (syncProjectId == Guid.Empty)
                    {
                        StingLog.Info($"DocumentSaved: {doc.Title} — no Planscape project linked, element sync skipped");
                    }
                    else
                    {
                        var payload = new Planscape.Shared.Models.PluginSyncPayload
                        {
                            ProjectId     = syncProjectId,
                            UserName      = client?.ConnectedUser ?? Environment.UserName ?? "Unknown",
                            RevitVersion  = Assembly.GetAssembly(typeof(Autodesk.Revit.DB.Document))?
                                              .GetName().Version?.ToString() ?? "",
                            PluginVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "",
                            Timestamp     = DateTime.UtcNow,
                            TagElements   = tagElements,
                            Compliance    = new Planscape.Shared.Models.ComplianceSync
                            {
                                TotalElements     = totalElements,
                                TaggedComplete    = taggedCount,
                                StaleCount        = staleCount,
                                PlaceholderCount  = placeholderCount,
                                WarningCount      = warningCount,
                                TagPercent        = tagPct,
                                StrictPercent     = strictPct,
                                ContainerPercent  = containerPct,
                                RagStatus         = ragStatus
                            }
                        };

                        var queue = OfflineQueue.Shared;
                        if (queue != null)
                        {
                            var chunks = BIMManager.PlatformSyncCommand.ChunkForTransport(payload);
                            foreach (var chunk in chunks) queue.Enqueue(chunk);
                            StingLog.Info($"DocumentSaved: {doc.Title} — compliance {tagPct:F1}% " +
                                $"({taggedCount}/{totalElements}) + {tagElements?.Count ?? 0} elements enqueued " +
                                $"in {chunks.Count} payload(s) (queue depth: {queue.Count})");

                            // C3 — drain immediately instead of waiting for the 5-min timer.
                            // Fire-and-forget; the scheduler handles retry on failure.
                            if (SyncScheduler.Instance != null)
                            {
                                _ = Task.Run(async () =>
                                {
                                    try { await SyncScheduler.Instance.SyncNowAsync(); }
                                    catch (Exception dEx) { StingLog.Warn($"DocumentSaved immediate drain: {dEx.Message}"); }
                                });
                            }
                        }
                        else
                        {
                            StingLog.Info($"DocumentSaved: {doc.Title} — SyncScheduler not running, sync skipped");
                        }
                    } // end: project linked
                }
                catch (Exception qEx)
                {
                    StingLog.Warn($"DocumentSaved enqueue: {qEx.Message}");
                }

                // Geometry delta sync — raise GeometrySyncHandler if any elements changed.
                // Must happen AFTER the compliance/tag enqueue so the ExternalEvent fires
                // on the next available Revit API idle slot (never inside this handler).
                try
                {
                    if (!StingTools.Core.Clash.LiveClashUpdater.GeometrySyncQueue.IsEmpty)
                        StingTools.Commands.IFC.GeometrySyncHandler.RaiseIfConnected();
                }
                catch (Exception geoEx)
                {
                    StingLog.Warn($"DocumentSaved geometry sync trigger: {geoEx.Message}");
                }
            }
            catch (Exception ex)
            {
                StingLog.Error($"DocumentSaved handler error: {ex.Message}");
            }
            finally
            {
            }
        }

        /// <summary>
        /// C3 — Collect element records for the sync payload.
        /// <para>
        /// No longer gated on ASS_TAG_1_TXT: an element is eligible for sync
        /// because it exists, not because someone has tagged it. Compliance %
        /// stays truthful because it is computed from tag completeness, not from
        /// row count.
        /// </para>
        /// Caps at <paramref name="max"/> to keep the save path fast, and defers
        /// the whole projection to <see cref="Core.Sync.TagElementSyncMapper"/>
        /// so this path cannot drift from the Sync Now path again.
        /// </summary>
        private static List<Planscape.Shared.Models.TagElementSync> CollectTagElements(
            Autodesk.Revit.DB.Document doc, int max = 5000)
        {
            var results = new List<Planscape.Shared.Models.TagElementSync>();
            if (doc == null) return results;

            var collector = new Autodesk.Revit.DB.FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .WhereElementIsViewIndependent();

            foreach (var el in collector)
            {
                if (results.Count >= max) break;
                results.Add(Core.Sync.TagElementSyncMapper.MapElement(
                    doc, el,
                    hydrateTiers: Core.Sync.TagElementSyncMapper.ShouldHydrateTiers(el)));
            }
            return results;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            StingLog.Info("STING Tools shutting down");

            // Unhook DocumentSaved sync handler
            try { application.ControlledApplication.DocumentSaved -= OnDocumentSaved; }
            catch (Exception ex) { StingLog.Warn($"DocumentSaved unhook: {ex.Message}"); }

            // S03 / Phase 91 — Tear down the sync scheduler and its background timer.
            // Acceptance criterion 2: call SyncScheduler.Stop() if SyncScheduler.Instance != null.
            // StopShared() is the correct static facade (there's no static Stop()); the explicit
            // guard is belt-and-braces since StopShared() is already null-safe internally.
            try
            {
                if (SyncScheduler.Instance != null)
                {
                    SyncScheduler.StopShared();
                    StingLog.Info("SyncScheduler stopped (Phase 91)");
                }
            }
            catch (Exception ex) { StingLog.Warn($"SyncScheduler stop: {ex.Message}"); }

            // Phase 184 — _activeIfcDropWatcher Dispose removed alongside the
            // Gap 9 auto-start block. The IfcDropWatcher class itself remains
            // available in Commands/IFC/StingBridgeStubs.cs.
            StingPluginHooks.ClearAll();
            StingAutoTagger.Unregister();
            StingCostStaleMarker.Unregister();
            try { StingStaleMarker.Unregister(); } catch { }
            try { StingTools.BOQ.StingCostDirtyMarker.Unregister(); } catch { }
            try { Core.Hvac.Loads.HvacEnvelopeStaleUpdater.Unregister(); } catch { }
            try { Core.Sustainability.SustainStaleUpdater.Unregister(); } catch { }
            StingTag7NarrativeUpdater.Unregister();
            try { Core.Sync.LiveSyncUpdater.Unregister(); } catch { }
            StingTools.Core.Plumbing.RealTimePipeSizer.Unregister();
            StingTools.Core.Symbols.SeedTypeSwapUpdater.Unregister();
            try { StingTools.Core.Routing.CableManifestUpdater.Unregister(); } catch { }

            // Phase 175 — unregister the SLD sync updater.
            try
            {
                if (_sldUpdaterId != null)
                    Autodesk.Revit.DB.UpdaterRegistry.UnregisterUpdater(_sldUpdaterId);
            }
            catch (Exception ex) { StingLog.Warn($"SLDSyncUpdater unregister: {ex.Message}"); }

            // Clash rec-2: Unregister the live clash IUpdater. Safe against re-entry
            // and no-op if never registered.
            try
            {
                Autodesk.Revit.DB.UpdaterRegistry.UnregisterUpdater(
                    StingTools.Core.Clash.LiveClashUpdater.UpdaterGuid);
                StingLog.Info("LiveClashUpdater unregistered");
            }
            catch (Exception ex) { StingLog.Warn($"LiveClashUpdater unregister: {ex.Message}"); }

            UI.ThemeManager.ClearTarget(); // H-02: Prevent memory leak from static WPF reference
            try { Planscape.Docs.Workflow.AuditLog.Shutdown(); }
            catch (Exception ex) { StingLog.Warn($"AuditLog shutdown: {ex.Message}"); }
            StingMcpServer.Stop();
            // DSCH-27: with PERF_TRACKING_ENABLED the tracker collected timings that
            // nothing ever showed. Write the session report to the log before closing it.
            if (PerformanceTracker.Enabled)
            {
                try { StingLog.Info(PerformanceTracker.GetReport()); }
                catch (Exception ex) { StingLog.Warn($"PerformanceTracker report: {ex.Message}"); }
            }
            StingLog.Shutdown();
            return Result.Succeeded;
        }

        // ── Assembly Pre-Flight Check ────────────────────────────────

        /// <summary>
        /// Logs the assembly environment at startup for crash diagnostics.
        /// Detects known conflict patterns (version mismatches for key assemblies)
        /// that have been observed to cause native Revit crashes.
        /// </summary>
        private static void LogAssemblyEnvironment()
        {
            try
            {
                var stingAsm = Assembly.GetExecutingAssembly().GetName();
                StingLog.Info($"STING Tools v{stingAsm.Version} loaded from {AssemblyPath}");

                // Check for assemblies we depend on that may conflict with other addins
                var criticalAssemblies = new[] {
                    "Newtonsoft.Json", "ClosedXML", "DocumentFormat.OpenXml",
                    "System.IO.Packaging", "WindowsBase", "RevitAPI", "RevitAPIUI"
                };

                var loaded = AppDomain.CurrentDomain.GetAssemblies();
                var conflicts = new List<string>();

                // Group loaded assemblies by short name to detect version conflicts
                var grouped = loaded
                    .Where(a => !a.IsDynamic)
                    .GroupBy(a => a.GetName().Name, StringComparer.OrdinalIgnoreCase)
                    .Where(g => g.Count() > 1 || criticalAssemblies.Contains(g.Key));

                foreach (var g in grouped)
                {
                    var versions = g.Select(a => a.GetName().Version?.ToString() ?? "?").Distinct().ToList();
                    if (versions.Count > 1)
                    {
                        string msg = $"CONFLICT: {g.Key} loaded with {versions.Count} versions: " +
                            string.Join(", ", versions);
                        StingLog.Warn(msg);
                        conflicts.Add(msg);
                    }
                    else if (criticalAssemblies.Contains(g.Key))
                    {
                        StingLog.Info($"Assembly: {g.Key} v{versions[0]}");
                    }
                }

                if (conflicts.Count > 0)
                {
                    StingLog.Warn($"Assembly pre-flight: {conflicts.Count} version conflict(s) detected. " +
                        "These may cause intermittent crashes. Check log for details.");
                }
                else
                {
                    StingLog.Info("Assembly pre-flight: no version conflicts detected.");
                }
            }
            catch (Exception ex)
            {
                // Pre-flight check is diagnostic only — never block startup
                StingLog.Warn($"Assembly pre-flight check failed: {ex.Message}");
            }
        }

        // ── Data File Validation ─────────────────────────────────────

        /// <summary>
        /// Validates that the data directory and critical data files exist at startup.
        /// Logs warnings for missing files and shows a one-time dialog if the data
        /// directory is completely missing — this is the #1 cause of command crashes.
        /// </summary>
        private static void ValidateDataFiles()
        {
            if (!Directory.Exists(DataPath))
            {
                StingLog.Warn($"Data directory not found: {DataPath}");
                StingLog.Warn("Data-dependent commands will use fallback defaults. " +
                    "Deploy the data/ folder alongside StingTools.dll.");
                // Don't block startup with a dialog — log is sufficient.
                // Commands that need data files already show their own error dialogs.
                return;
            }

            // Critical files that many commands depend on
            string[] criticalFiles = new[]
            {
                "PARAMETER_REGISTRY.json",
                "MR_PARAMETERS.txt",
                "MR_PARAMETERS.csv",
                "BLE_MATERIALS.csv",
                "MEP_MATERIALS.csv",
                "MR_SCHEDULES.csv",
                "FORMULAS_WITH_DEPENDENCIES.csv",
                "CATEGORY_BINDINGS.csv",
                "LABEL_DEFINITIONS.json",
            };

            var missing = new List<string>();
            foreach (string file in criticalFiles)
            {
                string path = FindDataFile(file);
                if (path == null)
                    missing.Add(file);
            }

            if (missing.Count > 0)
            {
                string list = string.Join(", ", missing);
                StingLog.Warn($"Missing {missing.Count} critical data files: {list}");
                StingLog.Warn($"Data path: {DataPath}");
                StingLog.Warn("Commands that depend on these files will show individual error messages.");
            }
            else
            {
                StingLog.Info($"Data validation passed: all {criticalFiles.Length} critical files found in {DataPath}");
            }

            // Phase 187: Tag-family catalogue drift check — verify TagFamilyCreator output
            // matches LABEL_DEFINITIONS.json category_labels keys. Any mismatch is a logged
            // warning; legend/display lookups would fail silently otherwise.
            try
            {
                var (missingFromCreator, extraInCreator) =
                    StingTools.Tags.TagFamilyConfig.AuditAgainstLabelDefinitions(DataPath);
                if (missingFromCreator.Count == 0 && extraInCreator.Count == 0)
                {
                    StingLog.Info(
                        $"Tag-family catalogue aligned: {StingTools.Tags.TagFamilyConfig.BuiltInFamilyCount} families " +
                        "match LABEL_DEFINITIONS.json category_labels 1:1.");
                }
                else
                {
                    if (missingFromCreator.Count > 0)
                        StingLog.Warn($"Tag-family drift — {missingFromCreator.Count} LABEL_DEFINITIONS keys " +
                                      $"have no TagFamilyCreator backing: {string.Join(", ", missingFromCreator)}");
                    if (extraInCreator.Count > 0)
                        StingLog.Warn($"Tag-family drift — {extraInCreator.Count} TagFamilyCreator outputs have " +
                                      $"no LABEL_DEFINITIONS entry: {string.Join(", ", extraInCreator)}");
                }
            }
            catch (System.Exception ex)
            {
                StingLog.Warn($"Tag-family catalogue drift check failed: {ex.Message}");
            }

            // IG-04 (the pyRevit manifest check) is removed: every script it lists was
            // retired in the C# consolidation and its paths are relative pyRevit paths, so
            // it warned about all of them on every startup and could never pass.

            // DATA-01: Validate schema version headers on TAG_CONFIG CSVs.
            // Routed through HandoverModeHelper so the active preset's CSVs
            // (Handover default, or DesignConstruction variant) are the ones
            // checked at startup.
            // doc is null at startup; helper falls back to PARAGRAPH_PRESETS.json active_preset.
            string[] versionedCsvs = HandoverModeHelper.GetAllTagConfigCsvs(null);
            foreach (string csv in versionedCsvs)
            {
                string path = FindDataFile(csv);
                if (path != null)
                    GetCsvSchemaVersion(path);
            }
        }

        // ── Dockable Panel Registration ──────────────────────────────

        // Single source of truth for the ribbon tab. A static flag avoids
        // the "tab already exists" exception when CreateRibbonTab is called
        // a second time (e.g. during a duplicate addin load).
        private const string RibbonTabName = "STING Tools";

        /// <summary>
        /// Idempotently create the shared "STING Tools" ribbon tab.
        /// Each registration step (main panel, Electrical, Plumbing) calls
        /// this first so a failure in one panel cannot prevent the others
        /// from rendering — the previous "all-in-one" try/catch let a WPF
        /// resource error in the main panel skip the CreateRibbonTab call,
        /// which then made Electrical and Plumbing throw "Unexpected tab".
        /// </summary>
        private static void EnsureRibbonTab(UIControlledApplication application)
        {
            // ── Phase 188 hardening — create the "STING Tools" ribbon tab
            // BEFORE the main registration body so that even if dockable-pane
            // registration throws (e.g. a missing XAML StaticResource), the
            // sibling panel registrations (Electrical, Plumbing, HVAC) can
            // still find the tab and add their ribbon panels successfully.
            const string tabName = "STING Tools";
            bool tabCreated = false;
            try
            {
                application.CreateRibbonTab(tabName);
                tabCreated = true;
                StingLog.Info($"CreateRibbonTab('{tabName}'): created OK");
            }
            catch (Exception tabEx)
            {
                // Most common cause is "Argument: Ribbon tab name already
                // exists" which is fine — the tab is there, we just can't
                // re-create. Anything else is a real failure.
                if (tabEx.Message.IndexOf("already", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    tabCreated = true;
                    StingLog.Info($"CreateRibbonTab('{tabName}'): tab already exists, reusing");
                }
                else
                {
                    StingLog.Warn($"CreateRibbonTab('{tabName}'): {tabEx.GetType().Name}: {tabEx.Message}");
                }
            }

            // ── Last-resort fallback: drop a toggle button into the standard
            // "Add-Ins" tab if our custom tab failed to create AND it doesn't
            // already exist. The user's report — "ribbon panels missing but
            // dockables work" — means the custom tab is broken on their setup,
            // so a guaranteed-visible button on a built-in tab is the safety net.
            if (!tabCreated)
            {
                try
                {
                    var addinsPanel = application.CreateRibbonPanel("STING Tools (fallback)");
                    AddButton(addinsPanel, "btnTogglePanelFallback", "STING\nPanel",
                        AssemblyPath, typeof(ToggleDockPanelCommand).FullName,
                        "Show/hide the STING Tools dockable panel (fallback on Add-Ins tab — custom 'STING Tools' tab failed to create).");
                    StingLog.Info("Add-Ins fallback panel registered with STING Panel toggle button.");
                }
                catch (Exception fbEx) { StingLog.Warn($"Add-Ins fallback: {fbEx.Message}"); }
            }
        }

        private void RegisterActivationButton(UIControlledApplication application)
        {
            var panel = application.CreateRibbonPanel("STING Tools", "Activation");
            var data = new PushButtonData(
                "STING_Activate", "Activate\nSTING",
                Assembly.GetExecutingAssembly().Location,
                "StingTools.Commands.Licensing.ActivateStingCommand")
            { ToolTip = "Activate STING Tools on this machine, or see how many trial days are left." };
            panel.AddItem(data);
        }

        private void RegisterDockablePanel(UIControlledApplication application)
        {
            string asmPath = AssemblyPath;
            const string tabName = "STING Tools";

            // Step 1 — external event handler. Independent try/catch so a
            // throw here doesn't stop the dockable-pane register or the
            // toggle button being added.
            try { StingDockPanel.Initialise(application); }
            catch (Exception ex) { StingLog.Error("StingDockPanel.Initialise", ex); }

            // Step 2 — dockable pane register.
            try
            {
                var provider = new StingDockPanelProvider();
                application.RegisterDockablePane(
                    StingDockPanelProvider.PaneId,
                    "STING Tools",
                    provider);
                StingLog.Info("RegisterDockablePanel: dockable pane registered");

                // STING Hub — quick-launch panel (added FIRST so it sits at the
                // left end of the tab). 9 small stacked buttons with runtime-
                // drawn letter icons; no image files on disk.
                RibbonPanel hubPanel = null;
                try { hubPanel = application.CreateRibbonPanel(tabName, "STING Hub"); }
                catch (Exception hpEx) { StingLog.Error($"CreateRibbonPanel('STING Hub') failed: {hpEx.Message}", hpEx); }
                if (hubPanel != null)
                {
                    try { BuildHubPanel(hubPanel); StingLog.Info("STING Hub panel populated"); }
                    catch (Exception bhEx) { StingLog.Error("BuildHubPanel failed", bhEx); }
                }

                // The main-panel + HVAC backup toggles that used to live in a
                // separate "Panel" ribbon group now live in the single
                // consolidated "STING Panels" group (BuildStingPanelsGroup).

                StingLog.Info("Dockable panel registered successfully");
            }
            catch (Exception ex)
            {
                StingLog.Error($"Failed to create ribbon tab '{RibbonTabName}'", ex);
            }
        }


        // ── Phase 177 — STING Electrical Center registration ────────────

        /// <summary>
        /// Register the STING Electrical Center as a second dockable panel
        /// (tabbed behind the Properties palette so it sits alongside the
        /// main panel) plus a ribbon button to toggle it.
        /// </summary>
        private void RegisterElectricalPanel(UIControlledApplication application)
        {
            EnsureRibbonTab(application);

            try
            {
                var provider = new StingTools.UI.StingElectricalPanelProvider();
                application.RegisterDockablePane(
                    StingTools.UI.StingElectricalPanelProvider.PaneId,
                    "⚡ STING Electrical",
                    provider);
            }
            catch (Exception ex)
            {
                StingLog.Error("RegisterDockablePane (Electrical) failed", ex);
            }
            // Ribbon toggle now lives in the consolidated "STING Panels" group.
        }

        // ── Phase 178c — STING Plumbing Center registration ─────────────
        private void RegisterPlumbingPanel(UIControlledApplication application)
        {
            EnsureRibbonTab(application);

            try { StingTools.UI.Plumbing.StingPlumbingCommandHandler.Initialise(application); }
            catch (Exception ex) { StingLog.Error("StingPlumbingCommandHandler.Initialise failed", ex); }

            try
            {
                var provider = new StingTools.UI.Plumbing.StingPlumbingPanelProvider();
                application.RegisterDockablePane(
                    StingTools.UI.Plumbing.StingPlumbingPanelProvider.PaneId,
                    "💧 STING Plumbing",
                    provider);
            }
            catch (Exception ex)
            {
                StingLog.Error("RegisterDockablePane (Plumbing) failed", ex);
            }
            // Ribbon toggle now lives in the consolidated "STING Panels" group.
        }

        // ── Phase 180 — STING HVAC Center registration ──────────────────
        private void RegisterHvacPanel(UIControlledApplication application)
        {
            try
            {
                StingLog.Info("RegisterHvacPanel: starting…");
                StingTools.UI.StingHvacCommandHandler.Initialise(application);
                StingLog.Info("RegisterHvacPanel: command handler initialised");
                var provider = new StingTools.UI.StingHvacPanelProvider();
                application.RegisterDockablePane(
                    StingTools.UI.StingHvacPanelProvider.PaneId,
                    "STING HVAC",
                    provider);
                StingLog.Info($"RegisterHvacPanel: dockable pane registered " +
                    $"(GUID={StingTools.UI.StingHvacPanelProvider.PaneGuid})");
                // Ribbon toggle now lives in the consolidated "STING Panels"
                // group (single HVAC toggle — was previously duplicated across
                // a dedicated 'STING HVAC' panel, the 'Panel' group, the Hub
                // tile and the Add-Ins fallback).
                StingLog.Info("HVAC dockable pane registered successfully.");
            }
            catch (Exception ex)
            {
                // Make this loud — TaskDialog so the user sees it, not just a log line.
                StingLog.Error("Failed to register HVAC dockable panel", ex);
                try
                {
                    Autodesk.Revit.UI.TaskDialog.Show(
                        "STING — HVAC panel registration failed",
                        $"The STING HVAC ribbon panel did not register:\n\n" +
                        $"{ex.GetType().Name}: {ex.Message}\n\n" +
                        $"Stack:\n{ex.StackTrace}\n\n" +
                        $"See StingTools.log for full details. " +
                        $"STING Electrical + STING Plumbing should still work.");
                }
                catch { /* TaskDialog may be unavailable at OnStartup time */ }
            }
        }

        // ── STING Copilot registration ───────────────────────────────────
        // Sibling to RegisterHvacPanel. The Copilot is a chat panel that drives
        // StingTools through the EXISTING MCP tools (shared McpToolDispatcher);
        // model-touching tools marshal onto the Revit API thread inside the
        // dispatcher via McpJobBridge, so this panel needs no command handler
        // of its own — just the dockable pane.
        private void RegisterCopilotPanel(UIControlledApplication application)
        {
            try
            {
                var provider = new StingTools.UI.StingCopilotPanelProvider();
                application.RegisterDockablePane(
                    StingTools.UI.StingCopilotPanelProvider.PaneId,
                    "STING Copilot",
                    provider);
                StingLog.Info($"RegisterCopilotPanel: dockable pane registered " +
                    $"(GUID={StingTools.UI.StingCopilotPanelProvider.PaneGuid})");
            }
            catch (Exception ex)
            {
                StingLog.Error("Failed to register Copilot dockable panel", ex);
            }
        }

        // ── STING Lightning Protection Center registration ───────────────
        // Sibling to RegisterHvacPanel / RegisterElectricalPanel / RegisterPlumbingPanel.
        // Surfaces the 20 LPS commands + 3 net-new panel commands (risk inline,
        // SPD coordinate, SPD recommend) in an inline 7-tab dockable panel.
        private void RegisterLpsPanel(UIControlledApplication application)
        {
            try
            {
                StingTools.UI.StingLpsCommandHandler.Initialise(application);
                var provider = new StingTools.UI.StingLpsPanelProvider();
                application.RegisterDockablePane(
                    StingTools.UI.StingLpsPanelProvider.PaneId,
                    "⚡ STING Lightning Protection",
                    provider);
                // Ribbon toggle now lives in the consolidated "STING Panels" group.
                StingLog.Info("LPS dockable pane registered successfully");
            }
            catch (Exception ex)
            {
                StingLog.Error("Failed to register LPS dockable panel", ex);
            }
        }

        // ── Phase 195 — STING Sustainability Center (EDGE/LEED) registration ──
        // Sibling to RegisterHvacPanel / RegisterPlumbingPanel. The 5th dockable
        // pane; built on the StingPlumbingPanel template (Provider + handler +
        // XAML + stable PaneGuid).
        private void RegisterSustainabilityPanel(UIControlledApplication application)
        {
            try
            {
                StingTools.UI.Sustainability.StingSustainabilityCommandHandler.Initialise(application);
                var provider = new StingTools.UI.Sustainability.StingSustainabilityPanelProvider();
                application.RegisterDockablePane(
                    StingTools.UI.Sustainability.StingSustainabilityPanelProvider.PaneId,
                    "♻ STING Sustainability",
                    provider);
                StingLog.Info("Sustainability dockable pane registered successfully.");
            }
            catch (Exception ex)
            {
                StingLog.Error("Failed to register Sustainability dockable panel", ex);
            }
        }

        /* Ribbon panels removed — all commands now accessible via the dockable panel.
           Original panels: Select (22 cmds), Docs (17 cmds), Tags (28 cmds),
           Organise (32 cmds), Temp (64 cmds). */

        // ── Data file utilities ───────────────────────────────────────

        /// <summary>Find a data file by name, searching DataPath, subdirectories,
        /// and common alternative locations relative to the DLL.</summary>
        public static string FindDataFile(string fileName)
        {
            if (string.IsNullOrEmpty(DataPath) && string.IsNullOrEmpty(AssemblyPath))
                return null;

            // 1. Primary: DataPath/fileName (e.g. .../CompiledPlugin/data/BLE_MATERIALS.csv)
            if (!string.IsNullOrEmpty(DataPath))
            {
                try
                {
                    string direct = Path.Combine(DataPath, fileName);
                    if (File.Exists(direct)) return direct;
                }
                catch (Exception ex) { StingLog.Warn($"Path.Combine or File.Exists can fail on invalid paths: {ex.Message}"); }
            }

            // 2. Search DataPath subdirectories (only if directory actually exists)
            if (!string.IsNullOrEmpty(DataPath))
            {
                try
                {
                    if (Directory.Exists(DataPath))
                    {
                        foreach (string f in Directory.GetFiles(
                            DataPath, fileName, SearchOption.AllDirectories))
                        {
                            return f;
                        }
                    }
                }
                catch (Exception ex)
                {
                    StingLog.Warn($"FindDataFile '{fileName}': {ex.Message}");
                }
            }

            // 3. Fallback: search alternative paths relative to DLL location
            //    Handles deployment where data/ is at a sibling or parent level
            string dllDir = Path.GetDirectoryName(AssemblyPath) ?? "";
            string[] alternativePaths = new[]
            {
                Path.Combine(dllDir, "Data", fileName),          // Data/ (capital D, source layout)
                Path.Combine(dllDir, "..", "data", fileName),    // ../data/ (parent)
                Path.Combine(dllDir, "..", "Data", fileName),    // ../Data/ (parent, capital)
                Path.Combine(dllDir, "..", "StingTools", "Data", fileName), // sibling project
            };

            foreach (string alt in alternativePaths)
            {
                try
                {
                    string resolved = Path.GetFullPath(alt);
                    if (File.Exists(resolved))
                    {
                        StingLog.Info($"FindDataFile '{fileName}' found at fallback: {resolved}");
                        return resolved;
                    }
                }
                catch (Exception ex) { StingLog.Warn($"path resolution failed, skip: {ex.Message}"); }
            }

            return null;
        }

        /// <summary>
        /// DATA-01: Parse the schema version from a CSV file's first line.
        /// Supports both `#SCHEMA_VERSION=X.Y` and `#!SCHEMA_VERSION=X.Y` formats.
        /// Returns null if not present or unreadable.
        /// </summary>
        public static string GetCsvSchemaVersion(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
                using (var reader = new StreamReader(filePath))
                {
                    string firstLine = reader.ReadLine();
                    if (firstLine == null) return null;
                    if (firstLine.StartsWith("#!SCHEMA_VERSION="))
                        return firstLine.Substring("#!SCHEMA_VERSION=".Length).Trim();
                    if (firstLine.StartsWith("#SCHEMA_VERSION="))
                    {
                        string versionPart = firstLine.Substring("#SCHEMA_VERSION=".Length);
                        int comma = versionPart.IndexOf(',');
                        return (comma >= 0 ? versionPart.Substring(0, comma) : versionPart).Trim();
                    }
                }
            }
            catch (Exception ex) { StingLog.Warn($"Schema version read failed for {filePath}: {ex.Message}"); }
            return null;
        }

        /// <summary>Parse a CSV line respecting quoted fields.</summary>
        /// <summary>
        /// RFC-4180 CSV line parser: quoted fields, and <c>""</c> inside a quoted field
        /// as one literal quote.
        ///
        /// G-2 — the previous implementation toggled an <c>inQuote</c> flag on every
        /// quote character and **never appended one**. Field boundaries survived, so
        /// nothing looked broken, but every quote character was deleted from the
        /// content:
        ///
        /// <code>
        ///   "ASS_ID_TXT + ""-"" + ASS_TAG_1_TXT"   →  ASS_ID_TXT + - + ASS_TAG_1_TXT
        ///   if(X = ""Standard Response"", 12, 9)   →  if(X = Standard Response, 12, 9)
        ///   if(GATE_BOOL, ASS_TAG_2_TXT, "")       →  if(GATE_BOOL, ASS_TAG_2_TXT, )
        /// </code>
        ///
        /// The first drops the separator from every concatenation formula. The second
        /// turns a string comparison into a bare identifier — which is why sprinkler
        /// coverage evaluated its fallback on every element. The third emits a Revit
        /// formula with an empty argument.
        ///
        /// Measured over the 76 shipped <c>Data/*.csv</c> files, 67,006 rows: this
        /// change alters **13,432 rows across 13 files** — 88 in
        /// FORMULAS_WITH_DEPENDENCIES.csv and ~13,300 in the STING_TAG_CONFIG_v5_0_*
        /// family, which carry Revit label formulas and were being corrupted the same
        /// way. **Field COUNT is unchanged on every one of the 67,006 rows**, so no
        /// caller's column indexing moves; every difference is a quote character
        /// restored inside a field, never a field boundary. All 13,432 differences are
        /// one-directional — the RFC parser keeps a quote the old one dropped, never
        /// the reverse.
        ///
        /// Lifted from <c>StingTools.Boq.Tests/FormulaSelfRefTests.cs:76-100</c>, which
        /// already carried a correct parser precisely because the shipped one could not
        /// read the file under test.
        /// </summary>
        public static string[] ParseCsvLine(string line)
        {
            var result = new System.Collections.Generic.List<string>();
            if (line == null) { result.Add(""); return result.ToArray(); }

            var current = new System.Text.StringBuilder();
            bool inQuote = false;

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQuote)
                {
                    if (c == '"')
                    {
                        // "" inside a quoted field is one literal quote; a lone quote
                        // closes the field.
                        if (i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                        else inQuote = false;
                    }
                    else current.Append(c);
                }
                else if (c == '"') inQuote = true;
                else if (c == ',') { result.Add(current.ToString()); current.Clear(); }
                else current.Append(c);
            }
            result.Add(current.ToString());
            return result.ToArray();
        }

        // ── Ribbon helpers ───────────────────────────────────────────────

        private static void AddButton(RibbonPanel panel, string name,
            string text, string asmPath, string className,
            string tooltip)
        {
            var data = new PushButtonData(name, text, asmPath, className);
            data.ToolTip = tooltip;
            panel.AddItem(data);
        }

        private static void AddPulldownItem(PulldownButton pulldown,
            string name, string text, string asmPath, string className,
            string tooltip)
        {
            var data = new PushButtonData(name, text, asmPath, className);
            data.ToolTip = tooltip;
            pulldown.AddPushButton(data);
        }

        // ── STING Panels — single consolidated toggle group ─────────────────

        /// <summary>
        /// One ribbon group exposing exactly one show/hide toggle per STING
        /// dockable panel (Main, Electrical, Plumbing, HVAC, Material Hub,
        /// LPS). Replaces the previously scattered per-discipline ribbon
        /// panels and the duplicate HVAC / main-panel backup buttons. Built
        /// unconditionally after the ribbon tab exists, so it never depends on
        /// the unreliable per-discipline "tab ready" gate the old buttons used.
        /// The Placement Centre is intentionally absent — it is a modeless
        /// window, not a dockable pane, and is launched from the Hub.
        /// </summary>
        private void BuildStingPanelsGroup(UIControlledApplication application)
        {
            try
            {
                var panel = application.CreateRibbonPanel(RibbonTabName, "STING Panels");
                string asm = AssemblyPath;
                AddButton(panel, "btnPanelMain",        "STING\nPanel",       asm, typeof(ToggleDockPanelCommand).FullName,
                    "Show/hide the main STING Tools dockable panel.");
                AddButton(panel, "btnPanelElectrical",  "STING\nElectrical",  asm, typeof(ToggleElectricalPanelCommand).FullName,
                    "Show/hide the STING Electrical Center dockable panel.");
                AddButton(panel, "btnPanelPlumbing",    "STING\nPlumbing",    asm, typeof(TogglePlumbingPanelCommand).FullName,
                    "Show/hide the STING Plumbing Center dockable panel.");
                AddButton(panel, "btnPanelHvac",        "STING\nHVAC",        asm, typeof(ToggleHvacPanelCommand).FullName,
                    "Show/hide the STING HVAC Center dockable panel.");
                AddButton(panel, "btnPanelMaterialHub", "STING\nMaterial Hub", asm, typeof(ToggleMaterialHubCommand).FullName,
                    "Show/hide the STING Material Hub dockable panel.");
                AddButton(panel, "btnPanelLps",         "STING\nLPS",         asm, typeof(ToggleLpsPanelCommand).FullName,
                    "Show/hide the STING Lightning Protection Center dockable panel.");
                AddButton(panel, "btnPanelSustain",     "STING\nSustain",     asm, typeof(ToggleSustainabilityPanelCommand).FullName,
                    "Show/hide the STING Sustainability Center (EDGE / LEED) dockable panel.");
                AddButton(panel, "btnPanelCopilot",     "STING\nCopilot",     asm, typeof(ToggleCopilotPanelCommand).FullName,
                    "Show/hide the STING Copilot AI chat panel.");
                AddButton(panel, "btnMcpServer",        "MCP\nServer",        asm, typeof(ToggleMcpServerCommand).FullName,
                    "Start/stop the STING MCP server — exposes STING to AI assistants (Claude Code / Desktop).");
                StingLog.Info("STING Panels ribbon group populated (8 dockable-panel toggles + MCP server).");
            }
            catch (Exception ex)
            {
                StingLog.Error("BuildStingPanelsGroup failed", ex);
            }
        }

        // ── STING Hub ribbon panel ──────────────────────────────────────────

        /// <summary>
        /// Render a square letter-tile icon at runtime: rounded rectangle in
        /// <paramref name="bgColor"/> with white bold Arial letters centred
        /// on top. Returned as a frozen <see cref="BitmapImage"/> suitable
        /// for <c>PushButtonData.Image</c> / <c>LargeImage</c>.
        /// </summary>
        private static BitmapImage MakeLetterIcon(string letters, DrawingColor bgColor, int size = 32)
        {
            try
            {
                using (var bmp = new Bitmap(size, size))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.TextRenderingHint = TextRenderingHint.AntiAlias;
                        g.Clear(DrawingColor.Transparent);

                        int radius = Math.Max(2, size / 5);
                        int d = radius * 2;
                        using (var path = new GraphicsPath())
                        {
                            path.AddArc(0, 0, d, d, 180, 90);
                            path.AddArc(size - d - 1, 0, d, d, 270, 90);
                            path.AddArc(size - d - 1, size - d - 1, d, d, 0, 90);
                            path.AddArc(0, size - d - 1, d, d, 90, 90);
                            path.CloseFigure();
                            using (var brush = new SolidBrush(bgColor))
                                g.FillPath(brush, path);
                        }

                        // Scale font to letter count so 2-character labels fill
                        // the tile without clipping.
                        float fontSize = letters != null && letters.Length >= 2
                            ? size * 0.42f
                            : size * 0.55f;
                        using (var font = new Font("Arial", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (var sf = new StringFormat
                        {
                            Alignment = StringAlignment.Center,
                            LineAlignment = StringAlignment.Center
                        })
                        using (var textBrush = new SolidBrush(DrawingColor.White))
                        {
                            g.DrawString(letters ?? string.Empty, font, textBrush,
                                new RectangleF(0, 0, size, size), sf);
                        }
                    }

                    using (var ms = new MemoryStream())
                    {
                        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                        ms.Position = 0;
                        var img = new BitmapImage();
                        img.BeginInit();
                        img.CacheOption = BitmapCacheOption.OnLoad;
                        img.StreamSource = ms;
                        img.EndInit();
                        img.Freeze();
                        return img;
                    }
                }
            }
            catch (Exception ex)
            {
                StingLog.Info($"MakeLetterIcon('{letters}') failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Build the STING Hub ribbon panel: 9 quick-launch small buttons laid
        /// out as three vertical stacks of three. Each button's icon is drawn
        /// at runtime via <see cref="MakeLetterIcon"/> — no image files on disk.
        ///
        /// Tag wiring (via the wrapper IExternalCommand classes below) routes
        /// through <see cref="StingDockPanel.DispatchCommand"/>, so each tag
        /// must be handled in <c>StingCommandHandler.Execute</c>.
        ///
        /// TODO — verify these tag strings are wired in StingCommandHandler.cs;
        /// the closest existing dispatchers use slightly different names
        /// (e.g. "BIMCoordinationCenter", "DocumentManager", "BOQCostManager",
        /// "Fabrication_OpenWorkspace", "Placement_OpenCentre",
        /// "DrawingTypes_Editor"). Add aliases or switch the hub tag strings
        /// when wiring up the handler:
        ///   BIMCoordCenter_Open, SheetManager_Open, DrawingTypes_Edit,
        ///   DocumentMgmt_Open, BOQ_ExportCost, Fabrication_Open,
        ///   Placement_Open, StructuralDWGWizard, Scheduling_Dashboard.
        /// </summary>
        private static void BuildHubPanel(RibbonPanel panel)
        {
            string asm = AssemblyPath;

            var specs = new (string tag, string label, string letters, DrawingColor color, string cls)[]
            {
                ("BIMCoordCenter_Open",  "Coord Center",  "CC", DrawingColor.SteelBlue,    typeof(HubBIMCoordCenterCommand).FullName),
                ("SheetManager_Open",    "Sheet Manager", "SM", DrawingColor.Teal,         typeof(HubSheetManagerCommand).FullName),
                ("DrawingTypes_Edit",    "Drawing Types", "DT", DrawingColor.MediumPurple, typeof(HubDrawingTypesCommand).FullName),
                ("TemplateManager_Open", "Template Mgr",  "TM", DrawingColor.DarkViolet,   typeof(HubTemplateManagerCommand).FullName),
                ("DocumentMgmt_Open",    "Doc Manager",   "DM", DrawingColor.DarkOrange,   typeof(HubDocumentMgmtCommand).FullName),
                ("BOQ_ExportCost",       "BOQ / Cost",    "BQ", DrawingColor.SeaGreen,     typeof(HubBoqExportCostCommand).FullName),
                ("Fabrication_Open",     "Fabrication",   "FW", DrawingColor.Firebrick,    typeof(HubFabricationCommand).FullName),
                ("Placement_Open",       "Placement",     "PC", DrawingColor.Goldenrod,    typeof(HubPlacementCommand).FullName),
                ("StructuralDWGWizard",  "Struct Wizard", "SW", DrawingColor.SlateGray,    typeof(HubStructuralDwgWizardCommand).FullName),
                // Replaces the old "Scheduling" button, which opened the 4D/5D
                // cost dashboard. That is programme management, not drawing
                // schedules, and it stays reachable from the dock panel's BIM
                // tab. The hub slot now opens the Scheduler.
                ("Scheduler",            "Scheduler",     "SC", DrawingColor.ForestGreen,  typeof(HubSchedulerCommand).FullName),
                ("Tag3D",                "3D Tag",        "T3", DrawingColor.Crimson,      typeof(HubTag3DCommand).FullName),
                ("CreateTagFamilies",    "Tag Families",  "TF", DrawingColor.DarkCyan,     typeof(HubCreateTagFamiliesCommand).FullName),
                ("AutoTag",              "Auto Tag",      "AT", DrawingColor.DarkGreen,      typeof(HubAutoTagCommand).FullName),
                ("ExportCenter",         "Export Center", "EC", DrawingColor.DarkSlateBlue,  typeof(HubExportCenterCommand).FullName),
                // Visibility Center. It lives here rather than only on the dock
                // panel's SELECT tab because the Quick Access Toolbar can only
                // be populated by right-clicking a RIBBON button — there is no
                // API for it, and a dock-panel button can never be pinned.
                // Ribbon registration is also what puts it in Revit's
                // Keyboard Shortcuts list.
                ("Vis_OpenDropdown",     "Show / Hide",   "SH", DrawingColor.MediumSeaGreen, typeof(HubVisibilityCommand).FullName),
            };

            var buttons = new List<PushButtonData>(12);
            foreach (var s in specs)
            {
                var data = new PushButtonData("Hub_" + s.tag, s.label, asm, s.cls)
                {
                    ToolTip = $"{s.label} — Right-click to pin to Quick Access Toolbar"
                };
                try
                {
                    data.Image      = MakeLetterIcon(s.letters, s.color, 16);
                    data.LargeImage = MakeLetterIcon(s.letters, s.color, 32);
                }
                catch (Exception ex)
                {
                    StingLog.Info($"Hub icon '{s.letters}' failed: {ex.Message}");
                }
                buttons.Add(data);
            }

            try
            {
                // Stack 3 at a time. A trailing pair MUST be added as a 2-item
                // stacked column, NOT as two separate AddItem() large buttons:
                // Revit renders the first trailing large button but silently
                // drops a second consecutive one (this dropped the 14th button,
                // "Export Center", from the hub). A lone trailing single is fine
                // as a large AddItem.
                int i = 0;
                for (; i + 3 <= buttons.Count; i += 3)
                    panel.AddStackedItems(buttons[i], buttons[i + 1], buttons[i + 2]);
                int rem = buttons.Count - i;
                if (rem == 2)
                    panel.AddStackedItems(buttons[i], buttons[i + 1]);
                else if (rem == 1)
                    panel.AddItem(buttons[i]);
            }
            catch (Exception ex)
            {
                StingLog.Warn($"BuildHubPanel: AddStackedItems failed, falling back to AddItem: {ex.Message}");
                foreach (var b in buttons)
                {
                    try { panel.AddItem(b); }
                    catch (Exception innerEx) { StingLog.Warn($"BuildHubPanel AddItem '{b.Name}': {innerEx.Message}"); }
                }
            }

            CaptureVisibilityHubButton(panel);
        }

        /// <summary>
        /// Hand the Visibility Center's Hub button to <c>VisibilityBadge</c> so its tooltip can
        /// carry the hidden-element count. Found by name after the panel is built because
        /// AddStackedItems/AddItem do not hand back a per-button reference in a shape that
        /// survives the fallback path.
        /// </summary>
        private static void CaptureVisibilityHubButton(RibbonPanel panel)
        {
            try
            {
                foreach (var item in panel.GetItems())
                {
                    var pb = item as PushButton;
                    if (pb != null && pb.Name == "Hub_Vis_OpenDropdown")
                    {
                        UI.VisibilityCenter.VisibilityBadge.RegisterHubButton(pb);
                        return;
                    }
                }
                StingLog.Info("BuildHubPanel: visibility Hub button not found for badge registration.");
            }
            catch (Exception ex)
            {
                StingLog.Warn($"CaptureVisibilityHubButton: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Toggle the STING Tools dockable panel visibility.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class ToggleDockPanelCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                DockablePane pane = ParameterHelpers.GetApp(commandData)
                    .GetDockablePane(StingDockPanelProvider.PaneId);

                if (pane == null)
                {
                    TaskDialog.Show("STING Panel",
                        "Dockable panel not found. Restart Revit to register it.");
                    return Result.Failed;
                }

                if (pane.IsShown())
                    pane.Hide();
                else
                    pane.Show();

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StingLog.Error("Toggle dockable panel failed", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// Phase 177 — toggle the STING Electrical Center dockable panel from the
    /// "⚡ Electrical" ribbon button. Mirrors <see cref="ToggleDockPanelCommand"/>
    /// but targets the electrical pane GUID.
    /// </summary>
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.ReadOnly)]
    public class ToggleElectricalPanelCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                var pane = ParameterHelpers.GetApp(commandData)
                    .GetDockablePane(StingTools.UI.StingElectricalPanelProvider.PaneId);
                if (pane == null)
                {
                    TaskDialog.Show("STING Electrical",
                        "Electrical panel not found. Restart Revit to register it.");
                    return Result.Failed;
                }
                if (pane.IsShown()) pane.Hide(); else pane.Show();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StingLog.Error("Toggle Electrical panel failed", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// Phase 178c — toggle the STING Plumbing Center dockable panel.
    /// </summary>
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.ReadOnly)]
    public class TogglePlumbingPanelCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                var pane = ParameterHelpers.GetApp(commandData)
                    .GetDockablePane(StingTools.UI.Plumbing.StingPlumbingPanelProvider.PaneId);
                if (pane == null)
                {
                    TaskDialog.Show("STING Plumbing",
                        "Plumbing panel not found. Restart Revit to register it.");
                    return Result.Failed;
                }
                if (pane.IsShown()) pane.Hide(); else pane.Show();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StingLog.Error("Toggle Plumbing panel failed", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// Phase 180 — toggle the STING HVAC Center dockable panel.
    /// Sibling to <see cref="ToggleElectricalPanelCommand"/> and
    /// <see cref="TogglePlumbingPanelCommand"/>.
    /// </summary>
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.ReadOnly)]
    public class ToggleHvacPanelCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                var pane = ParameterHelpers.GetApp(commandData)
                    .GetDockablePane(StingTools.UI.StingHvacPanelProvider.PaneId);
                if (pane == null)
                {
                    TaskDialog.Show("STING HVAC",
                        "HVAC panel not found. Restart Revit to register it.");
                    return Result.Failed;
                }
                if (pane.IsShown()) pane.Hide(); else pane.Show();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StingLog.Error("Toggle HVAC panel failed", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// Toggle the STING Copilot AI chat dockable panel.
    /// Sibling to <see cref="ToggleHvacPanelCommand"/>.
    /// </summary>
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.ReadOnly)]
    public class ToggleCopilotPanelCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                var pane = ParameterHelpers.GetApp(commandData)
                    .GetDockablePane(StingTools.UI.StingCopilotPanelProvider.PaneId);
                if (pane == null)
                {
                    TaskDialog.Show("STING Copilot",
                        "Copilot panel not found. Restart Revit to register it.");
                    return Result.Failed;
                }
                if (pane.IsShown()) pane.Hide(); else pane.Show();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StingLog.Error("Toggle Copilot panel failed", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// Phase 195 — toggle the STING Sustainability Center (EDGE/LEED) dockable
    /// panel. Sibling to <see cref="ToggleHvacPanelCommand"/>.
    /// </summary>
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.ReadOnly)]
    public class ToggleSustainabilityPanelCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                var pane = ParameterHelpers.GetApp(commandData)
                    .GetDockablePane(StingTools.UI.Sustainability.StingSustainabilityPanelProvider.PaneId);
                if (pane == null)
                {
                    TaskDialog.Show("STING Sustainability",
                        "Sustainability panel not found. Restart Revit to register it.");
                    return Result.Failed;
                }
                if (pane.IsShown()) pane.Hide(); else pane.Show();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StingLog.Error("Toggle Sustainability panel failed", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// One-click MCP server toggle. Sibling to <see cref="ToggleHvacPanelCommand"/>
    /// (ribbon "STING Panels" group + "ToggleMcpServer" dispatch tag). Starts/stops
    /// the in-process MCP server live, auto-generates + persists an auth token on
    /// first enable, and offers a copy-to-clipboard Claude Code config. No modal UI
    /// runs inside the server itself — this command is the human-facing surface.
    /// Blocked when unlicensed by the OnStartup license gate (panels/buttons are only
    /// registered for a licensed install) and by StingCommandHandler's tag hard-lock.
    /// </summary>
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.ReadOnly)]
    public class ToggleMcpServerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                if (StingTools.Mcp.StingMcpServer.IsRunning)
                {
                    StingTools.Mcp.StingMcpServer.StopAndPersist();
                    TaskDialog.Show("STING MCP Server", "MCP server stopped.");
                    return Result.Succeeded;
                }

                if (!StingTools.Mcp.StingMcpServer.StartAndPersist(out string err))
                {
                    TaskDialog.Show("STING MCP Server",
                        "Could not start the MCP server.\n\n" +
                        (string.IsNullOrEmpty(err) ? "Unknown error — see StingTools.log." : err));
                    return Result.Failed;
                }

                var info = StingTools.Mcp.StingMcpServer.GetConnectionInfo();

                var td = new TaskDialog("STING MCP Server")
                {
                    MainInstruction = "MCP server started.",
                    MainContent =
                        "STING is now exposed to AI assistants (Claude Code / Claude Desktop) over HTTP.\n\n" +
                        "URL:  " + info.Url + "\n" +
                        "Auth token:  " + info.Token + "\n\n" +
                        "Claude Code must send this token in the X-Sting-Mcp-Token header on every " +
                        "request. Use 'Copy Claude config' to put a ready-to-paste .mcp.json on your clipboard.",
                    CommonButtons = TaskDialogCommonButtons.Close,
                    DefaultButton = TaskDialogResult.Close,
                };
                td.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,
                    "Copy Claude config to clipboard");

                if (td.Show() == TaskDialogResult.CommandLink1)
                {
                    try { System.Windows.Clipboard.SetText(info.ClaudeConfig); }
                    catch (Exception cbEx) { StingLog.Warn("MCP config clipboard copy failed: " + cbEx.Message); }
                }
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StingLog.Error("Toggle MCP server failed", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// Toggle the STING Material Hub dockable panel. Sibling to
    /// <see cref="ToggleHvacPanelCommand"/> — the Hub ribbon "Material Hub"
    /// button reaches this via the "ToggleMaterialHub" dispatch tag.
    /// </summary>
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.ReadOnly)]
    public class ToggleMaterialHubCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                var app = ParameterHelpers.GetApp(commandData);
                // The Material Hub panel's Refresh() reads its document from
                // StingCommandHandler.CurrentApp. When the hub is opened from
                // its own ribbon toggle (not via a dock-panel command) that
                // static was never primed, so the grid came up empty. Prime
                // it here so the first open lists the project's materials.
                StingTools.UI.StingCommandHandler.SetCurrentApp(app);

                var pane = app.GetDockablePane(StingTools.UI.MaterialHubProvider.PaneId);
                if (pane == null)
                {
                    TaskDialog.Show("STING Material Hub",
                        "Material Hub panel not found. Restart Revit to register it.");
                    return Result.Failed;
                }
                if (pane.IsShown())
                {
                    pane.Hide();
                }
                else
                {
                    pane.Show();
                    // Repopulate on (re)open — the WPF Loaded handler only fires
                    // once, so a hidden-then-shown panel would otherwise keep a
                    // stale/empty grid.
                    try { StingTools.UI.MaterialHubPanel.LastInstance?.Refresh(); }
                    catch (Exception rEx) { StingLog.Warn($"Material Hub refresh on open: {rEx.Message}"); }
                }
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StingLog.Error("Toggle Material Hub panel failed", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// Toggle the STING Lightning Protection Center dockable panel.
    /// Sibling to <see cref="ToggleHvacPanelCommand"/> /
    /// <see cref="ToggleElectricalPanelCommand"/> / <see cref="TogglePlumbingPanelCommand"/>.
    /// </summary>
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.ReadOnly)]
    public class ToggleLpsPanelCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                var pane = ParameterHelpers.GetApp(commandData)
                    .GetDockablePane(StingTools.UI.StingLpsPanelProvider.PaneId);
                if (pane == null)
                {
                    TaskDialog.Show("STING LPS",
                        "LPS panel not found. Restart Revit to register it.");
                    return Result.Failed;
                }
                if (pane.IsShown()) pane.Hide(); else pane.Show();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StingLog.Error("Toggle LPS panel failed", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    // ── STING Hub button dispatchers ────────────────────────────────────────
    // Each ribbon button on the STING Hub panel is bound to one of these thin
    // wrappers. They run the dock-panel command SYNCHRONOUSLY inside this
    // IExternalCommand (StingDockPanel.DispatchCommandSync, see HubDispatcher.Run).
    //
    // So they must be TransactionMode.Manual, not ReadOnly. They were ReadOnly
    // from when they only raised an ExternalEvent and the work ran later in its
    // own context; once dispatch became synchronous, the wrapped command ran
    // inside a read-only command and every write it attempted failed with
    // "Cannot modify the document for either a read-only external command…".
    // Measured 2026-09-30: the Tag Families hub button built 5 families and
    // loaded none of the 211. Manual lets a read-only command run unchanged.

    internal static class HubDispatcher
    {
        /// <summary>
        /// Run a dock-panel command tag from a Hub ribbon button.
        ///
        /// A Hub button is an <see cref="IExternalCommand"/>, so this already
        /// runs on the Revit API thread. We therefore dispatch the tag
        /// SYNCHRONOUSLY and deterministically via
        /// <see cref="StingTools.UI.StingDockPanel.DispatchCommandSync"/> —
        /// the explicit tag is set and executed back-to-back on the same API
        /// thread, so it cannot be clobbered by another click and there is no
        /// dependence on <c>ExternalEvent.Raise()</c>'s Accepted/Pending
        /// return value (which the old code mis-read as success/failure, then
        /// fired a buggy async retry that ran the wrong command).
        ///
        /// We only treat the dispatch as failed when the tag is GENUINELY
        /// unhandled by the command switch — never on Raise() coalescing.
        /// </summary>
        public static Result Run(ExternalCommandData data, string tag, ref string message)
        {
            try
            {
                var uiApp = data?.Application;
                if (uiApp == null)
                {
                    message = "No Revit application context for Hub command.";
                    return Result.Failed;
                }

                bool handled = StingTools.UI.StingDockPanel.DispatchCommandSync(uiApp, tag);
                if (!handled)
                {
                    StingLog.Warn($"Hub dispatch: tag '{tag}' was not handled by the command switch.");
                    message = $"Hub command '{tag}' is not wired to a handler.";
                    return Result.Failed;
                }
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StingLog.Error($"Hub dispatch '{tag}' failed", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubBIMCoordCenterCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "BIMCoordinationCenter", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubSheetManagerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "SheetManager", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubDrawingTypesCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "DrawingTypes_Editor", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubDocumentMgmtCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "DocumentManager", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubBoqExportCostCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "BOQCostManager", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubFabricationCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "Fabrication_OpenWorkspace", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubPlacementCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "Placement_OpenCentre", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubStructuralDwgWizardCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "StrCADWizard", ref message);
    }

    /// <summary>Opens the Visibility Center dropdown (show/hide by category or
    /// ISO tag token). ReadOnly: the popup only reads to build its lists — the
    /// writes happen in Vis_Apply / Vis_Isolate / Vis_ResetAll.</summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubVisibilityCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "Vis_OpenFloating", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubSchedulingDashboardCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "SchedulingCostDashboard", ref message);
    }

    /// <summary>
    /// STING Hub → Scheduler. A ribbon button rather than a dock-panel one so
    /// it can be right-clicked onto the Quick Access Toolbar — the QAT only
    /// accepts ribbon items.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubSchedulerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "Scheduler", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubTag3DCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "Tag3D", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubCreateTagFamiliesCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "CreateTagFamilies", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubAutoTagCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "AutoTag", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubExportCenterCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "ExportCenter", ref message);
    }

    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HubTemplateManagerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
            => HubDispatcher.Run(data, "TemplateDashboard", ref message);
    }
}
