namespace Microtok.Tests;

using Microtok.Core;

public sealed class TextPolicyTests
{
    static TextPolicy WithList(string list)
    {
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, list);
            return new TextPolicy(file);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("scunthorp")]
    [InlineData("SCÜNTHORP")]
    [InlineData("scunth0rp")]
    [InlineData("you s.c.u.n.t.h.o.r.p")]
    [InlineData("s c u n t h o r p")]
    [InlineData("scuuuunthorp")]
    [InlineData("scun\u200Bthorp")]
    [InlineData("plonker")]
    public void Sees_through_the_usual_tricks(string text)
    {
        var policy = WithList("# comment\nscunthorp\nplonk*\n");
        Assert.False(policy.IsClean(text));
        Assert.False(policy.IsClean(new string('-', 900) + " " + text));
        Assert.True(policy.IsClean("Scunthorpe United, 3-0! I a m fine."));
    }

    // Slotrunner's own examples, then what the swearing list could catch by mistake.
    [Theory]
    [InlineData("enby, twink, dyke, queer and proud")]
    [InlineData("Je suis en retard, c'est râpé")]
    [InlineData("Un fagot et un pédalo")]
    [InlineData("um homem negro e um gato preto")]
    [InlineData("raccoon snigger Nigeria Niger spice suspicious Japan Pakistan")]
    [InlineData("therapist grape drape")]
    [InlineData("Heilbronn")]
    [InlineData("pedestrian pédagogue pedal")]
    [InlineData("I a m s p i n n i n g")]
    [InlineData("Score 455 points in 5 seconds")]
    [InlineData("Class assassin on the grass, pass the glass")]
    [InlineData("Moby Dick, peacock, cocktail, cockpit")]
    [InlineData("Bite the shiitake, scrap the constant computer")]
    [InlineData("Monique, un baiser au fond du cul-de-sac")]
    [InlineData("Une salopette, un pissenlit et des saucisses")]
    [InlineData("Con la computadora, pica-pau e piranha")]
    [InlineData("Sussex, Essex, sixty saxophones")]
    public void Leaves_ordinary_text_alone(string text) => Assert.True(TextPolicy.Default.IsClean(text));

    [Theory]
    [InlineData("What the FUCK")]
    [InlineData("sh1t")]
    [InlineData("f.u.c.k")]
    [InlineData("putain de canard")]
    [InlineData("Enculé")]
    [InlineData("que merda, caralho")]
    [InlineData("néonazi")]
    [InlineData("Hitl3r")]
    [InlineData("pédophile")]
    [InlineData("pedófilo")]
    public void Refuses_what_the_default_list_has(string text) => Assert.False(TextPolicy.Default.IsClean(text));

    [Theory]
    [InlineData("free stuff at https://scam.example")]
    [InlineData("scam.com")]
    [InlineData("me@example.org")]
    public void Refuses_addresses(string text) =>
        Assert.Throws<InvalidPackageException>(() => TextPolicy.Default.Check(Packages.Manifest() with { Description = text }));
}
