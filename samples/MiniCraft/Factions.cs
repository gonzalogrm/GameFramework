using GF.World.Entities;

namespace MiniCraft;

/// <summary>
/// Facciones de los enemigos (por tipo). Los de una misma facción se pasan la voz: el grito de alerta y la petición de ayuda solo los atiende su facción
/// (los ruidos sin facción, como un golpe o una explosión, los oye todo el mundo). 0 = sin facción.
/// </summary>
public static class Factions
{
    public static int Of(Entity e) => e.Def?.Name switch
    {
        "zombie" or "revenant" or "urn_wraith" or "star_wraith" or "phantom" => 1,
        "bandit" or "raider" => 2,
        "sentinel" or "robot" or "drone_guard" or "turret" => 3,
        "mutant" => 4,
        "temple_guardian" or "royal_guard" or "golem" => 5,
        "ogre" => 6,
        _ => 0,
    };

    public static string Name(int faction) => faction switch
    {
        1 => "no muertos",
        2 => "saqueadores",
        3 => "maquinas",
        4 => "mutantes",
        5 => "guardianes",
        6 => "ogros",
        _ => "ninguna",
    };
}
