using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microtok.Core;
using Microtok.Core.Sharing;
using Microtok.Server;

string Setting(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : fallback;

// The image has no curl to check on the server with.
if (args is ["health"])
{
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
    try
    {
        return (await http.GetAsync("http://127.0.0.1:8080/api/v1/info")).IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
    {
        return 1;
    }
}
if (args.Length > 0 && !args[0].StartsWith('-')) return Moderation.Run(new Store(Setting("MICROTOK_DATA", "data")), args);

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = MicrogamePackage.MaxPackedBytes);
builder.Services.AddSingleton(_ => new Store(builder.Configuration["MICROTOK_DATA"] is { Length: > 0 } folder ? folder : "data"));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, CoreJson.Default));
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // The player's address comes from the reverse proxy, only believed from this machine and Docker's private networks.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
    foreach (string network in new[] { "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16" }) o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
});
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(c => PerMinutes(c, 120, 1));
    o.AddPolicy("write", c => PerMinutes(c, 20, 60));
});

var app = builder.Build();
app.UseForwardedHeaders();
app.UseRateLimiter();

bool approval = app.Configuration["MICROTOK_APPROVAL"] == "on";
bool publishing = Setting("MICROTOK_PUBLISHING", "open") == "open";
var info = new ServerInfo(Setting("MICROTOK_NAME", "A Microtok server"), Setting("MICROTOK_MOTD", ""), 1, publishing);
var textPolicy = new TextPolicy(Path.Combine(Setting("MICROTOK_DATA", "data"), "blocklist.local.txt"));
// Fails now rather than at the first request when the folder isn't writable.
app.Services.GetRequiredService<Store>();

// Made again at each start and never written down: the marks in the database can't be turned back into addresses.
byte[] markKey = RandomNumberGenerator.GetBytes(32);
string AddressMark(HttpContext context, Guid microgame) =>
    Convert.ToHexStringLower(HMACSHA256.HashData(markKey, Encoding.UTF8.GetBytes($"{microgame} {AddressOf(context)}")));

var api = app.MapGroup("/api/v1");
api.MapGet("/info", () => info);

api.MapGet("/microgames", (Store store, string? search, int? page) =>
    store.Browse((search ?? "").Trim(), Math.Clamp(page ?? 1, 1, 10_000)));

api.MapGet("/microgames/{id:guid}/download", (Store store, Guid id) =>
    store.FindPackage(id) is { } path
        ? Results.File(Path.GetFullPath(path), "application/octet-stream", id + MicrogamePackage.Extension)
        : Error(404, "This microgame doesn't exist, or not anymore."));

api.MapPost("/microgames", async (Store store, HttpRequest request) =>
{
    if (!publishing) return Error(403, "This server doesn't accept new microgames.");
    if (PlayerOf(request) is not { } player) return Error(401, "Not signed in.");
    using var body = new MemoryStream();
    try
    {
        await request.Body.CopyToAsync(body);
    }
    catch (BadHttpRequestException e)
    {
        // Over MaxRequestBodySize, or cut short.
        return Error(e.StatusCode, e.StatusCode == 413 ? "The microgame is too big." : "The upload was interrupted.");
    }
    byte[] package = body.ToArray();
    MicrogameManifest manifest;
    try
    {
        manifest = MicrogamePackage.Read(package).Manifest;
        textPolicy.Check(manifest);
    }
    catch (InvalidPackageException e)
    {
        return Error(400, e.Message);
    }
    return store.Publish(player, manifest, package, approval) switch
    {
        PublishResult.Banned => Error(403, "You can't publish on this server anymore."),
        PublishResult.NotOwner => Error(403, "Somebody else published this microgame."),
        PublishResult.Pending => Results.StatusCode(StatusCodes.Status202Accepted),
        _ => Results.NoContent(),
    };
}).RequireRateLimiting("write");

api.MapDelete("/microgames/{id:guid}", (Store store, HttpRequest request, Guid id) =>
{
    if (PlayerOf(request) is not { } player) return Error(401, "Not signed in.");
    return store.Delete(player, id) ? Results.NoContent() : Error(404, "You didn't publish this microgame.");
});

api.MapPost("/microgames/{id:guid}/reports", (Store store, HttpRequest request, Guid id, ReportRequest report) =>
{
    if (PlayerOf(request) is not { } player) return Error(401, "Not signed in.");
    // Shown in a terminal: no control characters.
    string reason = new((report.Reason ?? "").Where(c => !char.IsControl(c)).Take(200).ToArray());
    return store.Report(player, AddressMark(request.HttpContext, id), id, reason) ? Results.NoContent() : Error(404, "This microgame doesn't exist, or not anymore.");
}).RequireRateLimiting("write");

app.Run();
return 0;

static IResult Error(int status, string message) => Results.Json(new ApiError(message), CoreJson.Default.ApiError, statusCode: status);

// No accounts: a player is whoever knows their token. Only its hash is kept, so a stolen database can't pose as anyone.
static string? PlayerOf(HttpRequest request)
{
    string header = request.Headers.Authorization.ToString();
    if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return null;
    string token = header["Bearer ".Length..];
    return token.Length == 64 && token.All(char.IsAsciiHexDigitLower) ? Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token))) : null;
}

static RateLimitPartition<string> PerMinutes(HttpContext context, int requests, int minutes) =>
    RateLimitPartition.GetFixedWindowLimiter(AddressOf(context), _ => new FixedWindowRateLimiterOptions { PermitLimit = requests, Window = TimeSpan.FromMinutes(minutes) });

// One home has a whole /64 in IPv6.
static string AddressOf(HttpContext context)
{
    var address = context.Connection.RemoteIpAddress ?? IPAddress.None;
    if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
    return address.AddressFamily == AddressFamily.InterNetworkV6
        ? Convert.ToHexString(address.GetAddressBytes(), 0, 8)
        : address.ToString();
}

public partial class Program;
