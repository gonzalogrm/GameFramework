using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xna.Framework;

namespace MiniCraft;

/// <summary>
/// Carga ai.json (junto al ejecutable): los ataques y habilidades de cada tipo de enemigo, las facciones, las mutaciones, los proyectiles y la duración de lo invocado.
/// Cada sección es opcional: la que falta se queda con los valores por defecto del código. Un archivo ausente o inválido no impide arrancar: se avisa y se usan los defectos.
/// Los nombres de tipo son los de entitytypes.json. Admite comentarios // y comas finales; los enumerados van en texto (kind: "area", shot: "plasma", effect: "stun"...).
/// </summary>
public static class AiData
{
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "ai.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    internal sealed class AiFile
    {
        public Dictionary<string, AttackSpec>? Attacks { get; set; }
        public Dictionary<string, List<AbilitySpec>>? Abilities { get; set; }
        public List<FactionSpec>? Factions { get; set; }
        public MutationSpec? Mutations { get; set; }
        public Dictionary<string, ProjectileSpec>? Projectiles { get; set; }
        public Dictionary<string, double>? Lifetimes { get; set; }
    }

    internal sealed class AttackSpec
    {
        public AttackKind Kind { get; set; } = AttackKind.Melee;
        public float Range { get; set; } = 1.2f;
        public float Arc { get; set; }
        public float Radius { get; set; }
        public float Windup { get; set; }
        public float DamageMult { get; set; } = 1f;
        public float CooldownMult { get; set; } = 1f;
        public float Knockback { get; set; }
        public ProjectileType Shot { get; set; } = ProjectileType.None;
        public int Burst { get; set; } = 1;
        public float Spread { get; set; } = 0.03f;
        public float KeepDistance { get; set; }
        public StatusKind? Effect { get; set; }
        public float EffectAmount { get; set; }
        public float EffectSeconds { get; set; }
    }

    internal sealed class AbilitySpec
    {
        public AbilityKind Kind { get; set; }
        public float Cooldown { get; set; } = 20f;
        public float CastTime { get; set; } = 0.6f;
        public float Amount { get; set; }
        public float Seconds { get; set; }
        public float Radius { get; set; }
        public string? Summon { get; set; }
        public int Max { get; set; } = 1;
    }

    internal sealed class FactionSpec
    {
        public string Title { get; set; } = "";
        public string[] Types { get; set; } = Array.Empty<string>();
    }

    internal sealed class MutationSpec
    {
        public string[] Always { get; set; } = Array.Empty<string>();
        public string[] Maybe { get; set; } = Array.Empty<string>();
        public double Chance { get; set; } = 0.12;
    }

    internal sealed class ProjectileSpec
    {
        public float Speed { get; set; } = 30f;
        public float Gravity { get; set; }
        public float Size { get; set; } = 0.15f;
        public int[]? Color { get; set; }
        public float Life { get; set; } = 2f;
    }

    /// <returns>Avisos de la carga (vacío si todo fue bien).</returns>
    public static List<string> Load(string path)
    {
        var messages = new List<string>();
        if (!File.Exists(path))
        {
            messages.Add($"Falta {path}: se usan los valores por defecto del codigo");
            return messages;
        }

        AiFile? file;
        try { file = JsonSerializer.Deserialize<AiFile>(File.ReadAllText(path), Options); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            messages.Add("ai.json no es valido (" + e.Message + "); se usan los valores por defecto");
            return messages;
        }
        if (file == null) return messages;

        if (file.Attacks is { Count: > 0 } attacks)
        {
            var table = new Dictionary<string, AttackDef>();
            foreach (var (type, a) in attacks)
            {
                if (a.Kind == AttackKind.Ranged && a.Shot == ProjectileType.None) messages.Add($"ataque '{type}': es a distancia pero no tiene 'shot'");
                table[type] = new AttackDef(a.Kind, a.Range, a.Arc, a.Radius, Math.Max(0f, a.Windup), a.DamageMult, a.CooldownMult, a.Knockback,
                    a.Shot, Math.Max(1, a.Burst), a.Spread, a.KeepDistance, a.Effect, a.EffectAmount, a.EffectSeconds);
            }
            AttackCatalog.Configure(table);
        }

        if (file.Abilities is { Count: > 0 } abilities)
        {
            var table = new Dictionary<string, AbilityDef[]>();
            foreach (var (type, list) in abilities)
            {
                var defs = new List<AbilityDef>();
                foreach (var a in list)
                {
                    if (a.Kind is AbilityKind.Summon or AbilityKind.Turret or AbilityKind.Decoy && string.IsNullOrEmpty(a.Summon))
                    {
                        messages.Add($"habilidad '{a.Kind}' de '{type}': falta 'summon' (el tipo que invoca); se ignora");
                        continue;
                    }
                    defs.Add(new AbilityDef(a.Kind, a.Cooldown, a.CastTime, a.Amount, a.Seconds, a.Radius, a.Summon, Math.Max(1, a.Max)));
                }
                table[type] = defs.ToArray();
            }
            AbilityCatalog.Configure(table);
        }

        if (file.Factions is { Count: > 0 } factions)
            Factions.Configure(factions.Select(f => (f.Title, f.Types)));

        if (file.Mutations is { } m)
            Mutations.Configure(m.Always, m.Maybe, m.Chance);

        if (file.Projectiles is { Count: > 0 } projectiles)
        {
            var table = new Dictionary<ProjectileType, ProjectileDef>();
            foreach (var (name, p) in projectiles)
            {
                if (!Enum.TryParse<ProjectileType>(name, true, out var type) || type == ProjectileType.None) { messages.Add($"proyectil '{name}': tipo desconocido; se ignora"); continue; }
                var color = p.Color is { Length: >= 3 } c ? new Color(c[0], c[1], c[2]) : Color.White;
                table[type] = new ProjectileDef(name, p.Speed, p.Gravity, p.Size, color, p.Life);
            }
            ProjectileDefs.Configure(table);
        }

        if (file.Lifetimes is { Count: > 0 } lifetimes) SummonRules.ConfigureLifetimes(lifetimes);
        return messages;
    }
}
