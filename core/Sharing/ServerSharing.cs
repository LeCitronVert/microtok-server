namespace Microtok.Core.Sharing;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

public sealed record ServerInfo(string Name, string Motd, int Api, bool Publishing);
public sealed record ReportRequest(string Reason);
public sealed record ApiError(string Error);

/// <summary>A Microtok server (server/ in the microtok-server repository): the official one, or anybody's.</summary>
public sealed class ServerSharing : SharingBackend, IDisposable
{
    readonly HttpClient _http;

    public override string Name { get; }

    /// <param name="address">https://..., or http:// for this computer only.</param>
    /// <param name="playerSecret">See <see cref="NewPlayerSecret"/>.</param>
    /// <param name="handler">For tests.</param>
    public ServerSharing(string name, string address, string playerSecret, HttpMessageHandler? handler = null)
    {
        if (!TryParseAddress(address, out var uri)) throw new SharingException($"Not a valid server address: {address}");
        Name = name;
        _http = new HttpClient(handler ?? new HttpClientHandler())
        {
            BaseAddress = uri,
            Timeout = TimeSpan.FromSeconds(60),
            MaxResponseContentBufferSize = MicrogamePackage.MaxPackedBytes,
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TokenFor(playerSecret, uri!));
    }

    public static bool TryParseAddress(string address, out Uri? uri) =>
        Uri.TryCreate(address.TrimEnd('/') + "/", UriKind.Absolute, out uri)
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

    /// <summary>Who the player is on servers. Made once and kept: whoever loses it can't update what they shared.</summary>
    public static string NewPlayerSecret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>A different token for each server: otherwise, whoever runs one could pose as its players on the others.</summary>
    static string TokenFor(string playerSecret, Uri server) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(playerSecret), Encoding.UTF8.GetBytes(server.GetLeftPart(UriPartial.Authority))));

    public Task<ServerInfo> Info() => Get("api/v1/info", CoreJson.Default.ServerInfo);

    public override Task<SharedPage> Browse(string search = "", int page = 1) =>
        Get($"api/v1/microgames?search={Uri.EscapeDataString(search)}&page={page}", CoreJson.Default.SharedPage);

    public override async Task<byte[]> Download(string id)
    {
        using var response = await Send(new HttpRequestMessage(HttpMethod.Get, $"api/v1/microgames/{Uri.EscapeDataString(id)}/download"));
        return await response.Content.ReadAsByteArrayAsync();
    }

    public override async Task<PublishOutcome> Publish(byte[] package)
    {
        var content = new ByteArrayContent(package);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await Send(new HttpRequestMessage(HttpMethod.Post, "api/v1/microgames") { Content = content });
        return response.StatusCode == HttpStatusCode.Accepted ? PublishOutcome.WaitingForApproval : PublishOutcome.Public;
    }

    /// <summary>Takes back a microgame this player shared.</summary>
    public async Task Delete(string id)
    {
        using var _ = await Send(new HttpRequestMessage(HttpMethod.Delete, $"api/v1/microgames/{Uri.EscapeDataString(id)}"));
    }

    public override async Task Report(string id, string reason)
    {
        var content = JsonContent.Create(new ReportRequest(reason), CoreJson.Default.ReportRequest);
        using var _ = await Send(new HttpRequestMessage(HttpMethod.Post, $"api/v1/microgames/{Uri.EscapeDataString(id)}/reports") { Content = content });
    }

    async Task<T> Get<T>(string path, JsonTypeInfo<T> type)
    {
        using var response = await Send(new HttpRequestMessage(HttpMethod.Get, path));
        try
        {
            return await response.Content.ReadFromJsonAsync(type) ?? throw new SharingException($"{Name} sent an answer that makes no sense.");
        }
        catch (JsonException)
        {
            throw new SharingException($"{Name} sent an answer that makes no sense.");
        }
    }

    async Task<HttpResponseMessage> Send(HttpRequestMessage request)
    {
        HttpResponseMessage response;
        try
        {
            using (request) response = await _http.SendAsync(request);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new SharingException($"{Name} can't be reached.");
        }
        if (response.IsSuccessStatusCode) return response;
        using (response) throw new SharingException(await ErrorOf(response));
    }

    async Task<string> ErrorOf(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests) return "Too many requests. Try again later.";
        try
        {
            if (await response.Content.ReadFromJsonAsync(CoreJson.Default.ApiError) is { Error: { Length: > 0 and <= 300 } error }) return error;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
        }
        return $"{Name} answered with an error ({(int)response.StatusCode}).";
    }

    public void Dispose() => _http.Dispose();
}
