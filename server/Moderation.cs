namespace Microtok.Server;

/// <summary>Moderation commands. No admin page on purpose: nothing to log into, nothing to break into.</summary>
public static class Moderation
{
    /// <returns>The exit code.</returns>
    public static int Run(Store store, string[] args)
    {
        if (args is ["pending"])
        {
            foreach (var p in store.Pending())
                Console.WriteLine($"{p.Id} {p.Version}  {(p.IsUpdate ? "update" : "new")}  \"{p.Title}\" by {p.Author}: {p.Description.ReplaceLineEndings(" ")}");
            return 0;
        }
        if (args is ["approve", var approved, var version])
            return Guid.TryParse(approved, out var approvedId) ? Report(store.Approve(approvedId, version), "This version isn't waiting (anymore): look at the list again.") : Usage();
        if (args is ["reports"])
        {
            foreach (var r in store.Reported())
                Console.WriteLine($"{r.Id}  {r.Reports} report(s){(r.Hidden ? ", hidden" : "")}  \"{r.Title}\" by {r.Author}: {r.Reasons}");
            return 0;
        }
        if (args is not [var command, var text] || !Guid.TryParse(text, out var id)) return Usage();
        bool? found = command switch
        {
            "reject" => store.Reject(id),
            "hide" => store.Hide(id),
            "show" => store.Clear(id),
            "ban" => store.BanOwnerOf(id),
            _ => null,
        };
        return found == null ? Usage() : Report(found.Value, "Nothing found for this id.");
    }

    static int Report(bool done, string otherwise)
    {
        Console.WriteLine(done ? "Done." : otherwise);
        return done ? 0 : 1;
    }

    static int Usage()
    {
        Console.Error.WriteLine("""
            pending        what waits for approval, oldest first
            approve <id> <version>
                           make it public, if this is still the version waiting
            reject <id>    refuse it; an earlier version that is public stays
            reports        what players reported, most reported first
            hide <id>      hide a microgame
            show <id>      nothing wrong: show it, forget its reports, and don't let new ones hide it
            ban <id>       ban whoever published it, and hide everything they published
            """);
        return 1;
    }
}
