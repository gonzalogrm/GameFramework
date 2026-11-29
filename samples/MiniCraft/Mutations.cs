using GF.Core;
using GF.World.Entities;

namespace MiniCraft;

/// <summary>Mutaciones de los enemigos (retrofuturismo: radiación, bioingeniería abandonada). Regen: se cura solo. Thorns: espinas óseas que devuelven daño. Leap: salta sobre ti. Venom: sus golpes envenenan. Acid: su sangre quema a quien lo golpea.</summary>
[Flags]
public enum Mutation { None = 0, Regen = 1, Thorns = 2, Leap = 4, Venom = 8, Acid = 16 }

/// <summary>
/// Qué mutaciones tiene una entidad. Salen de un hash de su id y su tipo (determinista: no se guardan y no cambian al recargar). Los tipos "always" (ai.json) tienen siempre
/// dos; los tipos "maybe", una con probabilidad "chance". Se tiñen un poco de verde.
/// </summary>
public static class Mutations
{
    private static readonly Mutation[] All = { Mutation.Regen, Mutation.Thorns, Mutation.Leap, Mutation.Venom, Mutation.Acid };
    private static HashSet<string> _always = new() { "mutant" };
    private static HashSet<string> _maybe = new() { "zombie", "bandit", "revenant", "raider", "ogre" };
    private static double _chance = 0.12;

    public static void Configure(IEnumerable<string> always, IEnumerable<string> maybe, double chance)
    {
        _always = new HashSet<string>(always);
        _maybe = new HashSet<string>(maybe);
        _chance = Math.Clamp(chance, 0.0, 1.0);
    }

    public static Mutation Of(Entity e)
    {
        string? name = e.Def?.Name;
        if (name == null) return Mutation.None;
        bool two = _always.Contains(name);
        if (!two && !_maybe.Contains(name)) return Mutation.None;

        ulong h = Hashing.Mix(((ulong)e.Id * 0x9E3779B97F4A7C15UL) ^ 0x4D75UL);
        if (!two && h % 10000UL >= (ulong)(_chance * 10000.0)) return Mutation.None;

        int first = (int)((h >> 8) % 5UL);
        var result = All[first];
        if (two) result |= All[(first + 1 + (int)((h >> 16) % 4UL)) % 5];   // una segunda, distinta
        return result;
    }

    public static bool Has(Entity e, Mutation m) => (Of(e) & m) != 0;

    public static string Describe(Mutation m)
    {
        var parts = new List<string>();
        if ((m & Mutation.Regen) != 0) parts.Add("regeneracion");
        if ((m & Mutation.Thorns) != 0) parts.Add("espinas");
        if ((m & Mutation.Leap) != 0) parts.Add("salto");
        if ((m & Mutation.Venom) != 0) parts.Add("veneno");
        if ((m & Mutation.Acid) != 0) parts.Add("sangre acida");
        return string.Join(", ", parts);
    }
}
