// ══════════════════════════════════════════════════════════════════════════
//  RateProviders.cs — Concrete IRateProvider implementations.
//
//  These providers preserve the priority order of the legacy
//  BOQCostManager.ResolveRate fallback chain (less the COBie type-map
//  provider, removed by DSCH-28: it keyed a COBie category list by Revit
//  category name and never priced anything the CSV had not already priced).
//  New providers (BCIS, Spon's, project rate card) slot in alongside
//  without editing existing code.
//
//  P0 of the Cost Management Implementation Plan.
// ══════════════════════════════════════════════════════════════════════════
using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;
using StingTools.BIMManager;
using StingTools.Core;
using StingTools.Core.Storage;

namespace StingTools.BOQ.Rates
{
    // ──────────────────────────────────────────────────────────────────────
    //  1. Parameter override (priority 100)
    //  Replaces ResolveRate Pass 0 — user wrote CST_UNIT_RATE_UGX directly
    //  via the BOQ panel edit flow, marking CST_RATE_SOURCE = "Override".
    //  Must win over all CSV/default matches so inline edits persist.
    // ──────────────────────────────────────────────────────────────────────
    internal sealed class ParameterOverrideRateProvider : IRateProvider
    {
        public string Id => "param-override";
        public int Priority => 100;
        public bool RequiresNetwork => false;

        public RateLookup Resolve(RateRequest req)
        {
            if (req?.Element == null) return null;
            try
            {
                string stored = ParameterHelpers.GetString(req.Element, "CST_RATE_SOURCE");
                if (!string.Equals(stored, "Override", StringComparison.OrdinalIgnoreCase)) return null;

                string rateStr = ParameterHelpers.GetString(req.Element, "CST_UNIT_RATE_UGX");
                // DSCH-26 — an override may declare the item NIL or INCL rather than price it.
                if (RateOutcomeToken.TryParse(rateStr, out RateOutcome declared, out string includedIn))
                    return new RateLookup
                    {
                        UnitRate = 0,
                        Outcome = declared,
                        IncludedIn = includedIn,
                        CurrencyCode = "UGX",
                        Unit = string.IsNullOrEmpty(req.Unit) ? "each" : req.Unit,
                        SourceId = Id,
                        Confidence = 100,
                        Provenance = "User override via CST_UNIT_RATE_UGX: " + RateOutcomeToken.ToToken(declared, includedIn),
                        MatchedKey = req.CategoryName
                    };
                if (!double.TryParse(rateStr, NumberStyles.Any, CultureInfo.InvariantCulture, out double ovr) || ovr <= 0)
                    return null;

                return new RateLookup
                {
                    UnitRate = ovr,
                    CurrencyCode = "UGX",
                    Unit = string.IsNullOrEmpty(req.Unit) ? "each" : req.Unit,
                    SourceId = Id,
                    Confidence = 100,
                    Provenance = "User override via CST_UNIT_RATE_UGX",
                    MatchedKey = req.CategoryName
                };
            }
            catch (Exception ex)
            {
                StingLog.Warn($"ParameterOverrideRateProvider: {ex.Message}");
                return null;
            }
        }
    }

    // ──────────────────────────────────────────────────────────────────────
    //  1b. Fohlio FF&E procurement rate (priority 96)
    //  Owner-procured FF&E carries the supplier's purchase-order price, and that
    //  price is the truth - not a rate-book average. STING COEXISTS with Fohlio
    //  (link, never duplicate): the rate is read from FOHLIO_UNIT_COST_NR, written
    //  by the official Fohlio Revit add-in or by STING's Fohlio_Import, falling back
    //  to the ES import snapshot. Sits above the material-library / CSV rates so the
    //  Owner's PO price wins, and below an explicit inline override (100).
    // ──────────────────────────────────────────────────────────────────────
    internal sealed class FohlioRateProvider : IRateProvider
    {
        public string Id => "fohlio";
        public int Priority => 96;
        public bool RequiresNetwork => false;

