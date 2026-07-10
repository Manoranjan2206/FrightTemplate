using CoreEmbed.Data;
using CoreEmbed.Services;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CoreEmbed.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class UsersController : ControllerBase
    {
        private readonly AppDbContext _db;

        public UsersController(AppDbContext db)
        {
            _db = db;
        }

        /// <summary>GET /api/users — Returns the list of all local users.</summary>
        [HttpGet]
        public IActionResult GetUsers()
        {
            try
            {
                var users = _db.Users.Select(u => new AppUser
                {
                    Id = u.Id,
                    DisplayName = u.DisplayName,
                    Username = u.Username
                }).ToList();
                return Ok(users);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = ex.Message });
            }
        }

        /// <summary>POST /api/users — Adds a new user to the local users list.</summary>
        [HttpPost]
        public IActionResult AddUser([FromBody] AppUser newUser)
        {
            try
            {
                if (newUser == null || string.IsNullOrWhiteSpace(newUser.Username))
                    return BadRequest("User with a valid username is required.");

                // Prevent duplicates by username
                if (_db.Users.Any(u => u.Username.ToLower() == newUser.Username.ToLower()))
                    return Conflict("A user with this username already exists.");

                // Auto-assign ID if not provided
                if (string.IsNullOrWhiteSpace(newUser.Id))
                    newUser.Id = Guid.NewGuid().ToString("N")[..8];

                _db.Users.Add(new UserEntity
                {
                    Id = newUser.Id,
                    DisplayName = newUser.DisplayName,
                    Username = newUser.Username
                });
                _db.SaveChanges();
                return Ok(newUser);
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = ex.Message });
            }
        }

        /// <summary>DELETE /api/users/{id} — Removes a user by ID.</summary>
        [HttpDelete("{id}")]
        public IActionResult DeleteUser(string id)
        {
            try
            {
                var user = _db.Users.FirstOrDefault(u => u.Id == id);
                if (user == null) return NotFound("User not found.");

                _db.Users.Remove(user);
                _db.SaveChanges();
                return Ok(new { message = "User deleted." });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new { error = ex.Message });
            }
        }
    }
}
