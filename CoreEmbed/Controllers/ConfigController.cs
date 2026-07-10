using CoreEmbed.Data;
using CoreEmbed.Services;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Linq;

namespace CoreEmbed.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class ConfigController : ControllerBase
    {
        private readonly AppDbContext _db;

        public ConfigController(AppDbContext db)
        {
            _db = db;
        }

        /// <summary>GET /api/config — Returns the current Bold Reports server configuration.</summary>
        [HttpGet]
        public IActionResult GetConfig()
        {
            try
            {
                var cfg = _db.Configs.FirstOrDefault(c => c.Id == 1);
                if (cfg == null)
                {
                    return Ok(new BoldConfig());
                }
                return Ok(new BoldConfig
                {
                    ServerUrl = cfg.ServerUrl,
                    SiteName = cfg.SiteName,
                    BearerToken = cfg.BearerToken
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = ex.Message });
            }
        }

        /// <summary>POST /api/config — Saves Bold Reports server configuration to SQLite database.</summary>
        [HttpPost]
        public IActionResult SaveConfig([FromBody] BoldConfig config)
        {
            try
            {
                if (config == null)
                    return BadRequest("Config body is required.");

                var cfg = _db.Configs.FirstOrDefault(c => c.Id == 1);
                if (cfg == null)
                {
                    cfg = new ConfigEntity { Id = 1 };
                    _db.Configs.Add(cfg);
                }

                cfg.ServerUrl = config.ServerUrl;
                cfg.SiteName = config.SiteName;
                cfg.BearerToken = config.BearerToken;

                _db.SaveChanges();
                return Ok(config);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = ex.Message });
            }
        }
    }
}