        // An UNBOUND parameter and a bound-but-empty one both read as 0, and this
        // provider treats 0 as "no Fohlio price" either way — correct as a rate
        // decision, useless as a diagnosis. A project that never loaded the shared
        // parameters would see FF&E priced off the rate book with nothing said. Latched
        // so it is one log line per session, not one per element.
        private static int _unboundReported;

        public RateLookup Resolve(RateRequest req)
        {
            if (req?.Element == null) return null;
            try
            {
                double cost = ParameterHelpers.GetDouble(req.Element, ParamRegistry.FOHLIO_UNIT_COST, 0);
                string currency = ParameterHelpers.GetString(req.Element, ParamRegistry.FOHLIO_CURRENCY);

                if (cost <= 0)
                {
                    // Fall back to the snapshot captured at the last Fohlio import, so a
                    // model whose parameter was cleared still prices off the last known PO.
                    var snap = StingFohlioSnapshotSchema.Read(req.Element);
                    if (snap != null && snap.UnitCost > 0)
                    {
                        cost = snap.UnitCost;
                        if (string.IsNullOrEmpty(currency)) currency = snap.Currency;
                    }
                }
                if (cost <= 0) { ReportIfUnbound(req.Element); return null; }

                // A Fohlio price with no recognisable currency is not priced from Fohlio. It was
                // assumed to be USD, so a blank-currency UGX quote of 4,500,000 went into the
                // bill as USD 4,500,000 — an invented currency on a tender figure.
                string iso = StingTools.ExLink.FohlioMoney.NormalizeCurrency(currency);
                if (iso == null)
                {
                    StingLog.Warn($"FohlioRateProvider: element {req.Element?.Id} has a Fohlio cost {cost} but no " +
                                  $"recognisable currency ('{currency}') — not priced from Fohlio; next provider used.");
                    return null;
                }

                return new RateLookup
                {
                    UnitRate = cost,
                    // The registry's FX adapter converts to the document currency.
                    CurrencyCode = iso,
                    Unit = string.IsNullOrEmpty(req.Unit) ? "each" : req.Unit,
                    SourceId = Id,
                    Confidence = 95,
                    Provenance = "Fohlio FF&E procurement",
                    MatchedKey = ParameterHelpers.GetString(req.Element, ParamRegistry.FOHLIO_REF)
                };
            }
            catch (Exception ex)
            {
                StingLog.Warn($"FohlioRateProvider: {ex.Message}");
                return null;
            }
        }

        /// <summary>Say so, once, when FOHLIO_UNIT_COST_NR is not bound on the element at
        /// all — which means this provider can never fire in this model, however much
        /// Fohlio data the project has imported. Distinguished from bound-and-empty,
        /// which is the ordinary "this element is not an FF&amp;E item" case and says
        /// nothing.</summary>
        private static void ReportIfUnbound(Element el)
        {
            if (System.Threading.Interlocked.CompareExchange(ref _unboundReported, 1, 0) != 0) return;
            try
            {
                if (ParameterHelpers.CachedLookup(el, ParamRegistry.FOHLIO_UNIT_COST) != null)
                {
                    // Bound — nothing to report. Release the latch so a later element that
                    // genuinely lacks the binding can still be the one that reports.
                    System.Threading.Interlocked.Exchange(ref _unboundReported, 0);
                    return;
                }
                StingLog.Warn(
                    $"FohlioRateProvider: {ParamRegistry.FOHLIO_UNIT_COST} is not bound in this model, so Owner-procured " +
                    "FF&E cannot be priced from the Fohlio register and will fall through to the material-library / CSV " +
                    "rate. Run Load Shared Parameters to bind it, then re-run the BOQ. (Reported once per session.)");
            }
            catch (Exception ex)
            {
                StingLog.Warn($"FohlioRateProvider unbound check: {ex.Message}");
            }
        }
    }

