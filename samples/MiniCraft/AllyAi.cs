using GF.Core;
using GF.World;
using GF.World.Entities;
using GF.World.Events;
using GF.World.Map;

namespace MiniCraft;

/// <summary>
/// Compañeros del jugador: criaturas pacíficas con la etiqueta "ally" (un perro al que se le habla con T). Se guarda con la entidad.
///   Follow  siguen al jugador (más deprisa cuanto más lejos queden); si el jugador se va tan lejos que su chunk se descarga, NpcSystem les da como destino
///           su posición y lo alcanzan en la simulación aproximada.
///   Idle / Wander  junto al jugador esperan y dan pequeños paseos a su alrededor.
///   Chase / Attack  atacan al enemigo más cercano que amenace al jugador (sin alejarse mucho de él).
/// Coordenadas LOCALES al jugador.
/// </summary>
internal sealed class AllyAi
{
    public const string Tag = "ally";
    private const double MaxSpeed = 10.0;
    private const float AllyDamage = 2.5f;

    private readonly EntityStore _store;
    private readonly WorldScale _scale;
    private readonly Random _rng = new(5511);
    private readonly List<Entity> _scratch = new();

    public AllyAi(EntityStore store, WorldScale scale)
    {
        _store = store; _scale = scale;
    }

    public static bool IsAlly(Entity e) =>
        e.Tag == Tag && e.Prototype is { } p && p.Is(EntityTypes.Creature) && !p.Is(EntityTypes.EnemyProto);

    private float Rnd(float lo, float hi) => lo + _rng.NextSingle() * (hi - lo);

    private void Move(Entity e, double dx, double dz, double factor, out float wishX, out float wishZ)
    {
        double len = Math.Max(0.01, Math.Sqrt(dx * dx + dz * dz));
        double speed = Math.Min(e.Speed * factor * StatusEffects.SpeedFactor(e), MaxSpeed);
        wishX = (float)(dx / len * speed);
        wishZ = (float)(dz / len * speed);
    }

    public bool Think(Entity e, NpcSystem.NpcState st, Vec3d local, Vec3d player, EventHub hub, float dt, out float wishX, out float wishZ)
    {
        wishX = wishZ = 0f;
        if (!IsAlly(e)) return false;
        var m = st.Mind;
        if (!m.Ready) { m.Ready = true; m.State = AiState.Follow; m.Tick = 0f; }
        m.StateTime += dt;
        m.HopTimer -= dt;   // enfriamiento del mordisco

        double pdx = player.X - local.X, pdz = player.Z - local.Z, pdist = Math.Sqrt(pdx * pdx + pdz * pdz);

        if ((m.Tick -= dt) <= 0f) { m.Tick = 0.4f; FindFoe(e, m, local, player); }
        var foe = m.TargetEntity;
        if (foe != null && (!_store.Contains(foe) || foe.Tier != SimulationTier.Active || foe.GetFloat("hp") <= 0f)) { m.TargetEntity = null; foe = null; }

        if (foe != null)
        {
            double fx = _scale.DeltaX(e.Position.X, foe.Position.X), fz = foe.Position.Z - e.Position.Z, fd = Math.Sqrt(fx * fx + fz * fz);
            if (pdist > 25.0 || fd > 20.0) m.TargetEntity = null;   // no se aleja demasiado del jugador persiguiendo
            else if (fd <= 1.4)
            {
                m.State = AiState.Attack;
                if (m.HopTimer <= 0f)
                {
                    m.HopTimer = 1.0f;
                    hub.Send(foe, new GameEvent(GameEvents.Melee, e, AllyDamage));
                }
                return true;
            }
            else
            {
                m.State = AiState.Chase;
                Move(e, fx, fz, 1.3, out wishX, out wishZ);
                return true;
            }
        }

        if (pdist > 6.0)
        {
            m.State = AiState.Follow;
            Move(e, pdx, pdz, pdist > 20.0 ? 1.8 : pdist > 10.0 ? 1.3 : 0.9, out wishX, out wishZ);
            return true;
        }

        // Junto al jugador: espera y da pequeños paseos a su alrededor.
        if (m.State != AiState.Wander && m.State != AiState.Idle) { m.State = AiState.Idle; m.Timer = Rnd(2f, 5f); m.StateTime = 0f; }
        m.Timer -= dt;
        if (m.State == AiState.Idle && m.Timer <= 0f)
        {
            double ang = _rng.NextDouble() * Math.PI * 2, r = 1.5 + _rng.NextDouble() * 2.5;
            m.Goal = new Vec3d(player.X + Math.Cos(ang) * r, player.Y, player.Z + Math.Sin(ang) * r);
            m.State = AiState.Wander;
            m.StateTime = 0f;
        }
        if (m.State == AiState.Wander)
        {
            double gx = m.Goal.X - local.X, gz = m.Goal.Z - local.Z;
            if (gx * gx + gz * gz < 1.0 || m.StateTime > 6f) { m.State = AiState.Idle; m.Timer = Rnd(3f, 8f); }
            else Move(e, gx, gz, 0.6, out wishX, out wishZ);
        }
        return true;
    }

    /// <summary>El enemigo más cercano (con vida) que esté cerca del jugador.</summary>
    private void FindFoe(Entity e, AiMind m, Vec3d local, Vec3d player)
    {
        _scratch.Clear();
        _store.QueryRadius(e.Position, 14.0, _scratch);
        Entity? best = null;
        double bestD = double.MaxValue;
        foreach (var t in _scratch)
        {
            if (t.Tier != SimulationTier.Active || t.Prototype?.Is(EntityTypes.EnemyProto) != true || t.GetFloat("hp") <= 0f) continue;
            double dx = _scale.DeltaX(e.Position.X, t.Position.X), dz = t.Position.Z - e.Position.Z;
            double d = Math.Sqrt(dx * dx + dz * dz);
            double px = local.X + dx - player.X, pz = local.Z + dz - player.Z;
            if (px * px + pz * pz > 18.0 * 18.0 || d >= bestD) continue;   // lejos del jugador: no es asunto suyo
            best = t; bestD = d;
        }
        _scratch.Clear();
        m.TargetEntity = best;
    }
}
