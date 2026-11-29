using GF.World.Entities;

namespace MiniCraft;

/// <summary>Forma de un ataque. Ranged (a distancia) se estrena en el parche 42.</summary>
public enum AttackKind { Melee, Cone, Area, Ranged }

/// <summary>
/// Un ataque de enemigo. Windup = segundos de preparación (el enemigo se queda quieto y se tiñe de rojo: da tiempo a esquivar); el daño se aplica al terminar,
/// solo si el jugador sigue dentro de la forma del ataque.
///   Melee  un golpe directo: alcanza hasta Range.
///   Cone   un barrido hacia donde miraba al empezar a prepararlo: alcanza hasta Range dentro de un arco de Arc grados (se esquiva rodeándolo).
///   Ranged dispara Burst proyectiles (Shot) con dispersión Spread desde hasta Range, y retrocede si el jugador se acerca a menos de KeepDistance.
///   Area   un impacto en el suelo: empieza a prepararse a Range y alcanza a todo lo que esté a menos de Radius a ras de suelo (se esquiva saltando o alejándose).
/// Effect (opcional): un efecto de estado que se aplica al jugador cuando el ataque le da (EffectAmount durante EffectSeconds).
/// DamageMult multiplica el daño (daño base + ataque equipado); CooldownMult, la recarga ("attack_cooldown"); Knockback empuja al jugador (bloques/s).
/// </summary>
public sealed record AttackDef(AttackKind Kind, float Range, float Arc, float Radius, float Windup, float DamageMult, float CooldownMult, float Knockback = 0f,
    ProjectileType Shot = ProjectileType.None, int Burst = 1, float Spread = 0.03f, float KeepDistance = 0f,
    StatusKind? Effect = null, float EffectAmount = 0f, float EffectSeconds = 0f);

/// <summary>Qué ataque usa cada tipo de entidad (por nombre del tipo). Los no listados golpean cuerpo a cuerpo, sin preparación.</summary>
public static class AttackCatalog
{
    public static readonly AttackDef Default = new(AttackKind.Melee, 1.2f, 0f, 0f, 0f, 1f, 1f);

    private static Dictionary<string, AttackDef> ByType = new()
    {
        ["bandit"] = new(AttackKind.Melee, 1.3f, 0f, 0f, 0.25f, 1f, 1f),
        ["raider"] = new(AttackKind.Ranged, 10f, 0f, 0f, 0.45f, 0.5f, 2.2f, Shot: ProjectileType.Bullet, Burst: 3, Spread: 0.12f, KeepDistance: 3.5f),   // escopeta
        ["sentinel"] = new(AttackKind.Melee, 1.4f, 0f, 0f, 0.3f, 1f, 1f),
        ["mutant"] = new(AttackKind.Ranged, 11f, 0f, 0f, 0.55f, 1f, 2f, Shot: ProjectileType.Acid, KeepDistance: 3f, Effect: StatusKind.Poison, EffectAmount: 0.8f, EffectSeconds: 6f),   // escupe ácido en arco
        ["drone_guard"] = new(AttackKind.Ranged, 14f, 0f, 0f, 0.35f, 0.8f, 1.6f, Shot: ProjectileType.Plasma, KeepDistance: 5f, Effect: StatusKind.Slow, EffectAmount: 0.55f, EffectSeconds: 2f),   // pulso que ralentiza
        ["star_wraith"] = new(AttackKind.Ranged, 13f, 0f, 0f, 0.6f, 0.9f, 1.8f, Shot: ProjectileType.Plasma, Spread: 0.02f, KeepDistance: 4f, Effect: StatusKind.Terror, EffectAmount: 1f, EffectSeconds: 3f),   // descarga psiónica
        ["temple_guardian"] = new(AttackKind.Cone, 2.8f, 110f, 0f, 0.5f, 1f, 1.2f),
        ["royal_guard"] = new(AttackKind.Cone, 2.8f, 110f, 0f, 0.5f, 1f, 1.2f),
        ["robot"] = new(AttackKind.Cone, 2.6f, 140f, 0f, 0.4f, 1.1f, 1f),
        ["ogre"] = new(AttackKind.Area, 2.8f, 0f, 3.2f, 0.9f, 1.4f, 1.6f, 12f, Effect: StatusKind.Stun, EffectAmount: 1f, EffectSeconds: 0.8f),
        ["turret"] = new(AttackKind.Ranged, 16f, 0f, 0f, 0.3f, 0.8f, 0.9f, Shot: ProjectileType.Bullet, Spread: 0.04f),
        ["golem"] = new(AttackKind.Area, 3.2f, 0f, 3.8f, 1.1f, 1.3f, 1.8f, 14f, Effect: StatusKind.Stun, EffectAmount: 1f, EffectSeconds: 1f),
    };

    /// <summary>Sustituye la tabla (ai.json).</summary>
    public static void Configure(Dictionary<string, AttackDef> table) => ByType = table;

    public static AttackDef For(Entity e) =>
        e.Def != null && ByType.TryGetValue(e.Def.Name, out var def) ? def : Default;
}