    // ──────────────────────────────────────────────────────────────────────
    //  2. Extensible Storage override (priority 95)
    //  Reads StingCostRateOverrideSchema. CA-1 — a stored override is in the
    //  project BASE currency (UGX) unless it carries an explicit ovr.Currency;
    //  the registry's currency adapter rebases any non-base code via the one
    //  doc-scoped FX.
    // ──────────────────────────────────────────────────────────────────────
    internal sealed class ExtensibleStorageRateProvider : IRateProvider
    {
        public string Id => "es-override";
        public int Priority => 95;
        public bool RequiresNetwork => false;

        public RateLookup Resolve(RateRequest req)
        {
            if (req?.Element == null) return null;
            try
            {
                var ovr = StingCostRateOverrideSchema.Read(req.Element);
                if (ovr == null) return null;
                if (!string.IsNullOrEmpty(ovr.UnreadableReason))
                {
                    // A v3 entity whose outcome cannot be decoded may be a Nil: never
                    // price from its stored rate. Said out loud; the next provider prices.
                    StingLog.WarnRateLimited("EsOverride.Unreadable",
                        $"ExtensibleStorageRateProvider {req.Element.Id}: {ovr.UnreadableReason} - override ignored.");
                    return null;
                }

                // DSCH-33 - the override's outcome and loading are decided Revit-free
                // (RateOverrideOutcome.Resolve). Z-21b - single-surface waste convention:
                // WASTE is applied on the QUANTITY only (DeriveQuantity reads
                // ovr.WastePercent via WasteFactor), NEVER baked into the rate, or an
                // element would waste twice. The rate carries OVERHEAD + PROFIT, which
                // are rate-side markups. A declared Nil / Included carries neither.
                var answer = RateOverrideOutcome.Resolve(ovr.Rate, ovr.Outcome, ovr.IncludedIn,
                    ovr.OverheadPercent, ovr.ProfitPercent);
                double loadedRate = answer.UnitRate;

                string provenance = string.IsNullOrEmpty(ovr.Note)
                    ? $"ES override by {ovr.StampedBy}"
                    : $"ES override: {ovr.Note}";
                if (ovr.OverheadPercent > 0 || ovr.ProfitPercent > 0)
                    provenance += $" (+{ovr.OverheadPercent:0.#}% OH, +{ovr.ProfitPercent:0.#}% profit)";
                if (ovr.WastePercent > 0)
                    provenance += $" (+{ovr.WastePercent:0.#}% waste on qty)";
                if (ovr.IsLocked)
                    provenance += $" [LOCKED by {ovr.LockedByUser}]";
                if (answer.Outcome != RateOutcome.Priced)
                    provenance = answer.OutcomeText + " - " + provenance;

                return new RateLookup
                {
                    UnitRate = loadedRate,
                    Outcome = answer.Outcome,
                    IncludedIn = answer.IncludedIn,
                    // CA-1 — an ES override that doesn't declare its currency is the
                    // project base (UGX), not GBP. Defaulting to GBP would FX-scale a
                    // UGX-intended override by ~4,700. Explicit ovr.Currency still wins.
                    CurrencyCode = string.IsNullOrEmpty(ovr.Currency) ? RateCurrency.Base : ovr.Currency,
                    Unit = string.IsNullOrEmpty(ovr.Unit) ? "each" : ovr.Unit,
                    SourceId = Id,
                    Confidence = 95,
                    Provenance = provenance,
                    MatchedKey = req.Element.UniqueId
                };
            }
            catch (Exception ex)
            {
                StingLog.Warn($"ExtensibleStorageRateProvider: {ex.Message}");
                return null;
            }
        }
    }

    // ──────────────────────────────────────────────────────────────────────
    //  3. CSV rate provider (priority 90 — category match, 85 — PROD match)
    //  Wraps the existing cost_rates_5d.csv loader. The dictionary is
    //  injected at construction so the registry can swap the source file
    //  without rebuilding the provider.
    // ──────────────────────────────────────────────────────────────────────
    internal sealed class CsvRateProvider : IRateProvider
    {
        private readonly Dictionary<string, (double rate, string unit)> _rates;
        private readonly IReadOnlyDictionary<string, DeclaredRate> _declared;
        private readonly string _sourceFile;

