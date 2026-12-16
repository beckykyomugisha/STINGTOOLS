// StingTools — Block-load command.
//
// Drives BlockLoadEngine against Revit Spaces (or Rooms when Spaces
// aren't bound). Honours the HVAC panel scope radio and writes per-
// space peak loads back as STING shared parameters so downstream
// commands (equipment selection, schedules, sustainability) can read
// them.
//
// What this gives the user over Revit's native loads:
//   - peak-picks at the SYSTEM level rather than summing per-zone peaks
//   - reports the diversity factor explicitly
//   - uses a location-aware climate site rather than a hardcoded design day
//
// Falls back to sensible defaults when a Space lacks envelope geometry —
// the result panel surfaces every skipped zone so users know exactly
// what data is missing before trusting the number.

using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using StingTools.Core;
using StingTools.Core.Climate;
using StingTools.Core.Hvac.Loads;
using StingTools.UI;

namespace StingTools.Commands.Hvac
{
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HvacBlockLoadCommand : IExternalCommand
    {
        /// <summary>
        /// null = the panel decides (cooling unless the load code names heating);
        /// true / false forces cooling / heating. The load-code combo on the LOADS
        /// tab has never been wired to the handler, so without the heating
        /// subclass below a heating pass could not be reached from the UI.
        /// </summary>
        protected virtual bool? ForceCooling => null;

        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                var ctx = ParameterHelpers.GetContext(commandData);
                if (ctx == null) { message = "No active document."; return Result.Failed; }
                var doc = ctx.Doc;

                var site = ClimateRegistry.ActiveSite(doc);
                // Snapshot the header context atomically (Phase 187c).
                var snap = StingHvacCommandHandler.Snapshot();
                bool cooling = ForceCooling ?? (string.IsNullOrEmpty(snap.LoadCode)
                            || !snap.LoadCode.ToLowerInvariant().Contains("heat"));
                string scope = snap.Scope ?? "Project";

                var envStats = new EnvelopeBuildStats();
                var (zones, skipped) = CollectZones(ctx, scope, envStats);
                if (zones.Count == 0)
                {
                    TaskDialog.Show("STING HVAC — Block Load",
                        $"No spaces/rooms in scope ({scope}). Place at least one Revit Space first.");
                    return Result.Cancelled;
                }

                // RTS class — resolved from PRJ_RTS_CLASS_TXT on Project Info
                // (Reactive / Light / Medium / Heavy). Defaults to Reactive
                // when unset so legacy projects see the same number.
                var rts = StingTools.Core.Hvac.Loads.RtsConstructionClass.Reactive;
                try
                {
                    string rtsTxt = doc.ProjectInformation?.LookupParameter("PRJ_RTS_CLASS_TXT")?.AsString();
                    if (!string.IsNullOrWhiteSpace(rtsTxt) &&
                        Enum.TryParse(rtsTxt, true, out StingTools.Core.Hvac.Loads.RtsConstructionClass r))
                        rts = r;
                }
                catch { }

                var results = BlockLoadEngine.Run(zones, site, cooling, rts, doc);
                double grand = results.Sum(r => r.BlockSensibleW);
                double sumPeaks = results.Sum(r => r.SumOfPeaksSensibleW);
                // Heating peaks come back negative (heat loss); show demand.
                double shownGrand    = cooling ? grand    : HeatLossW(grand);
                double shownSumPeaks = cooling ? sumPeaks : HeatLossW(sumPeaks);
                double diversity = Math.Abs(sumPeaks) > 0 ? grand / sumPeaks : 1.0;   // same sign both passes

                // Stamp per-space peaks back onto Revit so schedules see them.
                int stamped = 0;
                int stampCandidates = results.Sum(s => s.Zones.Count);
                if (stampCandidates > 0)
                {
                    using (var tx = new Transaction(doc, "STING Block-load Stamp"))
                    {
                        tx.Start();
                        foreach (var sys in results)
                        foreach (var z in sys.Zones)
                        {
                            var el = doc.GetElement(new ElementId(ParseLong(z.ZoneId)));
                            if (el == null) continue;
                            try
                            {
                                // Cooling and heating peaks land in DIFFERENT
                                // parameters. HVC_PEAK_SENS_W is read as the
                                // cooling duty by PropagateLoads, SelectIdus,
                                // CompareLoads and the gbXML import; a heating
                                // pass used to overwrite it with a (negative)
                                // heat-loss figure. See HeatingPeakParam.
                                if (cooling)
                                {
                                    if (ParameterHelpers.SetString(el, "HVC_PEAK_SENS_W",
                                        $"{z.PeakSensibleW:F0}", overwrite: true)) stamped++;
                                    ParameterHelpers.SetString(el, "HVC_PEAK_LAT_W",
                                        $"{z.PeakLatentW:F0}", overwrite: true);
                                    // HVC_PEAK_HOUR is a NUMBER parameter: "14:00" does not
                                    // parse as one, so the hour was refused on every run.
                                    ParameterHelpers.SetString(el, "HVC_PEAK_HOUR",
                                        z.PeakHour.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                        overwrite: true);
                                }
                                else
                                {
                                    if (ParameterHelpers.SetString(el, HeatingPeakParam,
                                        $"{HeatLossW(z.PeakSensibleW):F0}", overwrite: true)) stamped++;
                                }
                                ParameterHelpers.SetString(el, "HVC_OA_LS",
                                    $"{z.OaLs:F1}", overwrite: true);
                                // Phase 187f — clear the stale flag that the
                                // envelope IUpdater may have set since the
                                // previous BlockLoad run. Only a cooling pass
                                // clears it: the stale flag guards the cooling
                                // stamps every downstream command reads.
                                if (cooling)
                                {
                                    ParameterHelpers.SetInt(el, "HVC_LOAD_STALE_BOOL", 0, overwrite: true);
                                    ParameterHelpers.SetString(el, "HVC_LOAD_STALE_REASON_TXT", "", overwrite: true);
                                }
                            }
                            catch (Exception ex) { StingLog.Warn($"Block-load stamp {el.Id}: {ex.Message}"); }
                        }
                        tx.Commit();
                    }
                }

                // Result panel
                var panel = StingResultPanel.Create("HVAC — Block Load");
                panel.SetSubtitle($"site={site.Label} ({site.Cooling996DbC:F1}/{site.Cooling996McwbC:F1} °C) · " +
                                  $"ρ={site.AirDensityCoolingKgM3():F3} kg/m³ · " +
                                  $"{(cooling ? "Cooling" : "Heating")} · RTS={rts} · scope={scope}");
                panel.AddSection("BUILDING TOTAL")
                     .Metric(cooling ? "Block (peak) sensible" : "Block (peak) heat loss", $"{shownGrand / 1000:F1} kW")
                     .Metric("Σ per-zone peaks",     $"{shownSumPeaks / 1000:F1} kW")
                     .Metric("Diversity factor",     $"{diversity:F2}")
                     .Metric("Spaces sized",         zones.Count.ToString())
                     .Metric("Skipped (no data)",    skipped.ToString())
                     .Metric(cooling ? "Stamped HVC_PEAK_*" : $"Stamped {HeatingPeakParam}", stamped.ToString());

                // Tier-2 2.4 — surface the active design-day assumptions so an
                // override is visibly in effect (defaults shown when none set).
                var la = StingTools.Core.Hvac.Loads.LoadAssumptionsRegistry.Get(doc);
                panel.AddSection("DESIGN-DAY ASSUMPTIONS (2.4)")
                     .Metric("Cooling / heating DOY", $"{la.CoolingDesignDoy} / {la.HeatingDesignDoy}")
                     .Metric("Outdoor daily range",   $"{la.OutdoorDailyRangeK:F1} K")
                     .Metric("Diffuse fraction",      $"{la.DiffuseFraction:F2}")
                     .Metric("Infiltration Cp",       $"{la.InfiltrationWindwardCp:F2}")
                     .Text("Corporate baseline: Data/STING_LOAD_ASSUMPTIONS.json · " +
                           "project override: _BIM_COORD/load_assumptions.json.");
                // Inputs the engine assumed rather than read (e.g. a site with no
                // recorded design wind speed) — listed so the figure is not taken
                // for site data.
                var assumed = results.SelectMany(r => r.Assumptions).Distinct().ToList();
                if (assumed.Count > 0)
                {
                    var asec = panel.AddSection("ASSUMED INPUTS");
                    foreach (var a in assumed) asec.Text(a);
                }

                // Tier-2 2.1 — how much of the fabric came from model thermal
                // data vs the construction-profile fallback.
                int envModel = envStats.TotalModelDerived;
                int envFallback = envStats.TotalFallback;
                int envTotal = envModel + envFallback;
                panel.AddSection("ENVELOPE DATA SOURCE (2.1)")
                     .Metric("Segments — model-derived", $"{envModel} / {envTotal}")
                     .Metric("  · walls (U from type)",   $"{envStats.WallModelDerived} model · {envStats.WallFallback} profile")
                     .Metric("  · glazing (SHGC/U)",      $"{envStats.GlazingModelDerived} model · {envStats.GlazingFallback} profile")
                     .Text(envFallback == 0
                        ? "All envelope segments used model thermal data."
                        : "Segments without usable model thermal data fell back to the " +
                          "construction profile — see the STING log for per-segment detail.");

                panel.AddSection("PER SYSTEM");
                foreach (var s in results.OrderByDescending(r => r.BlockSensibleW))
                {
                    panel.Text($"{s.SystemId} · block {s.BlockSensibleW / 1000:F1} kW @ {s.BlockHour:D2}:00 · " +
                               $"diversity {s.DiversityFactor:F2} · {s.Zones.Count} zones");
                }

                panel.AddSection("TOP-10 ZONES BY PEAK");
                foreach (var z in results.SelectMany(r => r.Zones)
                                         .OrderByDescending(r => r.PeakSensibleW).Take(10))
                {
                    string dcvNote = z.DcvSavingsPct > 5
                        // KUT-6 - shown in the project's display unit (CFM on an imperial
                        // project). The STAMP above stays SI: HVC_OA_LS is l/s by its own
                        // name and every solver reads it that way.
                        ? $" · DCV avg {StingTools.Core.Units.MepDisplayUnits.AirFlow(z.AverageOaLs, 0)} (–{z.DcvSavingsPct:F0} %)"
                        : "";
                    panel.Text($"{z.ZoneName} · {z.PeakSensibleW / 1000:F1} kW @ {z.PeakHour:D2}:00 · " +
                               $"{z.AreaM2:F0} m² · OA {StingTools.Core.Units.MepDisplayUnits.AirFlow(z.OaLs, 0)}{dcvNote}");
                }

                // Aggregate DCV savings across the building.
                double sumDesignOa = results.SelectMany(r => r.Zones).Sum(z => z.OaLs);
                double sumAvgOa    = results.SelectMany(r => r.Zones).Sum(z => z.AverageOaLs);
                if (sumDesignOa > 0)
                {
                    double bldgSavings = 100.0 * (1.0 - sumAvgOa / sumDesignOa);
                    panel.AddSection("DCV — DESIGN-DAY VENTILATION SAVINGS")
                         .Metric("Σ design OA",      $"{sumDesignOa:F0} L/s")
                         .Metric("Σ DCV avg OA",     $"{sumAvgOa:F0} L/s")
                         .Metric("DCV savings",      $"{bldgSavings:F0} % vs design-day max")
                         .Text("DCV (ASHRAE 62.1 §6.2.7) modulates the per-person OA component " +
                               "against the occupancy schedule; per-area component stays constant.");
                }

                panel.Text("Block load = max over 24 hourly system totals. " +
                           "Diversity < 1 means zone peaks don't coincide; size plant to BLOCK, not Σpeaks.");
                panel.Show();

                try
                {
                    var p = StingHvacPanel.Instance;
                    if (p != null)
                    {
                        p.PushRunRow($"Block-load {(cooling ? "cooling" : "heating")} ({shownGrand / 1000:F0} kW, div {diversity:F2})", "⬤");

                        // Phase 187b — populate the previously-empty LoadsTab grid.
                        // Replace the contents wholesale so re-runs reflect the latest pass.
                        p.SpaceLoadRows.Clear();
                        // Each pass fills its own column; the other column is
                        // read back from the stamp the other pass left, so the
                        // grid shows both once both passes have run.
                        foreach (var z in results.SelectMany(r => r.Zones)
                                                .OrderByDescending(r => Math.Abs(r.PeakSensibleW)))
                        {
                            var el = doc.GetElement(new ElementId(ParseLong(z.ZoneId)));
                            double coolKw = cooling ? z.PeakSensibleW / 1000.0
                                                    : ReadStampW(el, "HVC_PEAK_SENS_W") / 1000.0;
                            double heatKw = cooling ? ReadStampW(el, HeatingPeakParam) / 1000.0
                                                    : HeatLossW(z.PeakSensibleW) / 1000.0;
                            double thisPassKw = cooling ? coolKw : heatKw;
                            string warn = "";
                            if (thisPassKw <= 0) warn = "no load";
                            else if (z.OaLs <= 0) warn = "no OA";
                            p.SpaceLoadRows.Add(new HvacSpaceLoadRow
                            {
                                SpaceName = z.ZoneName,
                                SpaceType = z.SystemId,
                                AreaM2    = z.AreaM2,
                                People    = 0,                                  // populated in F-3 phase
                                HeatingKw = heatKw,
                                CoolingKw = coolKw,
                                OAls      = z.OaLs,
                                Warning   = warn
                            });
                        }
                    }
                }
                catch (Exception ex) { StingLog.Warn($"Panel push: {ex.Message}"); }

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                StingLog.Error("HvacBlockLoadCommand", ex);
                message = ex.Message;
                return Result.Failed;
            }
        }

        // ── Zone collection ─────────────────────────────────────────

        private static (List<LoadZone> zones, int skipped) CollectZones(
            StingCommandContext ctx, string scope, EnvelopeBuildStats envStats = null)
        {
            var doc = ctx.Doc;
            var zones = new List<LoadZone>();
            int skipped = 0;
            // Phase 187b — per-space-type schedules + densities.
            var profileLib = StingTools.Core.Hvac.Loads.LoadProfileRegistry.Get(doc);
            // Phase 187c — construction profile (U-values, SHGC) per project.
            var construction = StingTools.Core.Hvac.Loads.ConstructionProfileRegistry.Active(doc);

            // Prefer MEP Spaces (have ventilation rates + design temps).
            var spaces = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_MEPSpaces)
                .WhereElementIsNotElementType()
                .Cast<Space>()
                .Where(s => s.Area > 0)
                .ToList();

            if (spaces.Count == 0)
            {
                // Fall back to architectural Rooms with default vent rates.
                var rooms = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_Rooms)
                    .WhereElementIsNotElementType()
                    .Cast<Autodesk.Revit.DB.Architecture.Room>()
                    .Where(r => r.Area > 0)
                    .ToList();
                foreach (var r in rooms)
                {
                    var z = ZoneFromRoom(r, profileLib, construction, envStats);
                    if (z != null) zones.Add(z); else skipped++;
                }
            }
            else
            {
                foreach (var s in spaces)
                {
                    var z = ZoneFromSpace(s, profileLib, construction, envStats);
                    if (z != null) zones.Add(z); else skipped++;
                }
            }

            return (zones, skipped);
        }

        private static LoadZone ZoneFromSpace(Space s,
            StingTools.Core.Hvac.Loads.LoadProfileLibrary profileLib,
            StingTools.Core.Hvac.Loads.ConstructionProfile construction,
            EnvelopeBuildStats envStats = null)
        {
            try
            {
                double areaM2 = UnitUtils.ConvertFromInternalUnits(s.Area, UnitTypeId.SquareMeters);
                double heightM = UnitUtils.ConvertFromInternalUnits(s.UnboundedHeight, UnitTypeId.Meters);
                if (heightM <= 0.1) heightM = 3.0; // sane default

                // Resolve space-type id: STING shared param first, then Revit
                // Space Type name. Profile library applies all of:
                //   occupant + lighting + equipment density
                //   schedules (24h arrays)
                //   OA per-person + per-m²
                //   setpoints, infiltration
                string spaceTypeId = s.LookupParameter("HVC_SPACE_TYPE_TXT")?.AsString();
                if (string.IsNullOrWhiteSpace(spaceTypeId))
                {
                    try
                    {
                        var st = s.SpaceType;
                        if (st != SpaceType.NoSpaceType) spaceTypeId = st.ToString();
                    }
                    catch { }
                }
                var profile = profileLib?.Get(spaceTypeId) ?? new StingTools.Core.Hvac.Loads.LoadProfile();

                var z = new LoadZone
                {
                    Id          = s.Id.Value.ToString(),
                    Name        = string.IsNullOrEmpty(s.Name) ? $"Space {s.Id}" : s.Name,
                    SystemId    = ResolveSystemId(s),
                    SpaceTypeId = string.IsNullOrEmpty(profile.Id) ? "Office" : profile.Id,
                    FloorAreaM2 = areaM2,
                    HeightM     = heightM
                };
                profile.ApplyTo(z);

                // Honour explicit Revit Space airflow if the user has set
                // "Specified Supply Airflow per area" — overrides the profile.
                double designOa = TryReadFlowByName(s, "Specified Supply Airflow per area");
                if (designOa <= 0) designOa = TryReadFlowByName(s, "Calculated Supply Airflow per area");
                if (designOa > 0) z.OaLpsPerM2 = designOa;

                // Occupant count: prefer explicit Revit param, else derive from
                // the profile's density (e.g. Kitchen = 5 m²/person → 12 ppl in
                // a 60 m² space, vs Office's 10 → 6 ppl).
                int occ = TryReadIntByName(s, "Number of People");
                if (occ <= 0) occ = profile.OccupantCountFor(areaM2);
                z.OccupantCount = occ;

                AddPerimeterEnvelope(s, z, construction, envStats);
                return z;
            }
            catch (Exception ex) { StingLog.Warn($"ZoneFromSpace {s.Id}: {ex.Message}"); return null; }
        }

        private static LoadZone ZoneFromRoom(Autodesk.Revit.DB.Architecture.Room r,
            StingTools.Core.Hvac.Loads.LoadProfileLibrary profileLib,
            StingTools.Core.Hvac.Loads.ConstructionProfile construction,
            EnvelopeBuildStats envStats = null)
        {
            try
            {
                double areaM2 = UnitUtils.ConvertFromInternalUnits(r.Area, UnitTypeId.SquareMeters);
                double heightM = UnitUtils.ConvertFromInternalUnits(r.UnboundedHeight, UnitTypeId.Meters);
                if (heightM <= 0.1) heightM = 3.0;

                // Room-only fallback path: no Space Type binding, use Department
                // name (if filled) as the profile key. Default to Office.
                string spaceTypeId = r.LookupParameter("Department")?.AsString();
                if (string.IsNullOrWhiteSpace(spaceTypeId))
                    spaceTypeId = r.LookupParameter("HVC_SPACE_TYPE_TXT")?.AsString() ?? "Office";
                var profile = profileLib?.Get(spaceTypeId) ?? new StingTools.Core.Hvac.Loads.LoadProfile();

                var z = new LoadZone
                {
                    Id          = r.Id.Value.ToString(),
                    Name        = string.IsNullOrEmpty(r.Name) ? $"Room {r.Id}" : r.Name,
                    SystemId    = "(default)",
                    SpaceTypeId = string.IsNullOrEmpty(profile.Id) ? "Office" : profile.Id,
                    FloorAreaM2 = areaM2,
                    HeightM     = heightM,
                    OccupantCount = profile.OccupantCountFor(areaM2)
                };
                profile.ApplyTo(z);
                AddPerimeterEnvelope(r, z, construction, envStats);
                return z;
            }
            catch (Exception ex) { StingLog.Warn($"ZoneFromRoom {r.Id}: {ex.Message}"); return null; }
        }

        /// <summary>
        /// Best-effort envelope detection — delegates to the shared
        /// <see cref="StingTools.Core.Hvac.Loads.EnvelopeDetector"/> so the
        /// sustainability annual-energy path reuses the identical conduction +
        /// per-façade solar input (WS A2).
        /// </summary>
        private static void AddPerimeterEnvelope(SpatialElement spatial, LoadZone z,
            StingTools.Core.Hvac.Loads.ConstructionProfile construction,
            EnvelopeBuildStats envStats = null)
            => StingTools.Core.Hvac.Loads.EnvelopeDetector.AddPerimeterEnvelope(spatial, z, construction, envStats);

        /// <summary>
        /// Drop the cached top-level lookup for a document. Called by
        /// <see cref="StingTools.Core.StingToolsApp"/>'s document-closing hook so
        /// the cache doesn't outlive its source document.
        /// </summary>
        public static void InvalidateTopLevelCache(Document doc)
            => StingTools.Core.Hvac.Loads.EnvelopeDetector.InvalidateTopLevelCache(doc);

        private static string ResolveSystemId(Space s)
        {
            try
            {
                string sysId = s.LookupParameter(ParamRegistry.HVC_SYSTEM_ID_TXT)?.AsString();
                if (!string.IsNullOrWhiteSpace(sysId)) return sysId;
                // Group by Zone if available — `Space.Zone` returns the Revit
                // HVAC Zone the space is assigned to. Wrapped because not
                // every project binds Zones.
                // SPACE_ZONE_NAME (every version) — Space.Zone is deprecated in Revit 2027.
                try
                {
                    string zoneName = s.get_Parameter(BuiltInParameter.SPACE_ZONE_NAME)?.AsString();
                    if (!string.IsNullOrWhiteSpace(zoneName)) return zoneName;
                }
                catch (Exception ex) { StingLog.Info($"Block load zone of space {s.Id}: {ex.Message}"); }
                return "(default)";
            }
            catch { return "(default)"; }
        }

        private static int TryReadIntByName(Element el, string name)
        {
            try
            {
                var p = el.LookupParameter(name);
                if (p == null) return 0;
                if (p.StorageType == StorageType.Integer) return p.AsInteger();
                if (p.StorageType == StorageType.Double)  return (int)Math.Round(p.AsDouble());
                return 0;
            }
            catch { return 0; }
        }

        private static double TryReadFlowByName(Element el, string name)
        {
            try
            {
                var p = el.LookupParameter(name);
                if (p == null || p.StorageType != StorageType.Double) return 0;
                return UnitUtils.ConvertFromInternalUnits(p.AsDouble(), UnitTypeId.LitersPerSecond);
            }
            catch { return 0; }
        }

        private static long ParseLong(string s)
        {
            return long.TryParse(s, out long v) ? v : -1;
        }

        /// <summary>
        /// Where a heating pass stamps its per-space peak. NRG_HEATING_LOAD_W
        /// ("design heating load W") is an existing NUMBER parameter bound to
        /// every category, so no new binding is needed. Kept apart from
        /// HVC_PEAK_SENS_W, which every downstream command reads as cooling.
        /// </summary>
        internal const string HeatingPeakParam = "NRG_HEATING_LOAD_W";

        /// <summary>
        /// The engine reports a heating peak as the most-negative hourly
        /// sensible balance (heat leaving the space). Stamps and the panel
        /// show heat loss as a positive demand.
        /// </summary>
        internal static double HeatLossW(double peakSensibleW) => Math.Max(0.0, -peakSensibleW);

        /// <summary>Read a W stamp written by an earlier pass; 0 when absent or unreadable.</summary>
        private static double ReadStampW(Element el, string name)
        {
            if (el == null) return 0;
            try
            {
                var p = el.LookupParameter(name);
                if (p == null || !p.HasValue) return 0;
                if (p.StorageType == StorageType.Double) return p.AsDouble();
                if (p.StorageType == StorageType.Integer) return p.AsInteger();
                return double.TryParse(p.AsString(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : 0;
            }
            catch (Exception ex) { StingLog.Warn($"Block-load read {name} on {el.Id}: {ex.Message}"); return 0; }
        }
    }

    /// <summary>
    /// Hvac_BlockLoadHeating — the same engine on the heating design day.
    /// Stamps NRG_HEATING_LOAD_W (heat loss, positive) and leaves the cooling
    /// stamps alone.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class HvacBlockLoadHeatingCommand : HvacBlockLoadCommand
    {
        protected override bool? ForceCooling => false;
    }
}
