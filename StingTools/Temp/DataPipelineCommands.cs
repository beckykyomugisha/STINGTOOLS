using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using ClosedXML.Excel;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using StingTools.Core;
using StingTools.Core.Validation;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB.Architecture;

namespace StingTools.Temp
{
    // ════════════════════════════════════════════════════════════════════
    //  Validate Template — C# port of VALIDAT_BIM_TEMPLATE.py (45 checks)
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// BIM template validation command — ports the key checks from VALIDAT_BIM_TEMPLATE.py.
    /// Validates data file integrity, parameter consistency, material completeness,
    /// formula dependencies, schedule definitions, and cross-references.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class ValidateTemplateCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            Document doc = ctx.Doc;

            string dataPath = StingToolsApp.DataPath;
            if (string.IsNullOrEmpty(dataPath) || !Directory.Exists(dataPath))
            {
                TaskDialog.Show("Validate Template",
                    $"Data directory not found: {dataPath}");
                return Result.Failed;
            }

            var results = new List<ValidationResult>();
            var sw = System.Diagnostics.Stopwatch.StartNew();

            // Run all check groups
            CheckDataFileInventory(dataPath, results);
            CheckParameterFile(dataPath, results);
            CheckBindingCoverage(dataPath, results);
            CheckMaterialLibraries(dataPath, results);
            CheckScheduleDefinitions(dataPath, results);
            CheckFormulaDependencies(dataPath, results);
            CheckSchemaConsistency(dataPath, results);
            CheckCategoryBindings(dataPath, results);
            CheckRemapTable(dataPath, results);
            CheckProjectState(doc, results);

            sw.Stop();

            // Summarise
            int passed = results.Count(r => r.Passed);
            int failed = results.Count(r => !r.Passed);
            int critical = results.Count(r => !r.Passed && r.Severity == "CRITICAL");
            int moderate = results.Count(r => !r.Passed && r.Severity == "MODERATE");

            var report = new StringBuilder();
            report.AppendLine("BIM Template Validation Report");
            report.AppendLine(new string('═', 50));
            report.AppendLine($"  Checks run: {results.Count}");
            report.AppendLine($"  Passed:     {passed}");
            report.AppendLine($"  Failed:     {failed}");
            if (critical > 0) report.AppendLine($"  CRITICAL:   {critical}");
            if (moderate > 0) report.AppendLine($"  MODERATE:   {moderate}");
            report.AppendLine($"  Time:       {sw.Elapsed.TotalSeconds:F1}s");
            report.AppendLine();

            // Show failures
            if (failed > 0)
            {
                report.AppendLine("── FAILURES ──");
                foreach (var r in results.Where(r => !r.Passed)
                    .OrderByDescending(r => r.Severity == "CRITICAL")
                    .ThenByDescending(r => r.Severity == "MODERATE"))
                {
                    report.AppendLine($"  [{r.Severity}] {r.CheckName}");
                    report.AppendLine($"           {r.Detail}");
                }
            }

            report.AppendLine();
            report.AppendLine("── ALL CHECKS ──");
            foreach (var r in results)
            {
                string status = r.Passed ? "PASS" : "FAIL";
                report.AppendLine($"  [{status}] {r.CheckName} — {r.Detail}");
            }

            // PERF-010: Declare csvExportPath before the write block so the
            // directory scan below can be replaced with a direct variable reuse.
            string csvExportPath = null;

            // Export to CSV
            try
            {
                string csvPath = OutputLocationHelper.GetRoutedTimestampedPath(doc, "Validation", "STING_Validation", ".csv");
                var csvLines = new List<string> { "Check,Severity,Status,Detail" };
                foreach (var r in results)
                    csvLines.Add($"\"{r.CheckName}\",\"{r.Severity}\",{(r.Passed ? "PASS" : "FAIL")},\"{r.Detail}\"");
                File.WriteAllLines(csvPath, csvLines);
                StingTools.BIMManager.BIMManagerEngine.AutoRegisterExport(doc, csvPath, "RP", "BIM template validation report (45 checks)");
                report.AppendLine($"\nCSV exported: {csvPath}");
                // PERF-010: Capture path here; avoids the Directory.GetFiles scan below.
                csvExportPath = csvPath;
            }
            catch (Exception ex)
            {
                StingLog.Warn($"Validation CSV export: {ex.Message}");
            }

            double passPct = results.Count > 0 ? passed * 100.0 / results.Count : 0;
            var panel = UI.StingResultPanel.Create("Validate Template")
                .SetSubtitle($"Validation: {passed}/{results.Count} checks passed" +
                    (critical > 0 ? $" ({critical} CRITICAL)" : ""))
                .SetOverallPct(passPct)
                .SetRawText(report.ToString());
            if (!string.IsNullOrEmpty(csvExportPath)) panel.SetCsvPath(csvExportPath);

            // Summary section
            panel.AddSection("SUMMARY")
                .RAGBar(passPct, $"{passPct:F0}% passed")
                .Metric("Checks run", results.Count.ToString())
                .MetricHighlight("Passed", passed.ToString())
                .MetricError("Failed", failed.ToString());
            if (critical > 0) panel.MetricError("CRITICAL", critical.ToString());
            if (moderate > 0) panel.MetricWarn("MODERATE", moderate.ToString());
            panel.Metric("Duration", $"{sw.Elapsed.TotalSeconds:F1}s");

