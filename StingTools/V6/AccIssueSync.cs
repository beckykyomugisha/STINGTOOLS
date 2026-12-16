// Licensed to Planscape under the STING Tools plug-in LICENSE. See LICENSE.
//
// StingTools/V6/AccIssueSync.cs — S6.4 (N-G8).
//
// Autodesk Construction Cloud (ACC) Issues round-trip.
//
// Push BCF issues from STING to ACC and pull ACC Issues back.
// Requires OAuth 2.0 three-legged flow; access token refresh is
// handled automatically. Rate-limit 429 responses are retried with
// exponential back-off.
//
// MVP scope: raw HttpClient + Newtonsoft.Json. A future phase may
// swap in the Autodesk Platform Services (APS) SDK once it ships a
// stable .NET 8 package.
//
// Credentials live in %APPDATA%\Planscape\acc_credentials.json so
// they never touch project files or source control.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Planscape.Shared.Helpers;
using StingTools.Core;

namespace StingTools.V6
{
    public sealed class AccCredentials
    {
        public string ClientId { get; set; } = string.Empty;
        public string ClientSecret { get; set; } = string.Empty;
        public string AccessToken { get; set; } = string.Empty;
        public string RefreshToken { get; set; } = string.Empty;
        public DateTime AccessTokenExpiry { get; set; }
        public string HubId { get; set; } = string.Empty;
        public string ProjectId { get; set; } = string.Empty;
        /// <summary>ACC Model-Coordination container id. Often differs from the Issues/ProjectId container. Falls back to ProjectId when empty.</summary>
        public string CoordContainerId { get; set; } = string.Empty;
        /// <summary>Default ACC issue type id used when an issue carries none — required by the ACC Issues API.
        /// Left empty, <see cref="AccIssueSync.EnsureIssueTypeAsync"/> resolves one from the container and caches it here.</summary>
        public string IssueTypeId { get; set; } = string.Empty;
        /// <summary>Subtype of <see cref="IssueTypeId"/>, cached alongside it. Only ever sent with that type —
        /// a subtype id belongs to one type, so pairing it with a different type is rejected.</summary>
        public string IssueSubtypeId { get; set; } = string.Empty;
        /// <summary>Multiply ACC clash 'dist' by this to get millimetres (default 1000 = metres). Set per the model's clash-result units.</summary>
        public double DistToMm { get; set; } = 1000.0;

        /// <summary>ACC Docs folder URN to upload models into (urn:adsk.wipprod:fs.folder:...). When empty, AccModelUpload auto-resolves the project's "Project Files" top folder.</summary>
        public string FolderUrn { get; set; } = string.Empty;

        /// <summary>Coordination container, falling back to the Issues/ProjectId container when unset.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public string CoordContainer => string.IsNullOrEmpty(CoordContainerId) ? ProjectId : CoordContainerId;

        // JsonIgnore: a computed value is not a credential. Serialising it also threw on a
        // never-set expiry (DateTime.MinValue.AddMinutes(-5) is out of range), which made
        // SaveCredentials fail — inside its catch, so a first save silently wrote nothing.
        [Newtonsoft.Json.JsonIgnore]
        public bool IsStale => string.IsNullOrEmpty(AccessToken)
            || AccessTokenExpiry <= DateTime.MinValue.AddMinutes(5)
            || DateTime.UtcNow >= AccessTokenExpiry.AddMinutes(-5);

        // IM-18 bookkeeping, never serialised: where ProjectId came from, and what the
        // machine file held, so a save restores the file's values instead of copying a
        // project's ids into it. See AccProjectScope.
        [Newtonsoft.Json.JsonIgnore] public AccProjectScopeSource ProjectScope { get; set; } = AccProjectScopeSource.None;
        [Newtonsoft.Json.JsonIgnore] public string FileProjectId { get; set; }
        [Newtonsoft.Json.JsonIgnore] public string FileCoordContainerId { get; set; }
        [Newtonsoft.Json.JsonIgnore] public string FileIssueTypeId { get; set; }
        [Newtonsoft.Json.JsonIgnore] public string FileIssueSubtypeId { get; set; }
    }

    public sealed class AccIssue
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Status { get; set; } = "open";
        public string IssueType { get; set; } = string.Empty;
        public string AssignedToUserId { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string LocationDescription { get; set; } = string.Empty;
    }

