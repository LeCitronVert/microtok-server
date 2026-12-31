namespace Microtok.Core;

using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>manifest.json of a .microtok package: what lists show without opening the microgame itself.</summary>
/// <param name="Format">Version of the package format, see <see cref="MicrogamePackage.CurrentFormat"/>.</param>
/// <param name="Id">Stays the same across updates and everywhere the microgame is shared.</param>
public sealed record MicrogameManifest(int Format, Guid Id, string Title, string Author, string Description = "")
{
    public const int MaxTitle = 64, MaxAuthor = 32, MaxDescription = 1000;

    /// <summary>Throws <see cref="InvalidPackageException"/> when a field can't be accepted.</summary>
    public void Validate()
    {
        if (Format < 1) throw new InvalidPackageException("The manifest has no valid format version.");
        if (Format > MicrogamePackage.CurrentFormat) throw new InvalidPackageException("This microgame was made with a newer version of Microtok.");
        if (Id == Guid.Empty) throw new InvalidPackageException("The microgame has no id.");
        CheckText("title", Title, MaxTitle, required: true);
        CheckText("author", Author, MaxAuthor, required: true);
        CheckText("description", Description, MaxDescription, required: false);
    }

    static void CheckText(string field, string? text, int max, bool required)
    {
        // Null when the JSON says so, whatever the type says.
        if (text is null || (required && string.IsNullOrWhiteSpace(text))) throw new InvalidPackageException($"The {field} is missing.");
        if (text.Length > max) throw new InvalidPackageException($"The {field} is too long ({max} characters max).");
        // Left-to-right and right-to-left overrides can disguise text.
        if (text.Any(c => c != '\n' && char.IsControl(c)) || text.Any(c => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069'))
            throw new InvalidPackageException($"The {field} contains forbidden characters.");
    }
}

/// <summary>Generated at compile time: consoles can't use reflection-based serialization.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = false)]
[JsonSerializable(typeof(MicrogameManifest))]
[JsonSerializable(typeof(Sharing.ServerInfo))]
[JsonSerializable(typeof(Sharing.SharedMicrogame))]
[JsonSerializable(typeof(Sharing.SharedPage))]
[JsonSerializable(typeof(Sharing.ReportRequest))]
[JsonSerializable(typeof(Sharing.ApiError))]
public sealed partial class CoreJson : JsonSerializerContext;
