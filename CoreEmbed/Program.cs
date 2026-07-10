using BoldReports.Web;
using CoreEmbed.Data;
using CoreEmbed.Services;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

ReportConfig.DefaultSettings = new ReportSettings().RegisterExtensions(new List<string> { "BoldReports.Data.WebData" });

// Add services to the container.
builder.Services.AddControllersWithViews();

// Register HttpClient factory (used by RdlPatchService to call Bold Reports API)
builder.Services.AddHttpClient();

// Register RdlPatchService for dependency injection
builder.Services.AddScoped<RdlPatchService>();

// Register SQLite Database context
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite("Data Source=data/app.db"));

// Enable CORS for Angular frontend
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAngular", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader();
    });
});

var app = builder.Build();

// Ensure Database exists and is populated
using (var scope = app.Services.CreateScope())
{
    try
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Directory.CreateDirectory("data");
        db.Database.EnsureCreated();
        SeedData(db);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[Program] Error initializing database: {ex.Message}");
    }
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

// Apply CORS policy
app.UseCors("AllowAngular");

app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

// Map attribute-routed API controllers
app.MapControllers();

// Run backend server on port 5000
app.Run("http://localhost:5000");

// Seeding logic to migrate existing JSON files to SQLite
void SeedData(AppDbContext db)
{
    // 1. Seed Config
    if (!db.Configs.Any())
    {
        bool configAdded = false;
        string configPath = Path.Combine(Directory.GetCurrentDirectory(), "data", "bold-config.json");
        if (File.Exists(configPath))
        {
            try
            {
                string json = File.ReadAllText(configPath);
                var config = JsonSerializer.Deserialize<ConfigEntity>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (config != null)
                {
                    db.Configs.Add(new ConfigEntity
                    {
                        Id = 1,
                        ServerUrl = config.ServerUrl,
                        SiteName = config.SiteName,
                        BearerToken = config.BearerToken
                    });
                    db.SaveChanges();
                    configAdded = true;
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Seed] Error seeding config: {ex.Message}"); }
        }
        
        // Fallback default
        if (!configAdded && !db.Configs.Any())
        {
            db.Configs.Add(new ConfigEntity
            {
                Id = 1,
                ServerUrl = "http://localhost:8090/reporting",
                SiteName = "site1",
                BearerToken = "bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJlbWFpbCI6InRlc3RAZ21haWwuY29tIiwibmFtZWlkIjoiMSIsInVuaXF1ZV9uYW1lIjoiMjBiZTNlMjEtMWU1Mi00NGRjLWFkZTgtYTM1ODlhMGZkZmY0IiwiSVAiOiI6OjEiLCJpc3N1ZWRfZGF0ZSI6IjE3ODM1ODM2MjgiLCJuYmYiOjE3ODM1ODM2MjgsImV4cCI6MTc4NDI0NjQwMCwiaWF0IjoxNzgzNTgzNjI4LCJpc3MiOiJodHRwOi8vbG9jYWxob3N0OjgwOTAvcmVwb3J0aW5nL3NpdGUvc2l0ZTEiLCJhdWQiOiJodHRwOi8vbG9jYWxob3N0OjgwOTAvcmVwb3J0aW5nL3NpdGUvc2l0ZTEifQ.zRzo80DrG3sxu8m_gQ9LBGn_KC_MpLTbJXsLk1oXhus"
            });
            db.SaveChanges();
        }
    }

    // 2. Seed Users
    if (!db.Users.Any())
    {
        bool usersAdded = false;
        string usersPath = Path.Combine(Directory.GetCurrentDirectory(), "data", "users.json");
        if (File.Exists(usersPath))
        {
            try
            {
                string json = File.ReadAllText(usersPath);
                var users = JsonSerializer.Deserialize<List<UserEntity>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (users != null && users.Count > 0)
                {
                    foreach (var u in users)
                    {
                        db.Users.Add(new UserEntity
                        {
                            Id = u.Id,
                            DisplayName = u.DisplayName,
                            Username = u.Username
                        });
                    }
                    db.SaveChanges();
                    usersAdded = true;
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Seed] Error seeding users: {ex.Message}"); }
        }

        // Fallback default
        if (!usersAdded && !db.Users.Any())
        {
            db.Users.Add(new UserEntity { Id = "user1", DisplayName = "Alice", Username = "alice" });
            db.Users.Add(new UserEntity { Id = "user2", DisplayName = "Bob", Username = "bob" });
            db.SaveChanges();
        }
    }

    // 3. Seed Books
    if (!db.Books.Any())
    {
        string booksPath = Path.Combine(Directory.GetCurrentDirectory(), "books.json");
        if (File.Exists(booksPath))
        {
            try
            {
                string json = File.ReadAllText(booksPath);
                var books = JsonSerializer.Deserialize<List<BookEntity>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (books != null && books.Count > 0)
                {
                    foreach (var b in books)
                    {
                        db.Books.Add(new BookEntity
                        {
                            Title = b.Title,
                            Author = b.Author,
                            Genre = b.Genre,
                            Price = b.Price,
                            Status = b.Status,
                            PageCount = b.PageCount,
                            PublishDate = b.PublishDate,
                            Excerpt = b.Excerpt,
                            Description = b.Description
                        });
                    }
                    db.SaveChanges();
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Seed] Error seeding books: {ex.Message}"); }
        }
    }

    // 4. Seed History
    if (!db.History.Any())
    {
        string historyPath = Path.Combine(Directory.GetCurrentDirectory(), "data", "report-history.json");
        if (File.Exists(historyPath))
        {
            try
            {
                string json = File.ReadAllText(historyPath);
                var history = JsonSerializer.Deserialize<List<HistoryEntity>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (history != null && history.Count > 0)
                {
                    foreach (var h in history)
                    {
                        var entity = new HistoryEntity
                        {
                            Id = Guid.NewGuid().ToString("N")[..8],
                            Timestamp = h.Timestamp,
                            UserId = h.UserId,
                            Username = h.Username,
                            ReportPath = h.ReportPath,
                            Status = h.Status,
                            ErrorMessage = h.ErrorMessage
                        };
                        if (h.ChangedColumns != null)
                        {
                            foreach (var c in h.ChangedColumns)
                            {
                                entity.ChangedColumns.Add(new ColumnChangeEntity
                                {
                                    Key = c.Key,
                                    OldLabel = c.OldLabel,
                                    NewLabel = c.NewLabel
                                });
                            }
                        }
                        db.History.Add(entity);
                    }
                    db.SaveChanges();
                }
            }
            catch (Exception ex) { Console.WriteLine($"[Seed] Error seeding history: {ex.Message}"); }
        }
    }
}
