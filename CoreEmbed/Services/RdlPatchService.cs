using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace CoreEmbed.Services
{
    /// <summary>
    /// Handles RDL template patching (regex field renames) and Bold Reports API operations
    /// (download template, create category, upload/update report).
    /// </summary>
    public class RdlPatchService
    {
        private readonly IHttpClientFactory _httpClientFactory;

        // Master template path – last-resort local fallback
        private static readonly string MasterTemplatePath =
            @"D:\Download\FrightTemplate.rdl";

        // Name used when uploading to Bold Server
        private const string ReportName = "FrightTemplate";

        // Report ID of the authoritative master template on Bold Server (Template/FrightTemplate).
        // Used as the primary fallback when the user's own category report does not exist yet.
        // This guarantees that the <ReportParameters> block (including "username" used by
        // =Parameters!username.Value in the X-User-Id ConnectString header) is always present.
        private const string MasterTemplateReportId = "8434728d-4b3b-4343-97a2-2f2d47eac202";

        private static readonly Dictionary<string, string> DefaultMappings = new()
        {
            { "ID", "ID" },
            { "Title", "Title" },
            { "Author", "Author" },
            { "Genre", "Genre" },
            { "Price", "Price" },
            { "Status", "Status" },
            { "PageCount", "Page Count" },
            { "PublishDate", "Publish Date" },
            { "Excerpt", "Excerpt" },
            { "Description", "Description" }
        };

        public RdlPatchService(IHttpClientFactory httpClientFactory)
        {
            _httpClientFactory = httpClientFactory;
        }

        // ─────────────────────────────────────────────────────────────────────
        // PUBLIC ENTRY POINT
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Main pipeline:
        /// 1. Try to download user's current report from Bold Server (base64 → XML).
        ///    Falls back to local master template if not found.
        /// 2. Apply regex field-rename patches.
        /// 3. Encode patched XML to base64.
        /// 4. Ensure category exists on server (create if needed).
        /// 5. Upload or update the report.
        /// Returns the new report path.
        /// </summary>
        public async Task<PatchResult> PatchAndUploadAsync(
            BoldConfig config,
            string username,
            Dictionary<string, string> columnMappings,
            Dictionary<string, string>? previousMappings = null)
        {
            // ── A. Check if mappings actually changed ────────────────────────
            bool mappingsChanged = false;
            if (previousMappings == null || previousMappings.Count == 0)
            {
                mappingsChanged = true;
            }
            else
            {
                foreach (var kvp in columnMappings)
                {
                    if (kvp.Key == "ID") continue;
                    previousMappings.TryGetValue(kvp.Key, out var prevVal);
                    if (prevVal != kvp.Value)
                    {
                        mappingsChanged = true;
                        break;
                    }
                }

                // Check if any keys were removed
                if (!mappingsChanged)
                {
                    foreach (var kvp in previousMappings)
                    {
                        if (kvp.Key == "ID") continue;
                        if (!columnMappings.ContainsKey(kvp.Key))
                        {
                            mappingsChanged = true;
                            break;
                        }
                    }
                }
            }

            // ── B. Check if report already exists on Bold Server ──────────────
            string? existingReportId = null;
            if (!mappingsChanged)
            {
                existingReportId = await GetExistingReportIdAsync(config, username);
            }

            var renames = BuildRenameMap(columnMappings);

            // ── C. Skip upload if unchanged and exists ────────────────────────
            if (!mappingsChanged && !string.IsNullOrEmpty(existingReportId))
            {
                Console.WriteLine($"[RdlPatchService] Mappings unchanged and report already exists in /{username}. Skipping patch & upload.");
                return new PatchResult
                {
                    Success = true,
                    ReportPath = $"/{username}/{ReportName}",
                    CategoryName = username,
                    Renames = renames
                };
            }

            // ── 1. Acquire template XML ──────────────────────────────────────
            // Priority order:
            //   a) User's existing report in their own category (preserves prior column renames)
            //   b) Authoritative master on Bold Server (Template/FrightTemplate via known ID)
            //      → guarantees the <ReportParameters> section (username param for X-User-Id header)
            //   c) Local .rdl file – last resort only
            string rdlXml = await TryDownloadUserReportAsync(config, username)
                            ?? await TryDownloadServerTemplateAsync(config)
                            ?? ReadMasterTemplate();

            // ── 2. Apply regex patches ───────────────────────────────────────
            string patchedXml = ApplyRdlPatches(rdlXml, renames, previousMappings);

            // ── 3. Patch ConnectString: inject Headers (X-User-Id) + update URL username param ──
            patchedXml = PatchConnectString(patchedXml, username);

            // ── 4. Inject <ReportParameters> block if missing ──────────────────────
            patchedXml = EnsureReportParameters(patchedXml);

            // ── 5. Encode to base64 ──────────────────────────────────────────
            string base64Content = Convert.ToBase64String(Encoding.UTF8.GetBytes(patchedXml));

            // ── 6. Ensure category ───────────────────────────────────────────
            string categoryId = await EnsureCategoryAsync(config, username);

            // ── 7. Upload or update report ───────────────────────────────────
            string reportPath = await UploadOrUpdateReportAsync(config, username, categoryId, base64Content);

            return new PatchResult
            {
                Success = true,
                ReportPath = reportPath,
                CategoryName = username,
                Renames = renames
            };
        }

        // ─────────────────────────────────────────────────────────────────────
        // STEP 1 – Download existing user report from Bold Server
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Retrieves the item ID of the report in the specified user's category from Bold Server.
        /// Returns null if not found.
        /// </summary>
        private async Task<string?> GetExistingReportIdAsync(BoldConfig config, string username)
        {
            try
            {
                var client = CreateClient(config);
                string itemsUrl = $"{config.ApiBase}/v1.0/items?itemType=Report&serverPath=/{username}";
                var response = await client.GetAsync(itemsUrl);
                if (!response.IsSuccessStatusCode) return null;

                string json = await response.Content.ReadAsStringAsync();
                if (string.IsNullOrWhiteSpace(json)) return null;

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        string? name = GetStringProp(el, "Name");
                        if (string.Equals(name, ReportName, StringComparison.OrdinalIgnoreCase))
                        {
                            string? id = GetStringProp(el, "Id");
                            if (!string.IsNullOrEmpty(id))
                            {
                                return id;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RdlPatchService] Error checking existing report for '{username}': {ex.Message}");
            }
            return null;
        }

        private async Task<string?> TryDownloadUserReportAsync(BoldConfig config, string username)
        {
            try
            {
                string? reportId = await GetExistingReportIdAsync(config, username);
                if (string.IsNullOrEmpty(reportId)) return null;

                var client = CreateClient(config);
                // Download report content (base64) via export/download endpoint
                string downloadUrl = $"{config.ApiBase}/v1.0/reports/{reportId}/download";
                var dlResponse = await client.GetAsync(downloadUrl);
                if (!dlResponse.IsSuccessStatusCode) return null;

                string dlJson = await dlResponse.Content.ReadAsStringAsync();
                if (string.IsNullOrWhiteSpace(dlJson)) return null;

                using var dlDoc = JsonDocument.Parse(dlJson);

                // Response has "content" field as base64 string
                if (dlDoc.RootElement.ValueKind == JsonValueKind.Object && dlDoc.RootElement.TryGetProperty("content", out var contentEl))
                {
                    string b64 = contentEl.GetString() ?? string.Empty;
                    if (!string.IsNullOrEmpty(b64))
                    {
                        byte[] bytes = Convert.FromBase64String(b64);
                        return Encoding.UTF8.GetString(bytes);
                    }
                }

                return null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RdlPatchService] Could not download user report, using master: {ex.Message}");
                return null;
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // STEP 1b – Download authoritative master template from Bold Server by known Report ID
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Downloads the master FrightTemplate directly from Bold Server using its known Report ID
        /// (8434728d-4b3b-4343-97a2-2f2d47eac202, Category: Template).
        ///
        /// This is the critical fallback that ensures the &lt;ReportParameters&gt; section —
        /// specifically the "username" parameter referenced as =Parameters!username.Value in the
        /// X-User-Id header of the Web API ConnectString — is present in the base XML before
        /// any column-rename patches are applied.
        /// </summary>
        private async Task<string?> TryDownloadServerTemplateAsync(BoldConfig config)
        {
            try
            {
                var client = CreateClient(config);
                // Use the known Report ID directly – no need to search the item list
                string downloadUrl = $"{config.ApiBase}/v1.0/reports/{MasterTemplateReportId}/download";

                Console.WriteLine($"[RdlPatchService] Fetching server master template: GET {downloadUrl}");
                var response = await client.GetAsync(downloadUrl);

                if (!response.IsSuccessStatusCode)
                {
                    Console.WriteLine($"[RdlPatchService] Server master template download failed: {(int)response.StatusCode}");
                    return null;
                }

                string json = await response.Content.ReadAsStringAsync();
                if (string.IsNullOrWhiteSpace(json)) return null;

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("content", out var contentEl))
                {
                    string b64 = contentEl.GetString() ?? string.Empty;
                    if (!string.IsNullOrEmpty(b64))
                    {
                        byte[] bytes = Convert.FromBase64String(b64);
                        string xml = Encoding.UTF8.GetString(bytes);
                        Console.WriteLine($"[RdlPatchService] Downloaded master template from Bold Server ({bytes.Length} bytes)");
                        return xml;
                    }
                }

                Console.WriteLine($"[RdlPatchService] Server master template response had no 'content' field.");
                return null;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[RdlPatchService] Could not download server master template, falling back to local file: {ex.Message}");
                return null;
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // STEP 1c – Read local master template (last resort)
        // ─────────────────────────────────────────────────────────────────────

        private static string ReadMasterTemplate()
        {
            if (!System.IO.File.Exists(MasterTemplatePath))
                throw new System.IO.FileNotFoundException(
                    $"Master template not found at: {MasterTemplatePath}");

            Console.WriteLine($"[RdlPatchService] Using local master template: {MasterTemplatePath}");
            return System.IO.File.ReadAllText(MasterTemplatePath, Encoding.UTF8);
        }

        // ─────────────────────────────────────────────────────────────────────
        // ─────────────────────────────────────────────────────────────────────
        // STEP 3b – Patch the WebAPI ConnectString (Headers + URL username)
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Parses the WebAPI ConnectString JSON embedded in &lt;ConnectString&gt;,
        /// ensures the Headers array contains X-User-Id pointing at =Parameters!username.Value,
        /// and updates the URL to include ?username={activeUser}.
        /// </summary>
        private static string PatchConnectString(string rdlXml, string username)
        {
            return Regex.Replace(
                rdlXml,
                @"(<ConnectString>)([\s\S]*?)(</ConnectString>)",
                m =>
                {
                    string rawJson = m.Groups[2].Value;
                    try
                    {
                        var node = JsonNode.Parse(rawJson);
                        if (node is not JsonObject obj) return m.Value;

                        // ─ Update URL: strip any existing ?username= and re-append ─────────
                        string url = obj["URL"]?.GetValue<string>() ?? string.Empty;
                        // Remove existing username query param
                        url = Regex.Replace(url, @"(\?|&)username=[^&\""]*", "");
                        // Remove trailing ? or & that may be left over
                        url = url.TrimEnd('?', '&');
                        // Append fresh param
                        url += $"?username={username}";
                        obj["URL"] = url;

                        // ─ Add / replace Headers array with X-User-Id ──────────────
                        obj.Remove("Headers");
                        obj["Headers"] = JsonNode.Parse(
                            JsonSerializer.Serialize(new[]
                            {
                                new { Key = "X-User-Id", Value = "=Parameters!username.Value" }
                            }));

                        string newJson = obj.ToJsonString();
                        Console.WriteLine($"[RdlPatchService] ConnectString patched – URL: {url}");
                        return m.Groups[1].Value + newJson + m.Groups[3].Value;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[RdlPatchService] ConnectString patch failed: {ex.Message}");
                        return m.Value;
                    }
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // STEP 3c – Ensure <ReportParameters> block is present
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Injects a &lt;ReportParameters&gt; section with hidden "username" and "userId"
        /// parameters if none is present in the RDL XML.
        ///
        /// These are consumed by the ConnectString expression =Parameters!username.Value
        /// in the X-User-Id header, and by the Bold Report Viewer's [parameters] binding.
        /// </summary>
        private static string EnsureReportParameters(string rdlXml)
        {
            // Already present – nothing to inject
            if (rdlXml.Contains("<ReportParameters>"))
            {
                Console.WriteLine("[RdlPatchService] <ReportParameters> already present – skipping injection.");
                return rdlXml;
            }

            Console.WriteLine("[RdlPatchService] Injecting <ReportParameters> block (username + userId).");

            const string parametersXml =
                "\n  <ReportParameters>" +
                "\n    <ReportParameter Name=\"username\">" +
                "\n      <DataType>String</DataType>" +
                "\n      <DefaultValue>" +
                "\n        <Values>" +
                "\n          <Value>default</Value>" +
                "\n        </Values>" +
                "\n      </DefaultValue>" +
                "\n      <AllowBlank>true</AllowBlank>" +
                "\n      <Nullable>true</Nullable>" +
                "\n      <Prompt>username</Prompt>" +
                "\n      <Hidden>true</Hidden>" +
                "\n    </ReportParameter>" +
                "\n    <ReportParameter Name=\"userId\">" +
                "\n      <DataType>String</DataType>" +
                "\n      <DefaultValue>" +
                "\n        <Values>" +
                "\n          <Value></Value>" +
                "\n        </Values>" +
                "\n      </DefaultValue>" +
                "\n      <AllowBlank>true</AllowBlank>" +
                "\n      <Nullable>true</Nullable>" +
                "\n      <Prompt>userId</Prompt>" +
                "\n      <Hidden>true</Hidden>" +
                "\n    </ReportParameter>" +
                "\n  </ReportParameters>";

            // Insert just before the closing </Report> tag
            int closeIdx = rdlXml.LastIndexOf("</Report>", StringComparison.Ordinal);
            if (closeIdx < 0)
            {
                Console.WriteLine("[RdlPatchService] Could not find </Report> tag – ReportParameters not injected.");
                return rdlXml;
            }

            return rdlXml.Insert(closeIdx, parametersXml + "\n");
        }

        // STEP 2 – Build rename map from column mappings
        // ─────────────────────────────────────────────────────────────────────

        private static Dictionary<string, string> BuildRenameMap(
            Dictionary<string, string> columnMappings)
        {
            var renames = new Dictionary<string, string>();
            foreach (var kvp in columnMappings)
            {
                // Skip ID (always read-only) and skip unchanged columns
                if (kvp.Key == "ID") continue;
                if (kvp.Key == kvp.Value) continue;
                renames[kvp.Key] = kvp.Value;
            }
            return renames;
        }

        // ─────────────────────────────────────────────────────────────────────
        // STEP 3 – Apply regex patches to RDL XML
        // ─────────────────────────────────────────────────────────────────────

        /// <summary>
        /// Applies two regex patterns per renamed column:
        ///
        /// Pattern 1 – DataSet &lt;Fields&gt; section:
        ///   &lt;Field Name="OldName"&gt;\s*&lt;DataField&gt;OldName&lt;/DataField&gt;
        ///   → &lt;Field Name="NewName"&gt;\n          &lt;DataField&gt;NewName&lt;/DataField&gt;
        ///
        /// Pattern 2 – Report items &lt;Value&gt; expressions:
        ///   =Fields!OldName\.Value
        ///   → =Fields!NewName.Value
        /// </summary>
        public static string ApplyRdlPatches(
            string rdlXml,
            Dictionary<string, string> renames,
            Dictionary<string, string>? previousMappings = null)
        {
            foreach (var (oldName, newName) in renames)
            {
                // Retrieve the default label for this key
                string defaultLabel = DefaultMappings.TryGetValue(oldName, out var dl) ? dl : oldName;

                // Retrieve the previous label for this key from history (or fallback to the default/original key name)
                string oldLabel = (previousMappings != null && previousMappings.TryGetValue(oldName, out var prev))
                    ? prev
                    : defaultLabel;

                // Build a combined list of all possible identifiers for the column we are patching
                var idents = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    oldName,
                    oldName.Replace(" ", "_"),
                    oldName.Replace("_", " "),
                    oldLabel,
                    oldLabel.Replace(" ", "_"),
                    oldLabel.Replace("_", " "),
                    defaultLabel,
                    defaultLabel.Replace(" ", "_"),
                    defaultLabel.Replace("_", " ")
                };

                // Escape each identifier and replace space with a pattern matching space or underscore
                var escapedIdents = idents
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => Regex.Escape(id.Replace(" ", "_SPACE_")).Replace("_SPACE_", @"[\s_]"));

                string combinedPattern = "(?:" + string.Join("|", escapedIdents) + ")";

                // Replace spaces with underscores for report expressions and field Name/DataField attributes
                string newNameForExpression = newName.Replace(" ", "_");

                // ── Regex 1: <Fields> section ────────────────────────────────
                // Matches both Name attr and DataField text (handling spaces or underscores)
                string fieldsPattern =
                    $@"<Field\s+Name=""{combinedPattern}""\s*>" +
                    $@"\s*<DataField>{combinedPattern}</DataField>";

                // Both Name attribute and DataField element are updated to use underscores instead of spaces
                string fieldsReplacement =
                    $"<Field Name=\"{newNameForExpression}\">\n          <DataField>{newNameForExpression}</DataField>";

                rdlXml = Regex.Replace(rdlXml, fieldsPattern, fieldsReplacement);

                // ── Regex 2: =Fields!Name.Value expressions ──────────────────
                // Matches inside <Value> tags anywhere in report items
                string valuePattern =
                    $@"=Fields!{combinedPattern}\.Value";

                string valueReplacement =
                    $"=Fields!{newNameForExpression}.Value";

                rdlXml = Regex.Replace(rdlXml, valuePattern, valueReplacement);

                // ── Regex 3: QueryDesignerState columns ──────────────────────
                // Matches <Column Name="OldName"
                string columnPattern = $@"<Column\s+Name=""{combinedPattern}""";
                string columnReplacement = $@"<Column Name=""{newNameForExpression}""";
                rdlXml = Regex.Replace(rdlXml, columnPattern, columnReplacement);

                // ── Regex 4: Header Textbox values ──────────────────────────
                // Matches <Value>OldLabel</Value> or <Value>OldName</Value>
                string headerPattern = $@"<Value>{combinedPattern}</Value>";
                string headerReplacement = $"<Value>{newName}</Value>";
                rdlXml = Regex.Replace(rdlXml, headerPattern, headerReplacement);
            }

            // ── Step 5: Remove duplicate dataset fields and columns ──────────────────
            var seenFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            rdlXml = Regex.Replace(rdlXml, @"\s*<Field\s+Name=""([^""]+)""\s*>([\s\S]*?)</Field>", m =>
            {
                string fieldName = m.Groups[1].Value;
                if (seenFields.Contains(fieldName))
                {
                    return "";
                }
                seenFields.Add(fieldName);
                return m.Value;
            });

            var seenColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            rdlXml = Regex.Replace(rdlXml, @"\s*<Column\s+Name=""([^""]+)""[^>]*/>", m =>
            {
                string columnName = m.Groups[1].Value;
                if (seenColumns.Contains(columnName))
                {
                    return "";
                }
                seenColumns.Add(columnName);
                return m.Value;
            });

            return rdlXml;
        }

        // ─────────────────────────────────────────────────────────────────────
        // STEP 5 – Ensure category exists on Bold Server
        // ─────────────────────────────────────────────────────────────────────

        private async Task<string> EnsureCategoryAsync(BoldConfig config, string username)
        {
            // ── First: try to find the category in the existing list ──────────
            string existingId = await FetchCategoryIdByNameAsync(config, username);
            if (!string.IsNullOrEmpty(existingId))
            {
                Console.WriteLine($"[RdlPatchService] Category '{username}' already exists, id={existingId}");
                return existingId;
            }

            // ── Not found: create a new category ─────────────────────────────
            var client = CreateClient(config);
            string createUrl = $"{config.ApiBase}/v1.0/categories";
            var createBody = new
            {
                Name = username,
                Description = $"Reports for user: {username}"
            };

            Console.WriteLine($"[RdlPatchService] Creating category '{username}' at {createUrl}");
            var createResp = await client.PostAsync(createUrl, JsonContent(createBody));

            string createJson = await createResp.Content.ReadAsStringAsync();
            Console.WriteLine($"[RdlPatchService] Category create response {(int)createResp.StatusCode}: {createJson}");

            createResp.EnsureSuccessStatusCode();

            if (!string.IsNullOrWhiteSpace(createJson))
            {
                try
                {
                    using var createDoc = JsonDocument.Parse(createJson);
                    if (createDoc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        // Try all known ID field names Bold Reports might return
                        foreach (string idField in new[] { "id", "Id", "categoryId", "CategoryId", "itemId", "ItemId" })
                        {
                            string? catId = GetStringProp(createDoc.RootElement, idField);
                            if (!string.IsNullOrEmpty(catId))
                            {
                                Console.WriteLine($"[RdlPatchService] Category created, id={catId} (field={idField})");
                                return catId;
                            }
                        }
                    }
                }
                catch (JsonException ex)
                {
                    Console.WriteLine($"[RdlPatchService] Category create response parse error: {ex.Message}");
                }
            }

            // Fallback: re-fetch the list
            string fallbackId = await FetchCategoryIdByNameAsync(config, username);
            Console.WriteLine($"[RdlPatchService] Category fallback fetch id={fallbackId}");
            return fallbackId;
        }

        private async Task<string> FetchCategoryIdByNameAsync(BoldConfig config, string username)
        {
            var client = CreateClient(config);
            string listUrl = $"{config.ApiBase}/v1.0/items?itemType=Category";
            var resp = await client.GetAsync(listUrl);
            if (!resp.IsSuccessStatusCode) return string.Empty;

            string json = await resp.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(json)) return string.Empty;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        string? name = GetStringProp(el, "Name");
                        if (string.Equals(name, username, StringComparison.OrdinalIgnoreCase))
                        {
                            string? id = GetStringProp(el, "Id");
                            if (!string.IsNullOrEmpty(id))
                                return id;
                        }
                    }
                }
            }
            catch (JsonException) { }
            return string.Empty;
        }

        // ─────────────────────────────────────────────────────────────────────
        // STEP 6 – Upload or update report on Bold Server
        // ─────────────────────────────────────────────────────────────────────

        private async Task<string> UploadOrUpdateReportAsync(
            BoldConfig config,
            string username,
            string categoryId,
            string base64Content)
        {
            var client = CreateClient(config);
            string? existingReportId = await GetExistingReportIdAsync(config, username);

            HttpResponseMessage uploadResp;

            if (string.IsNullOrEmpty(existingReportId))
            {
                // ── Add new report via JSON ──────────────────────────────────
                string addUrl = $"{config.ApiBase}/v1.0/reports";
                var addBody = new
                {
                    Name = ReportName,
                    Description = $"Report for {username}",
                    CategoryId = categoryId,
                    IsPublic = false,
                    ItemContent = base64Content
                };

                Console.WriteLine($"[RdlPatchService] POST {addUrl} – adding new report (JSON), categoryId={categoryId}");
                uploadResp = await client.PostAsync(addUrl, JsonContent(addBody));
            }
            else
            {
                // ── Update existing report via JSON ──────────────────────────
                string updateUrl = $"{config.ApiBase}/v1.0/reports";
                var updateBody = new
                {
                    ItemId = existingReportId,
                    Name = ReportName,
                    CategoryId = categoryId,
                    VersionComment = "Updated via application",
                    IsPublic = false,
                    ItemContent = base64Content
                };

                Console.WriteLine($"[RdlPatchService] PUT {updateUrl} – updating existing report id={existingReportId}");
                uploadResp = await client.PutAsync(updateUrl, JsonContent(updateBody));
            }

            // Log response body if not successful to help diagnose issues
            if (!uploadResp.IsSuccessStatusCode)
            {
                string errorBody = await uploadResp.Content.ReadAsStringAsync();
                Console.WriteLine($"[RdlPatchService] Upload failed {(int)uploadResp.StatusCode}: {errorBody}");
                uploadResp.EnsureSuccessStatusCode(); // throws
            }

            // Report path used by the viewer: /{username}/ReportName
            return $"/{username}/{ReportName}";
        }

        // ─────────────────────────────────────────────────────────────────────
        // HELPERS
        // ─────────────────────────────────────────────────────────────────────

        private HttpClient CreateClient(BoldConfig config)
        {
            var client = _httpClientFactory.CreateClient();
            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("bearer",
                    config.BearerToken.Replace("bearer ", "", StringComparison.OrdinalIgnoreCase));
            client.DefaultRequestHeaders.Accept.Clear();
            client.DefaultRequestHeaders.Accept.Add(
                new MediaTypeWithQualityHeaderValue("application/json"));
            return client;
        }

        private static string? GetStringProp(JsonElement el, string name)
        {
            if (el.TryGetProperty(name, out var prop)) return prop.GetString();
            string camel = char.ToLowerInvariant(name[0]) + name.Substring(1);
            if (el.TryGetProperty(camel, out prop)) return prop.GetString();
            string upper = char.ToUpperInvariant(name[0]) + name.Substring(1);
            if (el.TryGetProperty(upper, out prop)) return prop.GetString();
            return null;
        }

        private static StringContent JsonContent(object body)
        {
            string json = JsonSerializer.Serialize(body);
            return new StringContent(json, Encoding.UTF8, "application/json");
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // MODELS
    // ─────────────────────────────────────────────────────────────────────────

    public class BoldConfig
    {
        public string ServerUrl { get; set; } = string.Empty;
        public string SiteName { get; set; } = string.Empty;
        public string BearerToken { get; set; } = string.Empty;

        /// <summary>Full API base: {ServerUrl}/api/site/{SiteName}</summary>
        public string ApiBase =>
            $"{ServerUrl.TrimEnd('/')}/api/site/{SiteName}";
    }

    public class PatchResult
    {
        public bool Success { get; set; }
        public string ReportPath { get; set; } = string.Empty;
        public string CategoryName { get; set; } = string.Empty;
        public Dictionary<string, string> Renames { get; set; } = new();
        public string? ErrorMessage { get; set; }
    }

    public class AppUser
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
    }

    public class HistoryEntry
    {
        public string Timestamp { get; set; } = string.Empty;
        public string UserId { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public List<ColumnChange> ChangedColumns { get; set; } = new();
        public string ReportPath { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? ErrorMessage { get; set; }
    }

    public class ColumnChange
    {
        public string Key { get; set; } = string.Empty;
        public string OldLabel { get; set; } = string.Empty;
        public string NewLabel { get; set; } = string.Empty;
    }
}
