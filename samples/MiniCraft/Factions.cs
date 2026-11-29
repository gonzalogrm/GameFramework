using GF.World.Entities;

namespace MiniCraft;

/// <summary>
/// Facciones de los enemigos (por tipo; se definen en ai.json). Los de una misma facción se pasan la voz: el grito de alerta y la petición de ayuda solo los atiende su facción
/// (los ruidos sin facción, como un golpe o una explosión, los oye todo el mundo). 0 = sin facción.
/// </summary>
public static class Factions
{
    private static Dictionary<string, int> _byType = new();
    private static Dictionary<int, string> _titles = new();

    static Factions() => Configure(new[]
    {
        ("no muertos", new[] { "zombie", "revenant", "urn_wraith", "star_wraith", "phantom" }),
        ("saqueadores", new[] { "bandit", "raider" }),
        ("maquinas", new[] { "sentinel", "robot", "drone_guard", "turret" }),
        ("mutantes", new[] { "mutant" }),
        ("guardianes", new[] { "temple_guardian", "royal_guard", "golem" }),
        ("ogros", new[] { "ogre" }),
    });

    /// <summary>Sustituye las facciones: la número 1 es la primera de la lista, etc.</summary>
    public static void Configure(IEnumerable<(string Title, string[] Types)> factions)
    {
        var byType = new Dictionary<string, int>();
        var titles = new Dictionary<int, string>();
        int id = 0;
        foreach (var (title, types) in factions)
        {
            id++;
            titles[id] = title;
            foreach (var type in types) byType[type] = id;
        }
        _byType = byType;
        _titles = titles;
    }

    public static int Of(Entity e) => e.Def != null && _byType.TryGetValue(e.Def.Name, out int f) ? f : 0;

    public static string Name(int faction) => _titles.TryGetValue(faction, out var t) ? t : "ninguna";
}
