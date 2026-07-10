using CoreEmbed.Data;
using CoreEmbed.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace CoreEmbed.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class ReportsController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly RdlPatchService _rdlPatchService;

        public ReportsController(AppDbContext db, RdlPatchService rdlPatchService)
        {
            _db = db;
            _rdlPatchService = rdlPatchService;
        }

        private List<Dictionary<string, object>> LoadBooksFromDb()
        {
            var result = new List<Dictionary<string, object>>();
            foreach (var b in _db.Books.ToList())
            {
                var dict = new Dictionary<string, object>
                {
                    { "ID", b.ID },
                    { "Title", b.Title },
                    { "Author", b.Author },
                    { "Genre", b.Genre },
                    { "Price", b.Price },
                    { "Status", b.Status },
                    { "PageCount", b.PageCount },
                    { "PublishDate", b.PublishDate },
                    { "Excerpt", b.Excerpt },
                    { "Description", b.Description }
                };
                result.Add(dict);
            }
            return result;
        }

        [HttpGet("mapping")]
        public IActionResult GetMapping([FromQuery] string? username)
        {
            if (string.IsNullOrEmpty(username)) username = "default";
            var map = _db.Mappings
                .Where(m => m.Username.ToLower() == username.ToLower())
                .ToDictionary(m => m.Key, m => m.Label);

            if (map.Count == 0)
            {
                return Ok(new Dictionary<string, string>
                {
                    { "ID", "ID" },
                    { "Title", "Title" },
                    { "Author", "Author" },
                    { "Genre", "Genre" },
                    { "Price", "Price" },
                    { "Status", "Status" },
                    { "PageCount", "PageCount" },
                    { "PublishDate", "PublishDate" },
                    { "Excerpt", "Excerpt" },
                    { "Description", "Description" }
                });
            }
            return Ok(map);
        }

        [HttpPost("mapping")]
        public IActionResult SaveMapping([FromQuery] string? username, [FromBody] Dictionary<string, string> mapping)
        {
            if (mapping == null) return BadRequest("Mapping cannot be null");
            if (string.IsNullOrEmpty(username)) username = "default";

            var existing = _db.Mappings.Where(m => m.Username.ToLower() == username.ToLower()).ToList();
            _db.Mappings.RemoveRange(existing);

            foreach (var kvp in mapping)
            {
                _db.Mappings.Add(new MappingEntity
                {
                    Username = username,
                    Key = kvp.Key,
                    Label = kvp.Value
                });
            }

            _db.SaveChanges();
            return Ok(mapping);
        }

        /// <summary>
        /// DELETE /api/reports/mapping?username=xxx
        /// Clears the specific user's mapping rows from the database.
        /// The next GET /api/reports/mapping will return the clean defaults (no underscores).
        /// </summary>
        [HttpDelete("mapping")]
        public IActionResult DeleteUserMapping([FromQuery] string? username)
        {
            if (string.IsNullOrEmpty(username)) return BadRequest("username query param is required");
            var existing = _db.Mappings.Where(m => m.Username.ToLower() == username.ToLower()).ToList();
            _db.Mappings.RemoveRange(existing);
            _db.SaveChanges();
            return Ok(new { message = $"Mappings cleared for user '{username}'" });
        }

        /// <summary>
        /// DELETE /api/reports/mapping/all
        /// Wipes ALL mapping rows for ALL users from the database (full reset).
        /// </summary>
        [HttpDelete("mapping/all")]
        public IActionResult DeleteAllMappings()
        {
            var all = _db.Mappings.ToList();
            _db.Mappings.RemoveRange(all);
            _db.SaveChanges();
            return Ok(new { message = $"All mappings deleted ({all.Count} rows removed)" });
        }


        [HttpPost("update-book")]
        public IActionResult UpdateBook([FromBody] Dictionary<string, object> updatedBook)
        {
            if (updatedBook == null) return BadRequest("Book cannot be null");
            if (!updatedBook.ContainsKey("ID")) return BadRequest("Book ID is required");

            int targetId = 0;
            var rawId = updatedBook["ID"];
            if (rawId is System.Text.Json.JsonElement element)
            {
                if (element.ValueKind == System.Text.Json.JsonValueKind.Number && element.TryGetInt32(out int idVal))
                {
                    targetId = idVal;
                }
                else if (element.ValueKind == System.Text.Json.JsonValueKind.String && int.TryParse(element.GetString(), out int idStrVal))
                {
                    targetId = idStrVal;
                }
            }
            else
            {
                targetId = Convert.ToInt32(rawId);
            }

            var book = _db.Books.FirstOrDefault(b => b.ID == targetId);
            bool isNew = book == null;
            if (isNew)
            {
                book = new BookEntity { ID = targetId };
            }

            if (updatedBook.TryGetValue("Title", out var title)) book.Title = title?.ToString() ?? "";
            if (updatedBook.TryGetValue("Author", out var author)) book.Author = author?.ToString() ?? "";
            if (updatedBook.TryGetValue("Genre", out var genre)) book.Genre = genre?.ToString() ?? "";
            if (updatedBook.TryGetValue("Price", out var price)) book.Price = Convert.ToDouble(price);
            if (updatedBook.TryGetValue("Status", out var status)) book.Status = status?.ToString() ?? "";
            if (updatedBook.TryGetValue("PageCount", out var pageCount)) book.PageCount = Convert.ToDouble(pageCount);
            if (updatedBook.TryGetValue("PublishDate", out var publishDate)) book.PublishDate = publishDate?.ToString() ?? "";
            if (updatedBook.TryGetValue("Excerpt", out var excerpt)) book.Excerpt = excerpt?.ToString() ?? "";
            if (updatedBook.TryGetValue("Description", out var description)) book.Description = description?.ToString() ?? "";

            if (isNew)
            {
                _db.Books.Add(book);
            }
            _db.SaveChanges();

            return Ok(updatedBook);
        }

        // ─────────────────────────────────────────────────────────────────────
        // POST /api/reports/patch  – Patch RDL template and upload to Bold Server
        // ─────────────────────────────────────────────────────────────────────

        [HttpPost("patch")]
        public async Task<IActionResult> PatchReport([FromBody] PatchRequest request)
        {
            if (request == null)
                return BadRequest("Patch request cannot be null.");
            if (string.IsNullOrWhiteSpace(request.Username))
                return BadRequest("Username is required.");
            if (request.ColumnMappings == null || request.ColumnMappings.Count == 0)
                return BadRequest("Column mappings are required.");

            // ── Load config from SQLite ───────────────────────────────────
            var configEntity = _db.Configs.FirstOrDefault(c => c.Id == 1) ?? new ConfigEntity();
            var config = new BoldConfig
            {
                ServerUrl = configEntity.ServerUrl,
                SiteName = configEntity.SiteName,
                BearerToken = configEntity.BearerToken
            };

            // ── Load previous mappings from history ───────────────────────
            var previousMappings = new Dictionary<string, string>();
            var lastSuccess = _db.History
                .Include(h => h.ChangedColumns)
                .Where(h => h.Username == request.Username && h.Status == "success")
                .OrderByDescending(h => h.Timestamp)
                .FirstOrDefault();

            if (lastSuccess != null && lastSuccess.ChangedColumns != null)
            {
                foreach (var cc in lastSuccess.ChangedColumns)
                {
                    previousMappings[cc.Key] = cc.NewLabel;
                }
            }

            // ── Run patch pipeline ────────────────────────────────────────
            PatchResult result;
            try
            {
                result = await _rdlPatchService.PatchAndUploadAsync(
                    config,
                    request.Username,
                    request.ColumnMappings,
                    previousMappings);
            }
            catch (Exception ex)
            {
                // Log failure to history DB
                var errorHistory = new HistoryEntity
                {
                    Id = Guid.NewGuid().ToString("N")[..8],
                    Timestamp = DateTime.UtcNow.ToString("o"),
                    UserId = request.UserId,
                    Username = request.Username,
                    ReportPath = string.Empty,
                    Status = "error",
                    ErrorMessage = ex.Message
                };
                foreach (var change in BuildColumnChanges(request.ColumnMappings))
                {
                    errorHistory.ChangedColumns.Add(new ColumnChangeEntity
                    {
                        Key = change.Key,
                        OldLabel = change.OldLabel,
                        NewLabel = change.NewLabel
                    });
                }
                _db.History.Add(errorHistory);
                _db.SaveChanges();

                return StatusCode(500, new { error = ex.Message });
            }

            // ── Append history entry to SQLite ────────────────────────────
            var successHistory = new HistoryEntity
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                Timestamp = DateTime.UtcNow.ToString("o"),
                UserId = request.UserId,
                Username = request.Username,
                ReportPath = result.ReportPath,
                Status = "success"
            };
            foreach (var change in BuildColumnChanges(result.Renames))
            {
                successHistory.ChangedColumns.Add(new ColumnChangeEntity
                {
                    Key = change.Key,
                    OldLabel = change.OldLabel,
                    NewLabel = change.NewLabel
                });
            }
            _db.History.Add(successHistory);
            _db.SaveChanges();

            return Ok(new
            {
                reportPath = result.ReportPath,
                success = true,
                renames = result.Renames
            });
        }

        private static List<ColumnChange> BuildColumnChanges(Dictionary<string, string> renames)
        {
            var changes = new List<ColumnChange>();
            foreach (var kvp in renames)
                changes.Add(new ColumnChange { Key = kvp.Key, OldLabel = kvp.Key, NewLabel = kvp.Value });
            return changes;
        }

        // ─────────────────────────────────────────────────────────────────────
        // POST /api/reports/data
        // Returns:
        // 1. Raw data with original keys if username query param is null/empty.
        // 2. Renamed data matching the user's custom labels if username query param is provided.
        // ─────────────────────────────────────────────────────────────────────
        [HttpPost("data")]
        public IActionResult GetData([FromBody] DataRequest request, [FromQuery] string? username = null)
        {
            var filters = request.Filters;

            // Resolve the search term (always against the original Title key)
            string? searchTitle = null;
            if (filters != null && filters.Count > 0)
            {
                if (filters.TryGetValue("Title", out var v) && !string.IsNullOrEmpty(v))
                    searchTitle = v;
                else
                    searchTitle = filters.Values.FirstOrDefault(val => !string.IsNullOrEmpty(val));
            }

            // Load mapped column names if username is provided
            Dictionary<string, string>? userMappings = null;
            if (!string.IsNullOrEmpty(username))
            {
                userMappings = _db.Mappings
                    .Where(m => m.Username.ToLower() == username.ToLower())
                    .ToDictionary(m => m.Key, m => m.Label);
            }

            var result = new List<Dictionary<string, object>>();

            foreach (var book in LoadBooksFromDb())
            {
                // Filter by title (always uses original "Title" field)
                if (!string.IsNullOrEmpty(searchTitle) && book.ContainsKey("Title"))
                {
                    string bookTitle = book["Title"]?.ToString() ?? "";
                    if (!bookTitle.Contains(searchTitle, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                // If username is provided, rename keys to match customized labels
                if (userMappings != null && userMappings.Count > 0)
                {
                    var mappedBook = new Dictionary<string, object>();
                    foreach (var kvp in book)
                    {
                        string newKey = userMappings.TryGetValue(kvp.Key, out var label) ? (label?.Replace(" ", "_") ?? kvp.Key) : kvp.Key;
                        mappedBook[newKey] = kvp.Value;
                    }
                    result.Add(mappedBook);
                }
                else
                {
                    // Return raw book data
                    result.Add(book);
                }
            }

            return Ok(result);
        }
    }

    public class DataRequest
    {
        public Dictionary<string, string>? Mapping { get; set; }
        public Dictionary<string, string>? Filters { get; set; }
    }

    public class PatchRequest
    {
        public string UserId { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public Dictionary<string, string> ColumnMappings { get; set; } = new();
    }
}
