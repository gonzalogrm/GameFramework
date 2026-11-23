using GF.Core;
using GF.World;
using GF.World.Entities;
using GF.World.Events;
using GF.World.Map;
using GF.World.Voxel;

namespace MiniCraft;

/// <summary>
/// Cerebro de los enemigos (entidades con el componente "chase_player"). Máquina de estados:
///   Patrol   paseando (lo mueve NpcSystem). Si VE al jugador (alcance "aggro", niebla y línea de visión) se pone en Alerta; si lo tiene muy cerca, persigue ya.
///            Si OYE un ruido (AiNoise) va a investigarlo; si le hacen daño, se vuelve contra el jugador.
///   Alert    se queda quieto un instante (tiempo de reacción) y da un grito (ruido que oyen enemigos y criaturas cercanos).
///   Chase    persigue con A* (se replanifica cada ~1 s). Si pierde de vista al jugador 3 s, va a su última posición conocida.
///   Attack   a su alcance golpea cada "attack_cooldown" s (daño base + ataque de lo equipado).
///   Search   va al último sitio donde lo vio o al ruido, mira alrededor 4-7 s y vuelve a patrullar (30 s como máximo).
///   Retreat  moral: con menos del 25 % de vida, los que no son valientes huyen 8-12 s y no se retiran otra vez en 30 s.
/// Los depredadores de la fauna (PredatorAi) conservan la lógica anterior. Coordenadas LOCALES al jugador.
/// </summary>
internal sealed class EnemyAi
{
    private const int PathsPerFrame = 2;
    private const double MaxSpeed = 10.0;

    /// <summary>Multiplicador del alcance de visión entre dos puntos (ojos del enemigo, ojos del jugador). null = sin niebla. Lo asigna PlayScene (FogSystem.Sight).</summary>
    public static Func<Vec3d, Vec3d, float>? Visibility { get; set; }

    private readonly World<ushort> _world;
    private readonly BlockTable _table;
    private readonly WorldScale _scale;
    private readonly Random _rng = new(1234);
    private int _budget = PathsPerFrame;

    public EnemyAi(World<ushort> world, WorldScale scale)
    {
        _world = world; _scale = scale;
        _table = Blocks.Registry.GetTable();
    }

    public void BeginFrame() => _budget = PathsPerFrame;

    private float Rnd(float lo, float hi) => lo + _rng.NextSingle() * (hi - lo);

    private static void Go(AiMind m, NpcSystem.NpcState st, AiState state, float timer)
    {
        m.State = state;
        m.Timer = timer;
        m.StateTime = 0f;
        m.Arrived = false;
        m.HasGoal = false;
        st.Path = null;
    }

    private static void Init(Entity e, AiMind m)
    {
        m.Ready = true;
        m.State = AiState.Patrol;
        m.Courage = Hashing.Unit(Hashing.Mix(((ulong)e.Id * 0x9E3779B97F4A7C15UL) ^ 3UL));
        m.LastHp = -1f;
        m.NoiseSeq = AiNoise.Sequence;
    }

