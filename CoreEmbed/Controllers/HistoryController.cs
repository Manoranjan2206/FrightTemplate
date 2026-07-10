using CoreEmbed.Data;
using CoreEmbed.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;

namespace CoreEmbed.Controllers
{
    [ApiController]
    [Route("api/reports")]
    public class HistoryController : ControllerBase
    {
        private readonly AppDbContext _db;

        public HistoryController(AppDbContext db)
        {
            _db = db;
        }

        /// <summary>GET /api/reports/history — Returns all template change history entries.</summary>
        [HttpGet("history")]
        public IActionResult GetHistory()
        {
            try
            {
                var history = _db.History
                    .Include(h => h.ChangedColumns)
                    .Select(h => new HistoryEntry
                    {
                        Timestamp = h.Timestamp,
                        UserId = h.UserId,
                        Username = h.Username,
                        ReportPath = h.ReportPath,
                        Status = h.Status,
                        ErrorMessage = h.ErrorMessage,
                        ChangedColumns = h.ChangedColumns.Select(c => new ColumnChange
                        {
                            Key = c.Key,
                            OldLabel = c.OldLabel,
                            NewLabel = c.NewLabel
                        }).ToList()
                    })
                    .ToList();

                return Ok(history);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = ex.Message });
            }
        }
    }
}