            // Failures section
            if (failed > 0)
            {
                panel.AddSection("FAILURES", new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0xC6, 0x28, 0x28)));
                foreach (var r in results.Where(r => !r.Passed)
                    .OrderByDescending(r => r.Severity == "CRITICAL")
                    .ThenByDescending(r => r.Severity == "MODERATE"))
                {
                    panel.PassFail($"[{r.Severity}] {r.CheckName}", false, r.Detail);
                }
            }

            // All checks section
            panel.AddSection("ALL CHECKS");
            foreach (var r in results)
                panel.PassFail(r.CheckName, r.Passed, r.Detail);

            panel.Show();

            StingLog.Info($"ValidateTemplate: {passed}/{results.Count} passed, " +
                $"critical={critical}, time={sw.Elapsed.TotalSeconds:F1}s");
            return Result.Succeeded;
        }

        // ── Check implementations ──────────────────────────────────────

        private void CheckDataFileInventory(string dataPath, List<ValidationResult> results)
        {
            string[] requiredFiles =
            {
                "BLE_MATERIALS.csv", "MEP_MATERIALS.csv", "MR_PARAMETERS.txt",
                "MR_PARAMETERS.csv", "MR_SCHEDULES.csv", "MATERIAL_SCHEMA.json",
                "FORMULAS_WITH_DEPENDENCIES.csv", "SCHEDULE_FIELD_REMAP.csv",
                "BINDING_COVERAGE_MATRIX.csv", "CATEGORY_BINDINGS.csv"
            };

            int found = 0;
            var missing = new List<string>();
            foreach (string f in requiredFiles)
            {
                string path = StingToolsApp.FindDataFile(f);
                if (path != null)
                    found++;
                else
                    missing.Add(f);
            }

            results.Add(new ValidationResult(
                "Data file inventory", "CRITICAL",
                missing.Count == 0,
                missing.Count == 0
                    ? $"All {requiredFiles.Length} files present"
                    : $"Missing: {string.Join(", ", missing)}"));
        }

        /// <summary>Safe file reader — returns null and records error on IO failure.</summary>
        private string[] SafeReadAllLines(string path, string checkName, List<ValidationResult> results)
        {
            try
            {
                return File.ReadAllLines(path);
            }
            catch (Exception ex)
            {
                results.Add(new ValidationResult(checkName, "CRITICAL", false,
                    $"Failed to read file: {ex.Message}"));
                StingLog.Error($"SafeReadAllLines({path}): {ex.Message}", ex);
                return null;
            }
        }

        private void CheckParameterFile(string dataPath, List<ValidationResult> results)
        {
            string path = StingToolsApp.FindDataFile("MR_PARAMETERS.txt");
            if (path == null)
            {
                results.Add(new ValidationResult("Parameter file", "CRITICAL", false, "MR_PARAMETERS.txt not found"));
                return;
            }

            var lines = SafeReadAllLines(path, "Parameter file read", results);
            if (lines == null) return;
            // A shared-parameter file row is "PARAM<TAB>guid<TAB>name<TAB>...". Counting every
            // non-comment line took in the META / GROUP header rows, and the GUID was read from
            // column 0 -- the word "PARAM" -- so no GUID ever parsed and this check always failed.
            var paramRows = lines.Where(l => l.StartsWith("PARAM\t")).Select(l => l.Split('\t')).ToList();
            int paramCount = paramRows.Count;
            results.Add(new ValidationResult("Parameter count", "MODERATE",
                paramCount >= 50,
                $"{paramCount} parameters defined (expected 50+)"));

            int validGuids = paramRows.Count(p => p.Length >= 2 && Guid.TryParse(p[1].Trim(), out _));
            var dupGuids = paramRows.Where(p => p.Length >= 2).GroupBy(p => p[1].Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            results.Add(new ValidationResult("Parameter GUIDs", "MODERATE",
                validGuids == paramCount && dupGuids.Count == 0,
                validGuids == paramCount && dupGuids.Count == 0
                    ? $"All {validGuids} GUIDs valid and unique"
                    : $"{paramCount - validGuids} invalid, {dupGuids.Count} duplicated" +
                      (dupGuids.Count > 0 ? $" (e.g. {dupGuids[0]})" : "")));
        }

        private void CheckBindingCoverage(string dataPath, List<ValidationResult> results)
        {
            string path = StingToolsApp.FindDataFile("BINDING_COVERAGE_MATRIX.csv");
            if (path == null)
            {
                results.Add(new ValidationResult("Binding coverage matrix", "MODERATE", false, "File not found"));
                return;
            }

            var rawLines = SafeReadAllLines(path, Path.GetFileName(path), results);
            if (rawLines == null) return;
            var lines = rawLines.Where(l => !l.StartsWith("#")).ToArray();
            if (lines.Length < 2)
            {
                results.Add(new ValidationResult("BCM row count", "MODERATE", false, "Too few rows"));
                return;
            }

            string[] headers = StingToolsApp.ParseCsvLine(lines[0]);
            int categoryCount = headers.Length - 1; // First column is param name
            int paramRows = lines.Length - 1;

            results.Add(new ValidationResult("BCM dimensions", "MODERATE",
                categoryCount >= 20 && paramRows >= 10,
                $"{paramRows} params × {categoryCount} categories"));

            // Check for empty rows. DSCH-2: the parameter-name cell is never blank or
            // "0", so testing the whole row counted nothing — test the category cells.
            int nameCol = Array.FindIndex(headers, h => h.Trim().TrimStart('﻿')
                .Equals("Parameter_Name", StringComparison.OrdinalIgnoreCase));
            if (nameCol < 0)
                StingLog.Warn($"BINDING_COVERAGE_MATRIX.csv: header lacks column Parameter_Name ({path})");
            int emptyRows = 0;
            for (int i = 1; i < lines.Length; i++)
            {
                var cols = StingToolsApp.ParseCsvLine(lines[i]);
                if (cols.Where((c, ci) => ci != nameCol).All(c => string.IsNullOrWhiteSpace(c) || c == "0"))
                    emptyRows++;
            }
            results.Add(new ValidationResult("BCM empty parameters", "LOW",
                emptyRows == 0,
                emptyRows == 0 ? "No empty rows" : $"{emptyRows} params bound to zero categories"));
        }

        private void CheckMaterialLibraries(string dataPath, List<ValidationResult> results)
        {
            CheckMaterialFile("BLE_MATERIALS.csv", 800, results);
            CheckMaterialFile("MEP_MATERIALS.csv", 400, results);
        }

        private void CheckMaterialFile(string fileName, int expectedMin, List<ValidationResult> results)
        {
            string path = StingToolsApp.FindDataFile(fileName);
            if (path == null)
            {
                results.Add(new ValidationResult($"{fileName}", "CRITICAL", false, "File not found"));
                return;
            }

            var rawLines = SafeReadAllLines(path, Path.GetFileName(path), results);
            if (rawLines == null) return;
            var lines = rawLines.Where(l => !l.StartsWith("#")).ToArray();
            int rowCount = lines.Length - 1; // exclude header

            results.Add(new ValidationResult($"{fileName} row count", "MODERATE",
                rowCount >= expectedMin,
                $"{rowCount} materials (expected {expectedMin}+)"));

            // Check header completeness
            if (lines.Length > 0)
            {
                var headers = StingToolsApp.ParseCsvLine(lines[0]);
                bool hasName = headers.Any(h => h.IndexOf("Name", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    h.IndexOf("MAT_CODE", StringComparison.OrdinalIgnoreCase) >= 0);
                bool hasColor = headers.Any(h => h.IndexOf("Color", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    h.IndexOf("COLOUR", StringComparison.OrdinalIgnoreCase) >= 0);

                results.Add(new ValidationResult($"{fileName} schema", "MODERATE",
                    hasName,
                    $"{headers.Length} columns, Name={hasName}, Color={hasColor}"));
            }

            // Check for duplicate material codes. DSCH-2: read MAT_CODE by name — the
            // positional cols[0] is SOURCE_SHEET, which reported ~800 false duplicates.
            if (lines.Length > 1)
            {
                var table = CsvTable.Parse(lines, StingToolsApp.ParseCsvLine);
                if (!table.Has("MAT_CODE"))
                {
                    StingLog.Warn($"{fileName}: header lacks column MAT_CODE — duplicate check skipped ({path})");
                    return;
                }
                var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int dupes = 0;
                foreach (var row in table.Rows)
                {
                    string code = row["MAT_CODE"];
                    if (!string.IsNullOrWhiteSpace(code))
                    {
                        if (!codes.Add(code)) dupes++;
                    }
                }
                results.Add(new ValidationResult($"{fileName} duplicates", "MODERATE",
                    dupes == 0,
                    dupes == 0 ? "No duplicate codes" : $"{dupes} duplicate material codes"));
            }
        }

        private void CheckScheduleDefinitions(string dataPath, List<ValidationResult> results)
        {
            string path = StingToolsApp.FindDataFile("MR_SCHEDULES.csv");
            if (path == null)
            {
                results.Add(new ValidationResult("Schedule definitions", "MODERATE", false, "File not found"));
                return;
            }

            var rawLines = SafeReadAllLines(path, Path.GetFileName(path), results);
            if (rawLines == null) return;
            var lines = rawLines.Where(l => !l.StartsWith("#")).ToArray();
            int schedCount = lines.Length - 1;

            results.Add(new ValidationResult("Schedule count", "MODERATE",
                schedCount >= 100,
                $"{schedCount} schedules defined (expected 100+)"));

            // Check for required columns
            if (lines.Length > 0)
            {
                var headers = StingToolsApp.ParseCsvLine(lines[0]);
                bool hasName = headers.Any(h => h.IndexOf("Name", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    h.IndexOf("Schedule", StringComparison.OrdinalIgnoreCase) >= 0);
                bool hasCategory = headers.Any(h => h.IndexOf("Category", StringComparison.OrdinalIgnoreCase) >= 0);

                results.Add(new ValidationResult("Schedule schema", "MODERATE",
                    hasName && hasCategory,
                    $"Columns: {headers.Length}, Name={hasName}, Category={hasCategory}"));
            }
        }

        private void CheckFormulaDependencies(string dataPath, List<ValidationResult> results)
        {
            string path = StingToolsApp.FindDataFile("FORMULAS_WITH_DEPENDENCIES.csv");
            if (path == null)
            {
                results.Add(new ValidationResult("Formula file", "MODERATE", false, "File not found"));
                return;
            }

            var rawLines = SafeReadAllLines(path, Path.GetFileName(path), results);
            if (rawLines == null) return;
            var lines = rawLines.Where(l => !l.StartsWith("#")).ToArray();
            int formulaCount = lines.Length - 1;

            results.Add(new ValidationResult("Formula count", "MODERATE",
                formulaCount >= 100,
                $"{formulaCount} formulas (expected 100+)"));

            // Check for dependency levels (cycle detection proxy)
            if (lines.Length > 1)
            {
                var headers = StingToolsApp.ParseCsvLine(lines[0]);
                // DSCH-2: exact column name, not the first header containing "Dep"/"Level".
                int depIdx = Array.FindIndex(headers, h => h.Trim().TrimStart('﻿')
                    .Equals("Dependency_Level", StringComparison.OrdinalIgnoreCase));
                if (depIdx < 0)
                    StingLog.Warn($"FORMULAS_WITH_DEPENDENCIES.csv: header lacks column Dependency_Level ({path})");

                if (depIdx >= 0)
                {
                    int maxLevel = 0;
                    int invalidLevels = 0;
                    for (int i = 1; i < lines.Length; i++)
                    {
                        var cols = StingToolsApp.ParseCsvLine(lines[i]);
                        if (cols.Length > depIdx && int.TryParse(cols[depIdx], out int level))
                        {
                            if (level > maxLevel) maxLevel = level;
                        }
                        else
                        {
                            invalidLevels++;
                        }
                    }

                    results.Add(new ValidationResult("Formula dependency depth", "MODERATE",
                        maxLevel <= 10,
                        $"Max depth: {maxLevel}, invalid levels: {invalidLevels}"));
                }
            }
        }

        private void CheckSchemaConsistency(string dataPath, List<ValidationResult> results)
        {
            string path = StingToolsApp.FindDataFile("MATERIAL_SCHEMA.json");
            if (path == null)
            {
                results.Add(new ValidationResult("Material schema", "MODERATE", false, "File not found"));
                return;
            }

            try
            {
                string json = File.ReadAllText(path);
                var schema = JObject.Parse(json);

                // Check metadata
                var meta = schema["_metadata"];
                string version = meta?["version"]?.ToString() ?? "unknown";
                results.Add(new ValidationResult("Schema version", "LOW",
                    !string.IsNullOrEmpty(version),
                    $"Version: {version}"));

                // Check column definitions
                var columns = schema["columns"] ?? schema["fields"];
                int colCount = 0;
                if (columns is JArray arr)
                    colCount = arr.Count;
                else if (columns is JObject obj)
                    colCount = obj.Count;
                else
                    // DSCH round 5: MATERIAL_SCHEMA.json declares required_columns /
                    // optional_columns, never "columns" or "fields", so this always
                    // reported "0 columns defined" as a failure.
                    colCount = ((schema["required_columns"] as JArray)?.Count ?? 0)
                             + ((schema["optional_columns"] as JArray)?.Count ?? 0);

                results.Add(new ValidationResult("Schema columns", "MODERATE",
                    colCount >= 20,
                    $"{colCount} columns defined (expected 20+)"));
            }
            catch (Exception ex)
            {
                results.Add(new ValidationResult("Schema parse", "CRITICAL", false,
                    $"JSON parse error: {ex.Message}"));
            }
        }

        private void CheckCategoryBindings(string dataPath, List<ValidationResult> results)
        {
            string path = StingToolsApp.FindDataFile("CATEGORY_BINDINGS.csv");
            if (path == null)
            {
                results.Add(new ValidationResult("Category bindings", "MODERATE", false, "File not found"));
                return;
            }

            var rawLines = SafeReadAllLines(path, Path.GetFileName(path), results);
            if (rawLines == null) return;
            var lines = rawLines.Where(l => !l.StartsWith("#")).ToArray();
            int bindingCount = lines.Length - 1;

            results.Add(new ValidationResult("Binding count", "MODERATE",
                bindingCount >= 5000,
                $"{bindingCount} bindings (expected 5000+)"));

            // Check for required columns
            if (lines.Length > 0)
            {
                var headers = StingToolsApp.ParseCsvLine(lines[0]);
                bool hasParam = headers.Any(h =>
                    h.IndexOf("Param", StringComparison.OrdinalIgnoreCase) >= 0);
                bool hasCat = headers.Any(h =>
                    h.IndexOf("Category", StringComparison.OrdinalIgnoreCase) >= 0);
                bool hasType = headers.Any(h =>
                    h.IndexOf("Binding_Type", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    h.IndexOf("Type", StringComparison.OrdinalIgnoreCase) >= 0);

                results.Add(new ValidationResult("Bindings schema", "MODERATE",
                    hasParam && hasCat,
                    $"Param={hasParam}, Category={hasCat}, Type={hasType}"));
            }
        }

        private void CheckRemapTable(string dataPath, List<ValidationResult> results)
        {
            string path = StingToolsApp.FindDataFile("SCHEDULE_FIELD_REMAP.csv");
            if (path == null)
            {
                results.Add(new ValidationResult("Schedule field remap", "LOW", false, "File not found"));
                return;
            }

            var rawLines = SafeReadAllLines(path, Path.GetFileName(path), results);
            if (rawLines == null) return;
            var lines = rawLines.Where(l => !l.StartsWith("#")).ToArray();
            int remapCount = lines.Length - 1;

            results.Add(new ValidationResult("Remap entries", "LOW",
                remapCount >= 10,
                $"{remapCount} field remaps defined"));
        }

        private void CheckProjectState(Document doc, List<ValidationResult> results)
        {
            // Check shared parameters are loaded
            int sharedParams = 0;
            try
            {
                var defFile = doc.Application.OpenSharedParameterFile();
                if (defFile != null)
                {
                    foreach (DefinitionGroup grp in defFile.Groups)
                        sharedParams += grp.Definitions.Size;
                }
            }
            catch (Exception ex) { StingLog.Warn($"OpenSharedParameterFile: {ex.Message}"); }

            results.Add(new ValidationResult("Shared params loaded", "MODERATE",
                sharedParams >= 50,
                $"{sharedParams} shared parameters in file"));

            // Check project info
            var pi = doc.ProjectInformation;
            bool hasName = !string.IsNullOrWhiteSpace(pi?.Name);
            bool hasNumber = !string.IsNullOrWhiteSpace(pi?.Number);
            results.Add(new ValidationResult("Project information", "LOW",
                hasName && hasNumber,
                $"Name: {(hasName ? pi.Name : "EMPTY")}, Number: {(hasNumber ? pi.Number : "EMPTY")}"));

            // Check views
            int viewCount = new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .Cast<View>()
                .Count(v => !v.IsTemplate);
            results.Add(new ValidationResult("View count", "LOW",
                viewCount > 0,
                $"{viewCount} views in project"));

            // Check if the primary tag parameter exists
            bool hasTagParam = false;
            var elems = new FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .Where(e => e.Category != null && e.Category.HasMaterialQuantities)
                .Take(5);
            foreach (var elem in elems)
            {
                if (elem.LookupParameter(ParamRegistry.TAG1) != null)
                {
                    hasTagParam = true;
                    break;
                }
            }
            results.Add(new ValidationResult("Tag parameters bound", "MODERATE",
                hasTagParam,
                hasTagParam ? $"{ParamRegistry.TAG1} found on elements" : $"{ParamRegistry.TAG1} NOT bound — run Load Params"));
        }
    }

    /// <summary>Validation check result.</summary>
    internal class ValidationResult
    {
        public string CheckName { get; }
        public string Severity { get; }
        public bool Passed { get; }
        public string Detail { get; }

        public ValidationResult(string checkName, string severity, bool passed, string detail)
        {
            CheckName = checkName;
            Severity = severity;
            Passed = passed;
            Detail = detail;
        }
    }

    // ════════════════════════════════════════════════════════════════════
    //  Dynamic Bindings — load from CSV instead of hardcode
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Add the categories the binding spec (RESOLVED_BINDINGS.csv, with project profiles)
    /// gives each scoped parameter: create missing bindings, widen existing ones, never
    /// remove. Universal parameters are left to Load Shared Parameters.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class DynamicBindingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            Document doc = ctx.Doc;

            // PARAM-11: bind from the spec Load Shared Parameters uses (RESOLVED_BINDINGS.csv,
            // plus any project binding profiles), not CATEGORY_BINDINGS.csv. That file is the
            // resolver's hand-authored input -- the resolver honours only its Yes rows -- and
            // read wholesale it put 1,141 parameters on Generic Models as TYPE parameters.
            if (!SharedParamGuids.HasResolvedSpec)
            {
                TaskDialog.Show("Dynamic Bindings",
                    "RESOLVED_BINDINGS.csv could not be loaded, so there is no binding spec to apply.\n" +
                    $"Searched: {StingToolsApp.DataPath}");
                return Result.Failed;
            }
            var spec = SharedParamGuids.WithProfiles(doc, SharedParamGuids.ResolvedScopedBindings);
            var bindingGroups = new Dictionary<string, List<(string category, string bindType)>>(
                StringComparer.OrdinalIgnoreCase);
            int specRows = 0;
            foreach (var kvp in spec)
            {
                var list = new List<(string, string)>();
                foreach (var bic in kvp.Value ?? Array.Empty<BuiltInCategory>())
                {
                    string catName = null;
                    try { catName = Category.GetCategory(doc, bic)?.Name; }
                    catch (Exception ex) { StingLog.Warn($"DynamicBindings category {bic}: {ex.Message}"); }
                    if (!string.IsNullOrEmpty(catName)) { list.Add((catName, "Instance")); specRows++; }
                }
                if (list.Count > 0) bindingGroups[kvp.Key] = list;
            }

            TaskDialog confirm = new TaskDialog("Dynamic Bindings");
            confirm.MainInstruction = $"Add missing categories for {bindingGroups.Count} parameters";
            confirm.MainContent = "Source: RESOLVED_BINDINGS.csv (the spec Load Shared Parameters binds from)\n" +
                $"Category bindings: {specRows}\n" +
                $"Universal parameters ({SharedParamGuids.ResolvedUniversalParams.Count}) are left to Load Shared Parameters.\n\n" +
                "Creates missing bindings and adds missing categories.\n" +
                "Nothing is removed; Reconcile Bindings narrows to the spec.";
            confirm.CommonButtons = TaskDialogCommonButtons.Ok | TaskDialogCommonButtons.Cancel;
            if (confirm.Show() == TaskDialogResult.Cancel)
                return Result.Cancelled;

            // Open shared parameter file
            var defFile = doc.Application.OpenSharedParameterFile();
            if (defFile == null)
            {
                TaskDialog.Show("Dynamic Bindings",
                    "No shared parameter file set.\n" +
                    "Set it in Manage → Shared Parameters first.");
                return Result.Failed;
            }

            int bound = 0;
            int skipped = 0;
            int failed = 0;

            // PERF-R15: Pre-build definition index to avoid O(groups×defs) per param lookup
            var defIndex = new Dictionary<string, ExternalDefinition>(StringComparer.OrdinalIgnoreCase);
            foreach (DefinitionGroup grp in defFile.Groups)
                foreach (Definition d in grp.Definitions)
                    if (d is ExternalDefinition ed && !defIndex.ContainsKey(d.Name))
                        defIndex[d.Name] = ed;

            // PERF-005: Pre-build category dictionary ONCE before the binding loop.
            // FindCategory() was called per (paramName × catName) combination — O(bindings × categories)
            // linear scans of doc.Settings.Categories.  Dictionary gives O(1) lookup.
            var catDictDynamic = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
            foreach (Category c in doc.Settings.Categories)
                catDictDynamic[c.Name] = c;

            using (Transaction tx = new Transaction(doc, "STING Dynamic Parameter Bindings"))
            {
                tx.Start();

                foreach (var kvp in bindingGroups)
                {
                    string paramName = kvp.Key;
                    var targets = kvp.Value;

                    // Find definition in pre-built index (O(1) instead of O(n))
                    defIndex.TryGetValue(paramName, out ExternalDefinition def);
                    if (def == null)
                    {
                        skipped++;
                        continue;
                    }

                    // Build category set — PERF-005: O(1) dictionary lookup
                    // Exclude OST_Materials — materials use native Revit properties, not shared params
                    var catSet = doc.Application.Create.NewCategorySet();
                    foreach (var (catName, _) in targets)
                    {
                        if (catName.Equals("Materials", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (catDictDynamic.TryGetValue(catName, out Category cat))
                            catSet.Insert(cat);
                    }

                    if (catSet.Size == 0)
                    {
                        skipped++;
                        continue;
                    }

                    // Determine binding type (most common in group)
                    bool isType = targets.Count(t =>
                        t.bindType.Equals("Type", StringComparison.OrdinalIgnoreCase)) >
                        targets.Count / 2;

                    try
                    {
                        ElementBinding existingBinding = doc.ParameterBindings.get_Item(def) as ElementBinding;
                        if (existingBinding != null)
                        {
                            // Add missing categories to existing binding
                            bool modified = false;
                            var iter = catSet.GetEnumerator();
                            while (iter.MoveNext())
                            {
                                Category cat = iter.Current as Category;
                                if (cat != null && !existingBinding.Categories.Contains(cat))
                                {
                                    existingBinding.Categories.Insert(cat);
                                    modified = true;
                                }
                            }
                            if (modified)
                            {
                                doc.ParameterBindings.ReInsert(def, existingBinding);
                                bound++;
                            }
                            else
                            {
                                skipped++;
                            }
                        }
                        else
                        {
                            // Create new binding
                            ElementBinding binding = isType
                                ? (ElementBinding)doc.Application.Create.NewTypeBinding(catSet)
                                : (ElementBinding)doc.Application.Create.NewInstanceBinding(catSet);

                            if (doc.ParameterBindings.Insert(def, binding))
                                bound++;
                            else
                                failed++;
                        }
                    }
                    catch (Exception ex2)
                    {
                        failed++;
                        StingLog.Warn($"Bind '{paramName}': {ex2.Message}");
                    }
                }

                tx.Commit();
            }

            TaskDialog.Show("Dynamic Bindings",
                $"Bound: {bound}\nSkipped: {skipped} (existing or not found)\nFailed: {failed}");
            StingLog.Info($"DynamicBindings: bound={bound}, skipped={skipped}, failed={failed}");
            return Result.Succeeded;
        }

        // DEAD-001: FindDefinition removed — superseded by pre-built defIndex dictionary (above).
        // DEAD-001: FindCategory removed — superseded by pre-built catDictDynamic dictionary (above).
    }

    // ════════════════════════════════════════════════════════════════════
    //  Schema Validate — validate data files against MATERIAL_SCHEMA.json
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Validate BLE_MATERIALS.csv and MEP_MATERIALS.csv against MATERIAL_SCHEMA.json.
    /// Checks column presence, data types, required fields, and value ranges.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class SchemaValidateCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            string schemaPath = StingToolsApp.FindDataFile("MATERIAL_SCHEMA.json");
            if (schemaPath == null)
            {
                TaskDialog.Show("Schema Validate",
                    "MATERIAL_SCHEMA.json not found.");
                return Result.Failed;
            }

            JObject schema;
            try
            {
                schema = JObject.Parse(File.ReadAllText(schemaPath));
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Schema Validate", $"Schema parse error: {ex.Message}");
                return Result.Failed;
            }

            var report = new StringBuilder();
            report.AppendLine("Material Schema Validation");
            report.AppendLine(new string('═', 50));

            // Get expected columns from schema
            var expectedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var requiredColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool cellsMustBeFilled = true;

            var columns = schema["columns"] ?? schema["fields"];
            if (columns is JArray colArray)
            {
                foreach (var col in colArray)
                {
                    string name = col["name"]?.ToString() ?? col.ToString();
                    expectedColumns.Add(name);
                    if (col["required"]?.Value<bool>() == true)
                        requiredColumns.Add(name);
                }
            }
            else if (columns is JObject colObj)
            {
                foreach (var prop in colObj.Properties())
                {
                    expectedColumns.Add(prop.Name);
                    if (prop.Value["required"]?.Value<bool>() == true)
                        requiredColumns.Add(prop.Name);
                }
            }
            else
            {
                // DSCH round 5: the shipped schema's own shape. Without this branch
                // both sets stayed empty and the validation checked nothing.
                // required_columns there means "the file carries this column", not
                // "every cell is filled" (most material rows leave most properties
                // blank), so only column presence is checked for this shape.
                cellsMustBeFilled = false;
                foreach (var t in schema["required_columns"] as JArray ?? new JArray())
                {
                    expectedColumns.Add(t.ToString());
                    requiredColumns.Add(t.ToString());
                }
                foreach (var t in schema["optional_columns"] as JArray ?? new JArray())
                    expectedColumns.Add(t.ToString());
            }

            report.AppendLine($"Schema: {expectedColumns.Count} columns, {requiredColumns.Count} required");
            report.AppendLine();

            // Validate each material file
            int totalIssues = 0;
            totalIssues += ValidateFile("BLE_MATERIALS.csv", expectedColumns, requiredColumns, report, cellsMustBeFilled);
            totalIssues += ValidateFile("MEP_MATERIALS.csv", expectedColumns, requiredColumns, report, cellsMustBeFilled);

            TaskDialog td = new TaskDialog("Schema Validate");
            td.MainInstruction = totalIssues == 0
                ? "All material files match schema"
                : $"{totalIssues} schema violations found";
            td.MainContent = report.ToString();
            td.Show();

            return Result.Succeeded;
        }

        private int ValidateFile(string fileName, HashSet<string> expectedCols,
            HashSet<string> requiredCols, StringBuilder report, bool cellsMustBeFilled = true)
        {
            string path = StingToolsApp.FindDataFile(fileName);
            if (path == null)
            {
                report.AppendLine($"── {fileName}: NOT FOUND ──");
                return 1;
            }

            string[] rawLines;
            try
            {
                rawLines = File.ReadAllLines(path);
            }
            catch (Exception ex)
            {
                report.AppendLine($"── {fileName}: READ ERROR — {ex.Message} ──");
                StingLog.Error($"ValidateFile({fileName}): {ex.Message}", ex);
                return 1;
            }
            var lines = rawLines.Where(l => !l.StartsWith("#")).ToArray();
            if (lines.Length < 2)
            {
                report.AppendLine($"── {fileName}: EMPTY ──");
                return 1;
            }

            var headers = StingToolsApp.ParseCsvLine(lines[0]);
            var headerSet = new HashSet<string>(headers, StringComparer.OrdinalIgnoreCase);

            report.AppendLine($"── {fileName} ({lines.Length - 1} rows, {headers.Length} cols) ──");

            int issues = 0;

            // Check for missing required columns
            var missingRequired = requiredCols.Where(c => !headerSet.Contains(c)).ToList();
            if (missingRequired.Count > 0)
            {
                report.AppendLine($"  MISSING REQUIRED: {string.Join(", ", missingRequired.Take(10))}");
                issues += missingRequired.Count;
            }

            // Check for missing expected columns
            var missingExpected = expectedCols.Where(c => !headerSet.Contains(c)).ToList();
            if (missingExpected.Count > 0 && missingExpected.Count != missingRequired.Count)
            {
                int extra = missingExpected.Count - missingRequired.Count;
                report.AppendLine($"  Missing optional: {extra} columns");
            }

            // Check for extra columns not in schema
            var extraCols = headers.Where(h => !expectedCols.Contains(h)).ToList();
            if (extraCols.Count > 0)
            {
                report.AppendLine($"  Extra columns (not in schema): {extraCols.Count}");
            }

            // Sample data quality: check first 100 rows for empty required fields
            int emptyRequired = 0;
            for (int i = 1; cellsMustBeFilled && i < Math.Min(lines.Length, 101); i++)
            {
                var cols = StingToolsApp.ParseCsvLine(lines[i]);
                foreach (string req in requiredCols)
                {
                    int idx = Array.FindIndex(headers, h =>
                        h.Equals(req, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0 && idx < cols.Length && string.IsNullOrWhiteSpace(cols[idx]))
                        emptyRequired++;
                }
            }

            if (emptyRequired > 0)
            {
                report.AppendLine($"  Empty required fields: {emptyRequired} (in first 100 rows)");
                issues += emptyRequired;
            }

            if (issues == 0)
                report.AppendLine("  All checks passed");

            report.AppendLine();
            return issues;
        }
    }

    // ════════════════════════════════════════════════════════════════════
    //  BOQ Export Command — Professional Bill of Quantities
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Exports a professionally formatted Bill of Quantities (BOQ) as Excel (.xlsx)
    /// matching standard Ugandan/East African QS practice. Multi-sheet workbook:
    ///   Cover Page → Bill Sheets per discipline → Collection pages →
    ///   Bill Summaries → Main Summary with Contingencies + VAT.
    /// Columns: ITEM | DESCRIPTION | QTY | UNIT | RATE (UGX) | AMOUNT (UGX)
    /// Items use letter codes (A, B, C...). Sections end with "TO COLLECTION"
    /// or "TO SUMMARY". Full Excel formatting: bold headers, borders, merged cells,
    /// number formats (#,##0), print settings. Zero manual editing required after export.
    /// </summary>
    // P0-7 — RETIRED. This legacy exporter ran its own DiscMap + BOQ_TEMPLATE.csv
    // rate logic, a cost fork that drifted from the BOQ Cost Manager. No dispatch
    // tag routes here any more ("BOQExport" and "BOQExportLegacy" both resolve to
    // the canonical BOQ.BOQExportCommand). The class is left compiled but
    // unreferenced (it shares helpers with other DataPipeline commands in this
    // file); do not wire new tags to it. Use BOQ.BOQExportCommand instead.
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class BOQExportCommand : IExternalCommand
    {
        // ── Discipline to Bill Number mapping ──
        // Based on standard Ugandan MEP BOQ practice (see reference BOQs)
        private static readonly Dictionary<string, (int billNo, string billTitle)> BillMap =
            new Dictionary<string, (int, string)>(StringComparer.OrdinalIgnoreCase)
        {
            { "E", (1, "ELECTRICAL INSTALLATIONS") },
            { "LV", (1, "ELECTRICAL INSTALLATIONS") },
            { "M", (2, "MECHANICAL INSTALLATIONS") },
            { "P", (3, "PLUMBING INSTALLATIONS") },
            { "FP", (4, "FIRE FIGHTING INSTALLATIONS") },
            { "A", (5, "ARCHITECTURAL WORKS") },
            { "S", (6, "STRUCTURAL WORKS") },
            { "G", (7, "GENERAL WORKS") },
        };

        // ── Category → discipline mapping for items without DISC token ──
        // Delegates to TagConfig.DiscMap as single source of truth, with BOQ-specific fallbacks
        private static Dictionary<string, string> _categoryDiscCache;
        private static Dictionary<string, string> CategoryDisc
        {
            get
            {
                if (_categoryDiscCache != null) return _categoryDiscCache;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                // Pull from TagConfig.DiscMap (the authoritative source for all category→discipline mappings)
                foreach (var kvp in TagConfig.DiscMap)
                    map[kvp.Key] = kvp.Value;
                // BOQ-specific additions not in TagConfig (architecture categories)
                if (!map.ContainsKey("Stairs")) map["Stairs"] = "A";
                if (!map.ContainsKey("Ramps")) map["Ramps"] = "A";
                if (!map.ContainsKey("Railings")) map["Railings"] = "A";
                if (!map.ContainsKey("Topography")) map["Topography"] = "G";
                _categoryDiscCache = map;
                return map;
            }
        }

        // ── Standard percentages (Uganda) ──
        private const double ContingencyPercent = 0.05; // 5%
        private const double VATPercent = 0.18;         // 18% Uganda standard

        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            var doc = ctx.Doc;

            StingLog.Info("BOQ Export starting...");

            // ── Collect all taggable elements ──
            var allElems = new FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .Where(e => e.Category != null && e.Category.HasMaterialQuantities)
                .ToList();

            if (allElems.Count == 0)
            {
                TaskDialog.Show("BOQ Export", "No taggable elements found in project.");
                return Result.Succeeded;
            }

            // ── Calculate GIA from rooms ──
            var rooms = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Rooms)
                .WhereElementIsNotElementType()
                .Cast<Autodesk.Revit.DB.Architecture.Room>()
                .Where(r => r.Area > 0)
                .ToList();
            double giaM2 = rooms.Sum(r => r.Area) * 0.092903; // sqft to m²

            // ── DAT-007: Load rate defaults from BOQ_TEMPLATE.csv SECTION 8 ──
            var rateDefaults = LoadRateDefaults();
            int rateDefaultsApplied = 0;

            // ── Load NRM2 description templates + TAG7 integration settings ──
            BOQDescriptionEngine.LoadTemplates();
            // 3-layer paragraph catalogue (built-in + company library + project custom)
            BOQDescriptionEngine.LoadParagraphTemplates(doc);
            BOQDescriptionEngine.LoadMaterialLinks(doc);
            int tag7DescCount = 0;
            int paragraphDescCount = 0;

            // ── Build BOQ items ──
            var boqItems = new List<BOQItem>();
            int warnings = 0;
            int zeroCostCount = 0;
            int noDescCount = 0;
            int processed = 0;
            foreach (Element el in allElems)
            {
                if (++processed % 500 == 0)
                {
                    if (EscapeChecker.IsEscapePressed()) { StingLog.Info("BOQ export cancelled by user."); break; }
                    StingLog.Info($"BOQ export: processed {processed} elements...");
                }
                try
                {
                    string catName = el.Category?.Name ?? "Uncategorised";
                    var item = new BOQItem
                    {
                        ElementId = el.Id.Value,
                        Category = catName,
                        FamilyName = ParameterHelpers.GetFamilyName(el),
                        TypeName = ParameterHelpers.GetFamilySymbolName(el),
                        Description = ParameterHelpers.GetString(el, "ASS_DESCRIPTION_TXT"),
                        Tag = ParameterHelpers.GetString(el, ParamRegistry.TAG1),
                        Discipline = ParameterHelpers.GetString(el, ParamRegistry.DISC),
                        Level = ParameterHelpers.GetString(el, ParamRegistry.LVL),
                        Location = ParameterHelpers.GetString(el, ParamRegistry.LOC),
                        Zone = ParameterHelpers.GetString(el, ParamRegistry.ZONE),
                        System = ParameterHelpers.GetString(el, ParamRegistry.SYS),
                        Unit = ParameterHelpers.GetString(el, "ASS_PMT_INV_UNIT_TXT"),
                    };

                    // Read identity from type
                    ElementType eType = doc.GetElement(el.GetTypeId()) as ElementType;
                    if (eType != null)
                    {
                        if (string.IsNullOrEmpty(item.Description))
                            item.Description = eType.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION)?.AsString() ?? "";
                    }

                    // Resolve discipline: STING token → category fallback
                    if (string.IsNullOrEmpty(item.Discipline))
                        CategoryDisc.TryGetValue(catName, out item.Discipline);
                    if (string.IsNullOrEmpty(item.Discipline))
                        item.Discipline = "G";

                    // Resolve level
                    if (string.IsNullOrEmpty(item.Level))
                        item.Level = ParameterHelpers.GetLevelCode(doc, el);

                    // ── Measure true quantities from Revit geometry ──
                    MeasureRevitQuantities(el, item);

                    // Read cost parameters
                    item.UnitPrice = ReadDouble(el, "ASS_CST_UNIT_PRICE_UGX_NR");
                    item.Quantity = ReadDouble(el, "ASS_CST_QUANTITY_NR");
                    if (item.Quantity == 0) item.Quantity = 1;

                    // DAT-007: Apply rate default when unit price is empty
                    if (item.UnitPrice == 0 && rateDefaults.Count > 0)
                    {
                        string prodCode = ParameterHelpers.GetString(el, ParamRegistry.PROD);
                        if (!string.IsNullOrEmpty(prodCode) &&
                            rateDefaults.TryGetValue(prodCode, out double defaultRate))
                        {
                            item.UnitPrice = defaultRate;
                            rateDefaultsApplied++;
                        }
                    }

                    item.TotalCost = ReadDouble(el, "ASS_CST_TOTAL_UGX_NR");
                    if (item.TotalCost == 0 && item.UnitPrice > 0)
                        item.TotalCost = item.UnitPrice * item.Quantity;

                    // Generate unit if empty — SECTION 11 rules, then hardcoded fallback
                    if (string.IsNullOrEmpty(item.Unit))
                        item.Unit = BOQDescriptionEngine.InferUnitForCategory(catName);

                    // Use Revit measured qty as the primary quantity for linear/area items
                    if (item.MeasuredLength_m > 0 && (item.Unit == "LM" || item.Unit == "m"))
                    {
                        item.Quantity = Math.Round(item.MeasuredLength_m, 1);
                        item.Unit = "LM";
                    }
                    else if (item.MeasuredArea_m2 > 0 && (item.Unit == "SM" || item.Unit == "m\u00B2"))
                    {
                        item.Quantity = Math.Round(item.MeasuredArea_m2, 1);
                        item.Unit = "SM";
                    }

                    // Recalculate total from measured qty × rate
                    if (item.TotalCost == 0 && item.UnitPrice > 0)
                        item.TotalCost = item.UnitPrice * item.Quantity;

                    // Data quality tracking
                    if (item.TotalCost == 0 && item.UnitPrice == 0) zeroCostCount++;
                    if (string.IsNullOrEmpty(item.Description)) noDescCount++;

                    boqItems.Add(item);
                }
                catch (Exception ex)
                {
                    StingLog.Warn($"BOQ item {el.Id}: {ex.Message}");
                    warnings++;
                }
            }

            // ── Group by Bill (discipline) → Level → System/Category → Type ──
            var billGroups = boqItems
                .GroupBy(b =>
                {
                    if (BillMap.TryGetValue(b.Discipline, out var bm))
                        return (bm.billNo, bm.billTitle);
                    return (99, "GENERAL WORKS");
                })
                .OrderBy(g => g.Key.Item1)
                .ToList();

            // ═══════════════════════════════════════════════════════════════
            //  BUILD EXCEL WORKBOOK
            // ═══════════════════════════════════════════════════════════════
            using var wb = new XLWorkbook();
            double grandTotal = 0;
            var billTotals = new List<(int billNo, string title, double total)>();

            // ── Project info ──
            string projInfo = "";
            try { projInfo = doc.ProjectInformation?.Name ?? ""; } catch (Exception ex) { StingLog.Warn($"Read project information name: {ex.Message}"); }

            // ═══════════════════════════════════════════════════════════════
            //  COVER PAGE
            // ═══════════════════════════════════════════════════════════════
            var coverWs = wb.AddWorksheet("Cover Page");
            SetStandardColumnWidths(coverWs);
            int cr = 4; // start row
            var titleCell = coverWs.Cell(cr, 2);
            titleCell.Value = doc.Title;
            titleCell.Style.Font.Bold = true;
            titleCell.Style.Font.FontSize = 18;
            coverWs.Range(cr, 2, cr, 6).Merge();
            cr += 2;
            if (!string.IsNullOrEmpty(projInfo))
            {
                coverWs.Cell(cr, 2).Value = projInfo;
                coverWs.Cell(cr, 2).Style.Font.FontSize = 14;
                coverWs.Range(cr, 2, cr, 6).Merge();
                cr += 2;
            }
            var boqTitleCell = coverWs.Cell(cr, 2);
            boqTitleCell.Value = "BILL OF QUANTITIES";
            boqTitleCell.Style.Font.Bold = true;
            boqTitleCell.Style.Font.FontSize = 16;
            coverWs.Range(cr, 2, cr, 6).Merge();
            cr += 3;
            coverWs.Cell(cr, 2).Value = DateTime.Now.ToString("MMMM yyyy");
            coverWs.Cell(cr, 2).Style.Font.FontSize = 12;
            coverWs.Range(cr, 2, cr, 6).Merge();

            // ═══════════════════════════════════════════════════════════════
            //  PREAMBLE & MEASUREMENT NOTES
            //  Stating the rules of measurement up front is required for a
            //  contractually complete BOQ (NRM2 §1 General, RICS guidance).
            // ═══════════════════════════════════════════════════════════════
            WritePreambleSheet(wb, doc, boqItems.Count, billGroups.Count, giaM2);

            // ═══════════════════════════════════════════════════════════════
            //  BILL SHEETS (one worksheet per discipline)
            // ═══════════════════════════════════════════════════════════════
            foreach (var billGroup in billGroups)
            {
                int billNo = billGroup.Key.Item1;
                string billTitle = billGroup.Key.Item2;
                var billItems = billGroup.ToList();

                // Worksheet name max 31 chars
                string wsName = $"Bill {billNo}";
                var ws = wb.AddWorksheet(wsName);
                SetStandardColumnWidths(ws);
                int row = 1;

                // ── FLY SHEET header ──
                row++;
                WriteMergedBold(ws, row, 2, 6, $"BILL NO.{billNo}", 14); row++;
                WriteMergedBold(ws, row, 2, 6, billTitle, 12); row++;
                row++; // blank

                // ── Column headers ──
                WriteColumnHeaders(ws, row); row++;

                // ── Level groups ──
                var levelGroups = billItems
                    .GroupBy(b => string.IsNullOrEmpty(b.Level) ? "GENERAL" : b.Level)
                    .OrderBy(g => g.Key).ToList();

                int sectionNum = 0;
                double billTotal = 0;
                var billSectionTotals = new List<(string section, string pageRef, double total)>();

                foreach (var levelGroup in levelGroups)
                {
                    sectionNum++;
                    string levelName = GetLevelDisplayName(levelGroup.Key);
                    string pageRef = $"{billNo}/{sectionNum}";

                    // Section header
                    row++;
                    WriteMergedBold(ws, row, 2, 5, levelName, 11); row++;

                    // Sub-group by system/category
                    var subGroups = levelGroup
                        .GroupBy(b => !string.IsNullOrEmpty(b.System) ? b.System : b.Category)
                        .OrderBy(g => g.Key).ToList();

                    double sectionTotal = 0;
                    var collectionEntries = new List<(string subSection, double total)>();

                    foreach (var subGroup in subGroups)
                    {
                        string subSectionTitle = GetSubSectionTitle(subGroup.Key);

                        // Sub-section title (bold italic)
                        var subCell = ws.Cell(row, 2);
                        subCell.Value = subSectionTitle;
                        subCell.Style.Font.Bold = true;
                        subCell.Style.Font.Italic = true;
                        row++;

                        // Aggregate items by type
                        var typeGroups = subGroup
                            .GroupBy(b => $"{b.FamilyName}|{b.TypeName}")
                            .OrderBy(g => g.Key).ToList();

                        double subSectionTotal = 0;
                        int letterIdx = 0;

                        foreach (var tg in typeGroups)
                        {
                            string itemLetter = GetItemLetter(letterIdx++);
                            var sample = tg.First();
                            double qty = tg.Sum(b => b.Quantity);
                            double avgRate = tg.Where(b => b.UnitPrice > 0)
                                .Select(b => b.UnitPrice).DefaultIfEmpty(0).Average();
                            double lineTotal = tg.Sum(b => b.TotalCost);
                            if (lineTotal == 0 && avgRate > 0)
                                lineTotal = avgRate * qty;

                            // ── Paragraph / NRM2 / TAG7 intelligent description ──
                            // Paragraph mode (from BOQ_DESCRIPTIONS.json + material links) is preferred;
                            // BuildParagraphDescription falls back to BuildDescription internally.
                            string desc = "";
                            try
                            {
                                Element sampleEl = doc.GetElement(new ElementId(sample.ElementId));
                                if (sampleEl != null)
                                {
                                    desc = BOQDescriptionEngine.BuildParagraphDescription(
                                        doc, sampleEl, sample.Category,
                                        sample.FamilyName, sample.TypeName, sample.Description);
                                    if (!string.IsNullOrEmpty(desc) && desc != $"{sample.FamilyName} - {sample.TypeName}")
                                    {
                                        tag7DescCount++;
                                        // Paragraphs end in a full stop; count those as "paragraph-style"
                                        if (desc.TrimEnd().EndsWith(".")) paragraphDescCount++;
                                    }
                                }
                            }
                            catch (Exception ex2) { StingLog.Warn($"Build BOQ description for '{sample.FamilyName}': {ex2.Message}"); }
                            if (string.IsNullOrEmpty(desc))
                            {
                                desc = !string.IsNullOrEmpty(sample.Description)
                                    ? sample.Description
                                    : $"{sample.FamilyName} - {sample.TypeName}";
                            }

                            // ITEM | DESCRIPTION | QTY | UNIT | RATE | AMOUNT
                            // Paragraph descriptions wrap within the cell; quantities/rates/amounts
                            // remain in their own right-aligned numeric columns (NRM2 presentation).
                            ws.Cell(row, 1).Value = itemLetter;
                            ws.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                            ws.Cell(row, 1).Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
                            ws.Cell(row, 2).Value = desc;
                            ws.Cell(row, 2).Style.Alignment.WrapText = true;
                            ws.Cell(row, 2).Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
                            ws.Cell(row, 3).Value = qty;
                            ws.Cell(row, 3).Style.NumberFormat.Format = "#,##0";
                            ws.Cell(row, 3).Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
                            ws.Cell(row, 4).Value = sample.Unit;
                            ws.Cell(row, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                            ws.Cell(row, 4).Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
                            if (avgRate > 0) WriteAmount(ws, row, 5, avgRate);
                            if (lineTotal > 0) WriteAmount(ws, row, 6, lineTotal);
                            ws.Cell(row, 5).Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
                            ws.Cell(row, 6).Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
                            // Grow row height for long paragraphs (ClosedXML auto-height can be unreliable
                            // inside merged regions, so set a floor proportional to text length)
                            int estLines = Math.Max(1, (desc?.Length ?? 0) / 70);
                            if (estLines > 1) ws.Row(row).Height = Math.Min(90, 15 * estLines);
                            row++;

                            subSectionTotal += lineTotal;
                        }

                        collectionEntries.Add((subSectionTitle, subSectionTotal));
                        sectionTotal += subSectionTotal;
                    }

                    // ── TO COLLECTION (if multiple sub-sections) ──
                    if (subGroups.Count > 1 && collectionEntries.Count > 1)
                    {
                        row++;
                        WriteTotalRow(ws, row, "TO COLLECTION", sectionTotal); row++;
                        ws.Cell(row, 2).Value = pageRef;
                        ws.Cell(row, 2).Style.Font.FontSize = 9;
                        ws.Cell(row, 2).Style.Font.Italic = true;
                        row += 2;

                        // COLLECTION page
                        WriteMergedBold(ws, row, 2, 5, "COLLECTION", 11); row++;
                        foreach (var ce in collectionEntries)
                        {
                            ws.Cell(row, 2).Value = $"Total carried forward: {ce.subSection}";
                            if (ce.total > 0) WriteAmount(ws, row, 6, ce.total);
                            row++;
                        }
                    }

                    // ── TO SUMMARY ──
                    row++;
                    WriteTotalRow(ws, row, "TO SUMMARY", sectionTotal); row++;
                    ws.Cell(row, 2).Value = pageRef;
                    ws.Cell(row, 2).Style.Font.FontSize = 9;
                    ws.Cell(row, 2).Style.Font.Italic = true;
                    row++;

                    billSectionTotals.Add((levelName, pageRef, sectionTotal));
                    billTotal += sectionTotal;
                }

                // ═══════════════════════════════════════════════════════════
                //  BILL SUMMARY (at bottom of same sheet)
                // ═══════════════════════════════════════════════════════════
                row += 2;
                WriteMergedBold(ws, row, 2, 5, $"BILL NO.{billNo}", 12); row++;
                WriteMergedBold(ws, row, 2, 5, billTitle, 11); row++;
                WriteMergedBold(ws, row, 2, 5, "SUMMARY", 11); row++;
                row++;

                // Summary header
                ws.Cell(row, 1).Value = "ELEMENT";
                ws.Cell(row, 2).Value = "DESCRIPTION";
                ws.Cell(row, 4).Value = "PAGE NO.";
                ws.Cell(row, 5).Value = "AMOUNT (UGX)";
                var hdrRange = ws.Range(row, 1, row, 6);
                hdrRange.Style.Font.Bold = true;
                hdrRange.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
                row++;

                int elemNum = 0;
                foreach (var st in billSectionTotals)
                {
                    elemNum++;
                    ws.Cell(row, 1).Value = elemNum;
                    ws.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    ws.Cell(row, 2).Value = st.section;
                    ws.Cell(row, 4).Value = st.pageRef;
                    ws.Cell(row, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    if (st.total > 0) WriteAmount(ws, row, 5, st.total);
                    row++;
                }

                // Bill total
                row++;
                WriteTotalRow(ws, row, $"TOTAL BILL NO.{billNo} CARRIED TO MAIN SUMMARY", billTotal); row++;
                ws.Cell(row, 2).Value = $"{billNo}/S";
                ws.Cell(row, 2).Style.Font.FontSize = 9;
                ws.Cell(row, 2).Style.Font.Italic = true;

                // Print settings
                ws.PageSetup.SetRowsToRepeatAtTop(1, 1);
                ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
                ws.PageSetup.PageOrientation = XLPageOrientation.Portrait;
                ws.PageSetup.FitToPages(1, 0); // fit width to 1 page

                billTotals.Add((billNo, billTitle, billTotal));
                grandTotal += billTotal;
            }

            // ═══════════════════════════════════════════════════════════════
            //  MAIN SUMMARY SHEET
            // ═══════════════════════════════════════════════════════════════
            var msWs = wb.AddWorksheet("Main Summary");
            SetStandardColumnWidths(msWs);
            int mr = 2;

            // Project info
            msWs.Cell(mr, 1).Value = "PROJECT:";
            msWs.Cell(mr, 1).Style.Font.Bold = true;
            msWs.Cell(mr, 2).Value = doc.Title;
            msWs.Range(mr, 2, mr, 6).Merge();
            mr++;
            msWs.Cell(mr, 1).Value = "DATE:";
            msWs.Cell(mr, 1).Style.Font.Bold = true;
            msWs.Cell(mr, 2).Value = DateTime.Now.ToString("MMMM yyyy");
            mr++;
            if (giaM2 > 0)
            {
                msWs.Cell(mr, 1).Value = "GIA:";
                msWs.Cell(mr, 1).Style.Font.Bold = true;
                msWs.Cell(mr, 2).Value = $"{giaM2:F2} m\u00B2";
                mr++;
            }
            mr++;
            WriteMergedBold(msWs, mr, 2, 5, "MAIN SUMMARY", 14); mr++;
            mr++;

            // Header row
            msWs.Cell(mr, 1).Value = "BILL NO.";
            msWs.Cell(mr, 2).Value = "DESCRIPTION";
            msWs.Cell(mr, 4).Value = "PAGE NO.";
            msWs.Cell(mr, 6).Value = "AMOUNT (UGX)";
            var msHdr = msWs.Range(mr, 1, mr, 6);
            msHdr.Style.Font.Bold = true;
            msHdr.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            mr++;

            // Bill lines
            foreach (var bt in billTotals)
            {
                msWs.Cell(mr, 1).Value = bt.billNo;
                msWs.Cell(mr, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                msWs.Cell(mr, 2).Value = bt.title;
                msWs.Cell(mr, 4).Value = $"{bt.billNo}/S";
                msWs.Cell(mr, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                if (bt.total > 0) WriteAmount(msWs, mr, 6, bt.total);
                mr++;
            }

            // Sub-Total 1
            mr++;
            WriteTotalRow(msWs, mr, "SUB-TOTAL 1", grandTotal); mr++;

            // Contingencies
            double contingency = grandTotal * ContingencyPercent;
            msWs.Cell(mr, 2).Value = "ADD:  CONTINGENCIES";
            msWs.Cell(mr, 2).Style.Font.Bold = true;
            msWs.Cell(mr, 4).Value = $"{ContingencyPercent:P0}";
            msWs.Cell(mr, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            if (contingency > 0) WriteAmount(msWs, mr, 5, contingency);
            mr++;
            mr++;

            double subTotal2 = grandTotal + contingency;
            WriteTotalRow(msWs, mr, "SUB-TOTAL 2", subTotal2); mr++;

            // VAT
            double vat = subTotal2 * VATPercent;
            msWs.Cell(mr, 2).Value = "ADD:  VAT";
            msWs.Cell(mr, 2).Style.Font.Bold = true;
            msWs.Cell(mr, 4).Value = $"{VATPercent:P0}";
            msWs.Cell(mr, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            if (vat > 0) WriteAmount(msWs, mr, 5, vat);
            mr++;
            mr++;

            // TOTAL COST (double-bordered)
            double totalCost = subTotal2 + vat;
            var tcCell = msWs.Cell(mr, 2);
            tcCell.Value = "TOTAL COST";
            tcCell.Style.Font.Bold = true;
            tcCell.Style.Font.FontSize = 12;
            if (totalCost > 0) WriteAmount(msWs, mr, 6, totalCost);
            msWs.Cell(mr, 6).Style.Font.Bold = true;
            msWs.Cell(mr, 6).Style.Font.FontSize = 12;
            var tcRange = msWs.Range(mr, 1, mr, 6);
            tcRange.Style.Border.TopBorder = XLBorderStyleValues.Thin;
            tcRange.Style.Border.BottomBorder = XLBorderStyleValues.Double;
            mr++;

            // Cost per m²
            if (giaM2 > 0)
            {
                mr++;
                msWs.Cell(mr, 2).Value = "COST / m\u00B2 GIA (excl. VAT)";
                WriteAmount(msWs, mr, 6, subTotal2 / giaM2); mr++;
                msWs.Cell(mr, 2).Value = "COST / m\u00B2 GIA (incl. VAT)";
                WriteAmount(msWs, mr, 6, totalCost / giaM2); mr++;
            }

            // Signature blocks
            mr += 3;
            msWs.Cell(mr, 1).Value = "Signature of Employer";
            msWs.Cell(mr, 4).Value = "Signature of the Contractor";
            mr += 2;
            msWs.Cell(mr, 1).Value = "Witness: _______________";
            msWs.Cell(mr, 4).Value = "Witness: _______________";
            mr++;
            msWs.Cell(mr, 1).Value = "Date: _________________";
            msWs.Cell(mr, 4).Value = "Date: _________________";

            // Print settings
            msWs.PageSetup.PaperSize = XLPaperSize.A4Paper;
            msWs.PageSetup.PageOrientation = XLPageOrientation.Portrait;
            msWs.PageSetup.FitToPages(1, 1);

            // ═══════════════════════════════════════════════════════════════
            //  DATA QUALITY NOTES (separate sheet)
            // ═══════════════════════════════════════════════════════════════
            int unclassifiedCount = boqItems.Count(b => b.Discipline == "G" && b.Category != "Topography");
            if (zeroCostCount > 0 || noDescCount > 0 || unclassifiedCount > 0 || warnings > 0)
            {
                var dqWs = wb.AddWorksheet("Data Quality");
                SetStandardColumnWidths(dqWs);
                int dr = 2;
                WriteMergedBold(dqWs, dr, 2, 5, "DATA QUALITY NOTES", 12); dr++;
                dr++;
                if (zeroCostCount > 0)
                { dqWs.Cell(dr, 2).Value = $"WARNING: {zeroCostCount} elements have zero cost data"; dr++; }
                if (noDescCount > 0)
                { dqWs.Cell(dr, 2).Value = $"WARNING: {noDescCount} elements have no description"; dr++; }
                if (unclassifiedCount > 0)
                { dqWs.Cell(dr, 2).Value = $"WARNING: {unclassifiedCount} elements in General (review discipline assignment)"; dr++; }
                if (warnings > 0)
                { dqWs.Cell(dr, 2).Value = $"WARNING: {warnings} elements could not be processed"; dr++; }
            }

            // ═══════════════════════════════════════════════════════════════
            //  SAVE WORKBOOK
            // ═══════════════════════════════════════════════════════════════
            // Let user choose save location
            string safeTitle = string.Join("_", doc.Title.Split(Path.GetInvalidFileNameChars()));
            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string fileName = $"STING_BOQ_{safeTitle}_{timestamp}.xlsx";

            string exportPath = OutputLocationHelper.PromptForSaveLocation(
                doc, "Save Bill of Quantities", fileName,
                "Excel Files (*.xlsx)|*.xlsx|All Files (*.*)|*.*");
            if (exportPath == null)
                return Result.Cancelled;

            try
            {
                wb.SaveAs(exportPath);
                StingLog.Info($"BOQ exported to {exportPath}");
                StingTools.BIMManager.BIMManagerEngine.AutoRegisterExport(doc, exportPath, "BQ", "Bill of Quantities (STING BOQ export)");
            }
            catch (Exception ex)
            {
                StingLog.Error($"BOQ export failed: {ex.Message}");
                try
                {
                    exportPath = Path.Combine(OutputLocationHelper.GetRoutedDirectory(doc, "BOQ"), fileName);
                    wb.SaveAs(exportPath);
                }
                catch (Exception ex2)
                {
                    StingLog.Error($"BOQ fallback save failed: {ex2.Message}");
                    TaskDialog.Show("BOQ Export", $"Could not save BOQ file.\n{ex2.Message}\n{ex2.Message}");
                    return Result.Failed;
                }
            }

            // ── Summary dialog ──
            var summary = new StringBuilder();
            summary.AppendLine($"Bill of Quantities \u2014 {doc.Title}");
            summary.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm}");
            summary.AppendLine(new string('\u2550', 55));
            summary.AppendLine();
            summary.AppendLine($"Total Elements: {boqItems.Count:N0}");
            summary.AppendLine($"Unique Types:   {boqItems.Select(b => $"{b.Category}|{b.TypeName}").Distinct().Count():N0}");
            summary.AppendLine($"Bills:          {billGroups.Count}");
            if (giaM2 > 0)
                summary.AppendLine($"GIA:            {giaM2:F2} m\u00B2 ({rooms.Count} rooms)");
            summary.AppendLine();
            summary.AppendLine("BILL BREAKDOWN:");
            foreach (var bt in billTotals)
                summary.AppendLine($"  Bill {bt.billNo,-3} {bt.title,-35} {bt.total,14:N0}");
            summary.AppendLine();
            summary.AppendLine(new string('\u2500', 55));
            summary.AppendLine($"{"SUB-TOTAL 1:",-35} {grandTotal,14:N0}");
            summary.AppendLine($"{"ADD CONTINGENCIES (5%):",-35} {contingency,14:N0}");
            summary.AppendLine($"{"SUB-TOTAL 2:",-35} {subTotal2,14:N0}");
            summary.AppendLine($"{"ADD VAT (18%):",-35} {vat,14:N0}");
            summary.AppendLine(new string('\u2550', 55));
            summary.AppendLine($"{"TOTAL COST:",-35} {totalCost,14:N0}");
            if (giaM2 > 0)
            {
                summary.AppendLine();
                summary.AppendLine($"{"Cost/m\u00B2 GIA (excl. VAT):",-35} {(subTotal2 / giaM2),14:N0}");
                summary.AppendLine($"{"Cost/m\u00B2 GIA (incl. VAT):",-35} {(totalCost / giaM2),14:N0}");
            }
            if (zeroCostCount > 0 || noDescCount > 0 || unclassifiedCount > 0)
            {
                summary.AppendLine();
                summary.AppendLine("DATA QUALITY:");
                if (zeroCostCount > 0)
                    summary.AppendLine($"  {zeroCostCount} elements with zero cost");
                if (noDescCount > 0)
                    summary.AppendLine($"  {noDescCount} elements with no description");
                if (unclassifiedCount > 0)
                    summary.AppendLine($"  {unclassifiedCount} elements in General");
            }
            if (rateDefaultsApplied > 0)
                summary.AppendLine($"\n  {rateDefaultsApplied} elements used rate defaults from BOQ_TEMPLATE.csv");
            if (tag7DescCount > 0)
                summary.AppendLine($"  {tag7DescCount} line items enriched with TAG7/NRM2 descriptions");
            if (paragraphDescCount > 0)
                summary.AppendLine($"  {paragraphDescCount} line items rendered as NRM2 prose paragraphs");
            if (BOQDescriptionEngine.MaterialLinkCount > 0)
                summary.AppendLine($"  {BOQDescriptionEngine.MaterialLinkCount} material→BOQ links applied (Material Manager)");
            summary.AppendLine($"  Paragraph templates loaded: {BOQDescriptionEngine.ParagraphTemplateCount} (BOQ_DESCRIPTIONS.json)");
            summary.AppendLine();
            summary.AppendLine($"Exported to: {exportPath}");

            var td = new TaskDialog("STING Tools - BOQ Export");
            td.MainInstruction = "Bill of Quantities Export Complete";
            td.MainContent = summary.ToString();
            td.CommonButtons = TaskDialogCommonButtons.Ok;
            td.DefaultButton = TaskDialogResult.Ok;
            td.Show();
            return Result.Succeeded;
        }

        // ── Excel formatting helpers ──

        /// <summary>Set standard BOQ column widths: ITEM=7, DESC=55, QTY=10, UNIT=8, RATE=18, AMOUNT=20.</summary>
        private static void SetStandardColumnWidths(IXLWorksheet ws)
        {
            ws.Column(1).Width = 7;   // ITEM
            ws.Column(2).Width = 55;  // DESCRIPTION
            ws.Column(3).Width = 10;  // QTY
            ws.Column(4).Width = 8;   // UNIT
            ws.Column(5).Width = 18;  // RATE (UGX)
            ws.Column(6).Width = 20;  // AMOUNT (UGX)
            ws.Style.Font.FontName = "Arial";
            ws.Style.Font.FontSize = 10;
        }

        /// <summary>
        /// Writes the "Preamble" sheet stating the rules of measurement,
        /// description conventions, unit conventions, and data-quality disclaimers.
        /// Required by NRM2 for a contractually complete BOQ.
        /// </summary>
        private static void WritePreambleSheet(XLWorkbook wb, Document doc, int itemCount, int billCount, double giaM2)
        {
            var ws = wb.AddWorksheet("Preamble");
            SetStandardColumnWidths(ws);
            // Make column 2 wider and wrap all body text
            ws.Column(2).Width = 90;

            int r = 2;
            WriteMergedBold(ws, r, 2, 6, "PREAMBLE & NOTES ON THE BILL OF QUANTITIES", 14); r += 2;

            WritePreambleSection(ws, ref r, "1. RULES OF MEASUREMENT",
                "This Bill of Quantities has been prepared in accordance with the RICS New Rules of " +
                "Measurement (NRM2): Detailed measurement for building works. Quantities are measured net " +
                "in-place unless specifically noted otherwise. Descriptions follow the NRM2 work section " +
                "structure; each section is identified by its NRM2 reference in the column headings.");

            WritePreambleSection(ws, ref r, "2. DESCRIPTIONS",
                "Descriptions in the DESCRIPTION column are paragraph-form prose describing each item's " +
                "material, dimensions, finish, relevant standard, fire rating, location and other " +
                "properties relevant to pricing. Descriptions DO NOT state quantities, units, rates or " +
                "amounts — those are presented in the dedicated QTY, UNIT, RATE and AMOUNT columns " +
                "alongside each description. This separation is deliberate: tenderers price against the " +
                "description, and the measured quantity is audited independently.");

            WritePreambleSection(ws, ref r, "3. UNITS OF MEASUREMENT",
                "LM = linear metre  ·  SM = square metre  ·  CM = cubic metre  ·  NO = number/enumerated  ·  " +
                "KG = kilogram  ·  HR = hour  ·  LS = lump sum. All dimensions quoted in descriptions are in " +
                "millimetres (mm) unless otherwise stated. Rates and amounts are in local currency units as " +
                "indicated in column headings.");

            WritePreambleSection(ws, ref r, "4. SCOPE & ORIGIN OF QUANTITIES",
                "Quantities have been measured directly from the Revit BIM model by the STING plugin. " +
                "Lengths are taken from centreline geometry; areas from host-area-computed; volumes from " +
                "host-volume-computed. Where the model exports a measurable geometry, the measured value " +
                "takes precedence over any manually entered quantity on the element.");

            WritePreambleSection(ws, ref r, "5. RATES",
                "Rates shown in the RATE column are the project's priced rates as populated on each " +
                "element (ASS_CST_UNIT_PRICE_UGX_NR). Where an element has no priced rate, the plugin may " +
                "have substituted a default rate from the project's BOQ_TEMPLATE.csv — this substitution is " +
                "flagged in the Data Quality sheet. All rates are exclusive of VAT and contingency; these " +
                "are applied at the Main Summary.");

            WritePreambleSection(ws, ref r, "6. STRUCTURE OF THIS DOCUMENT",
                $"This document comprises: (a) a Cover Page; (b) this Preamble; (c) {billCount} discipline " +
                "Bill worksheets, each grouped by level then by system/category, with a per-bill Summary " +
                "at the foot of each sheet; (d) a Main Summary consolidating all bills with " +
                "contingencies, VAT and final total; and (e) a Data Quality sheet noting any measurement " +
                "or pricing gaps identified during export.");

            WritePreambleSection(ws, ref r, "7. MATERIAL LINKS",
                "Where a project material has been linked to a specific NRM2 paragraph template via the " +
                "STING Material Manager (BOQ Link tab), that paragraph is used in preference to the " +
                "category default. Unlinked materials fall back to the generic category paragraph.");

            WritePreambleSection(ws, ref r, "8. DISCLAIMERS",
                "The BOQ is generated from the BIM model at a single point in time; model changes after " +
                "export are NOT reflected. Tenderers should satisfy themselves of the adequacy of the " +
                "description and measured quantity before pricing. The Employer accepts no liability for " +
                "omissions inherent in the model or in the plugin's measurement rules.");

            // Export metadata footer
            r++;
            WriteMergedBold(ws, r, 2, 6, "EXPORT METADATA", 11); r++;
            ws.Cell(r, 2).Value = $"Project: {doc.Title}"; r++;
            ws.Cell(r, 2).Value = $"Generated: {DateTime.Now:yyyy-MM-dd HH:mm}"; r++;
            ws.Cell(r, 2).Value = $"By: {Environment.UserName ?? "unknown"}"; r++;
            ws.Cell(r, 2).Value = $"Items priced: {itemCount:N0}"; r++;
            if (giaM2 > 0) { ws.Cell(r, 2).Value = $"GIA: {giaM2:F2} m²"; r++; }
            ws.Cell(r, 2).Value = $"BOQ mode: {BOQDescriptionEngine.CurrentMode}  ·  " +
                                  $"Paragraph templates: {BOQDescriptionEngine.ParagraphTemplateCount}  ·  " +
                                  $"Material links: {BOQDescriptionEngine.MaterialLinkCount}";

            ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
            ws.PageSetup.PageOrientation = XLPageOrientation.Portrait;
            ws.PageSetup.FitToPages(1, 0);
        }

        private static void WritePreambleSection(IXLWorksheet ws, ref int r, string heading, string body)
        {
            var h = ws.Cell(r, 2);
            h.Value = heading;
            h.Style.Font.Bold = true;
            h.Style.Font.FontSize = 11;
            ws.Range(r, 2, r, 6).Merge();
            r++;
            var b = ws.Cell(r, 2);
            b.Value = body;
            b.Style.Alignment.WrapText = true;
            b.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
            ws.Range(r, 2, r, 6).Merge();
            // Grow row height for body text
            int estLines = Math.Max(2, (body?.Length ?? 0) / 110);
            ws.Row(r).Height = Math.Min(120, 14 * estLines);
            r += 2;
        }

        /// <summary>Write a merged bold cell spanning columns.</summary>
        private static void WriteMergedBold(IXLWorksheet ws, int row, int colStart, int colEnd,
            string text, double fontSize = 10)
        {
            var cell = ws.Cell(row, colStart);
            cell.Value = text;
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontSize = fontSize;
            ws.Range(row, colStart, row, colEnd).Merge();
        }

        /// <summary>Write 6-column header row with borders.</summary>
        private static void WriteColumnHeaders(IXLWorksheet ws, int row)
        {
            string[] headers = { "ITEM", "DESCRIPTION", "QTY", "UNIT", "RATE (UGX)", "AMOUNT (UGX)" };
            for (int c = 0; c < headers.Length; c++)
            {
                var cell = ws.Cell(row, c + 1);
                cell.Value = headers[c];
                cell.Style.Font.Bold = true;
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }
            var range = ws.Range(row, 1, row, 6);
            range.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            range.Style.Fill.BackgroundColor = XLColor.FromArgb(230, 230, 230);
        }

        /// <summary>Write an amount cell with number format and right-alignment.</summary>
        private static void WriteAmount(IXLWorksheet ws, int row, int col, double amount)
        {
            var cell = ws.Cell(row, col);
            cell.Value = Math.Round(amount, 0);
            cell.Style.NumberFormat.Format = "#,##0";
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        }

        /// <summary>Write a "TO COLLECTION" / "TO SUMMARY" / total row with borders.</summary>
        private static void WriteTotalRow(IXLWorksheet ws, int row, string label, double amount)
        {
            var cell = ws.Cell(row, 2);
            cell.Value = label;
            cell.Style.Font.Bold = true;
            if (amount > 0) WriteAmount(ws, row, 6, amount);
            ws.Cell(row, 6).Style.Font.Bold = true;
            var range = ws.Range(row, 1, row, 6);
            range.Style.Border.TopBorder = XLBorderStyleValues.Thin;
            range.Style.Border.BottomBorder = XLBorderStyleValues.Double;
        }

        /// <summary>Convert level code to display name for section headings.</summary>
        private static string GetLevelDisplayName(string levelCode)
        {
            if (string.IsNullOrEmpty(levelCode) || levelCode == "XX") return "GENERAL";
            if (levelCode == "GF" || levelCode == "L00") return "GROUND FLOOR";
            if (levelCode == "RF") return "ROOF LEVEL";
            if (levelCode.StartsWith("B")) return $"BASEMENT {levelCode.Substring(1)}";
            if (levelCode.StartsWith("L") && levelCode.Length > 1)
            {
                string numStr = levelCode.Substring(1).TrimStart('0');
                if (string.IsNullOrEmpty(numStr)) return "GROUND FLOOR";
                int num = int.TryParse(numStr, out int n) ? n : 0;
                return num switch
                {
                    1 => "FIRST FLOOR",
                    2 => "SECOND FLOOR",
                    3 => "THIRD FLOOR",
                    4 => "FOURTH FLOOR",
                    5 => "FIFTH FLOOR",
                    _ => $"LEVEL {num}"
                };
            }
            return levelCode.ToUpperInvariant();
        }

        /// <summary>Convert system/category code to readable sub-section title.</summary>
        private static string GetSubSectionTitle(string code)
        {
            return code switch
            {
                "HVAC" => "HEATING, VENTILATION AND AIR CONDITIONING",
                "DCW" => "DOMESTIC COLD WATER",
                "DHW" => "DOMESTIC HOT WATER",
                "HWS" => "HOT WATER SERVICES",
                "SAN" => "SANITARY INSTALLATIONS",
                "RWD" => "RAINWATER DRAINAGE",
                "GAS" => "GAS INSTALLATIONS",
                "FP" => "FIRE PROTECTION",
                "FLS" => "FIRE ALARM SYSTEM",
                "LV" => "LOW VOLTAGE SYSTEMS",
                "COM" => "COMMUNICATIONS",
                "ICT" => "ICT INSTALLATIONS",
                "SEC" => "SECURITY INSTALLATIONS",
                "NCL" => "NURSE CALL SYSTEM",
                _ => code.ToUpperInvariant()
            };
        }

        /// <summary>Get item letter code (A, B, C... AA, AB...)</summary>
        private static string GetItemLetter(int index)
        {
            if (index < 26) return ((char)('A' + index)).ToString();
            return ((char)('A' + index / 26 - 1)).ToString() + ((char)('A' + index % 26)).ToString();
        }

        /// <summary>
        /// Measures true quantities from Revit geometry (length, area, volume).
        /// </summary>
        private static void MeasureRevitQuantities(Element el, BOQItem item)
        {
            try
            {
                // Length: try CURVE_ELEM_LENGTH on any element (walls, MEP curves, beams, etc.)
                Parameter lenParam = el.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH);
                if (lenParam != null && lenParam.HasValue && lenParam.AsDouble() > 0)
                    item.MeasuredLength_m = lenParam.AsDouble() * 0.3048;
                else
                {
                    // Fallback to named "Length" parameter (structural framing, etc.)
                    Parameter namedLen = el.LookupParameter("Length");
                    if (namedLen != null && namedLen.StorageType == StorageType.Double && namedLen.AsDouble() > 0)
                        item.MeasuredLength_m = namedLen.AsDouble() * 0.3048;
                }

                // Area: try multiple built-in parameters (HOST_AREA, ROOM_AREA, curtain wall)
                Parameter areaParam = el.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED);
                if (areaParam == null || !areaParam.HasValue || areaParam.AsDouble() <= 0)
                    areaParam = el.get_Parameter(BuiltInParameter.ROOM_AREA);
                if (areaParam == null || !areaParam.HasValue || areaParam.AsDouble() <= 0)
                    areaParam = el.LookupParameter("Area");  // Fallback for curtain wall panels
                if (areaParam != null && areaParam.HasValue && areaParam.AsDouble() > 0)
                    item.MeasuredArea_m2 = areaParam.AsDouble() * 0.092903;

                // Volume: try built-in then named parameter
                Parameter volParam = el.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED);
                if (volParam == null || !volParam.HasValue || volParam.AsDouble() <= 0)
                {
                    Parameter namedVol = el.LookupParameter("Volume");
                    if (namedVol != null && namedVol.StorageType == StorageType.Double && namedVol.AsDouble() > 0)
                        volParam = namedVol;
                }
                if (volParam != null && volParam.HasValue && volParam.AsDouble() > 0)
                    item.Volume_m3 = volParam.AsDouble() * 0.0283168;
            }
            catch (Exception ex)
            {
                StingLog.Warn($"MeasureRevitQuantities {el.Id}: {ex.Message}");
            }
        }

        private static double ReadDouble(Element el, string paramName)
        {
            try
            {
                Parameter p = el.LookupParameter(paramName);
                if (p == null) return 0;
                if (p.StorageType == StorageType.Double)
                    return p.AsDouble();
                if (p.StorageType == StorageType.Integer)
                    return p.AsInteger();
                string s = p.AsString();
                return NumberText.TryParse(s, out double d) ? d : 0;
            }
            catch (Exception ex) { StingLog.Warn($"Suppressed: {ex.Message}"); return 0; }
        }

        /// <summary>
        /// DAT-007: Loads RATE_DEFAULTS section from BOQ_TEMPLATE.csv.
        /// Returns PROD_CODE → unit rate mapping for fallback pricing.
        /// </summary>
        private static Dictionary<string, double> LoadRateDefaults()
        {
            var rates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string csvPath = StingToolsApp.FindDataFile("BOQ_TEMPLATE.csv");
                if (string.IsNullOrEmpty(csvPath))
                    return rates;

                bool inRateSection = false;
                bool headerSkipped = false;
                foreach (string line in File.ReadLines(csvPath))
                {
                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("##")) continue;
                    if (string.IsNullOrEmpty(trimmed)) continue;

                    if (trimmed.StartsWith("SECTION,RATE_DEFAULTS", StringComparison.OrdinalIgnoreCase))
                    {
                        inRateSection = true;
                        headerSkipped = false;
                        continue;
                    }

                    if (inRateSection && trimmed.StartsWith("SECTION,", StringComparison.OrdinalIgnoreCase))
                        break; // next section

                    if (!inRateSection) continue;

                    if (!headerSkipped)
                    {
                        headerSkipped = true; // skip PROD_CODE,UNIT_RATE_UGX,UNIT,DESCRIPTION header
                        continue;
                    }

                    var cols = StingToolsApp.ParseCsvLine(trimmed);
                    if (cols.Length >= 2 && !string.IsNullOrEmpty(cols[0]))
                    {
                        // Invariant: BOQ_TEMPLATE.csv is authored with '.' decimals; the
                        // current culture reads "1.5" as 15 on a comma-decimal Windows locale.
                        if (double.TryParse(cols[1], System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out double rate) && rate > 0)
                            rates[cols[0].Trim()] = rate;
                    }
                }

                if (rates.Count > 0)
                    StingLog.Info($"BOQ rate defaults loaded: {rates.Count} PROD codes");
            }
            catch (Exception ex)
            {
                StingLog.Warn($"Failed to load rate defaults: {ex.Message}");
            }
            return rates;
        }

        private class BOQItem
        {
            public long ElementId;
            public string Category, FamilyName, TypeName, Description, Tag;
            public string Discipline, Level, Location, Zone, System, Unit;
            public double UnitPrice, Quantity, TotalCost;
            public double MeasuredLength_m, MeasuredArea_m2, Volume_m3;
        }
    }

    // ════════════════════════════════════════════════════════════════════
    //  Template VG Consistency Audit
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Audits all STING view templates for VG property consistency:
    /// - Validates discipline colour palette alignment across templates
    /// - Checks presentation templates have correct transparency values
    /// - Verifies naming conventions match between templates and filters
    /// - Reports filter coverage gaps and orphaned references
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class TemplateVGAuditCommand : IExternalCommand
    {
        // Expected discipline colours — must match TemplateCommands.DisciplineColors
        private static readonly Dictionary<string, (byte R, byte G, byte B)> ExpectedColors =
            new Dictionary<string, (byte, byte, byte)>
        {
            { "Mechanical", (0, 128, 255) },
            { "Electrical", (255, 200, 0) },
            { "Plumbing", (0, 180, 0) },
            { "Architectural", (160, 160, 160) },
            { "Structural", (200, 0, 0) },
            { "Fire Protection", (255, 100, 0) },
            { "Low Voltage", (160, 0, 200) },
            { "Conduits", (180, 180, 0) },
        };

        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            var doc = ctx.Doc;

            var report = new StringBuilder();
            report.AppendLine("STING Template VG Consistency Audit");
            report.AppendLine(new string('═', 50));
            report.AppendLine();

            int issues = 0;

            // Collect all STING templates
            var templates = new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .Cast<View>()
                .Where(v => v.IsTemplate && v.Name.StartsWith("STING"))
                .ToList();

            report.AppendLine($"STING Templates found: {templates.Count}");
            report.AppendLine();

            // Collect all STING filters
            var filters = new FilteredElementCollector(doc)
                .OfClass(typeof(ParameterFilterElement))
                .Cast<ParameterFilterElement>()
                .Where(f => f.Name.StartsWith("STING"))
                .ToDictionary(f => f.Name, f => f);

            report.AppendLine($"STING Filters found: {filters.Count}");
            report.AppendLine();

            // 1. Check discipline colour consistency
            report.AppendLine("─── DISCIPLINE COLOUR CONSISTENCY ───");
            foreach (var tmpl in templates)
            {
                var filterIds = tmpl.GetFilters();
                foreach (ElementId fId in filterIds)
                {
                    var fe = doc.GetElement(fId) as ParameterFilterElement;
                    if (fe == null || !fe.Name.StartsWith("STING - ")) continue;

                    try
                    {
                        var ogs = tmpl.GetFilterOverrides(fId);
                        Color lineCol = ogs.ProjectionLineColor;
                        if (!lineCol.IsValid) continue;

                        // Check if colour matches expected discipline
                        foreach (var kvp in ExpectedColors)
                        {
                            if (!fe.Name.Contains(kvp.Key)) continue;
                            var expected = kvp.Value;
                            if (lineCol.Red != expected.R || lineCol.Green != expected.G || lineCol.Blue != expected.B)
                            {
                                // Only report if colour is non-default (not black, not halftone grey)
                                if (lineCol.Red != 0 || lineCol.Green != 0 || lineCol.Blue != 0)
                                {
                                    if (lineCol.Red != 128 || lineCol.Green != 128 || lineCol.Blue != 128)
                                    {
                                        report.AppendLine($"  MISMATCH: {tmpl.Name} → {fe.Name}");
                                        report.AppendLine($"    Expected: RGB({expected.R},{expected.G},{expected.B})");
                                        report.AppendLine($"    Actual:   RGB({lineCol.Red},{lineCol.Green},{lineCol.Blue})");
                                        issues++;
                                    }
                                }
                            }
                            break;
                        }
                    }
                    catch (Exception ex) { StingLog.Warn($"Read discipline colour override: {ex.Message}"); }
                }
            }
            if (issues == 0) report.AppendLine("  All discipline colours consistent.");
            report.AppendLine();

            // 2. Check presentation template transparency
            int transIssues = 0;
            report.AppendLine("─── PRESENTATION TEMPLATE TRANSPARENCY ───");
            foreach (var tmpl in templates.Where(t => t.Name.Contains("Presentation") || t.Name.Contains("PRES")))
            {
                var filterIds = tmpl.GetFilters();
                foreach (ElementId fId in filterIds)
                {
                    try
                    {
                        var ogs = tmpl.GetFilterOverrides(fId);
                        int trans = ogs.Transparency;
                        // Presentation should have 15-40% transparency
                        if (trans > 0 && (trans < 10 || trans > 50))
                        {
                            var fe = doc.GetElement(fId);
                            report.AppendLine($"  UNUSUAL: {tmpl.Name} → {fe?.Name} transparency={trans}%");
                            transIssues++;
                        }
                    }
                    catch (Exception ex) { StingLog.Warn($"Read presentation transparency: {ex.Message}"); }
                }
            }
            if (transIssues == 0) report.AppendLine("  All presentation transparencies in range.");
            issues += transIssues;
            report.AppendLine();

            // 3. Check filter coverage — every template should have all discipline filters
            int coverageIssues = 0;
            report.AppendLine("─── FILTER COVERAGE ───");
            string[] requiredFilters = { "Mechanical", "Electrical", "Plumbing", "Architectural", "Structural" };
            foreach (var tmpl in templates.Where(t => !t.Name.Contains("Area") && !t.Name.Contains("Monochrome") && !t.Name.Contains("Dark")))
            {
                var applied = tmpl.GetFilters()
                    .Select(id => doc.GetElement(id)?.Name ?? "")
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var missing = requiredFilters
                    .Where(rf => !applied.Any(a => a.Contains(rf)))
                    .ToList();

                if (missing.Count > 0)
                {
                    report.AppendLine($"  MISSING: {tmpl.Name} lacks: {string.Join(", ", missing)}");
                    coverageIssues++;
                }
            }
            if (coverageIssues == 0) report.AppendLine("  All templates have full discipline filter coverage.");
            issues += coverageIssues;
            report.AppendLine();

            // 4. Check naming convention consistency
            int namingIssues = 0;
            report.AppendLine("─── NAMING CONVENTIONS ───");
            foreach (var tmpl in templates)
            {
                if (!tmpl.Name.StartsWith("STING - "))
                {
                    report.AppendLine($"  NON-STANDARD: '{tmpl.Name}' should start with 'STING - '");
                    namingIssues++;
                }
            }
            foreach (var kvp in filters)
            {
                if (!kvp.Key.StartsWith("STING - "))
                {
                    report.AppendLine($"  NON-STANDARD: Filter '{kvp.Key}' should start with 'STING - '");
                    namingIssues++;
                }
            }
            if (namingIssues == 0) report.AppendLine("  All naming conventions consistent.");
            issues += namingIssues;
            report.AppendLine();

            // 5. Check orphaned filter references
            int orphanIssues = 0;
            report.AppendLine("─── ORPHANED FILTER REFERENCES ───");
            foreach (var tmpl in templates)
            {
                foreach (ElementId fId in tmpl.GetFilters())
                {
                    if (doc.GetElement(fId) == null)
                    {
                        report.AppendLine($"  ORPHAN: {tmpl.Name} references deleted filter Id={fId}");
                        orphanIssues++;
                    }
                }
            }
            if (orphanIssues == 0) report.AppendLine("  No orphaned filter references.");
            issues += orphanIssues;
            report.AppendLine();

            // 6. Detail level consistency
            int detailIssues = 0;
            report.AppendLine("─── DETAIL LEVEL CONSISTENCY ───");
            foreach (var tmpl in templates)
            {
                bool isPres = tmpl.Name.Contains("Presentation") || tmpl.Name.Contains("Detail");
                var dl = tmpl.DetailLevel;
                if (isPres && dl != ViewDetailLevel.Fine)
                {
                    report.AppendLine($"  WARN: {tmpl.Name} is presentation but DetailLevel={dl} (expected Fine)");
                    detailIssues++;
                }
            }
            if (detailIssues == 0) report.AppendLine("  All detail levels appropriate.");
            issues += detailIssues;

            // Summary
            report.AppendLine();
            report.AppendLine(new string('═', 50));
            report.AppendLine($"TOTAL ISSUES: {issues}");
            report.AppendLine(issues == 0 ? "All checks passed." : "Review issues above and run Auto-Fix if needed.");

            TaskDialog.Show("Template VG Audit", report.ToString());
            return Result.Succeeded;
        }
    }

    // ════════════════════════════════════════════════════════════════════
    //  ENH-006: IFC Property Set Export Mapping
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Generates an IFC property set mapping table from PARAMETER_REGISTRY.json
    /// ifc_property_mapping section. Outputs a Revit-compatible IFC export
    /// parameter mapping file (.txt) that maps STING shared parameters to
    /// IFC IfcPropertySingleValue entries within named property sets.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class ExportIfcPropertyMapCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            Document doc = ctx.Doc;

            // Load IFC mapping from PARAMETER_REGISTRY.json
            string regPath = StingToolsApp.FindDataFile("PARAMETER_REGISTRY.json");
            if (string.IsNullOrEmpty(regPath))
            {
                TaskDialog.Show("IFC Property Map", "PARAMETER_REGISTRY.json not found.");
                return Result.Failed;
            }

            JObject registry;
            try
            {
                registry = JObject.Parse(File.ReadAllText(regPath));
            }
            catch (Exception ex)
            {
                TaskDialog.Show("IFC Property Map", $"Failed to parse registry: {ex.Message}");
                return Result.Failed;
            }

            var ifcSection = registry["ifc_property_mapping"]?["mappings"] as JArray;
            if (ifcSection == null || ifcSection.Count == 0)
            {
                TaskDialog.Show("IFC Property Map",
                    "No ifc_property_mapping section found in PARAMETER_REGISTRY.json.\n" +
                    "Add mappings to enable IFC export.");
                return Result.Failed;
            }

            // Build the IFC parameter mapping file (Revit format)
            // Format: SubElement[TAB]PropertySet[TAB]RevitParamName[TAB]IfcParamName[TAB]Type
            var sb = new StringBuilder();
            sb.AppendLine("# STING Tools — IFC Property Set Mapping");
            sb.AppendLine($"# Generated: {DateTime.Now:yyyy-MM-dd HH:mm}");
            sb.AppendLine($"# Mappings: {ifcSection.Count}");
            sb.AppendLine("#");
            sb.AppendLine("# Format: SubElement<TAB>PropertySet<TAB>RevitParamName<TAB>IfcParamName<TAB>Type");
            sb.AppendLine();

            int mapped = 0;
            var propertySets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (JToken mapping in ifcSection)
            {
                string paramName = mapping["param_name"]?.ToString() ?? "";
                string pset = mapping["ifc_property_set"]?.ToString() ?? "";
                string ifcName = mapping["ifc_property_name"]?.ToString() ?? "";

                if (string.IsNullOrEmpty(paramName) || string.IsNullOrEmpty(pset)) continue;

                // Determine type (text vs number)
                string ifcType = paramName.EndsWith("_NR") ? "Real" : "Text";

                sb.AppendLine($"\t{pset}\t{paramName}\t{ifcName}\t{ifcType}");
                mapped++;
                propertySets.Add(pset);
            }

            // Save the mapping file
            string outputPath = OutputLocationHelper.GetRoutedPath(doc, "IFC", "STING_IFC_PropertyMap.txt");

            try
            {
                File.WriteAllText(outputPath, sb.ToString());
            }
            catch (Exception ex)
            {
                StingLog.Error("IFC property map export failed", ex);
                TaskDialog.Show("IFC Property Map", $"Export failed: {ex.Message}");
                return Result.Failed;
            }

            var report = new StringBuilder();
            report.AppendLine("IFC Property Set Mapping Export");
            report.AppendLine(new string('═', 50));
            report.AppendLine($"  Parameters mapped: {mapped}");
            report.AppendLine($"  Property sets: {propertySets.Count}");
            foreach (string ps in propertySets.OrderBy(x => x))
                report.AppendLine($"    • {ps}");
            report.AppendLine();
            report.AppendLine($"  Output: {outputPath}");
            report.AppendLine();
            report.AppendLine("To use: In Revit IFC Export dialog → Modify Setup →");
            report.AppendLine("Property Sets → Load this file as custom mapping.");

            TaskDialog.Show("IFC Property Map", report.ToString());
            StingLog.Info($"IFC property map exported: {mapped} mappings to {outputPath}");
            return Result.Succeeded;
        }
    }

    // ════════════════════════════════════════════════════════════════════
    //  ENH-008: BEP (BIM Execution Plan) Validation
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Validates tag token values against a project BEP JSON file that defines
    /// allowed LOC/ZONE/DISC codes. Catches wrong discipline abbreviations,
    /// non-standard zone codes, and codes inconsistent with the project BEP.
    /// BEP file: the project's own project_bep.json (CoordStores.Bep), with the lists
    /// under "allowed_codes" (Create BEP) or at the top level (older hand-written files):
    ///   { "allowed_loc": ["BLD1","BLD2"], "allowed_zone": ["Z01","Z02"],
    ///     "allowed_disc": ["M","E","P","A","S"], "project_name": "..." }
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class ValidateBepComplianceCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            Document doc = ctx.Doc;

            // The project BEP is the one Create/Update BEP write. There is no fallback to the
            // shipped Data/project_bep.json: that is a corporate sample, and validating a
            // project against it reports another project's codes as this one's rules.
            string bepPath = CoordStores.Bep(doc);
            if (string.IsNullOrEmpty(bepPath) || !File.Exists(bepPath))
            {
                TaskDialog.Show("BEP Validation",
                    "This project has no BEP file.\n\n" +
                    "Use 'Create BEP' (ISO 19650-2 §5.3) to create a pre-contract BEP first.\n\n" +
                    $"Expected at:\n{bepPath ?? "(save the model first)"}\n\n" +
                    "The project_bep.json in the plugin data folder is a sample and is not used.");
                return Result.Cancelled;
            }

            JObject bep;
            try
            {
                bep = JObject.Parse(File.ReadAllText(bepPath));
            }
            catch (Exception ex)
            {
                TaskDialog.Show("BEP Validation", $"Failed to parse BEP file: {ex.Message}");
                return Result.Failed;
            }

            var allowedLoc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allowedZone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allowedDisc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allowedSys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allowedFunc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allowedProd = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Create BEP writes the lists under "allowed_codes"; the older hand-written
            // format kept them at the top level. Read whichever the file uses. Reading only
            // the top level made every wizard-created project BEP report "no allowed code
            // lists" — which is why Create BEP used to copy them into the plugin data folder.
            JToken codes = bep["allowed_codes"] as JObject ?? (JToken)bep;
            if (codes["allowed_loc"] is JArray locArr)
                foreach (string v in locArr) allowedLoc.Add(v);
            if (codes["allowed_zone"] is JArray zoneArr)
                foreach (string v in zoneArr) allowedZone.Add(v);
            if (codes["allowed_disc"] is JArray discArr)
                foreach (string v in discArr) allowedDisc.Add(v);
            if (codes["allowed_sys"] is JArray sysArr)
                foreach (string v in sysArr) allowedSys.Add(v);
            if (codes["allowed_func"] is JArray funcArr)
                foreach (string v in funcArr) allowedFunc.Add(v);
            if (codes["allowed_prod"] is JArray prodArr)
                foreach (string v in prodArr) allowedProd.Add(v);

            if (allowedLoc.Count == 0 && allowedZone.Count == 0 && allowedDisc.Count == 0
                && allowedSys.Count == 0 && allowedFunc.Count == 0 && allowedProd.Count == 0)
            {
                TaskDialog.Show("BEP Validation", "BEP file contains no allowed code lists.");
                return Result.Succeeded;
            }

            // Scan all tagged elements
            var known = new HashSet<string>(TagConfig.DiscMap.Keys);
            int scanned = 0;
            int violations = 0;
            var violationsByType = new Dictionary<string, int>
            {
                ["LOC"] = 0, ["ZONE"] = 0, ["DISC"] = 0,
                ["SYS"] = 0, ["FUNC"] = 0, ["PROD"] = 0
            };
            var sampleViolations = new List<string>();
            int processed = 0;

            foreach (Element el in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                if (++processed % 500 == 0)
                {
                    if (EscapeChecker.IsEscapePressed()) { StingLog.Info("BEP validation cancelled by user."); break; }
                }
                string cat = ParameterHelpers.GetCategoryName(el);
                if (!known.Contains(cat)) continue;

                string tag = ParameterHelpers.GetString(el, ParamRegistry.TAG1);
                if (string.IsNullOrEmpty(tag)) continue;
                scanned++;

                string disc = ParameterHelpers.GetString(el, ParamRegistry.DISC);
                string loc = ParameterHelpers.GetString(el, ParamRegistry.LOC);
                string zone = ParameterHelpers.GetString(el, ParamRegistry.ZONE);
                string sys = ParameterHelpers.GetString(el, ParamRegistry.SYS);
                string func = ParameterHelpers.GetString(el, ParamRegistry.FUNC);
                string prod = ParameterHelpers.GetString(el, ParamRegistry.PROD);

                bool hasViolation = false;

                if (allowedDisc.Count > 0 && !string.IsNullOrEmpty(disc) && !allowedDisc.Contains(disc))
                {
                    violationsByType["DISC"]++;
                    hasViolation = true;
                }
                if (allowedLoc.Count > 0 && !string.IsNullOrEmpty(loc) && loc != "XX" && !allowedLoc.Contains(loc))
                {
                    violationsByType["LOC"]++;
                    hasViolation = true;
                }
                if (allowedZone.Count > 0 && !string.IsNullOrEmpty(zone) && zone != "XX" && zone != "ZZ" && !allowedZone.Contains(zone))
                {
                    violationsByType["ZONE"]++;
                    hasViolation = true;
                }
                if (allowedSys.Count > 0 && !string.IsNullOrEmpty(sys) && sys != "GEN" && !allowedSys.Contains(sys))
                {
                    violationsByType["SYS"]++;
                    hasViolation = true;
                }
                if (allowedFunc.Count > 0 && !string.IsNullOrEmpty(func) && func != "GEN" && !allowedFunc.Contains(func))
                {
                    violationsByType["FUNC"]++;
                    hasViolation = true;
                }
                if (allowedProd.Count > 0 && !string.IsNullOrEmpty(prod) && prod != "GEN" && !allowedProd.Contains(prod))
                {
                    violationsByType["PROD"]++;
                    hasViolation = true;
                }

                if (hasViolation)
                {
                    violations++;
                    if (sampleViolations.Count < 10)
                        sampleViolations.Add($"  {el.Id}: {tag} (DISC={disc}, LOC={loc}, ZONE={zone}, SYS={sys}, FUNC={func}, PROD={prod})");
                }
            }

            var report = new StringBuilder();
            report.AppendLine("BEP Compliance Validation");
            report.AppendLine(new string('═', 50));
            report.AppendLine($"  BEP file: {Path.GetFileName(bepPath)}");
            report.AppendLine($"  Scanned: {scanned} tagged elements");
            report.AppendLine($"  Violations: {violations}");
            report.AppendLine();

            if (allowedDisc.Count > 0)
                report.AppendLine($"  Allowed DISC: {string.Join(", ", allowedDisc)} — violations: {violationsByType["DISC"]}");
            if (allowedLoc.Count > 0)
                report.AppendLine($"  Allowed LOC:  {string.Join(", ", allowedLoc)} — violations: {violationsByType["LOC"]}");
            if (allowedZone.Count > 0)
                report.AppendLine($"  Allowed ZONE: {string.Join(", ", allowedZone)} — violations: {violationsByType["ZONE"]}");
            if (allowedSys.Count > 0)
                report.AppendLine($"  Allowed SYS:  {string.Join(", ", allowedSys)} — violations: {violationsByType["SYS"]}");
            if (allowedFunc.Count > 0)
                report.AppendLine($"  Allowed FUNC: {string.Join(", ", allowedFunc)} — violations: {violationsByType["FUNC"]}");
            if (allowedProd.Count > 0)
                report.AppendLine($"  Allowed PROD: {string.Join(", ", allowedProd)} — violations: {violationsByType["PROD"]}");

            if (sampleViolations.Count > 0)
            {
                report.AppendLine();
                report.AppendLine("Sample violations:");
                foreach (string s in sampleViolations) report.AppendLine(s);
            }

            string status = violations == 0 ? "COMPLIANT" : $"{violations} VIOLATIONS";
            TaskDialog.Show("BEP Validation", report.ToString());
            StingLog.Info($"BEP validation: {scanned} scanned, {violations} violations");
            return Result.Succeeded;
        }
    }

    // ════════════════════════════════════════════════════════════════════════════
    //  RULE-BASED CLASH DETECTION (P12)
    //  Uses ElementIntersectsSolidFilter for MEP-structure and MEP-MEP clashes.
    //  Removes Navisworks dependency for common BIM coordination checks.
    // ════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Legacy AABB-only clash detection retained for direct external callers.
    /// Superseded by <see cref="StingTools.Core.Clash.ClashRunCommand"/>, which
    /// runs the full pipeline (mesh extraction → OBB tree narrow phase →
    /// matrix + rule classify → identity-stable history merge → grouping →
    /// triage → persistence to clashes.json). All STING button tags
    /// ("ClashDetect", "ClashDetection", "ClashRun") and workflow presets
    /// now route to ClashRunCommand.
    /// </summary>
    [Obsolete("Use StingTools.Core.Clash.ClashRunCommand. This legacy bounding-box-only path produces no clashes.json and no triage data.", false)]
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class ClashDetectionCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            var doc = ctx.Doc;

            // Define clash groups: MEP vs Structure
            var mepCats = new List<BuiltInCategory>
            {
                BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting,
                BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_FlexDuctCurves,
                BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting,
                BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_FlexPipeCurves,
                BuiltInCategory.OST_Conduit, BuiltInCategory.OST_ConduitFitting,
                BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting,
                BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_ElectricalEquipment,
            };

            var structCats = new List<BuiltInCategory>
            {
                BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_StructuralColumns,
                BuiltInCategory.OST_Floors, BuiltInCategory.OST_Walls,
                BuiltInCategory.OST_StructuralFoundation,
            };

            // Collect MEP and structure elements
            var mepFilter = new ElementMulticategoryFilter(mepCats);
            var mepElements = new FilteredElementCollector(doc)
                .WherePasses(mepFilter)
                .WhereElementIsNotElementType()
                .ToList();

            var structFilter = new ElementMulticategoryFilter(structCats);
            var structElements = new FilteredElementCollector(doc)
                .WherePasses(structFilter)
                .WhereElementIsNotElementType()
                .ToList();

            if (mepElements.Count == 0)
            {
                TaskDialog.Show("Clash Detection", "No MEP elements found to check for clashes.");
                return Result.Succeeded;
            }

            StingLog.Info($"ClashDetection: checking {mepElements.Count} MEP vs {structElements.Count} structure elements");

            // Phase 1: Bounding box pre-filter for performance
            var clashes = new List<(Element mep, Element other, string type)>();
            int checked_count = 0;

            foreach (var mepEl in mepElements)
            {
                BoundingBoxXYZ mepBB = mepEl.get_BoundingBox(null);
                if (mepBB == null) continue;

                // Check vs structure
                foreach (var strEl in structElements)
                {
                    BoundingBoxXYZ strBB = strEl.get_BoundingBox(null);
                    if (strBB == null) continue;

                    if (BoundingBoxesOverlap(mepBB, strBB))
                    {
                        // PERF-R8: Use direct BooleanOperationsUtils.ExecuteBooleanOperation instead of
                        // per-pair FilteredElementCollector. Previously created a new collector for EVERY
                        // bounding-box-overlapping pair, then scanned ALL model elements just to check one ID.
                        try
                        {
                            Solid mepSolid = GetSolid(mepEl);
                            Solid strSolid = GetSolid(strEl);
                            if (mepSolid != null && strSolid != null)
                            {
                                // Direct solid-solid intersection check — no collector needed
                                Solid intersection = BooleanOperationsUtils.ExecuteBooleanOperation(
                                    mepSolid, strSolid, BooleanOperationsType.Intersect);
                                if (intersection != null && intersection.Volume > 0)
                                {
                                    string mepCat = ParameterHelpers.GetCategoryName(mepEl);
                                    string strCat = ParameterHelpers.GetCategoryName(strEl);
                                    clashes.Add((mepEl, strEl, $"{mepCat} vs {strCat}"));
                                }
                            }
                            else if (mepSolid != null)
                            {
                                // Fallback: use ElementIntersectsSolidFilter but with targeted ID set
                                var intersectFilter = new ElementIntersectsSolidFilter(mepSolid);
                                bool hits = new FilteredElementCollector(doc, new List<ElementId> { strEl.Id })
                                    .WherePasses(intersectFilter)
                                    .Any();
                                if (hits)
                                {
                                    string mepCat = ParameterHelpers.GetCategoryName(mepEl);
                                    string strCat = ParameterHelpers.GetCategoryName(strEl);
                                    clashes.Add((mepEl, strEl, $"{mepCat} vs {strCat}"));
                                }
                            }
                        }
                        catch (Exception ex) { StingLog.Warn($"Solid extraction can fail on some families: {ex.Message}"); }
                    }
                    checked_count++;
                }

                // Check MEP vs MEP (same discipline cross-check)
                foreach (var otherMep in mepElements)
                {
                    if (otherMep.Id.Value <= mepEl.Id.Value) continue; // Avoid duplicates
                    checked_count++;
                    BoundingBoxXYZ otherBB = otherMep.get_BoundingBox(null);
                    if (otherBB == null) continue;

                    // Only cross-discipline: don't flag pipe fitting touching pipe
                    string mepCat = mepEl.Category?.Name ?? "";
                    string otherCat = otherMep.Category?.Name ?? "";
                    if (mepCat == otherCat) continue;

                    string mepDisc = TagConfig.DiscMap.TryGetValue(mepCat, out var mdVal) ? mdVal : "";
                    string otherDisc = TagConfig.DiscMap.TryGetValue(otherCat, out var odVal) ? odVal : "";
                    if (mepDisc == otherDisc) continue;

                    if (BoundingBoxesOverlap(mepBB, otherBB))
                    {
                        try
                        {
                            // PERF-R8: Use direct solid intersection instead of per-pair FilteredElementCollector
                            Solid mepSolid = GetSolid(mepEl);
                            Solid otherSolid = GetSolid(otherMep);
                            if (mepSolid != null && otherSolid != null)
                            {
                                Solid xsect = BooleanOperationsUtils.ExecuteBooleanOperation(
                                    mepSolid, otherSolid, BooleanOperationsType.Intersect);
                                bool hits = xsect != null && xsect.Volume > 0;
                                if (hits)
                                    clashes.Add((mepEl, otherMep, $"{mepCat} vs {otherCat} (cross-discipline)"));
                            }
                        }
                        catch (Exception ex) { StingLog.Warn($"Clash detection solid intersection: {ex.Message}"); }
                    }
                }

                // Cancel check
                if (checked_count % 500 == 0 && EscapeChecker.IsEscapePressed())
                {
                    StingLog.Info("ClashDetection: cancelled by user");
                    break;
                }
            }

            // Report results
            var report = new StringBuilder();
            report.AppendLine($"STING Clash Detection Report");
            report.AppendLine(new string('═', 50));
            report.AppendLine($"MEP elements: {mepElements.Count}");
            report.AppendLine($"Structure elements: {structElements.Count}");
            report.AppendLine($"Clashes found: {clashes.Count}");
            report.AppendLine();

            // Group by type
            var grouped = clashes.GroupBy(c => c.type).OrderByDescending(g => g.Count());
            foreach (var g in grouped.Take(10))
            {
                report.AppendLine($"  {g.Key}: {g.Count()} clashes");
                foreach (var c in g.Take(3))
                {
                    string loc1 = FormatLocation(c.mep);
                    report.AppendLine($"    ID {c.mep.Id.Value} @ {loc1} ↔ ID {c.other.Id.Value}");
                }
                if (g.Count() > 3) report.AppendLine($"    ... and {g.Count() - 3} more");
            }

            // Export to CSV
            if (clashes.Count > 0)
            {
                try
                {
                    string csvPath = OutputLocationHelper.GetRoutedTimestampedPath(doc, "Clash", "STING_CLASH_REPORT", ".csv");

                    var csv = new StringBuilder();
                    csv.AppendLine("ClashType,MEP_ElementId,MEP_Category,MEP_Tag,Other_ElementId,Other_Category,Level");

                    foreach (var c in clashes)
                    {
                        string mepTag = ParameterHelpers.GetString(c.mep, ParamRegistry.TAG1);
                        string lvl = ParameterHelpers.GetString(c.mep, ParamRegistry.LVL);
                        csv.AppendLine($"\"{c.type}\",{c.mep.Id.Value}," +
                            $"\"{ParameterHelpers.GetCategoryName(c.mep)}\",\"{mepTag}\"," +
                            $"{c.other.Id.Value},\"{ParameterHelpers.GetCategoryName(c.other)}\",\"{lvl}\"");
                    }

                    File.WriteAllText(csvPath, csv.ToString());
                    report.AppendLine($"\nCSV exported: {csvPath}");
                }
                catch (Exception ex)
                {
                    StingLog.Warn($"ClashDetection CSV export: {ex.Message}");
                }
            }

            TaskDialog.Show("Clash Detection", report.ToString());
            StingLog.Info($"ClashDetection: {clashes.Count} clashes found");
            return Result.Succeeded;
        }

        private static bool BoundingBoxesOverlap(BoundingBoxXYZ a, BoundingBoxXYZ b)
        {
            return a.Min.X <= b.Max.X && a.Max.X >= b.Min.X &&
                   a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y &&
                   a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;
        }

        private static Solid GetSolid(Element el)
        {
            var geoOpts = new Options { ComputeReferences = false, DetailLevel = ViewDetailLevel.Coarse };
            GeometryElement geoEl = el.get_Geometry(geoOpts);
            if (geoEl == null) return null;

            foreach (GeometryObject gObj in geoEl)
            {
                if (gObj is Solid s && s.Volume > 0) return s;
                if (gObj is GeometryInstance gi)
                {
                    foreach (GeometryObject iObj in gi.GetInstanceGeometry())
                    {
                        if (iObj is Solid is2 && is2.Volume > 0) return is2;
                    }
                }
            }
            return null;
        }

        private static string FormatLocation(Element el)
        {
            BoundingBoxXYZ bb = el.get_BoundingBox(null);
            if (bb == null) return "?";
            XYZ c = (bb.Min + bb.Max) / 2.0;
            return $"({c.X:F1}, {c.Y:F1}, {c.Z:F1})";
        }
    }

    // ════════════════════════════════════════════════════════════════════════════
    //  IFC EXPORT AUTOMATION (P13)
    //  Automated IFC 2x3/4 export with correct STING property sets.
    //  Uses Revit's built-in IFC exporter with custom property set mapping.
    // ════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Automated IFC export with STING property set configuration.
    /// Generates IFC parameter mapping file, configures export options,
    /// and exports to IFC 2x3 or IFC 4 with ISO 19650 properties.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class IFCExportCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            var doc = ctx.Doc;

            if (string.IsNullOrEmpty(doc.PathName))
            {
                TaskDialog.Show("IFC Export", "Save the project before exporting to IFC.");
                return Result.Cancelled;
            }

            // Prompt 12 — surface the "Stabilize IFC GUIDs first" prerequisite.
            // The exported file's GlobalIds must match the IFC_GLOBAL_ID_TXT
            // snapshot that cross-host identity keys on; a non-blocking prompt
            // (with one-click Stabilize) fires only when elements are unstabilised
            // or geometry-stale. A clean model exports without interruption.
            var ifcGuidReport = Commands.Interop.IfcGuidStabilityCheck.Evaluate(doc, taggedOnly: false);
            if (!Commands.Interop.IfcGuidStabilityCheck.ConfirmStabilised(doc, ifcGuidReport, "IFC export", commandData))
                return Result.Cancelled;

            // Choose IFC version
            var versionDlg = new TaskDialog("IFC Export");
            versionDlg.MainInstruction = "Select IFC export version";
            versionDlg.MainContent =
                "The export will include STING property sets:\n" +
                "  - STING_AssetTag (tag tokens, containers)\n" +
                "  - STING_AssetLifecycle (status, revision)\n" +
                "  - STING_AssetIdentity (description, manufacturer, model)\n" +
                "  - STING_AssetCost (unit cost, area)";
            versionDlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,
                "IFC 4 (Recommended)", "ISO 16739-1:2018 — latest standard");
            versionDlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink2,
                "IFC 2x3", "Legacy — broader software compatibility");

            var vResult = versionDlg.Show();
            bool useIfc4 = vResult == TaskDialogResult.CommandLink1;
            if (vResult != TaskDialogResult.CommandLink1 && vResult != TaskDialogResult.CommandLink2)
                return Result.Cancelled;

            // Generate the IFC property mapping file
            string mappingPath = OutputLocationHelper.GetRoutedPath(doc, "IFC", "STING_IFC_MAPPING.txt");

            GeneratePropertyMappingFile(mappingPath);

            // Set up IFC export options
            string ifcFileName = Path.GetFileNameWithoutExtension(doc.PathName) +
                                 $"_STING_{DateTime.Now:yyyyMMdd}";

            // Use Revit IFC export
            try
            {
                var ifcOptions = new IFCExportOptions();
                ifcOptions.FileVersion = useIfc4 ? IFCVersion.IFC4 : IFCVersion.IFC2x3CV2;
                ifcOptions.SpaceBoundaryLevel = 1;
                ifcOptions.ExportBaseQuantities = true;
                ifcOptions.WallAndColumnSplitting = true;
                ifcOptions.AddOption("ExportInternalRevitPropertySets", "true");
                ifcOptions.AddOption("ExportIFCCommonPropertySets", "true");
                ifcOptions.AddOption("ExportUserDefinedPsets", "true");
                ifcOptions.AddOption("ExportUserDefinedPsetsFileName", mappingPath);

                string exportDir = OutputLocationHelper.GetRoutedDirectory(doc, "IFC");
                doc.Export(exportDir, ifcFileName, ifcOptions);

                string version = useIfc4 ? "IFC 4" : "IFC 2x3";
                string outputPath = Path.Combine(exportDir, ifcFileName + ".ifc");
                TaskDialog.Show("IFC Export",
                    $"Export complete ({version}).\n\n" +
                    $"File: {outputPath}\n" +
                    $"Mapping: {mappingPath}\n\n" +
                    "STING property sets included:\n" +
                    "  STING_AssetTag\n" +
                    "  STING_AssetLifecycle\n" +
                    "  STING_AssetIdentity\n" +
                    "  STING_AssetCost");

                StingLog.Info($"IFC export: {version} → {outputPath}");
            }
            catch (Exception ex)
            {
                TaskDialog.Show("IFC Export", $"Export failed: {ex.Message}");
                StingLog.Error("IFC export failed", ex);
                return Result.Failed;
            }

            return Result.Succeeded;
        }

        private static void GeneratePropertyMappingFile(string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# STING IFC Property Mapping File");
            sb.AppendLine("# Generated by StingTools IFC Export");
            sb.AppendLine();

            // STING_AssetTag property set
            sb.AppendLine("PropertySet:\tSTING_AssetTag\tI\t" +
                "IfcBuildingElement,IfcDistributionElement,IfcFlowTerminal,IfcEnergyConversionDevice");
            sb.AppendLine($"\t{ParamRegistry.TAG1}\tText");
            sb.AppendLine($"\t{ParamRegistry.DISC}\tText");
            sb.AppendLine($"\t{ParamRegistry.LOC}\tText");
            sb.AppendLine($"\t{ParamRegistry.ZONE}\tText");
            sb.AppendLine($"\t{ParamRegistry.LVL}\tText");
            sb.AppendLine($"\t{ParamRegistry.SYS}\tText");
            sb.AppendLine($"\t{ParamRegistry.FUNC}\tText");
            sb.AppendLine($"\t{ParamRegistry.PROD}\tText");
            sb.AppendLine($"\t{ParamRegistry.SEQ}\tText");

            // STING_AssetLifecycle
            sb.AppendLine();
            sb.AppendLine("PropertySet:\tSTING_AssetLifecycle\tI\t" +
                "IfcBuildingElement,IfcDistributionElement");
            sb.AppendLine($"\t{ParamRegistry.STATUS}\tText");
            sb.AppendLine($"\t{ParamRegistry.REV}\tText");

            // STING_AssetIdentity
            sb.AppendLine();
            sb.AppendLine("PropertySet:\tSTING_AssetIdentity\tI\t" +
                "IfcBuildingElement,IfcDistributionElement");
            string descParam = "ASS_DESCRIPTION_TXT";
            string mfgParam = "ASS_MANUFACTURER_TXT";
            string modelParam = "ASS_MODEL_NR_TXT";
            sb.AppendLine($"\t{descParam}\tText");
            sb.AppendLine($"\t{mfgParam}\tText");
            sb.AppendLine($"\t{modelParam}\tText");

            // STING_AssetCost
            sb.AppendLine();
            sb.AppendLine("PropertySet:\tSTING_AssetCost\tI\t" +
                "IfcBuildingElement,IfcDistributionElement");
            string costParam = "ASS_CST_UNIT_PRICE_UGX_NR";
            string areaParam = "ASS_AREA_M2_TXT";
            sb.AppendLine($"\t{costParam}\tText");
            sb.AppendLine($"\t{areaParam}\tText");

            try
            {
                File.WriteAllText(path, sb.ToString());
                StingLog.Info($"IFC mapping file generated: {path}");
            }
            catch (Exception ioEx)
            {
                StingLog.Error($"Failed to write IFC mapping file '{path}': {ioEx.Message}");
            }
        }
    }

    // ════════════════════════════════════════════════════════════════════════════
    //  EXCEL ROUND-TRIP IMPORT (P9)
    //  Import BOQ/schedule data back from Excel into Revit parameters.
    //  Closes the quantity management loop for estimators working in Excel.
    // ════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Import BOQ data from Excel back into Revit element parameters.
    /// Matches elements by STING tag (ASS_TAG_1) and updates unit cost,
    /// quantity, description, and other editable parameters.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class ExcelBOQImportCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            var doc = ctx.Doc;

            // Find Excel files in the project directory
            string projectDir = !string.IsNullOrEmpty(doc.PathName)
                ? Path.GetDirectoryName(doc.PathName)
                : null;

            string xlsxPath = null;
            if (projectDir != null)
            {
                // Look for STING BOQ export files
                var candidates = Directory.GetFiles(projectDir, "STING_BOQ_*.xlsx")
                    .OrderByDescending(f => File.GetLastWriteTime(f))
                    .ToList();
                if (candidates.Count > 0) xlsxPath = candidates[0];
            }

            if (xlsxPath == null)
            {
                TaskDialog.Show("Excel BOQ Import",
                    "No STING BOQ Excel file found in the project directory.\n\n" +
                    "Expected file pattern: STING_BOQ_*.xlsx\n" +
                    "Export a BOQ first using the BOQ Export command, edit in Excel,\n" +
                    "then run this command to import changes back.");
                return Result.Cancelled;
            }

            StingLog.Info($"Excel import: reading {xlsxPath}");

            // Read Excel using ClosedXML
            var updates = new List<(string tag, string param, string value)>();
            try
            {
                using (var workbook = new ClosedXML.Excel.XLWorkbook(xlsxPath))
                {
                    var ws = workbook.Worksheets.FirstOrDefault();
                    if (ws == null)
                    {
                        TaskDialog.Show("Excel BOQ Import", "Excel file contains no worksheets.");
                        return Result.Cancelled;
                    }
                    int lastRow = ws.LastRowUsed()?.RowNumber() ?? 0;
                    if (lastRow < 2)
                    {
                        TaskDialog.Show("Excel BOQ Import", "Excel file has no data rows.");
                        return Result.Cancelled;
                    }

                    // Find column headers
                    var headers = new Dictionary<int, string>();
                    int lastCol = ws.LastColumnUsed()?.ColumnNumber() ?? 0;
                    for (int c = 1; c <= lastCol; c++)
                        headers[c] = ws.Cell(1, c).GetString().Trim();

                    int tagCol = headers.FirstOrDefault(h => h.Value == "Tag" || h.Value == "ASS_TAG_1").Key;
                    int costCol = headers.FirstOrDefault(h => h.Value == "Unit_Rate" || h.Value == "UnitPrice").Key;
                    int descCol = headers.FirstOrDefault(h => h.Value == "Description").Key;
                    int qtyCol = headers.FirstOrDefault(h => h.Value == "Quantity" || h.Value == "Qty").Key;

                    if (tagCol == 0)
                    {
                        TaskDialog.Show("Excel BOQ Import",
                            "Cannot find 'Tag' or 'ASS_TAG_1' column in Excel.\n" +
                            "The file must have a column identifying elements by STING tag.");
                        return Result.Cancelled;
                    }

                    for (int r = 2; r <= lastRow; r++)
                    {
                        string tag = ws.Cell(r, tagCol).GetString().Trim();
                        if (string.IsNullOrEmpty(tag)) continue;

                        if (costCol > 0)
                        {
                            string cost = ws.Cell(r, costCol).GetString().Trim();
                            if (!string.IsNullOrEmpty(cost))
                                updates.Add((tag, "ASS_CST_UNIT_PRICE_UGX_NR", cost));
                        }
                        if (descCol > 0)
                        {
                            string desc = ws.Cell(r, descCol).GetString().Trim();
                            if (!string.IsNullOrEmpty(desc))
                                updates.Add((tag, "ASS_DESCRIPTION_TXT", desc));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Excel BOQ Import", $"Error reading Excel: {ex.Message}");
                StingLog.Error("Excel import read failed", ex);
                return Result.Failed;
            }

            if (updates.Count == 0)
            {
                TaskDialog.Show("Excel BOQ Import", "No updatable data found in the Excel file.");
                return Result.Succeeded;
            }

            // Build element index by tag — filter to taggable categories only
            var tagIndex = new Dictionary<string, Element>();
            int boqIndexCount = 0;
            var boqCatFilter = new ElementMulticategoryFilter(SharedParamGuids.AllCategoryEnums);
            foreach (var el in new FilteredElementCollector(doc).WherePasses(boqCatFilter).WhereElementIsNotElementType())
            {
                string t = ParameterHelpers.GetString(el, ParamRegistry.TAG1);
                if (!string.IsNullOrEmpty(t) && !tagIndex.ContainsKey(t))
                    tagIndex[t] = el;
                boqIndexCount++;
                if (boqIndexCount % 5000 == 0)
                    StingLog.Info($"BOQImport: indexing elements... {boqIndexCount}");
            }

            // Confirm
            int matchable = updates.Select(u => u.tag).Distinct().Count(t => tagIndex.ContainsKey(t));
            var confirm = new TaskDialog("Excel BOQ Import");
            confirm.MainInstruction = $"Import {updates.Count} parameter updates";
            confirm.MainContent =
                $"Source: {Path.GetFileName(xlsxPath)}\n" +
                $"Updates: {updates.Count} values across {updates.Select(u => u.tag).Distinct().Count()} tags\n" +
                $"Matchable elements: {matchable}\n\n" +
                "Proceed with import?";
            confirm.CommonButtons = TaskDialogCommonButtons.Ok | TaskDialogCommonButtons.Cancel;
            if (confirm.Show() == TaskDialogResult.Cancel)
                return Result.Cancelled;

            // Apply updates
            int applied = 0, notFound = 0;
            using (Transaction tx = new Transaction(doc, "STING Excel BOQ Import"))
            {
                tx.Start();
                foreach (var (tag, param, value) in updates)
                {
                    if (tagIndex.TryGetValue(tag, out Element el))
                    {
                        ParameterHelpers.SetString(el, param, value, overwrite: true);
                        applied++;
                    }
                    else
                    {
                        notFound++;
                    }
                }
                tx.Commit();
            }

            TaskDialog.Show("Excel BOQ Import",
                $"Import complete:\n\n" +
                $"  Applied: {applied}\n" +
                $"  Not found: {notFound}\n" +
                $"  Source: {Path.GetFileName(xlsxPath)}");

            StingLog.Info($"Excel import: {applied} applied, {notFound} not found from {xlsxPath}");
            return Result.Succeeded;
        }
    }

    // ════════════════════════════════════════════════════════════════════════════
    //  KEYNOTE TABLE AUTO-SYNC (P11)
    //  Auto-syncs keynote entries from a STING CSV file into Revit's keynote
    //  table. Eliminates manual KNO file maintenance.
    // ════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Auto-sync keynote table from STING tag data.
    /// Generates a Revit-compatible keynote text file from the current project's
    /// tag configurations (DISC, SYS, FUNC, PROD codes) and loads it.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class KeynoteSyncCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            var doc = ctx.Doc;

            string knoPath = OutputLocationHelper.GetRoutedPath(doc, "Schedule", "STING_KEYNOTES.txt");

            // Generate keynote file from STING tag configuration
            var sb = new StringBuilder();
            sb.AppendLine("# STING Keynote Table");
            sb.AppendLine("# Auto-generated from tag configuration");
            sb.AppendLine($"# Generated: {DateTime.Now:yyyy-MM-dd HH:mm}");
            sb.AppendLine();

            // Discipline codes as top-level headings
            var discCodes = new Dictionary<string, string>
            {
                {"M", "Mechanical"}, {"E", "Electrical"}, {"P", "Plumbing"},
                {"A", "Architectural"}, {"S", "Structural"}, {"FP", "Fire Protection"},
                {"LV", "Low Voltage"}, {"G", "General"}
            };

            foreach (var disc in discCodes)
            {
                sb.AppendLine(KeynoteTableFormat.Row(disc.Key, disc.Value));
            }
            sb.AppendLine();

            // System codes under each discipline
            foreach (var sysEntry in TagConfig.SysMap)
            {
                string sysCode = sysEntry.Key;
                string funcCode = TagConfig.GetFuncCode(sysCode);
                sb.AppendLine(KeynoteTableFormat.Row(sysCode, $"{sysCode} System ({funcCode})"));
            }
            sb.AppendLine();

            // Product codes from PROD map
            foreach (var prodEntry in TagConfig.ProdMap)
            {
                string catName = prodEntry.Key;
                string prodCode = prodEntry.Value;
                sb.AppendLine(KeynoteTableFormat.Row(prodCode, catName));
            }

            // CSI MasterFormat sections present in the model (Phase G — CSI ↔ keynote
            // integration). Run CSI_Assign first to populate CSI_SECTION_TXT.
            var csiSections = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var el in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                {
                    if (el.Category == null) continue;
                    string sec = ParameterHelpers.GetString(el, ParamRegistry.CSI_SECTION);
                    if (string.IsNullOrWhiteSpace(sec)) continue;
                    if (!csiSections.ContainsKey(sec))
                        csiSections[sec] = ParameterHelpers.GetString(el, ParamRegistry.CSI_TITLE) ?? "";
                }
            }
            catch (Exception cx) { StingLog.Warn($"Keynote CSI scan: {cx.Message}"); }
            if (csiSections.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("# CSI MasterFormat sections (from model — CSI_Assign)");
                foreach (var kv in csiSections.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                    sb.AppendLine(KeynoteTableFormat.Row(kv.Key, kv.Value));
            }

            // Materials, keyed by their code, so a Keynote-by-Material tag prints the same
            // code a Material Tag does (Materials_SyncIdentity sets Keynote = code).
            var matRows = new System.Collections.Generic.SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (Material m in new FilteredElementCollector(doc).OfClass(typeof(Material)))
                {
                    string code = ParameterHelpers.GetString(m, "MAT_CODE");
                    if (string.IsNullOrWhiteSpace(code))
                        code = m.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString();
                    if (string.IsNullOrWhiteSpace(code) || matRows.ContainsKey(code.Trim())) continue;
                    string desc = m.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION)?.AsString() ?? "";
                    bool shortDesc = desc.Trim().Length > 0
                        && desc.Length <= StingTools.Core.Materials.MaterialIdentityPlanner.CalloutNameMaxLength
                        && !StingTools.Core.Materials.MaterialIdentityPlanner.IsStingEnrichedDescription(desc);
                    matRows[code.Trim()] = shortDesc ? desc.Trim() : m.Name;
                }
            }
            catch (Exception mx) { StingLog.Warn($"Keynote material scan: {mx.Message}"); }
            if (matRows.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(KeynoteTableFormat.Row("MAT", "Materials"));
                foreach (var kv in matRows)
                    sb.AppendLine(KeynoteTableFormat.Row(kv.Key, kv.Value, "MAT"));
            }

            try
            {
                File.WriteAllText(knoPath, sb.ToString());
            }
            catch (Exception ioEx)
            {
                StingLog.Error($"Failed to write keynote file '{knoPath}': {ioEx.Message}");
                return Result.Failed;
            }

            // Keynote file generated — user loads via Annotate > Keynoting Settings
            int entries = discCodes.Count + TagConfig.SysMap.Count + TagConfig.ProdMap.Count + csiSections.Count + matRows.Count;
            try
            {
                StingLog.Info($"Keynote file generated at {knoPath} with {entries} entries");
            }
            catch (Exception ex)
            {
                StingLog.Warn($"Keynote sync: {ex.Message}");
            }

            TaskDialog.Show("Keynote Sync",
                $"Keynote file generated: {Path.GetFileName(knoPath)}\n\n" +
                $"  Discipline codes: {discCodes.Count}\n" +
                $"  System codes: {TagConfig.SysMap.Count}\n" +
                $"  Product codes: {TagConfig.ProdMap.Count}\n" +
                $"  CSI sections (model): {csiSections.Count}\n" +
                $"  Materials (model, by code): {matRows.Count}\n" +
                $"  Total entries: {entries}\n\n" +
                $"File: {knoPath}");

            StingLog.Info($"Keynote sync: {entries} entries → {knoPath}");
            return Result.Succeeded;
        }
    }

    // ════════════════════════════════════════════════════════════════════════════
    //  Excel-to-Drafting View — Import spreadsheet tables into Revit views
    //  Excel-to-Drafting View with flexible data overlay.
    // ════════════════════════════════════════════════════════════════════════════

    #region Excel to Drafting View

    /// <summary>
    /// Import an Excel worksheet into a Revit Drafting View as a formatted table
    /// using TextNote cells and DetailLine grid lines. Supports column widths,
    /// row heights, bold headers, merged cells, and auto-scaling.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class ExcelToDraftingViewCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                var ctx = ParameterHelpers.GetContext(commandData);
                if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
                Document doc = ctx.Doc;

                StingLog.Info("ExcelToDraftingView: starting...");

                // Step 1: File picker
                var ofd = new Microsoft.Win32.OpenFileDialog
                {
                    Filter = "Excel Files (*.xlsx)|*.xlsx|All Files (*.*)|*.*",
                    Title = "Select Excel File to Import"
                };
                if (ofd.ShowDialog() != true) return Result.Cancelled;

                string xlsxPath = ofd.FileName;
                string fileName = Path.GetFileNameWithoutExtension(xlsxPath);

                // Step 2: Read Excel and let user pick worksheet
                using var wb = new XLWorkbook(xlsxPath);
                var sheetNames = wb.Worksheets.Select(ws => ws.Name).ToList();
                if (sheetNames.Count == 0)
                {
                    TaskDialog.Show("STING", "No worksheets found in the Excel file.");
                    return Result.Failed;
                }

                string selectedSheet = sheetNames[0];
                if (sheetNames.Count > 1)
                {
                    // Let user pick worksheet
                    var sheetDlg = new TaskDialog("Select Worksheet");
                    sheetDlg.MainInstruction = $"File has {sheetNames.Count} worksheets. Select one:";
                    if (sheetNames.Count >= 1)
                        sheetDlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, sheetNames[0]);
                    if (sheetNames.Count >= 2)
                        sheetDlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, sheetNames[1]);
                    if (sheetNames.Count >= 3)
                        sheetDlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, sheetNames[2]);
                    if (sheetNames.Count >= 4)
                        sheetDlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink4, sheetNames[3]);
                    var sheetResult = sheetDlg.Show();
                    selectedSheet = sheetResult switch
                    {
                        TaskDialogResult.CommandLink1 => sheetNames[0],
                        TaskDialogResult.CommandLink2 => sheetNames.Count >= 2 ? sheetNames[1] : sheetNames[0],
                        TaskDialogResult.CommandLink3 => sheetNames.Count >= 3 ? sheetNames[2] : sheetNames[0],
                        TaskDialogResult.CommandLink4 => sheetNames.Count >= 4 ? sheetNames[3] : sheetNames[0],
                        _ => sheetNames[0]
                    };
                }

                var ws = wb.Worksheet(selectedSheet);
                var usedRange = ws.RangeUsed();
                if (usedRange == null)
                {
                    TaskDialog.Show("STING", "Selected worksheet is empty.");
                    return Result.Failed;
                }

                int totalRows = usedRange.RowCount();
                int totalCols = usedRange.ColumnCount();
                int firstRow = usedRange.FirstRow().RowNumber();
                int firstCol = usedRange.FirstColumn().ColumnNumber();

                // Step 3: Read cell data
                var cellData = new string[totalRows, totalCols];
                var boldCells = new bool[totalRows, totalCols];
                for (int r = 0; r < totalRows; r++)
                {
                    for (int c = 0; c < totalCols; c++)
                    {
                        var cell = ws.Cell(firstRow + r, firstCol + c);
                        cellData[r, c] = cell.GetFormattedString() ?? "";
                        boldCells[r, c] = cell.Style.Font.Bold;
                    }
                }

                // Calculate column widths (in Revit internal feet)
                // Excel column width is in characters; approximate at 2.5mm per char
                double[] colWidths = new double[totalCols];
                for (int c = 0; c < totalCols; c++)
                {
                    double excelWidth = ws.Column(firstCol + c).Width;
                    // Convert Excel width units to feet (1 Excel unit ≈ 7 pixels ≈ 1.85mm)
                    double mmWidth = Math.Max(excelWidth * 1.85, 15); // min 15mm
                    colWidths[c] = mmWidth / 304.8; // mm to feet
                }

                double rowHeight = 6.0 / 304.8; // 6mm row height in feet
                // textSize available: 2.0 / 304.8 (2mm text height in feet)

                // Step 4: Create drafting view
                var viewFamilyType = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                    .FirstOrDefault(vft => vft.ViewFamily == ViewFamily.Drafting);

                if (viewFamilyType == null)
                {
                    TaskDialog.Show("STING", "No Drafting View family type found.");
                    return Result.Failed;
                }

                // Find or create text note type
                var textType = new FilteredElementCollector(doc)
                    .OfClass(typeof(TextNoteType)).Cast<TextNoteType>()
                    .FirstOrDefault();

                if (textType == null)
                {
                    TaskDialog.Show("STING", "No TextNoteType found in document.");
                    return Result.Failed;
                }

                using (var t = new Transaction(doc, "STING Excel to Drafting View"))
                {
                    t.Start();

                    // Create the drafting view
                    var draftView = ViewDrafting.Create(doc, viewFamilyType.Id);
                    // DT-R11-G: Revit refuses [ ] in a view name — "STING Excel — f (Sheet1)".
                    string viewName = StingTools.Core.Drawing.RevitNameRules.Sanitize($"STING Excel — {fileName} [{selectedSheet}]");
                    try { draftView.Name = viewName; }
                    catch (Exception ex) { StingLog.Warn($"Name conflict: {ex.Message}"); draftView.Name = StingTools.Core.Drawing.RevitNameRules.Sanitize($"STING Excel — {fileName} {DateTime.Now:HHmmss}"); }
                    draftView.Scale = 1; // 1:1 for data display

                    // Draw the table
                    double tableTop = 0;
                    double tableLeft = 0;

                    // Draw cell contents (TextNote per cell)
                    int cellsPlaced = 0;
                    for (int r = 0; r < totalRows; r++)
                    {
                        double x = tableLeft;
                        double y = tableTop - (r * rowHeight);

                        for (int c = 0; c < totalCols; c++)
                        {
                            string text = cellData[r, c];
                            if (!string.IsNullOrWhiteSpace(text))
                            {
                                // Place text slightly inset from cell boundary
                                double textX = x + (0.5 / 304.8); // 0.5mm inset
                                double textY = y - (1.5 / 304.8); // 1.5mm down from top

                                var noteOptions = new TextNoteOptions(textType.Id)
                                {
                                    HorizontalAlignment = HorizontalTextAlignment.Left
                                };

                                var note = TextNote.Create(doc, draftView.Id,
                                    new XYZ(textX, textY, 0), text, noteOptions);
                                cellsPlaced++;
                            }
                            x += colWidths[c];
                        }
                    }

                    // Draw grid lines (horizontal and vertical)
                    double tableWidth = colWidths.Sum();
                    double tableHeight = totalRows * rowHeight;

                    // Get a line style (thin lines) — use the first available
                    var lineStyles = doc.Settings.Categories
                        .get_Item(BuiltInCategory.OST_Lines).SubCategories;
                    GraphicsStyle thinLine = null;
                    foreach (Category cat in lineStyles)
                    {
                        if (cat.Name.Contains("Thin") || cat.Name.Contains("thin"))
                        {
                            thinLine = cat.GetGraphicsStyle(GraphicsStyleType.Projection);
                            break;
                        }
                    }
                    // Fallback to first available style
                    if (thinLine == null)
                    {
                        foreach (Category cat in lineStyles)
                        {
                            thinLine = cat.GetGraphicsStyle(GraphicsStyleType.Projection);
                            if (thinLine != null) break;
                        }
                    }

                    ElementId lineStyleId = thinLine?.Id ?? ElementId.InvalidElementId;

                    // Horizontal lines (top of each row + bottom of table)
                    for (int r = 0; r <= totalRows; r++)
                    {
                        double y = tableTop - (r * rowHeight);
                        var start = new XYZ(tableLeft, y, 0);
                        var end = new XYZ(tableLeft + tableWidth, y, 0);
                        if (start.DistanceTo(end) > 0.001)
                        {
                            var line = Line.CreateBound(start, end);
                            var detailLine = doc.Create.NewDetailCurve(draftView, line);
                            if (lineStyleId != ElementId.InvalidElementId)
                                detailLine.LineStyle = doc.GetElement(lineStyleId);
                        }
                    }

                    // Vertical lines (left of each column + right of table)
                    double xPos = tableLeft;
                    for (int c = 0; c <= totalCols; c++)
                    {
                        var start = new XYZ(xPos, tableTop, 0);
                        var end = new XYZ(xPos, tableTop - tableHeight, 0);
                        if (start.DistanceTo(end) > 0.001)
                        {
                            var line = Line.CreateBound(start, end);
                            var detailLine = doc.Create.NewDetailCurve(draftView, line);
                            if (lineStyleId != ElementId.InvalidElementId)
                                detailLine.LineStyle = doc.GetElement(lineStyleId);
                        }
                        if (c < totalCols) xPos += colWidths[c];
                    }

                    // Bold header row — make first row's horizontal lines thicker
                    // (handled by bold text styling in the TextNote)

                    t.Commit();

                    TaskDialog.Show("STING Excel Import",
                        $"Excel data imported to drafting view.\n\n" +
                        $"  View:    {draftView.Name}\n" +
                        $"  Source:  {Path.GetFileName(xlsxPath)} [{selectedSheet}]\n" +
                        $"  Rows:    {totalRows}\n" +
                        $"  Columns: {totalCols}\n" +
                        $"  Cells:   {cellsPlaced}\n\n" +
                        "The drafting view can be placed on any sheet.");
                }

                StingLog.Info($"ExcelToDraftingView: {totalRows}×{totalCols} from {fileName}[{selectedSheet}]");
                return Result.Succeeded;
            }
            catch (OperationCanceledException) { return Result.Cancelled; }
            catch (Exception ex)
            {
                StingLog.Error("ExcelToDraftingViewCommand failed", ex);
                TaskDialog.Show("STING", $"Excel import failed:\n{ex.Message}");
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// Export a Revit schedule to an Excel workbook with formatting preserved.
    /// Reverse of ExcelToDraftingView — takes schedule data out of Revit into XLSX.
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class ScheduleToExcelCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                var ctx = ParameterHelpers.GetContext(commandData);
                if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
                Document doc = ctx.Doc;

                StingLog.Info("ScheduleToExcel: starting...");

                // Collect all schedules
                var schedules = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>()
                    .Where(s => !s.IsTitleblockRevisionSchedule && !s.IsInternalKeynoteSchedule)
                    .OrderBy(s => s.Name).ToList();

                if (schedules.Count == 0)
                {
                    TaskDialog.Show("STING", "No schedules found in the project.");
                    return Result.Failed;
                }

                // Let user pick schedule
                var dlg = new TaskDialog("Select Schedule to Export");
                dlg.MainInstruction = $"Found {schedules.Count} schedules. Select one:";
                var top4 = schedules.Take(4).ToList();
                if (top4.Count >= 1) dlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, top4[0].Name);
                if (top4.Count >= 2) dlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, top4[1].Name);
                if (top4.Count >= 3) dlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, top4[2].Name);
                if (top4.Count >= 4) dlg.AddCommandLink(TaskDialogCommandLinkId.CommandLink4, top4[3].Name);
                var result = dlg.Show();
                int idx = result switch
                {
                    TaskDialogResult.CommandLink1 => 0,
                    TaskDialogResult.CommandLink2 => 1,
                    TaskDialogResult.CommandLink3 => 2,
                    TaskDialogResult.CommandLink4 => 3,
                    _ => -1
                };
                if (idx < 0 || idx >= top4.Count) return Result.Cancelled;

                var schedule = top4[idx];
                var tableData = schedule.GetTableData();
                var sectionBody = tableData.GetSectionData(SectionType.Body);
                int rows = sectionBody.NumberOfRows;
                int cols = sectionBody.NumberOfColumns;

                // Read header section
                var sectionHeader = tableData.GetSectionData(SectionType.Header);
                int headerRows = sectionHeader.NumberOfRows;

                using var wb = new XLWorkbook();
                var ws = wb.AddWorksheet(schedule.Name.Length > 31 ? schedule.Name.Substring(0, 31) : schedule.Name);

                // Write header rows
                int xlRow = 1;
                for (int r = 0; r < headerRows; r++)
                {
                    int headerCols = sectionHeader.NumberOfColumns;
                    for (int c = 0; c < headerCols; c++)
                    {
                        string val = schedule.GetCellText(SectionType.Header, r, c);
                        ws.Cell(xlRow, c + 1).Value = val;
                        ws.Cell(xlRow, c + 1).Style.Font.Bold = true;
                        ws.Cell(xlRow, c + 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#6A1B9A");
                        ws.Cell(xlRow, c + 1).Style.Font.FontColor = XLColor.White;
                    }
                    xlRow++;
                }

                // Write body rows
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        string val = schedule.GetCellText(SectionType.Body, r, c);
                        ws.Cell(xlRow, c + 1).Value = val;
                    }
                    xlRow++;
                }

                ws.Columns().AdjustToContents(1, 80);
                ws.PageSetup.PaperSize = XLPaperSize.A4Paper;

                // Save
                string safeName = string.Join("_", schedule.Name.Split(Path.GetInvalidFileNameChars()));
                string xlsxPath = OutputLocationHelper.GetRoutedPath(doc, "Excel", $"STING_Schedule_{safeName}_{DateTime.Now:yyyyMMdd}.xlsx");

                wb.SaveAs(xlsxPath);

                TaskDialog.Show("STING Schedule Export",
                    $"Schedule exported to Excel:\n\n" +
                    $"  Schedule: {schedule.Name}\n" +
                    $"  Rows:     {rows}\n" +
                    $"  Columns:  {cols}\n\n" +
                    $"  File: {xlsxPath}");

                StingLog.Info($"ScheduleToExcel: {schedule.Name} → {xlsxPath}");
                return Result.Succeeded;
            }
            catch (OperationCanceledException) { return Result.Cancelled; }
            catch (Exception ex)
            {
                StingLog.Error("ScheduleToExcelCommand failed", ex);
                TaskDialog.Show("STING", $"Schedule export failed:\n{ex.Message}");
                return Result.Failed;
            }
        }
    }

    /// <summary>
    /// Batch import sticky notes from an Excel file. Each row maps a tag or element ID
    /// to a note text, enabling bulk QA annotation from external review spreadsheets.
    /// Bulk QA annotation from external review spreadsheets.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class BatchStickyImportCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                var ctx = ParameterHelpers.GetContext(commandData);
                if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
                Document doc = ctx.Doc;

                StingLog.Info("BatchStickyImport: starting...");

                var ofd = new Microsoft.Win32.OpenFileDialog
                {
                    Filter = "Excel Files (*.xlsx)|*.xlsx|CSV Files (*.csv)|*.csv",
                    Title = "Select Notes File (Tag | Note columns)"
                };
                if (ofd.ShowDialog() != true) return Result.Cancelled;

                string filePath = ofd.FileName;

                // Build tag-to-element index
                var tagIndex = new Dictionary<string, Element>(StringComparer.OrdinalIgnoreCase);
                var knownCats = new HashSet<string>(TagConfig.DiscMap.Keys);
                int stickyIndexCount = 0;
                foreach (var el in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                {
                    string cat = ParameterHelpers.GetCategoryName(el);
                    if (!knownCats.Contains(cat)) continue;
                    string tag = ParameterHelpers.GetString(el, ParamRegistry.TAG1);
                    if (!string.IsNullOrEmpty(tag) && !tagIndex.ContainsKey(tag))
                        tagIndex[tag] = el;
                    stickyIndexCount++;
                    if (stickyIndexCount % 5000 == 0)
                        StingLog.Info($"StickyImport: indexing elements... {stickyIndexCount}");
                }

                // Read notes from file
                var notes = new List<(string tag, string note, string category)>();
                if (filePath.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    using var wb = new XLWorkbook(filePath);
                    var ws = wb.Worksheet(1);
                    var range = ws.RangeUsed();
                    if (range == null) { TaskDialog.Show("STING", "Worksheet is empty."); return Result.Failed; }

                    for (int r = 2; r <= range.RowCount() + range.FirstRow().RowNumber() - 1; r++)
                    {
                        string tag = ws.Cell(r, 1).GetFormattedString()?.Trim() ?? "";
                        string note = ws.Cell(r, 2).GetFormattedString()?.Trim() ?? "";
                        string cat = ws.Cell(r, 3).GetFormattedString()?.Trim() ?? "Info";
                        if (!string.IsNullOrEmpty(tag) && !string.IsNullOrEmpty(note))
                            notes.Add((tag, note, cat));
                    }
                }
                else
                {
                    // CSV fallback
                    foreach (string line in File.ReadLines(filePath).Skip(1))
                    {
                        var parts = StingToolsApp.ParseCsvLine(line);
                        if (parts.Length >= 2)
                        {
                            string tag = parts[0].Trim();
                            string note = parts[1].Trim();
                            string cat = parts.Length >= 3 ? parts[2].Trim() : "Info";
                            if (!string.IsNullOrEmpty(tag) && !string.IsNullOrEmpty(note))
                                notes.Add((tag, note, cat));
                        }
                    }
                }

                if (notes.Count == 0)
                {
                    TaskDialog.Show("STING", "No notes found in file.\nExpected columns: Tag | Note | Category (optional)");
                    return Result.Failed;
                }

                // Apply notes to elements
                int applied = 0;
                int notFound = 0;
                using (var t = new Transaction(doc, "STING Batch Sticky Import"))
                {
                    t.Start();
                    foreach (var (tag, note, category) in notes)
                    {
                        if (tagIndex.TryGetValue(tag, out Element el))
                        {
                            // Append to existing note with category prefix
                            string existing = ParameterHelpers.GetString(el, "ASS_NOTES_TXT");
                            string prefix = $"[{category.ToUpper()}]";
                            string newNote = string.IsNullOrEmpty(existing)
                                ? $"{prefix} {note}"
                                : $"{existing}\n{prefix} {note}";
                            ParameterHelpers.SetString(el, "ASS_NOTES_TXT", newNote, overwrite: true);
                            applied++;
                        }
                        else
                        {
                            notFound++;
                        }
                    }
                    t.Commit();
                }

                TaskDialog.Show("STING Batch Sticky Import",
                    $"Notes imported from: {Path.GetFileName(filePath)}\n\n" +
                    $"  Total notes:   {notes.Count}\n" +
                    $"  Applied:       {applied}\n" +
                    $"  Not found:     {notFound}\n\n" +
                    "Notes written to ASS_NOTES_TXT parameter.");

                StingLog.Info($"BatchStickyImport: {applied}/{notes.Count} applied from {filePath}");
                return Result.Succeeded;
            }
            catch (OperationCanceledException) { return Result.Cancelled; }
            catch (Exception ex)
            {
                StingLog.Error("BatchStickyImportCommand failed", ex);
                TaskDialog.Show("STING", $"Batch import failed:\n{ex.Message}");
                return Result.Failed;
            }
        }
    }

    #endregion

    // ════════════════════════════════════════════════════════════════════════════
    //  EXCEL LINK EXPORT — ExLink-style Category + Property Selector (P10)
    //  Lets users pick categories and properties, then exports to Excel.
    //  Category multi-select → property columns → XLSX export
    // ════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// ExLink-style Excel export: user picks categories and properties via
    /// cascading TaskDialogs, then exports selected data to a formatted XLSX file.
    /// Supports bidirectional workflow (exported data can be re-imported via ExcelBOQImport).
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class ExcelLinkExportCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            var doc = ctx.Doc;

            StingLog.Info("ExcelLink Export starting — category/property picker...");

            // ── Step 1: Discover categories present in the model ──
            var catCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var catBics = new Dictionary<string, BuiltInCategory>();
            foreach (Element el in new FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .Where(e => e.Category != null && !string.IsNullOrEmpty(e.Category.Name)))
            {
                string catName = global::StingTools.Core.ParameterHelpers.GetCategoryName(el);
                if (!catCounts.TryGetValue(catName, out int ccVal))
                {
                    try
                    {
                        catBics[catName] = (BuiltInCategory)el.Category.Id.Value;
                    }
                    catch (Exception ex) { StingLog.Warn($"Cast category ID to BuiltInCategory for '{catName}': {ex.Message}"); }
                }
                catCounts[catName] = ccVal + 1;
            }

            if (catCounts.Count == 0)
            {
                TaskDialog.Show("Excel Link", "No element categories found in the model.");
                return Result.Succeeded;
            }

            // Sort by count descending for usability
            var sortedCats = catCounts.OrderByDescending(kv => kv.Value).ToList();

            // ── Step 2: Category picker — paginated TaskDialog (4 per page) ──
            var selectedCats = new List<string>();
            int page = 0;
            int perPage = 4;
            int totalPages = (sortedCats.Count + perPage - 1) / perPage;
            bool pickingCategories = true;

            while (pickingCategories)
            {
                var pageCats = sortedCats.Skip(page * perPage).Take(perPage).ToList();
                var td = new TaskDialog("STING Excel Link — Select Categories");
                td.MainInstruction = $"Select categories to export (Page {page + 1}/{totalPages})";
                td.MainContent = selectedCats.Count > 0
                    ? $"Selected so far: {string.Join(", ", selectedCats)}\n\nClick a category to add/remove it, or click 'Done' to proceed."
                    : "Click categories to select them for export.";

                td.CommonButtons = TaskDialogCommonButtons.Cancel;
                td.DefaultButton = TaskDialogResult.Cancel;

                for (int i = 0; i < pageCats.Count; i++)
                {
                    string cat = pageCats[i].Key;
                    int count = pageCats[i].Value;
                    string check = selectedCats.Contains(cat) ? " ✓" : "";
                    td.AddCommandLink((TaskDialogCommandLinkId)(i + 1),
                        $"{cat}{check} ({count:N0} elements)");
                }

                td.FooterText = selectedCats.Count > 0
                    ? "Press 'Done Selecting' below to proceed to property selection."
                    : "Select at least one category.";

                // Navigation via VerificationText
                string navLabel = "";
                if (page < totalPages - 1 && selectedCats.Count > 0)
                    navLabel = "Done selecting — proceed to properties";
                else if (page < totalPages - 1)
                    navLabel = "Next page →";
                else if (selectedCats.Count > 0)
                    navLabel = "Done selecting — proceed to properties";
                if (!string.IsNullOrEmpty(navLabel))
                    td.VerificationText = navLabel;

                TaskDialogResult result = td.Show();

                if (result == TaskDialogResult.Cancel)
                    return Result.Cancelled;

                // Check navigation checkbox
                if (td.WasVerificationChecked())
                {
                    if (selectedCats.Count > 0)
                    {
                        pickingCategories = false; // proceed
                    }
                    else
                    {
                        page = Math.Min(page + 1, totalPages - 1);
                    }
                    continue;
                }

                // Toggle category selection
                int linkIdx = result switch
                {
                    TaskDialogResult.CommandLink1 => 0,
                    TaskDialogResult.CommandLink2 => 1,
                    TaskDialogResult.CommandLink3 => 2,
                    TaskDialogResult.CommandLink4 => 3,
                    _ => -1
                };

                if (linkIdx >= 0 && linkIdx < pageCats.Count)
                {
                    string cat = pageCats[linkIdx].Key;
                    if (selectedCats.Contains(cat))
                        selectedCats.Remove(cat);
                    else
                        selectedCats.Add(cat);
                }
            }

            if (selectedCats.Count == 0)
            {
                TaskDialog.Show("Excel Link", "No categories selected.");
                return Result.Cancelled;
            }

            // ── Step 3: Collect elements from selected categories ──
            var exportElements = new FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .Where(e => e.Category != null && selectedCats.Contains(global::StingTools.Core.ParameterHelpers.GetCategoryName(e)))
                .ToList();

            if (exportElements.Count == 0)
            {
                TaskDialog.Show("Excel Link", "No elements found in selected categories.");
                return Result.Cancelled;
            }

            // ── Step 4: Discover available parameters from selected elements ──
            var paramNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Always include standard identity fields
            var coreParams = new List<string> {
                "Category", "Family", "Type", "ElementId",
                ParamRegistry.TAG1, ParamRegistry.DISC, ParamRegistry.LOC,
                ParamRegistry.ZONE, ParamRegistry.LVL, ParamRegistry.SYS,
                ParamRegistry.FUNC, ParamRegistry.PROD, ParamRegistry.SEQ,
                "ASS_DESCRIPTION_TXT", "ASS_MANUFACTURER_TXT", "ASS_MODEL_NR_TXT"
            };

            // Sample first 100 elements to discover parameters
            int sampleCount = Math.Min(100, exportElements.Count);
            for (int i = 0; i < sampleCount; i++)
            {
                Element el = exportElements[i];
                foreach (Parameter p in el.Parameters)
                {
                    if (p.Definition != null && !string.IsNullOrEmpty(p.Definition.Name))
                        paramNames.Add(p.Definition.Name);
                }
                // Also check type parameters
                ElementType eType = doc.GetElement(el.GetTypeId()) as ElementType;
                if (eType != null)
                {
                    foreach (Parameter p in eType.Parameters)
                    {
                        if (p.Definition != null && !string.IsNullOrEmpty(p.Definition.Name))
                            paramNames.Add(p.Definition.Name);
                    }
                }
            }

            var allParams = paramNames.OrderBy(p => p).ToList();

            // ── Step 5: Property selection — paginated TaskDialog ──
            // Offer preset groups first, then custom selection
            var selectedParams = new List<string>();

            var presetTd = new TaskDialog("STING Excel Link — Property Selection");
            presetTd.MainInstruction = $"Select properties to export ({exportElements.Count:N0} elements, {selectedCats.Count} categories)";
            presetTd.MainContent = $"Categories: {string.Join(", ", selectedCats)}\n\n" +
                "Choose a property preset or select individual properties.";

            presetTd.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,
                "All STING Tag Parameters",
                "ISO 19650 tag tokens, assembled tags, description, manufacturer, model");
            presetTd.AddCommandLink(TaskDialogCommandLinkId.CommandLink2,
                "Identity + Spatial + Cost",
                "Tags, location, level, zone, room, dimensions, unit price, quantity, total cost");
            presetTd.AddCommandLink(TaskDialogCommandLinkId.CommandLink3,
                "All Available Parameters",
                $"Export all {allParams.Count} discovered parameters (large file)");
            presetTd.AddCommandLink(TaskDialogCommandLinkId.CommandLink4,
                "Custom Selection...",
                "Pick individual parameters from a list");
            presetTd.CommonButtons = TaskDialogCommonButtons.Cancel;

            TaskDialogResult presetResult = presetTd.Show();
            if (presetResult == TaskDialogResult.Cancel)
                return Result.Cancelled;

            switch (presetResult)
            {
                case TaskDialogResult.CommandLink1: // STING Tags
                    selectedParams.AddRange(coreParams);
                    // Add TAG containers
                    foreach (string tag in new[] { "ASS_TAG_2_TXT", "ASS_TAG_3_TXT", "ASS_TAG_4_TXT",
                        "ASS_TAG_5_TXT", "ASS_TAG_6_TXT", "ASS_TAG_7_TXT",
                        "ASS_TAG_7A_TXT", "ASS_TAG_7B_TXT", "ASS_TAG_7C_TXT",
                        "ASS_TAG_7D_TXT", "ASS_TAG_7E_TXT", "ASS_TAG_7F_TXT" })
                    {
                        if (allParams.Contains(tag)) selectedParams.Add(tag);
                    }
                    break;

                case TaskDialogResult.CommandLink2: // Identity + Spatial + Cost
                    selectedParams.AddRange(coreParams);
                    foreach (string p in new[] { "ASS_ROOM_NAME_TXT", "ASS_ROOM_NUM_TXT",
                        "ASS_DEPARTMENT_ASSIGNMENT_TXT", "ASS_GRID_REF_TXT",
                        "ASS_CST_UNIT_PRICE_UGX_NR", "ASS_CST_QUANTITY_NR", "ASS_CST_TOTAL_UGX_NR",
                        "ASS_PMT_INV_UNIT_TXT", "ASS_SIZE_TXT",
                        "BLE_WALL_HEIGHT_MM", "BLE_WALL_LENGTH_MM", "BLE_WALL_THICKNESS_MM",
                        "BLE_DOOR_WIDTH_MM", "BLE_DOOR_HEIGHT_MM",
                        "BLE_WINDOW_WIDTH_MM", "BLE_WINDOW_HEIGHT_MM",
                        "BLE_ELE_AREA_SQ_M" })
                    {
                        if (allParams.Contains(p)) selectedParams.Add(p);
                    }
                    break;

                case TaskDialogResult.CommandLink3: // All parameters
                    selectedParams.AddRange(coreParams);
                    selectedParams.AddRange(allParams.Where(p => !coreParams.Contains(p)));
                    break;

                case TaskDialogResult.CommandLink4: // Custom selection
                    selectedParams.AddRange(coreParams); // always include core
                    // Paginated parameter picker
                    var remainingParams = allParams.Where(p => !coreParams.Contains(p)).ToList();
                    int pPage = 0;
                    int pPerPage = 4;
                    int pTotalPages = (remainingParams.Count + pPerPage - 1) / pPerPage;
                    bool pickingParams = true;
                    var customParams = new HashSet<string>();

                    while (pickingParams)
                    {
                        var pageParams = remainingParams.Skip(pPage * pPerPage).Take(pPerPage).ToList();
                        var ptd = new TaskDialog("STING Excel Link — Custom Properties");
                        ptd.MainInstruction = $"Select properties (Page {pPage + 1}/{pTotalPages})";
                        ptd.MainContent = customParams.Count > 0
                            ? $"Selected: {customParams.Count} custom + {coreParams.Count} core parameters"
                            : $"Core parameters ({coreParams.Count}) always included. Select additional ones.";

                        for (int i = 0; i < pageParams.Count; i++)
                        {
                            string pName = pageParams[i];
                            string check = customParams.Contains(pName) ? " ✓" : "";
                            ptd.AddCommandLink((TaskDialogCommandLinkId)(i + 1), $"{pName}{check}");
                        }
                        ptd.CommonButtons = TaskDialogCommonButtons.Cancel;

                        string pNavLabel;
                        if (pPage < pTotalPages - 1)
                            pNavLabel = "Next page →";
                        else
                            pNavLabel = "Done selecting — export now";
                        ptd.VerificationText = pNavLabel;

                        TaskDialogResult pResult = ptd.Show();
                        if (pResult == TaskDialogResult.Cancel)
                        {
                            pickingParams = false;
                            break;
                        }

                        if (ptd.WasVerificationChecked())
                        {
                            if (pPage < pTotalPages - 1)
                                pPage++;
                            else
                                pickingParams = false;
                            continue;
                        }

                        int pLinkIdx = pResult switch
                        {
                            TaskDialogResult.CommandLink1 => 0,
                            TaskDialogResult.CommandLink2 => 1,
                            TaskDialogResult.CommandLink3 => 2,
                            TaskDialogResult.CommandLink4 => 3,
                            _ => -1
                        };

                        if (pLinkIdx >= 0 && pLinkIdx < pageParams.Count)
                        {
                            string pName = pageParams[pLinkIdx];
                            if (customParams.Contains(pName))
                                customParams.Remove(pName);
                            else
                                customParams.Add(pName);
                        }
                    }
                    selectedParams.AddRange(customParams);
                    break;
            }

            // Deduplicate
            selectedParams = selectedParams.Distinct().ToList();

            StingLog.Info($"ExcelLink: exporting {exportElements.Count} elements, {selectedParams.Count} properties");

            // ── Step 6: Build Excel workbook ──
            using var wb = new XLWorkbook();
            var ws = wb.AddWorksheet("STING Export");

            // Header row
            for (int c = 0; c < selectedParams.Count; c++)
            {
                var cell = ws.Cell(1, c + 1);
                cell.Value = selectedParams[c];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromArgb(0, 112, 192);
                cell.Style.Font.FontColor = XLColor.White;
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }

            // Data rows
            int row = 2;
            foreach (Element el in exportElements)
            {
                for (int c = 0; c < selectedParams.Count; c++)
                {
                    string paramName = selectedParams[c];
                    string value = "";

                    // Handle special computed fields
                    switch (paramName)
                    {
                        case "Category":
                            value = global::StingTools.Core.ParameterHelpers.GetCategoryName(el);
                            break;
                        case "Family":
                            value = ParameterHelpers.GetFamilyName(el);
                            break;
                        case "Type":
                            value = ParameterHelpers.GetFamilySymbolName(el);
                            break;
                        case "ElementId":
                            value = el.Id.Value.ToString();
                            break;
                        default:
                            // Try instance parameter first
                            value = ParameterHelpers.GetString(el, paramName);
                            // Fall back to type parameter
                            if (string.IsNullOrEmpty(value))
                            {
                                ElementType eType = doc.GetElement(el.GetTypeId()) as ElementType;
                                if (eType != null)
                                    value = ParameterHelpers.GetString(eType, paramName);
                            }
                            break;
                    }

                    if (!string.IsNullOrEmpty(value))
                    {
                        // Try to write as number for numeric columns
                        if (NumberText.TryParse(value, out double numVal))
                        {
                            ws.Cell(row, c + 1).Value = numVal;
                            ws.Cell(row, c + 1).Style.NumberFormat.Format = "#,##0.##";
                        }
                        else
                        {
                            ws.Cell(row, c + 1).Value = value;
                        }
                    }
                }
                row++;
                if ((row - 2) % 500 == 0 && EscapeChecker.IsEscapePressed())
                {
                    StingLog.Info($"ExcelExport: cancelled by user after {row - 2} rows");
                    break;
                }
            }

            // Auto-fit columns (cap at 40 chars wide)
            for (int c = 1; c <= selectedParams.Count; c++)
            {
                ws.Column(c).AdjustToContents(1, Math.Min(row, 200));
                if (ws.Column(c).Width > 40) ws.Column(c).Width = 40;
            }

            // Freeze header row
            ws.SheetView.FreezeRows(1);

            // Auto-filter
            if (row > 2)
                ws.Range(1, 1, row - 1, selectedParams.Count).SetAutoFilter();

            // Print settings
            ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
            ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;

            // ── Save ──
            string defaultDir = OutputLocationHelper.GetRoutedDirectory(doc, "Excel");
            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string safeTitle = string.Join("_", doc.Title.Split(Path.GetInvalidFileNameChars()));
            string fileName = $"STING_LINK_{safeTitle}_{timestamp}.xlsx";

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save Excel Link Export",
                Filter = "Excel Files (*.xlsx)|*.xlsx|All Files (*.*)|*.*",
                FileName = fileName,
                InitialDirectory = defaultDir
            };
            if (dlg.ShowDialog() != true)
                return Result.Cancelled;

            try
            {
                wb.SaveAs(dlg.FileName);
                StingLog.Info($"ExcelLink exported to {dlg.FileName}");
            }
            catch (Exception ex)
            {
                StingLog.Error($"ExcelLink export failed: {ex.Message}");
                string fallback = Path.Combine(Path.GetTempPath(), fileName);
                try { wb.SaveAs(fallback); }
                catch (Exception ex2)
                {
                    TaskDialog.Show("Excel Link", $"Could not save:\n{ex2.Message}\n{ex2.Message}");
                    return Result.Failed;
                }
            }

            TaskDialog.Show("STING Excel Link",
                $"Export complete!\n\n" +
                $"Categories: {string.Join(", ", selectedCats)}\n" +
                $"Properties: {selectedParams.Count}\n" +
                $"Elements:   {exportElements.Count:N0}\n" +
                $"Rows:       {row - 2:N0}\n\n" +
                $"Saved to: {dlg.FileName}");

            return Result.Succeeded;
        }
    }

    // ════════════════════════════════════════════════════════════════════════════
    //  BOQ DESCRIPTION INTELLIGENCE — TAG7 + NRM2 Integration Engine
    //  Provides QS-grade natural language descriptions for BOQ line items
    //  by combining TAG7 narrative sections with NRM2 description templates.
    // ════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Shared engine for generating intelligent BOQ descriptions from TAG7 narratives
    /// and NRM2 CSV templates. Used by BOQExportCommand for rich item descriptions.
    /// </summary>
    internal static class BOQDescriptionEngine
    {
        /// <summary>NRM2 description template loaded from BOQ_TEMPLATE.csv Section 9.</summary>
        internal class DescriptionTemplate
        {
            public string Category;
            public string NRM2Ref;
            public string Pattern;
            public string[] DimensionTokens;
            public string WorkmanshipStd;
        }

        /// <summary>TAG7 integration settings loaded from BOQ_TEMPLATE.csv Section 10.</summary>
        internal class Tag7Settings
        {
            public bool UseTag7Identity = true;
            public bool UseTag7Tech = true;
            public bool UseTag7Spatial = false;
            public bool UseTag7Lifecycle = false;
            public bool FallbackToFamilyType = true;
            public bool IncludeMaterialName = true;
            public bool IncludeDimensions = true;
            public bool IncludeWorkmanshipStd = true;
            public int DescriptionMaxLength = 250;
            public string BOQMode = "NRM2"; // NRM2 or NARRATIVE
        }

        private static Dictionary<string, DescriptionTemplate> _templates;
        private static Tag7Settings _settings;

        /// <summary>Paragraph templates loaded from BOQ_DESCRIPTIONS.json (one per NRM2 item).</summary>
        internal class ParagraphTemplate
        {
            public string Category;
            public string Nrm2Section;
            public string Paragraph;           // e.g., "Supply and fix [material] [element_type] ..."
            public string[] Placeholders;      // e.g., ["material","element_type","location","standard"]
            // Variant match criteria (Gap 3) — empty = no constraint
            public string FamilyContains;
            public string TypeContains;
            public string SystemContains;
            public string DiscContains;
            public int Specificity =>
                  (string.IsNullOrEmpty(FamilyContains) ? 0 : 1)
                + (string.IsNullOrEmpty(TypeContains) ? 0 : 1)
                + (string.IsNullOrEmpty(SystemContains) ? 0 : 1)
                + (string.IsNullOrEmpty(DiscContains) ? 0 : 1);
        }

        /// <summary>All paragraph templates indexed per-category (may have multiple variants per category).</summary>
        private static List<ParagraphTemplate> _paragraphs;

        /// <summary>Material-name → paragraph-template override (loaded from _bim_manager/material_boq_links.json).</summary>
        private static Dictionary<string, ParagraphTemplate> _materialLinks;

        /// <summary>
        /// Tokens that MUST NEVER appear in a description paragraph. Costs and
        /// quantities belong in their own columns; a QS should never see figures
        /// embedded in the descriptive prose.
        /// </summary>
        private static readonly HashSet<string> _forbiddenParagraphTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "qty", "quantity", "rate", "unit_rate", "amount", "total", "cost",
            "price", "unit_price", "subtotal"
        };

        /// <summary>
        /// Load NRM2 description templates and TAG7 integration settings from BOQ_TEMPLATE.csv.
        /// </summary>
        internal static void LoadTemplates()
        {
            _templates = new Dictionary<string, DescriptionTemplate>(StringComparer.OrdinalIgnoreCase);
            _settings = new Tag7Settings();

            try
            {
                string csvPath = StingToolsApp.FindDataFile("BOQ_TEMPLATE.csv");
                if (string.IsNullOrEmpty(csvPath)) return;

                string currentSection = "";
                bool headerSkipped = false;

                foreach (string line in File.ReadLines(csvPath))
                {
                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("##") || string.IsNullOrEmpty(trimmed)) continue;

                    if (trimmed.StartsWith("SECTION,", StringComparison.OrdinalIgnoreCase))
                    {
                        currentSection = trimmed.Substring(8).Trim().ToUpperInvariant();
                        headerSkipped = false;
                        continue;
                    }

                    if (currentSection == "DESCRIPTION_TEMPLATES")
                    {
                        if (!headerSkipped) { headerSkipped = true; continue; }
                        var cols = StingToolsApp.ParseCsvLine(trimmed);
                        if (cols.Length >= 5)
                        {
                            _templates[cols[0].Trim()] = new DescriptionTemplate
                            {
                                Category = cols[0].Trim(),
                                NRM2Ref = cols[1].Trim(),
                                Pattern = cols[2].Trim(),
                                DimensionTokens = cols[3].Trim().Split('|'),
                                WorkmanshipStd = cols[4].Trim()
                            };
                        }
                    }
                    else if (currentSection == "TAG7_INTEGRATION")
                    {
                        if (!headerSkipped) { headerSkipped = true; continue; }
                        var cols = StingToolsApp.ParseCsvLine(trimmed);
                        if (cols.Length >= 2)
                        {
                            string key = cols[0].Trim().ToUpperInvariant();
                            string val = cols[1].Trim();
                            switch (key)
                            {
                                case "USE_TAG7_IDENTITY": _settings.UseTag7Identity = val.Equals("TRUE", StringComparison.OrdinalIgnoreCase); break;
                                case "USE_TAG7_TECH": _settings.UseTag7Tech = val.Equals("TRUE", StringComparison.OrdinalIgnoreCase); break;
                                case "USE_TAG7_SPATIAL": _settings.UseTag7Spatial = val.Equals("TRUE", StringComparison.OrdinalIgnoreCase); break;
                                case "USE_TAG7_LIFECYCLE": _settings.UseTag7Lifecycle = val.Equals("TRUE", StringComparison.OrdinalIgnoreCase); break;
                                case "FALLBACK_TO_FAMILY_TYPE": _settings.FallbackToFamilyType = val.Equals("TRUE", StringComparison.OrdinalIgnoreCase); break;
                                case "INCLUDE_MATERIAL_NAME": _settings.IncludeMaterialName = val.Equals("TRUE", StringComparison.OrdinalIgnoreCase); break;
                                case "INCLUDE_DIMENSIONS": _settings.IncludeDimensions = val.Equals("TRUE", StringComparison.OrdinalIgnoreCase); break;
                                case "INCLUDE_WORKMANSHIP_STD": _settings.IncludeWorkmanshipStd = val.Equals("TRUE", StringComparison.OrdinalIgnoreCase); break;
                                case "DESCRIPTION_MAX_LENGTH": int.TryParse(val, out int maxLen); if (maxLen > 0) _settings.DescriptionMaxLength = maxLen; break;
                                case "BOQ_MODE": _settings.BOQMode = val; break;
                            }
                        }
                    }
                }

                if (_templates.Count > 0)
                    StingLog.Info($"BOQ description templates loaded: {_templates.Count} categories");
            }
            catch (Exception ex)
            {
                StingLog.Warn($"Failed to load BOQ description templates: {ex.Message}");
            }

            // Also load the paragraph catalogue (NRM2-per-item prose templates)
            LoadParagraphTemplates();
        }

        /// <summary>
        /// Loads NRM2 paragraph templates.
        /// When <paramref name="doc"/> is supplied, this merges THREE sources via
        /// <see cref="BOQTemplateLibrary.LoadAll"/>:
        ///   1. built-in   — Data/BOQ_DESCRIPTIONS.json (ships with plugin)
        ///   2. company    — %APPDATA%/STING/boq_templates_library.json (reusable across projects)
        ///   3. project    — &lt;project&gt;/_bim_manager/boq_custom_templates.json (per-project)
        /// When doc is null, falls back to built-in only (keeps compatibility with
        /// any callers that don't have a document handle).
        /// </summary>
        internal static void LoadParagraphTemplates(Document doc = null)
        {
            _paragraphs = new List<ParagraphTemplate>();
            try
            {
                IEnumerable<BOQTemplate> merged;
                if (doc != null)
                {
                    merged = BOQTemplateLibrary.LoadAll(doc, StingToolsApp.DataPath);
                }
                else
                {
                    merged = BOQTemplateLibrary.LoadBuiltin(StingToolsApp.DataPath);
                }

                foreach (var t in merged)
                {
                    if (string.IsNullOrEmpty(t?.Paragraph)) continue;
                    // Safety check: strip any forbidden cost/qty tokens at load time.
                    // ForbiddenPlaceholders lives in BOQTemplateLibrary and is also
                    // enforced at placeholder-resolution time as a belt-and-braces measure.
                    foreach (var token in t.Placeholders ?? Array.Empty<string>())
                    {
                        if (_forbiddenParagraphTokens.Contains(token))
                            StingLog.Warn($"BOQ template ({t.Source}): cost/qty token '{token}' in paragraph for {t.Category} §{t.Nrm2Section} — stripped at export.");
                    }

                    _paragraphs.Add(new ParagraphTemplate
                    {
                        Category = t.Category ?? "",
                        Nrm2Section = t.Nrm2Section ?? "",
                        Paragraph = t.Paragraph ?? "",
                        Placeholders = t.Placeholders ?? Array.Empty<string>(),
                        FamilyContains = t.FamilyContains ?? "",
                        TypeContains = t.TypeContains ?? "",
                        SystemContains = t.SystemContains ?? "",
                        DiscContains = t.DiscContains ?? ""
                    });
                }

                if (_paragraphs.Count > 0)
                    StingLog.Info($"BOQ paragraph templates loaded: {_paragraphs.Count}" +
                                  (doc != null ? " (built-in + company + project)" : " (built-in only)"));
            }
            catch (Exception ex) { StingLog.Warn($"LoadParagraphTemplates: {ex.Message}"); }
        }

        /// <summary>
        /// Loads per-material paragraph overrides from _bim_manager/material_boq_links.json
        /// (written by the Material Manager BOQ Link tab). Call once per export run.
        /// </summary>
        internal static void LoadMaterialLinks(Document doc)
        {
            _materialLinks = new Dictionary<string, ParagraphTemplate>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string projDir = Path.GetDirectoryName(doc.PathName) ?? "";
                if (string.IsNullOrEmpty(projDir)) return;
                string p = Path.Combine(ProjectFolderEngine.GetMetaPath(doc, "STING_BIM_MANAGER"), "material_boq_links.json");
                if (!File.Exists(p)) return;
                var arr = JArray.Parse(File.ReadAllText(p));
                foreach (var item in arr)
                {
                    string name = item["material_name"]?.ToString();
                    string para = item["paragraph"]?.ToString() ?? "";
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(para)) continue;
                    _materialLinks[name] = new ParagraphTemplate
                    {
                        Category = item["category"]?.ToString() ?? "",
                        Nrm2Section = item["nrm2_section"]?.ToString() ?? "",
                        Paragraph = para,
                        Placeholders = Array.Empty<string>()
                    };
                }
                if (_materialLinks.Count > 0)
                    StingLog.Info($"Material→BOQ links loaded: {_materialLinks.Count}");
            }
            catch (Exception ex) { StingLog.Warn($"LoadMaterialLinks: {ex.Message}"); }
        }

        /// <summary>The current BOQ mode (NRM2 / NARRATIVE / PARAGRAPH) — exposed for callers.</summary>
        internal static string CurrentMode => _settings?.BOQMode ?? "NRM2";

        /// <summary>Paragraph template count (for pre-flight reporting).</summary>
        internal static int ParagraphTemplateCount => _paragraphs?.Count ?? 0;

        /// <summary>Material link count (for pre-flight reporting).</summary>
        internal static int MaterialLinkCount => _materialLinks?.Count ?? 0;

        /// <summary>
        /// Builds a prose paragraph description for a BOQ line item.
        /// Rules (NRM2-compliant):
        ///   1. Paragraph describes the ITEM'S PROPERTIES ONLY
        ///      (material, dimensions, standard, finishes, location, fire rating).
        ///   2. NEVER includes quantity, unit rate, amount, or cost — those go
        ///      in dedicated columns at the export layer.
        ///   3. Placeholder resolution draws from STING tokens, native Revit
        ///      parameters, measured geometry, and TAG7 narrative sections.
        ///   4. Template selection priority:
        ///        a) material link override (if the element's material is linked)
        ///        b) category-matched paragraph from BOQ_DESCRIPTIONS.json
        ///        c) NRM2 {TOKEN} pattern from BOQ_TEMPLATE.csv (legacy)
        ///        d) TAG7-joined sentence (final fallback)
        /// </summary>
        internal static string BuildParagraphDescription(Document doc, Element el,
            string categoryName, string familyName, string typeName, string existingDesc)
        {
            if (_paragraphs == null) LoadParagraphTemplates();
            if (_materialLinks == null) _materialLinks = new Dictionary<string, ParagraphTemplate>(StringComparer.OrdinalIgnoreCase);

            // Gather element properties for placeholder resolution.
            var vals = BuildPlaceholderValues(doc, el, categoryName, familyName, typeName, existingDesc);

            // 1. Material link override takes priority
            ParagraphTemplate tpl = null;
            string materialName = vals.TryGetValue("material", out var m) ? m : "";
            if (!string.IsNullOrEmpty(materialName) && _materialLinks.TryGetValue(materialName, out var linkTpl))
                tpl = linkTpl;

            // 2. Category-matched paragraph with specificity-ranked selection (Gap 3).
            //    Variant templates (FamilyContains/TypeContains/SystemContains/DiscContains)
            //    beat plain category templates when all their non-empty matchers match the
            //    element. A variant with 2 matching matchers beats one with 1.
            if (tpl == null && _paragraphs != null)
            {
                string system = ParameterHelpers.GetString(el, ParamRegistry.SYS) ?? "";
                string disc = ParameterHelpers.GetString(el, ParamRegistry.DISC) ?? "";
                string family = familyName ?? "";
                string type = typeName ?? "";

                bool VariantMatches(ParagraphTemplate p)
                {
                    // All non-empty variant fields must be satisfied
                    if (!string.IsNullOrEmpty(p.FamilyContains) &&
                        family.IndexOf(p.FamilyContains, StringComparison.OrdinalIgnoreCase) < 0) return false;
                    if (!string.IsNullOrEmpty(p.TypeContains) &&
                        type.IndexOf(p.TypeContains, StringComparison.OrdinalIgnoreCase) < 0) return false;
                    if (!string.IsNullOrEmpty(p.SystemContains) &&
                        system.IndexOf(p.SystemContains, StringComparison.OrdinalIgnoreCase) < 0) return false;
                    if (!string.IsNullOrEmpty(p.DiscContains) &&
                        !string.Equals(disc, p.DiscContains, StringComparison.OrdinalIgnoreCase)) return false;
                    return true;
                }

                bool CategoryMatches(ParagraphTemplate p)
                {
                    if (string.IsNullOrEmpty(p.Category)) return false;
                    if (string.Equals(p.Category, categoryName, StringComparison.OrdinalIgnoreCase)) return true;
                    return categoryName.IndexOf(p.Category, StringComparison.OrdinalIgnoreCase) >= 0 ||
                           p.Category.IndexOf(categoryName, StringComparison.OrdinalIgnoreCase) >= 0;
                }

                tpl = _paragraphs
                    .Where(p => CategoryMatches(p) && VariantMatches(p))
                    .OrderByDescending(p => p.Specificity)  // more-specific variants win
                    .ThenBy(p => string.Equals(p.Category, categoryName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .FirstOrDefault();
            }

            // 3. If still no paragraph template, fall back to existing NRM2/TAG7 builder.
            if (tpl == null)
                return BuildDescription(doc, el, categoryName, familyName, typeName, existingDesc);

            // 4. Resolve [placeholder] tokens.
            string result = ResolveParagraphPlaceholders(tpl.Paragraph, vals);

            // 5. Truncate only if grossly oversize (NRM2 items can be long, allow 500 chars).
            int maxLen = Math.Max(_settings?.DescriptionMaxLength ?? 250, 500);
            if (result.Length > maxLen) result = result.Substring(0, maxLen - 3) + "...";

            return result;
        }

        /// <summary>
        /// Builds the placeholder value dictionary used for paragraph resolution.
        /// Keys are lowercase to match BOQ_DESCRIPTIONS.json placeholder names.
        /// </summary>
        private static Dictionary<string, string> BuildPlaceholderValues(Document doc, Element el,
            string categoryName, string familyName, string typeName, string existingDesc)
        {
            var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Put(string key, string val) { if (!string.IsNullOrEmpty(val)) v[key] = val; }
            // First parameter with a value, in the unit its name states.
            string First(params string[] names)
            {
                foreach (var n in names)
                {
                    string s = ParameterHelpers.GetValueText(el, n);
                    if (!string.IsNullOrWhiteSpace(s) && s != "0") return s;
                }
                return "";
            }

            // Identity
            Put("material", GetMaterialName(doc, el));
            Put("element_type", typeName);
            Put("family", familyName);
            Put("type", typeName);
            Put("manufacturer", ParameterHelpers.GetString(el, "ASS_MANUFACTURER_TXT"));
            Put("model", ParameterHelpers.GetString(el, "ASS_MODEL_NR_TXT"));
            Put("model_ref", ParameterHelpers.GetString(el, "ASS_MODEL_NR_TXT"));
            Put("manufacturer_ref", (ParameterHelpers.GetString(el, "ASS_MANUFACTURER_TXT") + " " + ParameterHelpers.GetString(el, "ASS_MODEL_NR_TXT")).Trim());

            // Spatial context
            string loc = ParameterHelpers.GetString(el, ParamRegistry.LOC);
            string zone = ParameterHelpers.GetString(el, ParamRegistry.ZONE);
            string lvl = ParameterHelpers.GetString(el, ParamRegistry.LVL);
            string room = "";
            try
            {
                var r = ParameterHelpers.GetRoomAtElement(doc, el);
                if (r != null) room = r.Name ?? "";
            }
            catch (Exception ex) { StingLog.Warn($"Room lookup for BOQ paragraph: {ex.Message}"); }
            string locDesc = BuildLocationPhrase(room, loc, zone, lvl);
            Put("location", locDesc);
            Put("level", lvl);

            // Dimensions (mm / m / m²) sourced from STING params with safe fallbacks.
            PutDim(el, v, "width",       "BLE_DOOR_WIDTH_MM", "BLE_WINDOW_WIDTH_MM", "BLE_CBL_TRAY_WIDTH_MM", "BLE_WALL_LENGTH_MM");
            PutDim(el, v, "height",      "BLE_WALL_HEIGHT_MM", "BLE_DOOR_HEIGHT_MM", "BLE_WINDOW_HEIGHT_MM");
            PutDim(el, v, "thickness",   "BLE_WALL_THICKNESS_MM", "BLE_FLR_THICKNESS_MM");
            PutDim(el, v, "depth",       "BLE_CBL_TRAY_DEPTH_MM", "BLE_FLR_THICKNESS_MM");
            PutDim(el, v, "sill_height", "BLE_WINDOW_SILL_HEIGHT_FROM_FLR_MM");
            PutDim(el, v, "size",        "ASS_SIZE_TXT");
            PutDim(el, v, "diameter",    "ASS_SIZE_TXT");
            PutDim(el, v, "airflow",     ParamRegistry.HVC_AIRFLOW);
            PutDim(el, v, "rating",      "ELC_PWR_KW");
            PutDim(el, v, "voltage",     "ELC_VOLTAGE_V");
            PutDim(el, v, "phases",      "ELC_CKT_PHASE_COUNT_NR");

            // Specs / standards
            Put("fire_rating", ParameterHelpers.GetString(el, "PER_FIRE_RATING_TXT"));
            Put("standard", ResolveWorkmanshipStandard(categoryName));
            Put("finish", ParameterHelpers.GetString(el, "ASS_FINISH_TXT"));
            Put("insulation", ParameterHelpers.GetString(el, "BLE_WALL_INSULATION_TXT"));
            // substrate / fixings / edge trim have no parameter anywhere; the names read
            // here before were never defined, so they are no longer read.
            Put("frame_material", ParameterHelpers.GetString(el, "PER_FRAME_MATERIAL_TXT"));
            Put("hardware", First("BLE_DOOR_HARDWARE_SPECIFICATION_TXT", "BLE_CASEWORK_HARDWARE_TXT"));
            Put("glass_spec", First("ARC_GLAZING_SPEC_TXT", "BLE_WINDOW_GLAZING_TYPE_SINGLE_DOUBLE_TRIPLE_TXT", "BLE_DOOR_GLAZING_TYPE_TXT", "BLE_PANEL_GLASS_TYPE_TXT"));
            Put("door_type", typeName);
            Put("window_type", typeName);
            Put("foundation_type", typeName);
            Put("terminal_type", typeName);
            Put("concrete_spec", ParameterHelpers.GetString(el, "BLE_STRUCT_CONCRETE_GRADE_TXT"));
            Put("reinforcement", ParameterHelpers.GetString(el, "STR_REBAR_DETAIL_TXT"));
            Put("section_size", ParameterHelpers.GetString(el, "STR_SECTION_PROFILE_TXT"));
            Put("equipment_type", typeName);
            Put("furniture_type", typeName);
            Put("casework_type", typeName);
            Put("worktop_material", ParameterHelpers.GetString(el, "BLE_CASEWORK_MATERIAL_TXT"));
            // Support / hanger / baluster / rib spacing, all in mm.
            Put("spacing", First("PLM_PPE_SUPPORTS_SPACING_MM", "HVC_DCT_SUPPORTS_SPACING_MM", "ELC_CDT_SUPPORT_SPACING_MM",
                                 "ELC_CBT_SUPPORT_SPACING_MM", "STING_HANGER_SPACING_MM", "BLE_RAILING_BALUSTER_SPACING_MM", "BLE_SLAB_RIB_SPACING_MM"));
            Put("dimensions", BuildDimensionSummary(v));

            // User-provided descriptions (last resort)
            Put("description", existingDesc ?? ParameterHelpers.GetString(el, "ASS_DESCRIPTION_TXT"));
            Put("notes", ParameterHelpers.GetString(el, "ASS_NOTES_TXT"));

            return v;
        }

        /// <summary>Builds a readable location phrase from spatial tokens.</summary>
        private static string BuildLocationPhrase(string room, string loc, string zone, string lvl)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(lvl) && lvl != "XX")
            {
                string lvlName = lvl switch
                {
                    "GF" or "L00" => "Ground Floor",
                    "RF" => "Roof Level",
                    _ when lvl.StartsWith("B") => $"Basement {lvl.Substring(1)}",
                    _ when lvl.StartsWith("L") => $"Level {lvl.Substring(1).TrimStart('0')}",
                    _ => lvl
                };
                parts.Add(lvlName);
            }
            if (!string.IsNullOrEmpty(room)) parts.Add(room);
            else if (!string.IsNullOrEmpty(zone) && zone != "ZZ") parts.Add($"Zone {zone}");
            if (parts.Count == 0 && !string.IsNullOrEmpty(loc) && loc != "XX") parts.Add(loc);
            return string.Join(", ", parts);
        }

        /// <summary>Maps category to a default workmanship standard (BS EN / Part L / etc.).</summary>
        /// <summary>
        /// Category → (workmanship standard, default unit) rules loaded from
        /// BOQ_TEMPLATE.csv SECTION 11. Populated lazily by
        /// <see cref="EnsureInferenceRules"/>. Items near the top of the CSV
        /// section win on ties (first-match-wins).
        /// </summary>
        private static List<(string pattern, string standard, string unit)> _inferenceRules;

        /// <summary>Loads SECTION 11 rules on first use.</summary>
        private static void EnsureInferenceRules()
        {
            if (_inferenceRules != null) return;
            var rules = new List<(string, string, string)>();
            try
            {
                string csvPath = StingToolsApp.FindDataFile("BOQ_TEMPLATE.csv");
                if (!string.IsNullOrEmpty(csvPath) && File.Exists(csvPath))
                {
                    bool inSection = false;
                    bool headerSkipped = false;
                    foreach (string line in File.ReadLines(csvPath))
                    {
                        string t = line?.Trim();
                        if (string.IsNullOrEmpty(t) || t.StartsWith("##")) continue;
                        if (t.StartsWith("SECTION,", StringComparison.OrdinalIgnoreCase))
                        {
                            inSection = t.Substring(8).Trim().Equals("CATEGORY_INFERENCE", StringComparison.OrdinalIgnoreCase);
                            headerSkipped = false;
                            continue;
                        }
                        if (!inSection) continue;
                        if (!headerSkipped) { headerSkipped = true; continue; }
                        var cols = StingToolsApp.ParseCsvLine(t);
                        if (cols.Length >= 3)
                        {
                            string pat = cols[0].Trim().ToLowerInvariant();
                            string std = cols[1].Trim();
                            string unit = cols[2].Trim();
                            if (!string.IsNullOrEmpty(pat)) rules.Add((pat, std, unit));
                        }
                    }
                }
            }
            catch (Exception ex) { StingLog.Warn($"EnsureInferenceRules: {ex.Message}"); }
            _inferenceRules = rules;
            if (rules.Count > 0) StingLog.Info($"BOQ category inference rules loaded: {rules.Count}");
        }

        /// <summary>
        /// Data-driven unit inference — SECTION 11 first, then hardcoded fallback.
        /// Used by BOQExportCommand when ASS_PMT_INV_UNIT_TXT is empty on an element.
        /// </summary>
        internal static string InferUnitForCategory(string category)
        {
            if (string.IsNullOrEmpty(category)) return "NO";
            EnsureInferenceRules();
            string c = category.ToLowerInvariant();
            foreach (var r in _inferenceRules)
                if (c.Contains(r.pattern) && !string.IsNullOrEmpty(r.unit)) return r.unit;
            // Legacy fallback
            if (c.Contains("pipe") || c.Contains("duct") || c.Contains("conduit") || c.Contains("cable tray")) return "LM";
            if (c.Contains("floor") || c.Contains("ceiling") || c.Contains("wall") || c.Contains("roof")) return "SM";
            if (c.Contains("concrete") || c.Contains("foundation")) return "CM";
            return "NO";
        }

        /// <summary>Exposes the loaded inference rule count (for reporting).</summary>
        internal static int InferenceRuleCount
        {
            get { EnsureInferenceRules(); return _inferenceRules.Count; }
        }

        /// <summary>
        /// Returns the default workmanship standard for a category. First tries
        /// SECTION 11 rules (CSV-driven), then falls back to hardcoded defaults
        /// for projects that haven't populated the CSV.
        /// </summary>
        private static string ResolveWorkmanshipStandard(string category)
        {
            if (string.IsNullOrEmpty(category)) return "BS 8000 general workmanship";
            EnsureInferenceRules();
            string c = category.ToLowerInvariant();
            foreach (var r in _inferenceRules)
                if (c.Contains(r.pattern) && !string.IsNullOrEmpty(r.standard)) return r.standard;
            // Fallback — legacy hardcoded defaults keep the plugin working if the CSV
            // section is missing (e.g., users running the stock 1.0 data files).
            if (c.Contains("wall") || c.Contains("partition")) return "BS EN 1996 / BS 8000-3 workmanship";
            if (c.Contains("floor")) return "BS EN 13670 / BS 8000-2";
            if (c.Contains("ceiling")) return "BS 8212";
            if (c.Contains("roof")) return "BS 8217 / BS 5534";
            if (c.Contains("door") || c.Contains("window")) return "BS 8000-11 / BS EN 14351";
            if (c.Contains("pipe") || c.Contains("plumb")) return "BS EN 12056 / BS 6700";
            if (c.Contains("duct") || c.Contains("mechanical") || c.Contains("hvac")) return "CIBSE Guide B / DW/144";
            if (c.Contains("cable") || c.Contains("electric") || c.Contains("conduit")) return "BS 7671 / BS 8519";
            if (c.Contains("fire")) return "BS 9999 / BS 5839";
            if (c.Contains("structural") || c.Contains("foundation") || c.Contains("column") || c.Contains("beam")) return "BS EN 1992 / BS EN 1993";
            return "BS 8000 workmanship and the specification";
        }

        /// <summary>Reads a dimension parameter and puts it (as a rounded string) into the placeholder map.</summary>
        private static void PutDim(Element el, Dictionary<string, string> v, string key, params string[] paramNames)
        {
            if (v.ContainsKey(key)) return;
            foreach (string pName in paramNames)
            {
                // GetValueText: most of these are LENGTH / NUMBER, where GetString returned "".
                string s = ParameterHelpers.GetValueText(el, pName);
                if (!string.IsNullOrEmpty(s) && s != "0")
                {
                    // If numeric, round to sensible precision
                    if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d))
                        s = Math.Round(d, 1).ToString("0.#");
                    v[key] = s;
                    return;
                }
            }
        }

        /// <summary>Builds a "300 × 450 mm" style dimension summary when individual fields exist.</summary>
        private static string BuildDimensionSummary(Dictionary<string, string> v)
        {
            var dims = new List<string>();
            if (v.TryGetValue("width", out var w)) dims.Add(w);
            if (v.TryGetValue("height", out var h)) dims.Add(h);
            if (v.TryGetValue("depth", out var d)) dims.Add(d);
            if (dims.Count >= 2) return string.Join(" × ", dims) + " mm";
            if (v.TryGetValue("size", out var sz)) return sz;
            return "";
        }

        /// <summary>
        /// Resolves [token] placeholders in a BOQ_DESCRIPTIONS.json paragraph.
        /// For every token present in the template:
        ///   - if the key is a forbidden cost/quantity token → strip it (safety net).
        ///   - if a value exists → substitute verbatim.
        ///   - if no value → remove the [token] and tidy the surrounding prose so
        ///     we don't leave "including ,  and" or dangling "at mm" fragments.
        /// </summary>
        private static string ResolveParagraphPlaceholders(string paragraph, Dictionary<string, string> values)
        {
            if (string.IsNullOrEmpty(paragraph)) return "";
            string s = paragraph;

            // Find every [token] in the paragraph; the token name is whatever sits between [ and ].
            var tokens = System.Text.RegularExpressions.Regex
                .Matches(s, @"\[([a-zA-Z0-9_]+)\]")
                .Cast<System.Text.RegularExpressions.Match>()
                .Select(m => m.Groups[1].Value)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var tok in tokens)
            {
                if (_forbiddenParagraphTokens.Contains(tok))
                {
                    // Safety net — never let cost/qty tokens leak into prose
                    s = ReplacePlaceholder(s, tok, "");
                    continue;
                }

                if (values.TryGetValue(tok, out var val) && !string.IsNullOrEmpty(val))
                    s = ReplacePlaceholder(s, tok, val);
                else
                    s = ReplacePlaceholder(s, tok, "");
            }

            return TidyParagraph(s);
        }

        private static string ReplacePlaceholder(string s, string token, string replacement)
        {
            return s.Replace("[" + token + "]", replacement ?? "");
        }

        /// <summary>Cleans up a resolved paragraph so missing placeholders leave no ugly artifacts.</summary>
        private static string TidyParagraph(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var rx = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            // Remove dangling "at mm"/"× mm"/"and mm" fragments caused by missing dimension tokens
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\bat\s+mm\b", "", rx);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\bat\s*m²\b", "", rx);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"×\s*mm", "", rx);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\bmm\s+(?=[;,.])", "", rx);
            // "including ," / "including  and" / ", ," / ", ." / ". ," /  " ,"
            s = System.Text.RegularExpressions.Regex.Replace(s, @",\s*,", ",", rx);
            s = System.Text.RegularExpressions.Regex.Replace(s, @",\s*and\b", " and", rx);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\band\s*,", ",", rx);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"including\s*,", "including", rx);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"including\s+and\b", "including", rx);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\bto\s*[;,.]", ";", rx);
            // Collapse whitespace
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+([;,.])", "$1");
            s = System.Text.RegularExpressions.Regex.Replace(s, @";\s*;", ";", rx);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\.\s*\.", ".", rx);
            // Ensure it ends in a full stop
            s = s.Trim(' ', ';', ',', '\t');
            if (s.Length > 0 && !s.EndsWith(".")) s += ".";
            return s;
        }
        /// 1. TAG7 Section A (Identity) — asset name, manufacturer, model
        /// 2. TAG7 Section E (Technical) — discipline-specific specs
        /// 3. NRM2 template pattern — category-specific description template
        /// 4. Measured dimensions — from Revit geometry
        /// 5. Material name — from compound structure or type parameter
        /// Falls back gracefully when data is missing.
        /// </summary>
        internal static string BuildDescription(Document doc, Element el, string categoryName,
            string familyName, string typeName, string existingDesc)
        {
            if (_templates == null) LoadTemplates();

            // ── Gather element data for token replacement ──
            string mfr = ParameterHelpers.GetString(el, "ASS_MANUFACTURER_TXT");
            string model = ParameterHelpers.GetString(el, "ASS_MODEL_NR_TXT");
            string size = ParameterHelpers.GetString(el, "ASS_SIZE_TXT");
            string desc = existingDesc ?? ParameterHelpers.GetString(el, "ASS_DESCRIPTION_TXT");
            string disc = ParameterHelpers.GetString(el, ParamRegistry.DISC);
            string sys = ParameterHelpers.GetString(el, ParamRegistry.SYS);
            string func = ParameterHelpers.GetString(el, ParamRegistry.FUNC);
            string fireRating = ParameterHelpers.GetValueText(el, "PER_FIRE_RATING_HR");
            string material = GetMaterialName(doc, el);

            // System/function descriptions
            string sysDesc = "";
            string funcDesc = "";
            if (!string.IsNullOrEmpty(sys))
                TagConfig.SystemDescriptions.TryGetValue(sys, out sysDesc);
            if (!string.IsNullOrEmpty(func))
                TagConfig.FunctionDescriptions.TryGetValue(func, out funcDesc);

            // ── Read TAG7 sections if available ──
            string tag7Identity = "";
            string tag7Tech = "";
            string tag7Spatial = "";

            if (_settings.UseTag7Identity)
                tag7Identity = ParameterHelpers.GetString(el, "ASS_TAG_7A_TXT");
            if (_settings.UseTag7Tech)
                tag7Tech = ParameterHelpers.GetString(el, "ASS_TAG_7E_TXT");
            if (_settings.UseTag7Spatial)
                tag7Spatial = ParameterHelpers.GetString(el, "ASS_TAG_7C_TXT");

            // ── Read dimensions ──
            // Registry params use _MM / _DEG suffixes. The previous _NR forms
            // here always returned empty strings because the params don't exist.
            var dims = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ReadDimension(el, dims, "HEIGHT", "BLE_WALL_HEIGHT_MM", "BLE_DOOR_HEIGHT_MM", "BLE_WINDOW_HEIGHT_MM");
            ReadDimension(el, dims, "WIDTH", "BLE_DOOR_WIDTH_MM", "BLE_WINDOW_WIDTH_MM", "BLE_CBL_TRAY_WIDTH_MM");
            ReadDimension(el, dims, "THICKNESS", "BLE_WALL_THICKNESS_MM", "BLE_FLR_THICKNESS_MM");
            ReadDimension(el, dims, "LENGTH", "BLE_WALL_LENGTH_MM");
            ReadDimension(el, dims, "SILL_HEIGHT", "BLE_WINDOW_SILL_HEIGHT_FROM_FLR_MM");
            ReadDimension(el, dims, "DIAMETER", "ASS_SIZE_TXT");
            ReadDimension(el, dims, "TREAD", "BLE_STAIR_GOING_MM");
            ReadDimension(el, dims, "RISE", "BLE_STAIR_RISE_MM");
            ReadDimension(el, dims, "SLOPE", "BLE_ROOF_SLOPE_DEG");
            ReadDimension(el, dims, "AIRFLOW", "HVC_AIRFLOW_LS_NR");

            // Measured geometry
            try
            {
                if (el is Autodesk.Revit.DB.MEPCurve curve)
                {
                    Parameter lenP = curve.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH);
                    if (lenP != null && !dims.ContainsKey("LENGTH"))
                        dims["LENGTH"] = Math.Round(lenP.AsDouble() * 0.3048, 1).ToString();
                }
                Parameter areaP = el.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED);
                if (areaP != null && areaP.AsDouble() > 0 && !dims.ContainsKey("AREA"))
                    dims["AREA"] = Math.Round(areaP.AsDouble() * 0.092903, 1).ToString();
                Parameter volP = el.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED);
                if (volP != null && volP.AsDouble() > 0 && !dims.ContainsKey("VOLUME"))
                    dims["VOLUME"] = Math.Round(volP.AsDouble() * 0.0283168, 2).ToString();
            }
            catch (Exception ex) { StingLog.Warn($"Read element dimensions for BOQ: {ex.Message}"); }

            // ── Mode selection: NRM2 template vs TAG7 narrative ──
            string result;

            if (_settings.BOQMode == "NARRATIVE" && !string.IsNullOrEmpty(tag7Identity))
            {
                // TAG7 natural language mode — use TAG7 sections directly
                result = tag7Identity;
                if (!string.IsNullOrEmpty(tag7Tech))
                    result += "; " + tag7Tech;
                if (!string.IsNullOrEmpty(tag7Spatial))
                    result += "; " + tag7Spatial;
            }
            else if (_templates.TryGetValue(categoryName, out DescriptionTemplate template))
            {
                // NRM2 template mode — replace tokens in template pattern
                result = template.Pattern;

                // Replace tokens
                result = ReplaceToken(result, "{FAMILY}", familyName);
                result = ReplaceToken(result, "{TYPE}", typeName);
                result = ReplaceToken(result, "{MFR}", mfr);
                result = ReplaceToken(result, "{MODEL}", model);
                result = ReplaceToken(result, "{SIZE}", size);
                result = ReplaceToken(result, "{MATERIAL}", material);
                result = ReplaceToken(result, "{FIRE_RATING}", fireRating);
                result = ReplaceToken(result, "{DESC}", desc);
                result = ReplaceToken(result, "{SYS_DESC}", sysDesc);
                result = ReplaceToken(result, "{FUNC_DESC}", funcDesc);
                result = ReplaceToken(result, "{PROD_DESC}", "");
                result = ReplaceToken(result, "{TAG7_IDENTITY}", tag7Identity);
                result = ReplaceToken(result, "{TAG7_TECH}", tag7Tech);
                result = ReplaceToken(result, "{TAG7_SPATIAL}", tag7Spatial);

                // Replace dimension tokens
                foreach (var dim in dims)
                    result = ReplaceToken(result, "{" + dim.Key + "}", dim.Value);

                // Clean up unreplaced tokens and empty clauses
                result = CleanDescription(result);

                // Append workmanship standard if configured
                if (_settings.IncludeWorkmanshipStd &&
                    !string.IsNullOrEmpty(template.WorkmanshipStd) &&
                    template.WorkmanshipStd != "N/A")
                {
                    result = result.TrimEnd(';', ' ');
                    result += $"; to {template.WorkmanshipStd}";
                }
            }
            else
            {
                // No template — build description from available data
                var parts = new List<string>();

                // Use TAG7 identity if available, otherwise build from components
                if (!string.IsNullOrEmpty(tag7Identity))
                {
                    parts.Add(tag7Identity);
                }
                else
                {
                    if (!string.IsNullOrEmpty(material)) parts.Add(material);
                    if (!string.IsNullOrEmpty(familyName)) parts.Add(familyName);
                    if (!string.IsNullOrEmpty(typeName) && typeName != familyName) parts.Add(typeName);
                }

                if (!string.IsNullOrEmpty(tag7Tech))
                    parts.Add(tag7Tech);
                else if (!string.IsNullOrEmpty(mfr) || !string.IsNullOrEmpty(model))
                {
                    string mfrModel = (mfr + " " + model).Trim();
                    if (!string.IsNullOrEmpty(mfrModel)) parts.Add(mfrModel);
                }

                if (!string.IsNullOrEmpty(desc) && !parts.Any(p => p.Contains(desc)))
                    parts.Add(desc);

                result = string.Join("; ", parts.Where(p => !string.IsNullOrEmpty(p)));
            }

            // ── Truncate if needed ──
            if (result.Length > _settings.DescriptionMaxLength)
                result = result.Substring(0, _settings.DescriptionMaxLength - 3) + "...";

            // ── Final fallback ──
            if (string.IsNullOrEmpty(result) && _settings.FallbackToFamilyType)
            {
                result = !string.IsNullOrEmpty(desc) ? desc
                    : $"{familyName} - {typeName}";
            }

            return result ?? "";
        }

        /// <summary>
        /// Get material name from element's compound structure or type parameter.
        /// </summary>
        private static string GetMaterialName(Document doc, Element el)
        {
            try
            {
                // Try STING material parameter first
                string mat = ParameterHelpers.GetString(el, "INS_MATERIAL_TXT");
                if (!string.IsNullOrEmpty(mat)) return mat;

                // Try structural material parameter
                Parameter matParam = el.get_Parameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM);
                if (matParam != null && matParam.AsElementId() != ElementId.InvalidElementId)
                {
                    var material = doc.GetElement(matParam.AsElementId());
                    if (material != null) return material.Name;
                }

                // Try type-level material
                ElementType eType = doc.GetElement(el.GetTypeId()) as ElementType;
                if (eType != null)
                {
                    mat = ParameterHelpers.GetString(eType, "INS_MATERIAL_TXT");
                    if (!string.IsNullOrEmpty(mat)) return mat;
                }
            }
            catch (Exception ex) { StingLog.Warn($"Read element material for BOQ: {ex.Message}"); }
            return "";
        }

        /// <summary>Read a dimension value from multiple possible parameter names.</summary>
        private static void ReadDimension(Element el, Dictionary<string, string> dims,
            string key, params string[] paramNames)
        {
            if (dims.ContainsKey(key)) return;
            foreach (string pName in paramNames)
            {
                string val = ParameterHelpers.GetString(el, pName);
                if (!string.IsNullOrEmpty(val) && val != "0")
                {
                    dims[key] = val;
                    return;
                }
            }
        }

        /// <summary>Replace a token in the template, removing the clause if value is empty.</summary>
        private static string ReplaceToken(string template, string token, string value)
        {
            if (!template.Contains(token)) return template;
            if (!string.IsNullOrEmpty(value))
                return template.Replace(token, value);
            // Remove the token — leave placeholder for cleanup
            return template.Replace(token, "");
        }

        /// <summary>Clean up empty clauses, double semicolons, trailing separators.</summary>
        private static string CleanDescription(string desc)
        {
            // Remove empty clauses ("; ;", "; ;")
            while (desc.Contains("; ;")) desc = desc.Replace("; ;", ";");
            while (desc.Contains(";;")) desc = desc.Replace(";;", ";");
            // Remove clauses that are just the separator after token removal
            desc = System.Text.RegularExpressions.Regex.Replace(desc, @";\s*;", ";");
            // Remove leading/trailing semicolons and whitespace
            desc = desc.Trim(' ', ';', '\t');
            // Collapse multiple spaces
            while (desc.Contains("  ")) desc = desc.Replace("  ", " ");
            // Clean "mm diameter" → remove if diameter was empty
            desc = System.Text.RegularExpressions.Regex.Replace(desc, @"\s*mm\s+(diameter|thick|wide|high|long)\s*;?", "");
            desc = System.Text.RegularExpressions.Regex.Replace(desc, @"\s*m²?\s+area\s*;?", "");
            desc = System.Text.RegularExpressions.Regex.Replace(desc, @"\s*m³?\s+volume\s*;?", "");
            desc = System.Text.RegularExpressions.Regex.Replace(desc, @"\s*m\s+long\s*;?", "");
            // Clean remaining empty sections
            desc = System.Text.RegularExpressions.Regex.Replace(desc, @";\s*$", "");
            return desc.Trim();
        }
    }

    // ══════════════════════════════════════════════════════════════════
    //  FUT-03: CROSS-MODEL CLASH DETECTION
    // ══════════════════════════════════════════════════════════════════

    /// <summary>FUT-03: Enhanced clash detection that includes linked Revit models.
    /// Checks host MEP vs linked structure and cross-link MEP-to-MEP clashes.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class CrossModelClashCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            Document doc = ctx.Doc;

            var links = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .ToList();

            if (links.Count == 0)
            {
                TaskDialog.Show("STING", "No linked models found. Use standard Clash Detection for single-model checks.");
                return Result.Cancelled;
            }

            var mepCats = new List<BuiltInCategory>
            {
                BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_PipeCurves,
                BuiltInCategory.OST_Conduit, BuiltInCategory.OST_CableTray,
                BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_ElectricalEquipment,
            };

            var structCats = new List<BuiltInCategory>
            {
                BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_StructuralColumns,
                BuiltInCategory.OST_Floors, BuiltInCategory.OST_Walls,
            };

            // Collect host MEP elements with bounding boxes
            var hostMep = new FilteredElementCollector(doc)
                .WherePasses(new ElementMulticategoryFilter(mepCats))
                .WhereElementIsNotElementType()
                .Where(e => e.get_BoundingBox(null) != null)
                .ToList();

            int crossClashes = 0;
            var clashReport = new StringBuilder();
            clashReport.AppendLine("CROSS-MODEL CLASH DETECTION REPORT");
            clashReport.AppendLine($"Host MEP elements: {hostMep.Count}");
            clashReport.AppendLine($"Linked models: {links.Count}\n");

            foreach (var linkInst in links)
            {
                try
                {
                    var linkType = doc.GetElement(linkInst.GetTypeId()) as RevitLinkType;
                    Document linkedDoc = linkInst.GetLinkDocument();
                    if (linkedDoc == null) continue;

                    Transform linkTransform = linkInst.GetTotalTransform();

                    // Get linked structure elements
                    var linkedStruct = new FilteredElementCollector(linkedDoc)
                        .WherePasses(new ElementMulticategoryFilter(structCats))
                        .WhereElementIsNotElementType()
                        .Where(e => e.get_BoundingBox(null) != null)
                        .ToList();

                    int linkClashes = 0;
                    foreach (var mepEl in hostMep)
                    {
                        BoundingBoxXYZ mepBB = mepEl.get_BoundingBox(null);
                        foreach (var strEl in linkedStruct)
                        {
                            BoundingBoxXYZ strBB = strEl.get_BoundingBox(null);
                            // Transform linked BB to host coordinates
                            XYZ tMin = linkTransform.OfPoint(strBB.Min);
                            XYZ tMax = linkTransform.OfPoint(strBB.Max);
                            XYZ adjMin = new XYZ(Math.Min(tMin.X, tMax.X), Math.Min(tMin.Y, tMax.Y), Math.Min(tMin.Z, tMax.Z));
                            XYZ adjMax = new XYZ(Math.Max(tMin.X, tMax.X), Math.Max(tMin.Y, tMax.Y), Math.Max(tMin.Z, tMax.Z));

                            if (mepBB.Min.X <= adjMax.X && mepBB.Max.X >= adjMin.X &&
                                mepBB.Min.Y <= adjMax.Y && mepBB.Max.Y >= adjMin.Y &&
                                mepBB.Min.Z <= adjMax.Z && mepBB.Max.Z >= adjMin.Z)
                            {
                                linkClashes++;
                            }
                        }

                        if (EscapeChecker.IsEscapePressed()) break;
                    }

                    crossClashes += linkClashes;
                    clashReport.AppendLine($"  {linkType?.Name ?? linkInst.Name}: {linkedStruct.Count} struct elements, {linkClashes} clashes");
                }
                catch (Exception ex) { StingLog.Warn($"CrossModelClash link: {ex.Message}"); }
            }

            clashReport.AppendLine($"\nTotal cross-model clashes: {crossClashes}");

            // Export CSV
            if (crossClashes > 0)
            {
                try
                {
                    string csvPath = OutputLocationHelper.GetRoutedTimestampedPath(doc, "Clash", "STING_CROSS_CLASH", ".csv");
                    File.WriteAllText(csvPath, clashReport.ToString());
                    clashReport.AppendLine($"\nReport: {csvPath}");
                }
                catch (Exception ex) { StingLog.Warn($"CrossClash export: {ex.Message}"); }
            }

            TaskDialog.Show("Cross-Model Clash Detection", clashReport.ToString());
            return Result.Succeeded;
        }
    }

    // ══════════════════════════════════════════════════════════════════
    //  FUT-08: NAMING CONVENTION ENFORCEMENT ENGINE
    // ══════════════════════════════════════════════════════════════════

    /// <summary>FUT-08: Validates naming conventions across all model elements
    /// against ISO 19650, BS 1192, and project-specific rules.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class NamingConventionAuditCommand : IExternalCommand
    {
        // ISO 19650 / BS 1192 naming patterns
        private static readonly (string Pattern, string Description)[] NamingRules = new[]
        {
            (@"^[A-Z][A-Za-z0-9\s\-_]+$", "Must start with uppercase, alphanumeric only"),
            (@"[^A-Za-z0-9\s\-_\(\)\.]", "Contains special characters not allowed per BS 1192"),
            (@"\s{2,}", "Contains double spaces"),
            (@"^\s|\s$", "Leading or trailing spaces"),
            (@"[Cc]opy\s*\d*$", "Contains 'Copy' suffix (duplicate element)"),
        };

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            Document doc = ctx.Doc;

            var violations = new List<(string Type, string Name, string Rule, long Id)>();

            // Check view names
            var views = new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .Cast<View>()
                .Where(v => !v.IsTemplate)
                .ToList();
            foreach (var v in views)
            {
                string name = v.Name ?? "";
                foreach (var (pattern, desc) in NamingRules)
                {
                    if (System.Text.RegularExpressions.Regex.IsMatch(name, pattern) &&
                        pattern.Contains("[^")) // Violation patterns
                        violations.Add(("View", name, desc, v.Id.Value));
                    else if (pattern.Contains("Copy") &&
                        System.Text.RegularExpressions.Regex.IsMatch(name, pattern))
                        violations.Add(("View", name, desc, v.Id.Value));
                }
            }

            // Check sheet names
            var sheets = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewSheet))
                .Cast<ViewSheet>()
                .ToList();
            foreach (var s in sheets)
            {
                string name = s.Name ?? "";
                string number = s.SheetNumber ?? "";
                if (string.IsNullOrWhiteSpace(number))
                    violations.Add(("Sheet", name, "Empty sheet number", s.Id.Value));
                if (name.Length > 80)
                    violations.Add(("Sheet", name, "Name exceeds 80 characters", s.Id.Value));
            }

            // Check family type names
            var types = new FilteredElementCollector(doc)
                .WhereElementIsElementType()
                .ToList();
            foreach (var t in types.Take(5000)) // Cap for performance
            {
                string name = t.Name ?? "";
                if (name.Contains("  "))
                    violations.Add(("Type", name, "Double spaces in type name", t.Id.Value));
                if (System.Text.RegularExpressions.Regex.IsMatch(name, @"[Cc]opy\s*\d*$"))
                    violations.Add(("Type", name, "Contains 'Copy' suffix", t.Id.Value));
            }

            // Check level names
            var levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .ToList();
            foreach (var lvl in levels)
            {
                string name = lvl.Name ?? "";
                if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^(Level\s*\d+|L\d{2}|GF|B\d|RF|Roof|Ground|Basement)"))
                    violations.Add(("Level", name, "Non-standard level name format", lvl.Id.Value));
            }

            var report = new StringBuilder();
            report.AppendLine($"NAMING CONVENTION AUDIT — {violations.Count} violations\n");

            var grouped = violations.GroupBy(v => v.Type);
            foreach (var g in grouped)
            {
                report.AppendLine($"{g.Key}: {g.Count()} violations");
                foreach (var v in g.Take(10))
                    report.AppendLine($"  [{v.Id}] \"{v.Name}\" — {v.Rule}");
                if (g.Count() > 10) report.AppendLine($"  ... and {g.Count() - 10} more");
                report.AppendLine();
            }

            TaskDialog.Show("STING Naming Audit", report.ToString());
            StingLog.Info($"NamingAudit: {violations.Count} violations across {views.Count} views, {sheets.Count} sheets");
            return Result.Succeeded;
        }
    }

    // ══════════════════════════════════════════════════════════════════
    //  FUT-09: MEP SERVICE CLEARANCE VALIDATION
    // ══════════════════════════════════════════════════════════════════

    /// <summary>FUT-09: Validates MEP service clearances against CIBSE Guide B/W minimum
    /// clearance requirements for maintenance access and safety.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class MEPClearanceValidationCommand : IExternalCommand
    {
        // Minimum clearances in feet (per CIBSE Guide W, BS 8313)
        private static readonly Dictionary<BuiltInCategory, double> MinClearanceFt = new Dictionary<BuiltInCategory, double>
        {
            [BuiltInCategory.OST_DuctCurves] = 0.5,          // 150mm maintenance access
            [BuiltInCategory.OST_PipeCurves] = 0.33,          // 100mm
            [BuiltInCategory.OST_Conduit] = 0.25,             // 75mm
            [BuiltInCategory.OST_CableTray] = 0.5,            // 150mm
            [BuiltInCategory.OST_MechanicalEquipment] = 2.0,  // 600mm maintenance zone
            [BuiltInCategory.OST_ElectricalEquipment] = 3.0,  // 900mm arc flash per BS 7671
        };

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            Document doc = ctx.Doc;

            var violations = new List<(Element El, double ActualClearanceMm, double RequiredMm, string Direction)>();

            int clearanceChecked = 0;
            bool clearanceCancelled = false;
            foreach (var kv in MinClearanceFt)
            {
                if (clearanceCancelled) break;
                var elems = new FilteredElementCollector(doc)
                    .OfCategory(kv.Key)
                    .WhereElementIsNotElementType()
                    .ToList();

                double reqFt = kv.Value;
                foreach (var el in elems)
                {
                    BoundingBoxXYZ bb = el.get_BoundingBox(null);
                    if (bb == null) continue;

                    // Check clearance to nearest wall/floor/ceiling by expanding BB and checking intersections
                    XYZ expanded = new XYZ(reqFt, reqFt, reqFt);
                    Outline searchOutline = new Outline(bb.Min - expanded, bb.Max + expanded);

                    try
                    {
                        var bbFilter = new BoundingBoxIntersectsFilter(searchOutline);
                        var nearby = new FilteredElementCollector(doc)
                            .WherePasses(bbFilter)
                            .WherePasses(new ElementMulticategoryFilter(new[]
                            {
                                BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors,
                                BuiltInCategory.OST_Ceilings, BuiltInCategory.OST_StructuralFraming
                            }))
                            .WhereElementIsNotElementType()
                            .Where(n => n.Id != el.Id)
                            .ToList();

                        foreach (var nearEl in nearby)
                        {
                            BoundingBoxXYZ nearBB = nearEl.get_BoundingBox(null);
                            if (nearBB == null) continue;

                            // Calculate actual clearance (closest face distance)
                            double dx = Math.Max(0, Math.Max(bb.Min.X - nearBB.Max.X, nearBB.Min.X - bb.Max.X));
                            double dy = Math.Max(0, Math.Max(bb.Min.Y - nearBB.Max.Y, nearBB.Min.Y - bb.Max.Y));
                            double dz = Math.Max(0, Math.Max(bb.Min.Z - nearBB.Max.Z, nearBB.Min.Z - bb.Max.Z));
                            double clearanceFt = Math.Sqrt(dx * dx + dy * dy + dz * dz);

                            if (clearanceFt < reqFt && clearanceFt > 0.01) // Avoid self-intersection false positives
                            {
                                double actualMm = clearanceFt * 304.8;
                                double requiredMm = reqFt * 304.8;
                                string dir = nearEl.Category?.Name ?? "Structure";
                                violations.Add((el, actualMm, requiredMm, dir));
                                break; // One violation per element is enough
                            }
                        }
                    }
                    catch (Exception ex) { StingLog.Warn($"MEPClearance {el.Id}: {ex.Message}"); }

                    clearanceChecked++;
                    if (clearanceChecked % 500 == 0)
                    {
                        StingLog.Info($"MEPClearance: checked {clearanceChecked} elements, {violations.Count} violations so far");
                        if (EscapeChecker.IsEscapePressed())
                        {
                            StingLog.Info("MEPClearance: cancelled by user");
                            clearanceCancelled = true;
                            break;
                        }
                    }
                }
            }

            var report = new StringBuilder();
            report.AppendLine($"MEP CLEARANCE VALIDATION — {violations.Count} violations\n");
            report.AppendLine("Standard: CIBSE Guide W / BS 8313 / BS 7671\n");

            var grouped = violations.GroupBy(v => v.El.Category?.Name ?? "Unknown");
            foreach (var g in grouped)
            {
                report.AppendLine($"{g.Key}: {g.Count()} clearance violations");
                foreach (var v in g.Take(5))
                {
                    string tag = ParameterHelpers.GetString(v.El, ParamRegistry.TAG1);
                    report.AppendLine($"  [{v.El.Id.Value}] {tag}: {v.ActualClearanceMm:F0}mm vs {v.RequiredMm:F0}mm min ({v.Direction})");
                }
                if (g.Count() > 5) report.AppendLine($"  ... and {g.Count() - 5} more");
            }

            TaskDialog.Show("STING MEP Clearance", report.ToString());
            return Result.Succeeded;
        }
    }

    // ══════════════════════════════════════════════════════════════════
    //  FUT-12: IFC PROPERTY SET VALIDATION ON IMPORT
    // ══════════════════════════════════════════════════════════════════

    /// <summary>FUT-12: Validates IFC property sets against expected STING parameter schema.
    /// Checks imported IFC elements have required property sets per ISO 16739.</summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class IFCPropertyValidationCommand : IExternalCommand
    {
        // Required IFC property sets per ISO 16739
        private static readonly Dictionary<string, string[]> RequiredPsets = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Wall"] = new[] { "Pset_WallCommon", "Identity Data", "Dimensions" },
            ["Door"] = new[] { "Pset_DoorCommon", "Identity Data" },
            ["Window"] = new[] { "Pset_WindowCommon", "Identity Data" },
            ["Slab"] = new[] { "Pset_SlabCommon", "Structural" },
            ["Column"] = new[] { "Pset_ColumnCommon", "Structural" },
            ["Beam"] = new[] { "Pset_BeamCommon", "Structural" },
            ["Space"] = new[] { "Pset_SpaceCommon", "Area" },
        };

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var ctx = ParameterHelpers.GetContext(commandData);
            if (ctx == null) { TaskDialog.Show("STING", "No document open."); return Result.Failed; }
            Document doc = ctx.Doc;

            // Check for IFC-imported elements (they have IFC GUID parameter)
            int total = 0, withPset = 0, missingPset = 0;
            var issues = new List<string>();

            var allElems = new FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .ToList();

            int processed = 0;
            foreach (var el in allElems)
            {
                if (++processed % 500 == 0 && EscapeChecker.IsEscapePressed())
                {
                    StingLog.Info("IFC validation cancelled by user.");
                    break;
                }

                // Check if element has IFC properties
                string ifcGuid = null;
                try
                {
                    var p = el.LookupParameter("IfcGUID") ?? el.LookupParameter("IFC GUID");
                    ifcGuid = p?.AsString();
                }
                catch (Exception ex) { StingLog.Warn($"IFC GUID lookup: {ex.Message}"); }

                if (string.IsNullOrEmpty(ifcGuid)) continue;
                total++;

                string catName = global::StingTools.Core.ParameterHelpers.GetCategoryName(el);
                bool hasRequiredPsets = true;

                foreach (var kv in RequiredPsets)
                {
                    if (catName.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    foreach (string psetName in kv.Value)
                    {
                        // Check if element has parameters from this property set
                        bool found = false;
                        foreach (Parameter p in el.Parameters)
                        {
                            if (p.Definition?.Name?.Contains(psetName) == true)
                            { found = true; break; }
                        }
                        if (!found)
                        {
                            hasRequiredPsets = false;
                            if (issues.Count < 50)
                                issues.Add($"  [{el.Id.Value}] {catName}: missing {psetName}");
                        }
                    }
                }

                if (hasRequiredPsets) withPset++;
                else missingPset++;
            }

            var report = new StringBuilder();
            report.AppendLine($"IFC PROPERTY SET VALIDATION\n");
            report.AppendLine($"IFC elements found: {total}");
            report.AppendLine($"With required property sets: {withPset}");
            report.AppendLine($"Missing property sets: {missingPset}\n");

            if (issues.Count > 0)
            {
                report.AppendLine("Issues:");
                foreach (string issue in issues) report.AppendLine(issue);
            }

            if (total == 0) report.AppendLine("No IFC-imported elements found in this model.");

            TaskDialog.Show("STING IFC Validation", report.ToString());
            return Result.Succeeded;
        }
    }
}