        public string Id => "csv-default";
        public int Priority => 90;
        public bool RequiresNetwork => false;

        public CsvRateProvider(Dictionary<string, (double rate, string unit)> rates, string sourceFile = null,
                               IReadOnlyDictionary<string, DeclaredRate> declared = null)
        {
            _rates = rates ?? new Dictionary<string, (double, string)>(StringComparer.OrdinalIgnoreCase);
            _declared = declared;
            _sourceFile = sourceFile ?? "cost_rates_5d.csv";
        }

        public RateLookup Resolve(RateRequest req)
        {
            if (req == null) return null;

            // The five passes live in CsvRateLookup — Revit-free, so the pass ORDER
            // (the thing K-16b found wrong) is assertable without a Document. This is
            // the present half: unpack the request, call the compute half, pack the
            // answer. No decision is taken here.
            var m = CsvRateLookup.Resolve(_rates, _sourceFile,
                        req.CategoryName, req.Discipline, req.ProdCode,
                        req.SystemType, req.MatCode, _declared);
            if (m == null) return null;

            return new RateLookup
            {
                UnitRate = m.UnitRate,
                CurrencyCode = "UGX",
                Unit = m.Unit,
                SourceId = Id,
                Confidence = m.Confidence,
                ResolutionLevel = m.Level,
                Provenance = m.Provenance,
                MatchedKey = m.MatchedKey,
                Outcome = m.Outcome,           // DSCH-26
                IncludedIn = m.IncludedIn ?? "",
            };
        }
    }

    // ──────────────────────────────────────────────────────────────────────
    //  4. Scheduling4DEngine default provider (priority 60)
    //  Last resort — uses the hard-coded default rates inside the 4D
    //  scheduling engine. Phase P3 of the plan removes this dictionary in
    //  favour of routing 4D through the registry, but until then this
    //  provider keeps behaviour identical to the legacy fallback chain.
    // ──────────────────────────────────────────────────────────────────────
    internal sealed class DefaultRateProvider : IRateProvider
    {
        public string Id => "default-baseline";
        public int Priority => 60;
        public bool RequiresNetwork => false;

        public RateLookup Resolve(RateRequest req)
        {
            if (req == null || string.IsNullOrEmpty(req.CategoryName)) return null;
            try
            {
                if (!Scheduling4DEngine.DefaultCostRates.TryGetValue(req.CategoryName, out var dcr))
                    return null;
                // DSCH-26 / DSCH-34 — the parser (DefaultCostRatesCsv) refuses a bare 0
                // and keeps NOT MEASURED categories out of this table, so a non-positive
                // rate cannot normally arrive; if one does it is "no benchmark", never a
                // declared nil — the line stays unpriced and visible as such.
                if (dcr.ratePerUnit <= 0) return null;

                return new RateLookup
                {
                    UnitRate = dcr.ratePerUnit,
                    // CA-1 — the default baseline (STING_DEFAULT_COST_RATES.csv) holds
                    // USD-magnitude global benchmarks (Walls=85, not ~315,000 UGX). It
                    // was mislabelled UGX, so any category served only by this table
                    // priced ~3,700× too LOW. Label USD; the registry rebases to the
                    // project base via the one doc-scoped FX. A QS who wants UGX-native
                    // defaults edits the higher-priority cost_rates_5d.csv (UGX).
                    CurrencyCode = "USD",
                    Unit = string.IsNullOrEmpty(dcr.unit) ? "each" : dcr.unit,
                    SourceId = Id,
                    Confidence = 60,
                    Provenance = string.IsNullOrEmpty(dcr.description)
                        ? "Scheduling4DEngine default (USD benchmark)"
                        : $"Scheduling4DEngine: {dcr.description} (USD benchmark)",
                    MatchedKey = req.CategoryName
                };
            }
            catch (Exception ex)
            {
                StingLog.Warn($"DefaultRateProvider: {ex.Message}");
                return null;
            }
        }
    }
}
