namespace Microtok.Core.Sharing;

/// <summary>A microgame somebody shared. <paramref name="Id"/> is the backend's own: a microgame id on servers, an item id on the Workshop.</summary>
public sealed record SharedMicrogame(string Id, string Title, string Author, string Description, DateTimeOffset Updated);

public sealed record SharedPage(IReadOnlyList<SharedMicrogame> Items, bool HasMore);

public enum PublishOutcome { Public, WaitingForApproval }

/// <summary>The message can be shown to the player.</summary>
public sealed class SharingException(string message) : Exception(message);

/// <summary>
/// Somewhere to share microgames online: the Steam Workshop, or a Microtok server. Which ones exist depends on the platform.
/// Every method throws <see cref="SharingException"/> on failure.
/// </summary>
public abstract class SharingBackend
{
    public abstract string Name { get; }
    /// <param name="page">From 1. Newest first.</param>
    public abstract Task<SharedPage> Browse(string search = "", int page = 1);
    /// <summary>The .microtok file. Not checked: give it to <see cref="MicrogameLibrary.Import"/>.</summary>
    public abstract Task<byte[]> Download(string id);
    /// <summary>Shares a microgame, or updates it when this player already did.</summary>
    public abstract Task<PublishOutcome> Publish(byte[] package);
    public abstract Task Report(string id, string reason);
}