    public static class AccIssueSync
    {
        private static readonly HttpClient _http = new HttpClient();

        internal const string DefaultHost = "https://developer.api.autodesk.com";
        private static string _host = DefaultHost;

        /// <summary>Test seam: point the client at a loopback listener. Production never
        /// calls this. Pass null to restore the real APS host.</summary>
        internal static void OverrideHostForTests(string host)
            => _host = string.IsNullOrEmpty(host) ? DefaultHost : host.TrimEnd('/');

        /// <summary>Test seam: the 429 back-off wait. Production waits the real interval;
        /// tests replace it with a no-op so the suite does not sleep 7 seconds proving the
        /// retry runs. Production timings are never altered to suit a test.</summary>
        internal static Func<TimeSpan, Task> DelayHook = t => Task.Delay(t);

        private static string AuthUrl   => _host + "/authentication/v2/token";
        private static string IssuesUrl => _host + "/construction/issues/v1";

        /// <summary>
        /// Ensure the access token is fresh; refresh via
        /// refresh_token grant if expired. Thread-safe via semaphore.
        /// </summary>
        private static readonly SemaphoreSlim _tokenLock = new SemaphoreSlim(1, 1);
        public static async Task<bool> EnsureAuthAsync(AccCredentials creds)
        {
            if (!creds.IsStale) return true;
            await _tokenLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!creds.IsStale) return true;
                var form = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("grant_type", "refresh_token"),
                    new KeyValuePair<string, string>("refresh_token", creds.RefreshToken ?? string.Empty),
                });
                var basic = Convert.ToBase64String(
                    Encoding.UTF8.GetBytes($"{creds.ClientId}:{creds.ClientSecret}"));
                var req = new HttpRequestMessage(HttpMethod.Post, AuthUrl) { Content = form };
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
                var resp = await _http.SendAsync(req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    StingLog.Warn($"AccIssueSync: token refresh returned {(int)resp.StatusCode}");
                    return false;
                }
                var json = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                creds.AccessToken        = (string)json["access_token"] ?? creds.AccessToken;
                creds.RefreshToken       = (string)json["refresh_token"] ?? creds.RefreshToken;
                int expiresIn            = (int?)json["expires_in"] ?? 3600;
                creds.AccessTokenExpiry  = DateTime.UtcNow.AddSeconds(expiresIn);
                SaveCredentials(creds);
                return true;
            }
            catch (Exception ex)
            {
                StingLog.Error("AccIssueSync.EnsureAuth failed", ex);
                return false;
            }
            finally { _tokenLock.Release(); }
        }

        /// <summary>
        /// Resolve a usable issue_type_id for the container, so a push does not
        /// depend on someone having hand-entered a GUID in acc_credentials.json.
        ///
        /// Order: an already-cached <see cref="AccCredentials.IssueTypeId"/> wins and
        /// costs nothing; otherwise the container's issue types are fetched once and a
        /// Clash/Coordination type is preferred, falling back to the first offered.
        /// The chosen id (and its first subtype) is cached on the credentials and
        /// persisted, so the fetch happens once per machine rather than per issue.
        ///
        /// Returns false — and logs why — rather than throwing: a push with no type
        /// still runs and ACC reports the rejection, which is more informative than a
        /// pre-emptive exception here.
        /// </summary>
        public static async Task<bool> EnsureIssueTypeAsync(AccCredentials creds)
        {
            if (creds == null) return false;
            if (!string.IsNullOrEmpty(creds.IssueTypeId)) return true;
            if (!await EnsureAuthAsync(creds).ConfigureAwait(false)) return false;
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get,
                    $"{IssuesUrl}/containers/{creds.ProjectId}/issue-types?include=subtypes&limit=200");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", creds.AccessToken);
                var resp = await _http.SendAsync(req).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    StingLog.Warn($"AccIssueSync.EnsureIssueType: issue-types returned {(int)resp.StatusCode}");
                    return false;
                }
                var j = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                var results = j["results"] as JArray;
                if (results == null || results.Count == 0)
                {
                    StingLog.Warn("AccIssueSync.EnsureIssueType: container exposes no issue types.");
                    return false;
                }

                JToken chosen = null;
                foreach (var t in results)
                {
                    string title = ((string)t["title"] ?? string.Empty).ToLowerInvariant();
                    if (title.Contains("clash") || title.Contains("coordination")) { chosen = t; break; }
                }
                if (chosen == null) chosen = results[0];

                string id = (string)chosen["id"] ?? string.Empty;
                if (string.IsNullOrEmpty(id))
                {
                    StingLog.Warn("AccIssueSync.EnsureIssueType: chosen issue type carries no id.");
                    return false;
                }
                creds.IssueTypeId = id;
                var subs = chosen["subtypes"] as JArray;
                creds.IssueSubtypeId = (subs != null && subs.Count > 0)
                    ? ((string)subs[0]["id"] ?? string.Empty) : string.Empty;
                SaveCredentials(creds);
                StingLog.Info($"AccIssueSync: resolved issue type '{(string)chosen["title"]}' ({id}).");
                return true;
            }
            catch (Exception ex)
            {
                StingLog.Error("AccIssueSync.EnsureIssueType failed", ex);
                return false;
            }
        }

        /// <summary>Push a STING-originated issue to ACC.</summary>
        public static async Task<string> PushIssueAsync(AccCredentials creds, AccIssue issue)
        {
            // INT-12: only a still-open issue is raised, and it is created with a status the
            // Issues v1 API defines. STING's own spellings (IN_PROGRESS, RESOLVED …) used to be
            // posted verbatim; ACC rejects anything outside its enum.
            string accStatus = AccIssueStatusMap.ToAccCreateStatus(issue?.Status);
            if (accStatus == null)
            {
                StingLog.Warn($"AccIssueSync.PushIssue: not pushed — STING status '{issue?.Status}' is not an open " +
                              "state, so there is no ACC status to create it with.");
                return null;
            }
            if (!await EnsureAuthAsync(creds).ConfigureAwait(false)) return null;
            string issueType = !string.IsNullOrEmpty(issue.IssueType) ? issue.IssueType : creds.IssueTypeId;
            if (string.IsNullOrEmpty(issueType))
            {
                await EnsureIssueTypeAsync(creds).ConfigureAwait(false);
                issueType = creds.IssueTypeId;
            }
            var body = new JObject
            {
                ["title"]               = issue.Title,
                ["description"]         = issue.Description,
                ["status"]              = accStatus,
                ["location_description"]= issue.LocationDescription,
            };
            // ACC requires a valid issue_type_id. Only send it when we have one;
            // omitting an empty value is safer than posting "" (which ACC rejects).
            if (!string.IsNullOrEmpty(issueType)) body["issue_type_id"] = issueType;
            else StingLog.Warn("AccIssueSync.PushIssue: no issue_type_id — none configured and none resolvable " +
                               "from the container; set IssueTypeId in acc_credentials.json. ACC may reject.");
            // The cached subtype belongs to the cached type. Sending it beside an
            // issue's own, different type is an ACC rejection, so pair them or omit.
            if (!string.IsNullOrEmpty(creds.IssueSubtypeId) && issueType == creds.IssueTypeId)
                body["issue_subtype_id"] = creds.IssueSubtypeId;
            string url = $"{IssuesUrl}/containers/{creds.ProjectId}/issues";
            string payload = body.ToString();

            // The request MUST be built inside the loop. An HttpRequestMessage is
            // single-use: re-sending one throws InvalidOperationException("The request
            // message was already sent"), so the old shape logged "ACC 429 — retrying"
            // and then dropped the issue at the call site's catch. PullIssuesAsync below
            // already builds per attempt; this now matches it.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", creds.AccessToken);

                using var resp = await _http.SendAsync(req).ConfigureAwait(false);
                if ((int)resp.StatusCode == 429)
                {
                    int wait = 1 << attempt;
                    StingLog.Warn($"ACC 429 — retrying in {wait}s");
                    await DelayHook(TimeSpan.FromSeconds(wait)).ConfigureAwait(false);
                    continue;
                }
                if (!resp.IsSuccessStatusCode)
                {
                    StingLog.Warn($"AccIssueSync.PushIssue returned {(int)resp.StatusCode}");
                    return null;
                }
                var j = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                return (string)j["id"];
            }
            StingLog.Warn("AccIssueSync.PushIssue: ACC rate-limited all 4 attempts; issue not created.");
            return null;
        }

        /// <summary>Pull the full issue set from ACC, following pagination (offset
        /// loop) so large projects aren't truncated at the first page. 429s retried
        /// per page with back-off; stops at the first short page or maxPages cap.
        ///
        /// Returns an <see cref="AccFetchResult{T}"/>, not a bare list, because the three
        /// old exits — auth failure, a mid-pagination HTTP error, and success — all
        /// returned a <c>List&lt;AccIssue&gt;</c> that the caller could not tell apart.
        /// AccSyncIssueStatusCommand then read "issue absent from the list" as
        /// "ACC deleted our issue", so an expired token made every escalated clash look
        /// deleted, and a page-2 failure produced a PARTIAL reconciliation presented as a
        /// complete one — after which the escalation sidecar was written.
        ///
        /// A PARTIAL read is a FAILURE. Only a run that read every page it needed is
        /// Ok/EmptyOk; the rows gathered before the break are still returned in Value for
        /// diagnostics, and Detail names how many pages succeeded.</summary>
        public static async Task<AccFetchResult<List<AccIssue>>> PullIssuesAsync(
            AccCredentials creds, int pageSize = 100, int maxPages = 200)
        {
            var list = new List<AccIssue>();
            if (!await EnsureAuthAsync(creds).ConfigureAwait(false))
            {
                StingLog.Warn("AccIssueSync.PullIssues: no access token (refresh rejected or absent).");
                return AccFetchResult<List<AccIssue>>.Failure(AccFetchStatus.AuthFailed, list, 0,
                    "no ACC access token could be obtained — the refresh token in acc_credentials.json " +
                    "was rejected or is absent, so no issue was read at all");
            }

            int offset = 0;
            int pagesRead = 0;
            for (int page = 0; page < maxPages; page++)
            {
                JObject j = null;
                int lastStatus = 0;
                for (int attempt = 0; attempt < 4 && j == null; attempt++)
                {
                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get,
                            $"{IssuesUrl}/containers/{creds.ProjectId}/issues?limit={pageSize}&offset={offset}");
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", creds.AccessToken);
                        using var resp = await _http.SendAsync(req).ConfigureAwait(false);
                        lastStatus = (int)resp.StatusCode;
                        if (lastStatus == 429) { await DelayHook(TimeSpan.FromSeconds(1 << attempt)).ConfigureAwait(false); continue; }
                        if (!resp.IsSuccessStatusCode)
                        {
                            StingLog.Warn($"AccIssueSync.PullIssues {lastStatus} at offset {offset}");
                            var st = AccFetchOutcome.Classify(lastStatus, -1);
                            return AccFetchResult<List<AccIssue>>.Failure(st, list, lastStatus,
                                $"the issue list failed at page {pagesRead + 1} (offset {offset}) after " +
                                $"{pagesRead} page(s) succeeded — {AccFetchOutcome.Describe(st, lastStatus)}. " +
                                $"The {list.Count} issue(s) already read are an INCOMPLETE set and must not be " +
                                "reconciled against.");
                        }
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        try { j = JObject.Parse(body); }
                        catch (Exception ex)
                        {
                            StingLog.Warn("AccIssueSync.PullIssues parse: " + ex.Message);
                            return AccFetchResult<List<AccIssue>>.Failure(AccFetchStatus.TransportFailed, list, lastStatus,
                                $"page {pagesRead + 1} of the issue list was not valid JSON ({ex.Message}) after " +
                                $"{pagesRead} page(s) succeeded");
                        }
                    }
                    catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is IOException)
                    {
                        // A network failure part-way through pagination is the shape that
                        // produced a partial reconciliation. It is a failure, not a short read.
                        StingLog.Warn("AccIssueSync.PullIssues transport: " + ex.Message);
                        return AccFetchResult<List<AccIssue>>.Failure(AccFetchStatus.TransportFailed, list, 0,
                            $"the issue list request did not complete at page {pagesRead + 1} after " +
                            $"{pagesRead} page(s) succeeded: {ex.Message}");
                    }
                }
                if (j == null)
                {
                    // Four consecutive 429s. Whatever we have is a partial set.
                    return AccFetchResult<List<AccIssue>>.Failure(AccFetchStatus.TransportFailed, list, lastStatus,
                        $"Autodesk rate-limited page {pagesRead + 1} of the issue list on all 4 attempts " +
                        $"(HTTP {lastStatus}) after {pagesRead} page(s) succeeded");
                }

                var results = j["results"] as JArray;
                if (results == null)
                {
                    // 200 with an unrecognised payload — a schema/sub-path change, never
                    // "this container has no issues".
                    return AccFetchResult<List<AccIssue>>.Failure(AccFetchStatus.TransportFailed, list, lastStatus,
                        $"page {pagesRead + 1} of the issue list carried no 'results' array — the " +
                        "construction/issues/v1 payload shape has changed");
                }
                foreach (var t in results)
                {
                    list.Add(new AccIssue
                    {
                        Id                  = (string)t["id"] ?? string.Empty,
                        Title               = (string)t["title"] ?? string.Empty,
                        Description         = (string)t["description"] ?? string.Empty,
                        // No status is not "open" — it is reported as unknown (INT-12).
                        Status              = (string)t["status"] ?? string.Empty,
                        IssueType           = (string)t["issue_type_id"] ?? string.Empty,
                        AssignedToUserId    = (string)t["assigned_to"] ?? string.Empty,
                        LocationDescription = (string)t["location_description"] ?? string.Empty,
                    });
                }
                pagesRead++;
                if (results.Count < pageSize) return AccFetchResult<List<AccIssue>>.Success(list, list.Count == 0);
                offset += pageSize;
            }

            // Ran out of maxPages without ever seeing a short page: there is more than we
            // read, so this is also an incomplete set.
            return AccFetchResult<List<AccIssue>>.Failure(AccFetchStatus.TransportFailed, list, 200,
                $"stopped at the {maxPages}-page cap with {pagesRead} page(s) read and no final short " +
                "page — the container holds more issues than this read covered, so the set is INCOMPLETE");
        }

        // D1: test-oracle - StingTools.Acc.Tests/AccIssueStatusMapTests.cs
        /// <summary>True only when ACC says the issue is closed — "closed", the one terminal
        /// Issues v1 status. This used to substring-match "closed" / "resolved" /
        /// "not_an_issue" / "void", three of which are not Issues v1 values, and called every
        /// other string open. See <see cref="AccIssueStatusMap"/> (INT-12).</summary>
        public static bool IsClosedStatus(string status) => AccIssueStatusMap.IsClosed(status);

        public static string CredentialsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Planscape", "acc_credentials.json");

        public static AccCredentials LoadCredentials()
        {
            try
            {
                if (!File.Exists(CredentialsPath)) return new AccCredentials();
                var j = JObject.Parse(File.ReadAllText(CredentialsPath));
                return j.ToObject<AccCredentials>() ?? new AccCredentials();
            }
            catch (Exception ex)
            {
                StingLog.Warn("AccIssueSync.LoadCredentials: " + ex.Message);
                return new AccCredentials();
            }
        }

        /// <summary>The JSON the machine credentials file receives. When the container ids
        /// came from the project's settings (IM-18), the file keeps the values it already
        /// had for them and for the per-container issue type - a project's ids never leak
        /// into the machine-wide file. Revit-free, so it is unit-tested.</summary>
        public static JObject ToMachineFile(AccCredentials c)
        {
            var j = JObject.FromObject(c);
            if (c.ProjectScope == AccProjectScopeSource.ProjectSettings)
            {
                j["ProjectId"] = c.FileProjectId ?? string.Empty;
                j["CoordContainerId"] = c.FileCoordContainerId ?? string.Empty;
                j["IssueTypeId"] = c.FileIssueTypeId ?? string.Empty;
                j["IssueSubtypeId"] = c.FileIssueSubtypeId ?? string.Empty;
            }
            return j;
        }

        public static void SaveCredentials(AccCredentials c)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CredentialsPath)!);
                File.WriteAllText(CredentialsPath, ToMachineFile(c).ToString());
            }
            catch (Exception ex) { StingLog.Warn("AccIssueSync.SaveCredentials: " + ex.Message); }
        }
    }
}
