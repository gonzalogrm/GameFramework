using GF.Core;
using GF.World;
using GF.World.Entities;
using GF.World.Map;
using GF.World.Voxel;

namespace MiniCraft;

/// <summary>
/// Caza de los depredadores de la fauna (tipos "fauna_*" con el prototipo enemigo). El golpe al jugador lo sigue gestionando EnemyAi; aquí, cuando el jugador no
/// está a su alcance, el depredador CAZA a los herbívoros salvajes:
///   hambre (propiedad "hunger" sube con el tiempo) >= 0,5  ->  busca presa con línea de visión (28 bloques)
///   Stalk (acecha despacio) -> Chase (se lanza al estar a 9 bloques o si la presa lo nota) -> Attack (muerde) -> Rest (come) y la hambre vuelve a 0.
/// Si la presa escapa (12 s de persecución o muy lejos), desiste y espera 25 s. Con las demás cosas no manda: el paseo lo lleva NpcSystem.
/// </summary>
internal sealed class PredatorAi
{
    private const double MaxSpeed = 10.0;

    private readonly EntityStore _store;
    private readonly World<ushort> _world;
    private readonly BlockTable _table;
    private readonly WorldScale _scale;
    private readonly Random _rng = new(7731);
    private readonly List<Entity> _scratch = new();

    public PredatorAi(EntityStore store, World<ushort> world, WorldScale scale)
    {
        _store = store; _world = world; _scale = scale;
        _table = Blocks.Registry.GetTable();
    }

    public static bool Applies(Entity e) =>
        e.Speed > 0.1 && e.Def != null && e.Def.Name.StartsWith("fauna_", StringComparison.Ordinal) &&
        e.Prototype?.Is(EntityTypes.EnemyProto) == true;

    private static bool IsPrey(Entity t) =>
        t.Tier == SimulationTier.Active && t.Def != null && t.Def.Name.StartsWith("fauna_", StringComparison.Ordinal) &&
        t.Prototype?.Is(EntityTypes.EnemyProto) != true && t.GetFloat("hp") > 0f;

    private float Rnd(float lo, float hi) => lo + _rng.NextSingle() * (hi - lo);

    private static void Go(AiMind m, AiState state, float timer)
    {
        m.State = state;
        m.Timer = timer;
        m.StateTime = 0f;
        if (state != AiState.Stalk && state != AiState.Chase && state != AiState.Attack) m.TargetEntity = null;
    }

    public bool Think(Entity e, NpcSystem.NpcState st, Vec3d local, Vec3d player, float dt, out float wishX, out float wishZ)
    {
        wishX = wishZ = 0f;
        if (!Applies(e)) return false;
        var m = st.Mind;
        if (!m.Ready) { m.Ready = true; Go(m, AiState.Idle, 0f); m.Tick = Rnd(0f, 0.5f); }

        m.StateTime += dt;
        m.Timer -= dt;
        m.SocialCooldown -= dt;   // enfriamiento de caza
        m.HopTimer -= dt;         // enfriamiento del mordisco

        if ((m.FearTick += dt) >= 1f)   // la hambre sube sola
        {
            m.FearTick = 0f;
            e.Set("hunger", MathF.Min(1.5f, e.GetFloat("hunger") + 1f / 240f));
        }

        switch (m.State)
        {
            case AiState.Rest:   // comiendo
                if (m.Timer <= 0f) Go(m, AiState.Idle, 0f);
                return true;

            case AiState.Stalk:
            case AiState.Chase:
            case AiState.Attack:
                return Hunt(e, m, local, out wishX, out wishZ);

            default:
                if ((m.Tick -= dt) <= 0f)
                {
                    m.Tick = 0.5f;
                    if (m.SocialCooldown <= 0f && e.GetFloat("hunger") >= 0.5f) FindPrey(e, m, local);
                }
                return false;   // sin presa: el paseo normal
        }
    }

    private void FindPrey(Entity e, AiMind m, Vec3d local)
    {
        _scratch.Clear();
        _store.QueryRadius(e.Position, 28.0, _scratch);
        Entity? best = null;
        double bestD = double.MaxValue;
        double eye = (e.Def?.Height ?? 1.0) * 0.9;
        foreach (var t in _scratch)
        {
            if (ReferenceEquals(t, e) || !IsPrey(t)) continue;
            double dx = _scale.DeltaX(e.Position.X, t.Position.X), dz = t.Position.Z - e.Position.Z, dy = t.Position.Y - e.Position.Y;
            double d = Math.Sqrt(dx * dx + dz * dz);
            if (d >= bestD || Math.Abs(dy) > 6.0) continue;
            var from = new Vec3d(local.X, local.Y + eye, local.Z);
            var to = new Vec3d(local.X + dx, t.Position.Y + (t.Def?.Height ?? 1.0) * 0.9, local.Z + dz);
            if (!AiNoise.CanSee(_world, _table, from, to)) continue;
            best = t; bestD = d;
        }
        _scratch.Clear();
        if (best == null) { m.SocialCooldown = 4f; return; }   // sin presa a la vista: lo vuelve a intentar pronto
        m.TargetEntity = best;
        Go(m, AiState.Stalk, 0f);
        m.TargetEntity = best;
    }

    private bool Hunt(Entity e, AiMind m, Vec3d local, out float wishX, out float wishZ)
    {
        wishX = wishZ = 0f;
        var prey = m.TargetEntity;
        if (prey == null || !_store.Contains(prey) || !IsPrey(prey)) { GiveUp(m, 8f); return false; }

        double dx = _scale.DeltaX(e.Position.X, prey.Position.X), dz = prey.Position.Z - e.Position.Z;
        double dist = Math.Sqrt(dx * dx + dz * dz);
        double factor = 0.0;

        switch (m.State)
        {
            case AiState.Stalk:
                if (dist > 35.0 || m.StateTime > 25f) { GiveUp(m, 15f); return false; }
                if (dist <= 9.0 || (prey.Data as NpcSystem.NpcState)?.Mind.State == AiState.Flee) { Go(m, AiState.Chase, 0f); m.TargetEntity = prey; break; }
                factor = 0.5;
                break;

            case AiState.Chase:
                if (dist > 32.0 || m.StateTime > 12f) { GiveUp(m, 25f); return false; }
                if (dist <= 1.5) { Go(m, AiState.Attack, 0f); m.TargetEntity = prey; break; }
                factor = 1.4;
                break;

            case AiState.Attack:
                if (dist > 2.3) { Go(m, AiState.Chase, 0f); m.TargetEntity = prey; break; }
                if (m.HopTimer <= 0f)
                {
                    m.HopTimer = 1.0f;
                    float hp = prey.GetFloat("hp") - MathF.Max(1f, e.GetFloat("damage"));
                    if (hp <= 0f)
                    {
                        _store.Remove(prey);   // la presa cae sin avisos en pantalla
                        e.Set("hunger", 0f);
                        Go(m, AiState.Rest, Rnd(10f, 18f));
                        return true;
                    }
                    prey.Set("hp", hp);
                }
                break;
        }

        if (factor > 0.0 && dist > 0.01)
        {
            double speed = Math.Min(e.Speed * factor * StatusEffects.SpeedFactor(e), MaxSpeed);
            wishX = (float)(dx / dist * speed);
            wishZ = (float)(dz / dist * speed);
        }
        return true;
    }

    private static void GiveUp(AiMind m, float cooldown)
    {
        Go(m, AiState.Idle, 0f);
        m.SocialCooldown = cooldown;
    }
}
