using GF.Core;
using GF.World.Entities;

namespace MiniCraft;

/// <summary>
/// Habilidades de los enemigos. Tecnología: Shield (escudo de energía propio), Emp (pulso que aturde a quien esté cerca), Summon (invoca drones), Turret (despliega una torreta).
/// Psiónica: Push (empuje telequinético que te lanza lejos), Mind (descarga mental: aturde y aterra), Heal (cura a los enemigos heridos cercanos), Decoy (invoca ilusiones).
/// </summary>
public enum AbilityKind { Shield, Emp, Summon, Turret, Push, Mind, Heal, Decoy }

/// <summary>
/// Una habilidad. Cooldown = segundos hasta poder repetirla; CastTime = lo que tarda en prepararla (quieto y teñido de azul: se puede interrumpir aturdiéndolo).
/// Amount/Seconds: puntos y duración del escudo, o duración del aturdimiento del pulso. Radius: alcance del pulso. Summon: tipo de entidad que invoca o despliega
/// (máximo Max a la vez por invocador).
/// </summary>
public sealed record AbilityDef(AbilityKind Kind, float Cooldown, float CastTime, float Amount = 0f, float Seconds = 0f, float Radius = 0f,
    string? Summon = null, int Max = 1);

/// <summary>Qué habilidades tiene cada tipo de entidad (por nombre del tipo). Se evalúan en orden cuando el enemigo está en combate y ve al jugador.</summary>
public static class AbilityCatalog
{
    private static readonly AbilityDef[] None = Array.Empty<AbilityDef>();

    private static Dictionary<string, AbilityDef[]> ByType = new()
    {
        ["star_wraith"] = new AbilityDef[]
        {
            new(AbilityKind.Heal, 18f, 0.8f, Amount: 6f, Radius: 9f),
            new(AbilityKind.Push, 10f, 0.6f, Amount: 14f, Radius: 6.5f),
        },
        ["urn_wraith"] = new AbilityDef[] { new(AbilityKind.Mind, 14f, 0.7f, Amount: 2.5f, Seconds: 0.6f, Radius: 12f) },
        ["revenant"] = new AbilityDef[] { new(AbilityKind.Decoy, 30f, 0.9f, Summon: "phantom", Max: 2) },
        ["sentinel"] = new AbilityDef[]
        {
            new(AbilityKind.Shield, 30f, 0.6f, Amount: 8f, Seconds: 12f),
            new(AbilityKind.Summon, 35f, 1.0f, Summon: "drone_guard", Max: 2),
        },
        ["robot"] = new AbilityDef[]
        {
            new(AbilityKind.Shield, 30f, 0.6f, Amount: 8f, Seconds: 12f),
            new(AbilityKind.Emp, 12f, 0.9f, Seconds: 0.8f, Radius: 6f),
            new(AbilityKind.Turret, 40f, 1.0f, Summon: "turret", Max: 1),
        },
    };

    /// <summary>Sustituye la tabla (ai.json).</summary>
    public static void Configure(Dictionary<string, AbilityDef[]> table) => ByType = table;

    public static AbilityDef[] For(Entity e) =>
        e.Def != null && ByType.TryGetValue(e.Def.Name, out var list) ? list : None;
}

/// <summary>Las entidades invocadas llevan la etiqueta "tipo:idInvocador:segundo" y desaparecen solas pasado su tiempo de vida.</summary>
public static class SummonRules
{
    private static Dictionary<string, double> Lifetimes = new() { ["turret"] = 45.0, ["drone_guard"] = 60.0, ["phantom"] = 12.0 };

    /// <summary>Segundos de vida por tipo de entidad invocada (ai.json).</summary>
    public static void ConfigureLifetimes(Dictionary<string, double> table) => Lifetimes = table;

    public static string TagFor(string type, long owner, double time) => $"{type}:{owner}:{(int)time}";
    public static bool IsOwnedBy(Entity e, string type, long owner) => e.Tag != null && e.Tag.StartsWith($"{type}:{owner}:", StringComparison.Ordinal);

    public static bool Expired(Entity e, double time)
    {
        if (e.Tag == null) return false;
        var parts = e.Tag.Split(':');
        if (parts.Length != 3 || !int.TryParse(parts[2], out int born)) return false;
        double life = Lifetimes.TryGetValue(parts[0], out double l) ? l : 0.0;
        return life > 0.0 && time - born > life;
    }
}

/// <summary>Tipos de entidad invocables que se registran en código (como la fauna) al abrir el mundo: la torreta desplegable y el fantasma (ilusión psiónica).</summary>
public static class TurretType
{
    public static void Ensure()
    {
        if (!EntityTypes.Registry.TryGetId("turret", out _))
        {
            var proto = new Prototype("torreta", EntityTypes.EnemyProto)
                .Text("species", "Torreta").Float("hp", 18f).Float("max_hp", 18f).Float("damage", 1.5f).Float("aggro", 18f);
            EntityTypes.Registry.Register("turret", new EntityDef("turret", 0.0, 120, 140, 175, 0.7f, 0.7f, proto, 4, null, null, 0));
        }
        if (!EntityTypes.Registry.TryGetId("phantom", out _))
        {
            var proto = new Prototype("fantasma", EntityTypes.EnemyProto)
                .Text("species", "Fantasma").Float("hp", 1f).Float("max_hp", 1f).Float("damage", 0.5f).Float("aggro", 20f);
            EntityTypes.Registry.Register("phantom", new EntityDef("phantom", 3.6, 170, 120, 230, 0.6f, 1.8f, proto, 2, null, null, 0));
        }
    }
}