    /// <returns>true si el enemigo está comprometido (alerta, persiguiendo, atacando, buscando o retirándose): entonces manda wishX/wishZ, no el paseo.</returns>
    public bool Think(Entity e, NpcSystem.NpcState st, Vec3d local, Vec3d player, PlayerState target, EventHub hub, float dt,
        out float wishX, out float wishZ)
    {
        wishX = wishZ = 0f;
        if (e.Prototype is not { } proto || !proto.HasComponent("chase_player")) return false;
        st.AttackCooldown -= dt;
        if (PredatorAi.Applies(e)) return Legacy(e, st, local, player, target, hub, out wishX, out wishZ, dt);

        var m = st.Mind;
        if (!m.Ready) Init(e, m);
        m.StateTime += dt;
        m.Timer -= dt;
        m.SocialCooldown -= dt;   // enfriamiento de la retirada

        double dx = player.X - local.X, dz = player.Z - local.Z, dy = player.Y - local.Y;
        double dist = Math.Sqrt(dx * dx + dz * dz);
        bool alive = target.Hp > 0f;
        float hp = e.GetFloat("hp"), maxHp = MathF.Max(1f, e.GetFloat("max_hp"));
        bool hurt = m.LastHp >= 0f && hp < m.LastHp - 0.001f;
        m.LastHp = hp;

        // Percepción: alcance (reducido por la niebla) y línea de visión (cada 0,2 s).
        double aggro = e.GetFloat("aggro");
        if (dist <= aggro && dist > 1.2 && Visibility is { } sight)
            aggro *= sight(local + new Vec3d(0, 1.4, 0), player + new Vec3d(0, 1.4, 0));
        bool inRange = alive && dist <= aggro && Math.Abs(dy) <= 10.0;
        if ((m.Tick -= dt) <= 0f)
        {
            m.Tick = 0.2f;
            m.SeesPlayer = inRange && (dist < 3.0 || AiNoise.CanSee(_world, _table,
                local + new Vec3d(0, (e.Def?.Height ?? 1.8) * 0.9, 0), player + new Vec3d(0, 1.5, 0)));
        }
        if (!inRange) m.SeesPlayer = false;
        if (m.SeesPlayer) { m.HasLastSeen = true; m.LastSeenPos = player; m.SinceSeen = 0f; }
        else m.SinceSeen += dt;

        bool heard = Listen(e, m, local);

        if (!alive)
        {
            if (m.State != AiState.Patrol) Go(m, st, AiState.Patrol, 0f);
            return false;
        }

        // ---- Transiciones
        bool brave = m.Courage >= 0.7f || (e.HasProperty("leader") && e.GetBool("leader"));
        bool fighting = m.State == AiState.Chase || m.State == AiState.Attack;
        if (fighting && !brave && hp / maxHp < 0.25f && m.SocialCooldown <= 0f)
            Go(m, st, AiState.Retreat, Rnd(8f, 12f));
        else if (hurt && m.State != AiState.Chase && m.State != AiState.Attack && m.State != AiState.Retreat)
        {
            m.HasLastSeen = true; m.LastSeenPos = player; m.SinceSeen = 0f;   // le han hecho daño: se vuelve contra el jugador
            Go(m, st, AiState.Chase, 0f);
        }
        else switch (m.State)
        {
            case AiState.Alert:
                if (m.Timer <= 0f)
                {
                    if (m.SeesPlayer) Go(m, st, AiState.Chase, 0f);
                    else StartSearch(m, st, m.LastSeenPos);
                }
                break;

            case AiState.Chase:
            case AiState.Attack:
                if (m.SinceSeen > 3f) StartSearch(m, st, m.LastSeenPos);
                else if (dist <= 1.2 && Math.Abs(dy) < 1.8) { if (m.State != AiState.Attack) Go(m, st, AiState.Attack, 0f); }
                else if (m.State == AiState.Attack && (dist > 1.8 || Math.Abs(dy) >= 2.5)) Go(m, st, AiState.Chase, 0f);
                break;

            case AiState.Search:
                if (m.SeesPlayer) Go(m, st, AiState.Chase, 0f);
                else if (heard) { m.Goal = m.HeardPos; m.HasGoal = true; m.Arrived = false; st.Path = null; }
                else if ((m.Arrived && m.Timer <= 0f) || m.StateTime > 30f) Go(m, st, AiState.Patrol, 0f);
                break;

            case AiState.Retreat:
                if (m.Timer <= 0f || dist > 28.0) { Go(m, st, AiState.Patrol, 0f); m.SocialCooldown = 30f; }
                break;

            default:   // Patrol
                if (m.State != AiState.Patrol) Go(m, st, AiState.Patrol, 0f);
                if (m.SeesPlayer)
                {
                    if (dist < 6.0) Go(m, st, AiState.Chase, 0f);
                    else { Go(m, st, AiState.Alert, 0.7f); AiNoise.Emit(e.Position, 12f, e.Id); }   // grito
                }
                else if (heard) StartSearch(m, st, m.HeardPos);
                break;
        }

        // ---- Acciones
        switch (m.State)
        {
            case AiState.Alert:
                return true;

            case AiState.Attack:
                if (st.AttackCooldown <= 0f)
                {
                    st.AttackCooldown = e.GetFloat("attack_cooldown");
                    // Golpe base + el ataque de TODO lo que lleva equipado: un enemigo de tres brazos con tres armas hace el daño de las tres.
                    hub.Send(target, new GameEvent(GameEvents.Melee, e, e.GetFloat("damage") + Combat.Attack(e)));
                }
                return true;

            case AiState.Chase:
                Follow(e, st, local, m.SeesPlayer ? player : m.LastSeenPos, dt, 1.0, out wishX, out wishZ);
                return true;

            case AiState.Search:
            {
                if (!m.HasGoal) { Go(m, st, AiState.Patrol, 0f); return false; }
                double gx = m.Goal.X - local.X, gz = m.Goal.Z - local.Z;
                if (!m.Arrived && gx * gx + gz * gz < 4.0) { m.Arrived = true; m.Timer = Rnd(4f, 7f); }   // llega y mira alrededor
                if (!m.Arrived) Follow(e, st, local, m.Goal, dt, 0.8, out wishX, out wishZ);
                return true;
            }

            case AiState.Retreat:
            {
                double len = Math.Max(0.01, dist);
                double speed = Math.Min(e.Speed * 1.2 * StatusEffects.SpeedFactor(e), MaxSpeed);
                wishX = (float)(-dx / len * speed);
                wishZ = (float)(-dz / len * speed);
                return true;
            }

            default:
                return false;
        }
    }

    private static void StartSearch(AiMind m, NpcSystem.NpcState st, Vec3d goal)
    {
        Go(m, st, AiState.Search, 0f);
        m.Goal = goal;
        m.HasGoal = true;
    }

    /// <summary>Oído: el ruido más cercano emitido desde la última vez. Deja el punto en m.HeardPos (marco local).</summary>
    private bool Listen(Entity e, AiMind m, Vec3d local)
    {
        long seq = AiNoise.Sequence;
        bool any = false;
        double best = double.MaxValue;
        for (long i = Math.Max(m.NoiseSeq, seq - AiNoise.Capacity); i < seq; i++)
        {
            if (!AiNoise.TryGet(i, out var n) || AiNoise.Now - n.Time > 2.0 || n.Source == e.Id) continue;
            double dx = _scale.DeltaX(e.Position.X, n.Pos.X), dz = n.Pos.Z - e.Position.Z;
            double d = Math.Sqrt(dx * dx + dz * dz);
            if (d > n.Radius || Math.Abs(n.Pos.Y - e.Position.Y) > 20.0 || d >= best) continue;
            best = d; any = true;
            m.HeardPos = new Vec3d(local.X + dx, n.Pos.Y, local.Z + dz);
        }
        m.NoiseSeq = seq;
        return any;
    }

    /// <summary>Camina hacia 'goal' siguiendo un camino A* (replanificado cada ~1 s y mientras quede presupuesto de búsquedas por frame).</summary>
    private void Follow(Entity e, NpcSystem.NpcState st, Vec3d local, Vec3d goal, float dt, double factor, out float wishX, out float wishZ)
    {
        wishX = wishZ = 0f;
        st.RepathTimer -= dt;
        if ((st.Path == null || st.RepathTimer <= 0f) && _budget > 0)
        {
            _budget--;
            st.RepathTimer = 0.8f + (float)_rng.NextDouble() * 0.4f;
            st.Path = VoxelPathfinder.FindPath(_world, Blocks.Registry, StandCell(local), StandCell(goal), maxNodes: 400);
            st.PathIndex = 0;
        }

        double tx = goal.X, tz = goal.Z;
        if (st.Path != null)
        {
            while (st.PathIndex < st.Path.Count)
            {
                var w = st.Path[st.PathIndex];
                double wx = w.X + 0.5 - local.X, wz = w.Z + 0.5 - local.Z;
                if (wx * wx + wz * wz < 0.2) { st.PathIndex++; continue; }
                tx = w.X + 0.5; tz = w.Z + 0.5;
                break;
            }
        }

        double mx = tx - local.X, mz = tz - local.Z, len = Math.Sqrt(mx * mx + mz * mz);
        if (len > 1e-6)
        {
            double speed = Math.Min(e.Speed * factor * StatusEffects.SpeedFactor(e), MaxSpeed);
            wishX = (float)(mx / len * speed);
            wishZ = (float)(mz / len * speed);
        }
    }

    /// <summary>La lógica anterior (sin estados), que siguen usando los depredadores de la fauna.</summary>
    private bool Legacy(Entity e, NpcSystem.NpcState st, Vec3d local, Vec3d player, PlayerState target, EventHub hub,
        out float wishX, out float wishZ, float dt)
    {
        wishX = wishZ = 0f;
        double dx = player.X - local.X, dz = player.Z - local.Z, dy = player.Y - local.Y;
        double dist = Math.Sqrt(dx * dx + dz * dz);

        double aggro = e.GetFloat("aggro");
        if (dist <= aggro && dist > 1.2 && Visibility is { } sight)
            aggro *= sight(local + new Vec3d(0, 1.4, 0), player + new Vec3d(0, 1.4, 0));

        if (target.Hp <= 0f || dist > aggro || Math.Abs(dy) > 10)
        {
            st.Path = null;
            return false;
        }

        if (dist <= 1.2 && Math.Abs(dy) < 1.8)
        {
            if (st.AttackCooldown <= 0f)
            {
                st.AttackCooldown = e.GetFloat("attack_cooldown");
                hub.Send(target, new GameEvent(GameEvents.Melee, e, e.GetFloat("damage") + Combat.Attack(e)));
            }
            return true;
        }

        Follow(e, st, local, player, dt, 1.0, out wishX, out wishZ);
        return true;
    }

    private static CellCoord StandCell(Vec3d p) =>
        new(IntMath.FloorToInt(p.X), IntMath.FloorToInt(p.Y + 0.1), IntMath.FloorToInt(p.Z));
}
